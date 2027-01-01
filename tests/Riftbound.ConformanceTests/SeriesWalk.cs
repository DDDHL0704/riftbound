using System.Text.Json;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Run = Riftbound.ConformanceTests.SealedSubmittedOpeningTests.Run;

namespace Riftbound.ConformanceTests;

// Tournament rules 404, 407. Keep a single room, journal and random stream across all games.
public sealed partial class SeriesWalk(int seed)
{
    private static readonly string[] Players = ["alice", "bob"];
    private readonly Random random = new(seed);
    private string format = (seed % 3) switch { 0 => "standard", 1 => "sealed", _ => "draft" };
    private readonly HashSet<string> records = [];
    private readonly List<string> stops = [];
    private readonly Dictionary<string, int> commands = [];
    private readonly Dictionary<string, OfficialDecklist> decks = [];
    private readonly Dictionary<string, string[]> sideboards = [];
    private readonly Dictionary<string, string[]> previousPrivate = [];
    private Run run = null!;
    private int game, step, checks, swaps, fields, picks, mulligans;
    private readonly List<string> orders = [];
    private readonly List<string> stopRecords = [];
    private string last = "";
    private MatchState State => run.State;
    public string Summary() => JsonSerializer.Serialize(new { format, game, step, last, checks, swaps, fields, picks, mulligans,
        records = records.Order(), stops, stopRecords, orders, commands });

    // The external rule walk observes accepted transitions, never exploratory choices.
    private Action<int, MatchState, string, GameCommand, ResolutionResult>? observe;
    private Func<MatchState, ActionPromptDto, GameCommand?>? prefer;
    private Func<int, MatchJournalEntry, GameCommand?, IMatchSession, Task>? resume;
    private MatchClockTests.TestClock? clock;
    private bool FullGame => observe is not null || resume is not null;
    private bool FocusedResume => resume is not null && seed % 15 is 0 or 1 or 3;
    private bool single;
    private readonly HashSet<string> cheapReactions = [];

    public Task PlayStandard(bool bestOfThree,
        Action<int, MatchState, string, GameCommand, ResolutionResult> onStep)
    {
        return ObserveGames("standard", bestOfThree, onStep);
    }

    internal Task ObserveGames(string kind, bool bestOfThree,
        Action<int, MatchState, string, GameCommand, ResolutionResult> onStep,
        Func<MatchState, ActionPromptDto, GameCommand?>? preferAction = null)
    {
        format = kind;
        single = !bestOfThree;
        observe = onStep;
        prefer = preferAction;
        return Play();
    }

    internal Task PlayForResume(string mode, MatchClockTests.TestClock time,
        Func<int, MatchJournalEntry, GameCommand?, IMatchSession, Task> onStep)
    {
        format = mode == "sealed" ? "sealed" : "standard";
        single = mode == "single";
        clock = time;
        resume = onStep;
        return Play();
    }

    public async Task Play()
    {
        var set = limitedSet ?? new[] { "OGN", "SFD", "RAD" }[seed / 3 % 3];
        run = new(options: single ? MatchSessionOptions.ForOpeningRule(OpeningRules.Standard)
            : format == "standard" ? MatchSessionOptions.ForConstructedSeries()
            : MatchSessionOptions.ForSealed(set, null, 3, format == "draft"), seed: seed, timeProvider: clock);
        foreach (var player in Players)
        {
            await run.Join(player);
            if (resume is not null) await resume(1, run.Journal.Entries[^1], null, run.Live);
        }
        var catalog = await OfficialCardCatalog.LoadRuntimeAsync();
        if (limitedSet != null) prints = catalog.Cards.ToDictionary(c => c.CardNo);
        if (format == "draft")
        {
            var hands = new Dictionary<(string, int), (string CardNo, bool Foil)[]>();
            var picked = Players.ToDictionary(player => player, _ => new List<string>());
            for (var round = 1; round <= PassDraft.PerSeat; round++)
            foreach (var player in Players)
            {
                var draft = run.Live.SnapshotFor(player).Draft!;
                var card = limitedSet == null ? draft.Cards[random.Next(draft.Cards.Count)] : DraftChoice(draft);
                if (limitedSet != null)
                {
                    Assert.Equal(round, draft.PickNumber);
                    Assert.Equal(PassDraft.PackSize - (round - 1) % PassDraft.PackSize, draft.Cards.Count);
                    // Copy IDs are local to one pick. Only the prints and foil flags survive the pass.
                    if (hands.Remove((player, round), out var passed))
                        Assert.True(passed.SequenceEqual(draft.Cards.Select(c => (c.CardNo, c.Foil)).Order()));
                    if (draft.Cards.Count > 1)
                        hands[(Players.Single(p => p != player), round + 1)] = draft.Cards
                            .Where(c => c.CopyId != card.CopyId).Select(c => (c.CardNo, c.Foil)).Order().ToArray();
                    picked[player].Add(card.CardNo);
                }
                var prompt = run.Live.PromptFor(player);
                var raw = JsonSerializer.SerializeToElement(new { cmdType = CommandTypes.DraftPick, pickNumber = round,
                    copyId = card.CopyId, promptId = prompt.PromptId, snapshotTick = prompt.SnapshotTick });
                var prior = State;
                var pick = new DraftPickCommand(round, card.CopyId);
                var result = await run.Act(player, pick, raw);
                observe?.Invoke(0, prior, player, pick, result);
                picks++;
            }
            if (limitedSet != null)
                foreach (var player in Players)
                    Assert.True(picked[player].Order().SequenceEqual(State.PlayerSealedPools![player].Pool
                        .SelectMany(pair => Enumerable.Repeat(pair.Key, pair.Value)).Order()));
            await Check();
        }
        foreach (var player in Players)
        {
            if (format == "standard")
                (decks[player], sideboards[player]) = targetPlan is null
                    ? Constructed(catalog, player == "alice")
                    : (targetPlan.Deck(seed, player == "alice" ? 0 : 1), []);
            else
            {
                var pool = State.PlayerSealedPools![player];
                if (limitedSet == null) decks[player] = await SealedSubmittedOpeningTests.Deck(pool, false, false, 1);
                sideboards[player] = [];
            }
        }
        for (game = 1; game <= 3; game++)
        {
            step = 0;
            await Open(catalog);
            await PlayGame();
            if (State.Status == MatchStatuses.Finished) break;
        }
        Assert.Equal(MatchStatuses.Finished, State.Status);
        if (!single) Assert.Equal(2, State.SeriesState!.Games.Count(g => g.WinnerPlayerId == State.WinnerPlayerId));
    }

    private async Task Act(string player, GameCommand command, bool cold = true)
    {
        last = $"{game}/{step} {player} {command.CmdType}";
        commands[command.CmdType] = commands.GetValueOrDefault(command.CmdType) + 1;
        var before = State;
        clock?.Advance(100);
        var payment = await WatchPayment(command, player);
        var result = await run.Act(player, command);
        payment?.Invoke(result);
        if (resume is not null) await resume(game, run.Journal.Entries[^1], command, run.Live);
        observe?.Invoke(game, before, player, command, result);
        // A public battle record can name an older incarnation. The shared check proves its generation before scanning private IDs.
        FullGameEndToEndTests.AssertNoHiddenZoneLeak(result);
        if (command is SurrenderCommand && State.Status != MatchStatuses.Finished)
            foreach (var viewer in Players)
            {
                var history = await run.Live.ReadEventHistoryAsync(viewer, 0, 100, default);
                Assert.Null(history.Error);
                Assert.Empty(history.Batches);
            }
        // Full-length games verify the whole journal in Check at each game boundary.
        // Keep the short surrender walk's original checkpoints unchanged.
        if (cold && !FullGame) await Check();
    }

    private async Task Check()
    {
        // Reconnect adds seat preferences to stored prompts. Compare what the players actually receive on both sides.
        string View(string player) => MatchStateHasher.HashValue(new { view = run.Live.SnapshotFor(player), prompt = run.Live.PromptFor(player) });
        var before = Players.ToDictionary(player => player, View);
        await run.Cold();
        foreach (var viewer in Players)
        {
            Assert.Equal(before[viewer], View(viewer));
            var other = viewer == "alice" ? "bob" : "alice";
            var snapshot = run.Live.SnapshotFor(viewer);
            var prompt = JsonSerializer.Serialize(run.Live.PromptFor(viewer));
            Assert.Contains(other, snapshot.Players.Keys);
            var visible = JsonSerializer.SerializeToElement(snapshot.Players[other], JsonSerializerOptions.Web);
            var zones = visible.GetProperty("zones");
            if (State.PlayerZones.TryGetValue(other, out var cards))
            {
                Assert.False(zones.TryGetProperty("mainDeck", out _));
                Assert.False(zones.TryGetProperty("runeDeck", out _));
                var objects = visible.GetProperty("objects");
                var hidden = cards.Hand.Where(id => !CoreRuleEngine.IsPubliclyRevealedHandCard(State, id)).ToArray();
                Assert.Equal(hidden.Length, zones.GetProperty("handHidden").GetInt32());
                Assert.Equal(cards.Hand.Except(hidden).Order(StringComparer.Ordinal),
                    zones.GetProperty("hand").EnumerateArray().Select(id => id.GetString()));
                foreach (var id in hidden.Concat(cards.MainDeck.Where(id => !CoreRuleEngine.IsPubliclyRevealedDeckCard(State, id)))
                    .Concat(cards.RuneDeck))
                    if (!CoreRuleEngine.CanViewObservedDeckCard(State, id, viewer))
                    {
                        Assert.False(objects.TryGetProperty(id, out _), id);
                        Assert.DoesNotContain(JsonSerializer.Serialize(id), prompt);
                    }
            }
            if (previousPrivate.TryGetValue(other, out var ids))
            {
                // A new game may reuse an ID. Current private IDs were checked above even if they were reused.
                var view = JsonSerializer.Serialize(snapshot);
                foreach (var id in ids.Where(id => !State.CardObjects.ContainsKey(id)))
                {
                    Assert.DoesNotContain(JsonSerializer.Serialize(id), view);
                    Assert.DoesNotContain(JsonSerializer.Serialize(id), prompt);
                }
            }
        }
        checks++;
    }

    private (OfficialDecklist, string[]) Constructed(OfficialCardCatalog catalog, bool annie, bool includeStandby = false)
    {
        // Annie supplies a real end-step response window even when no other triggered skill is on the chain.
        var legend = annie ? "OGS·017/024" : "UNL-181/219";
        var champion = annie ? "OGS·001/024" : "UNL-022/219";
        if (FullGame)
        {
            var roles = catalog.Cards.Where(c => c.CardCategoryName == "传奇" && c.CardColorList.Count == 2
                && c.Hero.Length > 0 && ChinaStandardBanList.IsAllowed(c, OfficialDeckFormat.ChinaStandard20260724))
                .DistinctBy(c => c.Hero).OrderBy(c => c.CardNo, StringComparer.Ordinal).ToArray();
            // A few constructed seeds bring the actual cards for extra turns, copies,
            // control changes and standby. The other seeds retain the full role rotation.
            var selected = FocusedResume
                ? roles.Single(c => c.Hero == (annie ? "烈娜塔·戈拉斯克" : "乐芙兰"))
                : roles[(seed % roles.Length + (annie ? 0 : roles.Length / 2)) % roles.Length];
            legend = selected.CardNo;
            champion = catalog.Cards.First(c => c.CardCategoryName == "英雄单位" && c.Hero == selected.Hero
                && ChinaStandardBanList.IsAllowed(c, OfficialDeckFormat.ChinaStandard20260724)
                && c.CardColorList.All(t => RuneTrait.IsNeutral(t) || selected.CardColorList.Contains(t))).CardNo;
        }
        var source = catalog.Cards.Single(c => c.CardNo == legend);
        var championName = catalog.Cards.Single(c => c.CardNo == champion).CardName;
        var legal = catalog.Cards.Where(c => ChinaStandardBanList.IsAllowed(c, OfficialDeckFormat.ChinaStandard20260724)
            && c.CardColorList.All(t => RuneTrait.IsNeutral(t) || source.CardColorList.Contains(t))).ToArray();
        var shuffled = legal.Where(c => c.CardCategoryName is "单位" or "英雄单位" or "装备" or "法术"
                && c.CardName != championName && c.CardGroupLimit != 1 && !c.CardEffect.Contains("{{唯我}}"))
            .DistinctBy(c => c.CardName).OrderBy(_ => random.Next()).ToArray();
        var cheap = shuffled.Where(c => c.CardCategoryName == "单位" && c.Energy <= 3 && (c.ReturnEnergy ?? 0) == 0);
        var preferred = !FullGame ? [] : shuffled.Where(c => c.CardCategoryName == "法术"
            && c.CardEffect.Contains("反应") && c.Energy <= 2 && (c.ReturnEnergy ?? 0) == 0).Take(2);
        if (!single) cheapReactions.UnionWith(preferred.Select(c => c.CardNo));
        var standby = shuffled.Where(c => StandbyParser.HasPrintedKeyword(c.CardEffect)).Take(includeStandby ? 3 : 0);
        var focus = legal.Where(c => FocusedResume && (c.CardNo is "OGN·122/298" or "UNL-081/219"
            || (c.CardNo is "SFD·202/221" or "UNL-200/219") && c.Hero == source.Hero));
        var names = focus.Concat(cheap.Take(7)).Concat(standby).Concat(preferred).Concat(shuffled)
            .Select(c => c.CardNo).Distinct().Take(17).ToArray();
        var colors = !FullGame ? ["red"] : source.CardColorList;
        var runes = colors.Select(color => legal.First(c => SealedDeckRules.IsBasicRune(c)
            && c.CardColorList.Contains(color)).CardNo).ToArray();
        var fields = legal.Where(c => c.CardCategoryName == "战场").DistinctBy(c => c.CardName)
            .OrderBy(_ => random.Next()).OrderByDescending(c => annie && c.CardNo == (FocusedResume ? "UNL-206/219" : "RAD·162/167"))
            .Take(3).Select(c => c.CardNo).ToArray();
        var deck = new OfficialDecklist(legend, champion, [champion, .. names.Take(13).SelectMany(no => Enumerable.Repeat(no, 3))],
            Enumerable.Range(0, 12).Select(i => runes[i % runes.Length]).ToArray(), fields);
        return (deck, names[13..]);
    }

    private void Swap(OfficialCardCatalog catalog, string player)
    {
        var deck = decks[player];
        var main = deck.MainDeck.ToArray();
        if (format == "standard")
        {
            var index = random.Next(1, main.Length);
            var board = sideboards[player] = sideboards[player].ToArray();
            var incoming = random.Next(board.Length);
            // A card swapped out earlier may still have copies in the main deck.
            if (main[index] == board[incoming])
                index = Array.FindIndex(main, 1, no => no != board[incoming]);
            (main[index], board[incoming]) = (board[incoming], main[index]);
        }
        else
        {
            var pool = State.PlayerSealedPools![player];
            var context = SealedRoomPools.DeckContext(State.SessionOptions!, pool);
            var spare = pool.Pool.Where(pair => pair.Value > main.Count(no => no == pair.Key))
                .Select(pair => pair.Key).Order(StringComparer.Ordinal).OrderBy(_ => random.Next());
            var start = random.Next(main.Length);
            var incoming = spare.ToArray();
            bool TryReplace(int index)
            {
                var old = main[index];
                foreach (var no in incoming.Where(no => no != old))
                {
                    main[index] = no;
                    if (OfficialDeckValidator.Validate(deck with { MainDeck = main }, catalog, OfficialDeckFormat.Sealed, context).IsValid)
                        return true;
                }
                main[index] = old;
                return false;
            }
            if (!Enumerable.Range(0, main.Length).Any(i => TryReplace((start + i) % main.Length))) return;
        }
        decks[player] = deck with { MainDeck = main };
        swaps++;
    }

    private async Task Submit(string player)
    {
        var deck = decks[player];
        var viewer = Players.Single(p => p != player);
        var before = run.Live.SnapshotFor(viewer);
        await Act(player, new SubmitDeckCommand(deck.LegendCardNo, deck.ChampionCardNo, deck.MainDeck,
            deck.RuneDeck, deck.Battlefields, Sideboard: !single && format == "standard" ? sideboards[player] : null));
        var after = run.Live.SnapshotFor(viewer);
        Assert.Equal(before.OpeningSetup?.Sideboard, after.OpeningSetup?.Sideboard);
        Assert.Equal(before.OpeningSetup?.OwnDeck?.MainDeck, after.OpeningSetup?.OwnDeck?.MainDeck);
        Assert.Equal(before.OpeningSetup?.OwnDeck?.Sideboard, after.OpeningSetup?.OwnDeck?.Sideboard);
        Assert.Equal(before.SealedPool?.Pool, after.SealedPool?.Pool);
        var submitted = run.Journal.Entries[^1].Events;
        if (single)
        {
            // CN 108.3.e. Standard singles publicly identify the selected champion
            // (also in the submitted main deck) and legend, never the remaining cards.
            var entry = Assert.Single(submitted);
            Assert.Equal("DECK_SUBMITTED", entry.Kind);
            Assert.Equal(deck.ChampionCardNo, entry.Payload["championCardNo"]);
            Assert.Equal(deck.LegendCardNo, entry.Payload["legendCardNo"]);
            Assert.Equal(player, entry.Payload["playerId"]);
            Assert.Equal(deck.MainDeck.Count, entry.Payload["mainDeckCount"]);
            Assert.Equal(deck.RuneDeck.Count, entry.Payload["runeDeckCount"]);
            Assert.Equal(deck.Battlefields.Count, entry.Payload["battlefieldCount"]);
            Assert.Equal(6, entry.Payload.Count);
        }
        var exposed = JsonSerializer.Serialize(new { snapshot = after with { OpeningSetup = null, SealedPool = null },
            prompt = run.Live.PromptFor(viewer) });
        var eventText = JsonSerializer.Serialize(submitted);
        foreach (var no in deck.MainDeck.Concat(sideboards[player]).Distinct())
        {
            Assert.DoesNotContain(JsonSerializer.Serialize(no), exposed);
            if (!single || no != deck.ChampionCardNo)
                Assert.DoesNotContain(JsonSerializer.Serialize(no), eventText);
        }
    }

    private async Task Open(OfficialCardCatalog catalog)
    {
        if (single)
        {
            foreach (var player in Players) await Submit(player);
            foreach (var player in Players) await Act(player, new ReadyCommand());
            await Mulligan(State.ActivePlayerId);
            return;
        }
        var chooser = run.Live.SnapshotFor("alice").Series!.PlayOrderChooserPlayerId!;
        if (game > 1) Assert.NotEqual(State.SeriesState!.Games[game - 2].WinnerPlayerId, chooser);
        var goFirst = random.Next(2) == 1;
        await Act(chooser, new ChoosePlayOrderCommand(goFirst));
        orders.Add(goFirst ? "first" : "second");
        if (format == "standard")
        {
            if (game == 1) foreach (var player in Players) await Submit(player);
            foreach (var player in Players)
            {
                var options = run.Live.PromptFor(player).Candidates!.Single(c => c.Action == CommandTypes.ChooseSeriesBattlefield).Sources!;
                await Act(player, new ChooseSeriesBattlefieldCommand(options[random.Next(options.Count)].Id));
                fields++;
            }
        }
        foreach (var player in Players)
        {
            if (limitedSet != null)
            {
                var deck = LimitedDeck(catalog, player);
                if (game > 1 && !deck.MainDeck.Order().SequenceEqual(decks[player].MainDeck.Order())) swaps++;
                decks[player] = deck;
            }
            else if (game > 1) Swap(catalog, player);
            if (format != "standard")
            {
                var pool = State.PlayerSealedPools![player].Pool;
                var used = run.Live.SnapshotFor(player).Series!.UsedBattlefields[player];
                var choices = catalog.Cards.Where(c => c.CardCategoryName == "战场"
                    && pool.GetValueOrDefault(c.CardNo) > used.Count(n => n == c.CardNo)).ToArray();
                var field = choices.Length == 0 ? SealedDeckRules.BlankBattlefieldCardNo : choices[random.Next(choices.Length)].CardNo;
                decks[player] = decks[player] with { Battlefields = [field] };
                if (choices.Length > 0) fields++;
            }
            if (format != "standard" || game > 1) await Submit(player);
        }
        foreach (var player in Players) await Act(player, new ReadyCommand());
        var first = State.SeriesState!.Games[^1].FirstPlayerId!;
        Assert.Equal(goFirst, chooser == first);
        await Mulligan(first);
    }

    private async Task Mulligan(string first)
    {
        Assert.Empty(State.MulliganCompletedPlayerIds);
        Assert.Empty(State.CardPlays.Finalized);
        Assert.Empty(State.CardPlays.Resolved);
        Assert.Empty(ExpiringRecords());
        foreach (var player in new[] { first, Players.Single(p => p != first) })
        {
            var hand = State.PlayerZones[player].Hand;
            var replaced = hand.OrderBy(_ => random.Next()).Take(random.Next(3)).ToArray();
            await Act(player, new MulliganCommand(replaced));
            mulligans += replaced.Length;
        }
        Assert.Equal(Players, State.MulliganCompletedPlayerIds);
    }

    // Force a game boundary before an unused grant or a once-per-turn receipt is cleared normally.
    private IEnumerable<string> ExpiringRecords()
    {
        if (State.RuleTextModeUses is { Uses.Count: > 0 }) yield return "mode";
        if (State.CardObjects.Values.Any(c => c.UntilEndOfTurnEffects.Any(m =>
            m.StartsWith(TemporaryUnitEffectRules.DamagePreventionPrefix, StringComparison.Ordinal))))
            yield return "prevention";
        foreach (var marker in State.UntilEndOfTurnEffects)
            if (marker.StartsWith(CoreRuleEngine.NextUnitPlayGrantPrefix, StringComparison.Ordinal)
                || marker.StartsWith(CoreRuleEngine.FirstConquestUsePrefix, StringComparison.Ordinal))
                yield return MarkerName(marker);
    }

    private static string MarkerName(string marker) => marker.Split([':', '|'], 2)[0];

    private void Observe()
    {
        if (State.CardObjects.Values.Any(c => c.MovementCountThisTurn != 0)) records.Add("move");
        if (State.DestroyedUnitOwnerIdsThisTurn.Count > 0) records.Add("destroyed");
        if (State.PlayerCardsPlayedThisTurn.Values.Any(n => n > 0)) records.Add("cardCount");
        if (State.CardPlays.Finalized.Count > 0) records.Add("played");
        if (State.CardPlays.Resolved.Count > 0) records.Add("resolved");
        if (State.DeathLedger.Counts.Count != 0) records.Add("death");
        if (State.DrawLedger.Counts.Count != 0) records.Add("draw");
        if (State.RunePools.Values.Any(pool => pool.PaidPowerThisTurn > 0)) records.Add("power");
        if (State.BattlefieldConquests is { Entries.Count: > 0 }) records.Add("conquest");
        records.UnionWith(State.UntilEndOfTurnEffects.Select(MarkerName));
    }

    private async Task PlayGame()
    {
        // Split the first two games so both transitions are exercised.
        var loser = FullGame ? null
            : game == 2 ? State.SeriesState!.Games[0].WinnerPlayerId! : Players[random.Next(2)];
        var target = new[] { "stack", "choice", "duel", "battle", "end", "opponent" }[(seed / 3 + game * 2) % 6];
        var minimum = random.Next(5, 12);
        while (State.Status == MatchStatuses.InProgress && (single || State.SeriesState!.Games.Count == game))
        {
            if (step >= 1200) throw new InvalidOperationException("Game exceeded 1200 actions");
            Observe();
            var windows = new List<string>();
            if (State.StackItems.Count > 0) windows.Add("stack");
            if (State.PendingRuleChoice != null || State.PendingCardChoice != null || State.PendingHandChoice != null || State.PendingPayment != null) windows.Add("choice");
            if (State.BattleState.IsActive) windows.Add("battle");
            if (State.SpellDuelState.IsActive) windows.Add("duel");
            if (State.EndStep != null) windows.Add("end");
            if (State.TurnPlayerId != loser) windows.Add("opponent");
            var expiring = ExpiringRecords().ToArray();
            records.UnionWith(expiring);
            if (loser is not null && (game < 3 && expiring.Length > 0
                || step >= minimum && (windows.Contains(target) || step >= (target == "battle" ? 48 : 32))))
            {
                stops.Add(windows.Count == 0 ? "main" : string.Join("+", windows));
                stopRecords.Add(string.Join("+", State.UntilEndOfTurnEffects.Select(MarkerName).Union(expiring).Order()));
                foreach (var p in Players)
                    previousPrivate[p] = State.PlayerZones[p].Hand.Concat(State.PlayerZones[p].MainDeck).ToArray();
                await Act(loser, new SurrenderCommand());
                return;
            }
            var prompt = Players.Select(run.Live.PromptFor).First(p => p.Actionable);
            last = $"{game}/{step} {prompt.PlayerId} {string.Join(",", prompt.EnabledActions())}";
            var command = prefer?.Invoke(State, prompt)
                ?? (limitedSet == null ? await Next(State, prompt) : await LimitedAction(prompt));
            if (limitedSet != null) Assert.Contains(command.CmdType, prompt.EnabledActions());
            step++;
            await Act(prompt.PlayerId, command, step % 6 == 0);
        }
        stops.Add("normal");
        if (resume is null) await Check();
    }

    private async Task<GameCommand> Next(MatchState state, ActionPromptDto prompt)
    {
        var actions = prompt.EnabledActions();
        // A discard replacement suspends the original hand choice (CN 370, 371.2).
        // Answer the current payment prompt before returning to hand selection.
        if (actions.Contains(CommandTypes.ChooseHandCards) && state.PendingHandChoice is { } hand)
            return new ChooseHandCardsCommand(hand.ChoiceId, hand.ChoiceWindow,
                hand.LegalObjectIds.OrderBy(_ => random.Next()).Take(hand.RequiredCount).ToArray());
        if (targetPlan != null && (actions.Contains(CommandTypes.EndTurn) || actions.Contains(CommandTypes.PassFocus)
            || actions.Contains(CommandTypes.PassPriority)) && await PreferredAction(state, prompt) is { } preferredAction)
            return preferredAction;
        var moves = TokenRecoveryWalkTests.Moves(prompt).Where(m => m.Destination != "BASE").ToArray();
        // Singles spend their runes aggressively. Series also exercise off-turn
        // reactions by leaving up to two ready runes when holding one.
        bool reserve = cheapReactions.Count != 0 && state.PlayerZones[prompt.PlayerId].Hand
            .Any(id => cheapReactions.Contains(state.CardObjects[id].CardNo!));
        if (FullGame && (actions.Contains(CommandTypes.PassFocus) || actions.Contains(CommandTypes.PassPriority)))
        {
            if (reserve && prompt.PlayerId != state.TurnPlayerId && actions.Contains(CommandTypes.TapRune)
                && state.RunePools[prompt.PlayerId].Mana < 2)
            {
                var runes = prompt.Candidates!.First(c => c.Enabled && c.Action == CommandTypes.TapRune).Sources!;
                if (runes.Count > 0) return new TapRuneCommand(runes[random.Next(runes.Count)].Id);
            }
            if (limitedSet == null && actions.Contains(CommandTypes.PlayCard))
            {
                var response = TokenRecoveryWalkTests.Choose(state, prompt, random);
                if (response is PlayCardCommand && (await ProbePayment(new CoreRuleEngine(), state, prompt, response, "walk")).Accepted) return response;
            }
        }
        if (actions.Contains(CommandTypes.EndTurn))
        {
            if (resume is not null && await ResumeAction(state, prompt) is { } focus) return focus;
            // Leave an occasional single on home defence through its first
            // deck cycle. Ordinary races almost never reach burnout (CN 432).
            if (single && seed % 64 == 0 && state.TurnNumber <= 72)
            {
                moves = [];
                if (state.TurnNumber > 4 && random.Next(10) != 0) return new EndTurnCommand();
            }
            if (moves.Length > 0 && random.Next(4) != 0)
            {
                var attacks = moves.Where(m => state.BattlefieldStates.TryGetValue(m.Destination, out var field)
                    && field.OccupantControllerIds.Any(id => id != prompt.PlayerId)).ToArray();
                var choices = attacks.Length > 0 ? attacks : moves;
                return choices[random.Next(choices.Length)];
            }
            if (actions.Contains(CommandTypes.TapRune))
            {
                var runes = prompt.Candidates!.First(c => c.Action == CommandTypes.TapRune && c.Enabled).Sources!;
                if (runes.Count > (reserve && state.TurnNumber > 4 ? 2 : 0)) return new TapRuneCommand(runes[random.Next(runes.Count)].Id);
            }
            if (FullGame && actions.Contains(CommandTypes.RecycleRune)
                && state.RunePools[prompt.PlayerId].TotalPower == 0 && random.Next(4) == 0)
            {
                var choices = prompt.Candidates!.First(c => c.Enabled && c.Action == CommandTypes.RecycleRune).Sources!;
                if (choices.Count != 0) return new RecycleRuneCommand(choices[random.Next(choices.Count)].Id);
            }
            if (limitedSet == null && actions.Contains(CommandTypes.PlayCard))
            {
                var engine = new CoreRuleEngine();
                for (var i = 0; i < 5; i++)
                {
                    var candidate = TokenRecoveryWalkTests.Choose(state, prompt, random);
                    if (candidate is not PlayCardCommand) continue;
                    var legal = await ProbePayment(engine, state, prompt, candidate, "walk");
                    if (legal.Accepted) return candidate;
                }
            }
        }
        var choice = TokenRecoveryWalkTests.TryFinish(state, prompt, moves, random);
        // Keep the walk's choices unchanged when available. Forced effects may require
        // a different declaration, such as splitting damage or refusing a play cost.
        if (choice == null)
        {
            var engine = new CoreRuleEngine();
            foreach (var option in PromptCommandAuditTests.Offered(state, prompt)
                .Where(c => c is not SurrenderCommand))
                if ((await engine.ResolveAsync(state, new("walk", prompt.PlayerId, option.CmdType), option, default)).Accepted)
                    return option;
            throw new InvalidOperationException("No legal continuation in the current prompt");
        }
        // A list of eligible objects is not a legal combination. Try each prompt step in order.
        if (choice is ChooseCardsCommand or PayCostCommand)
        {
            var engine = new CoreRuleEngine();
            async Task<bool> Legal(GameCommand option) => (await ProbePayment(engine, state, prompt, option, "walk")).Accepted;
            if (await Legal(choice)) return choice;
            var candidate = prompt.Candidates!.First(c => c.Enabled && c.Action == choice.CmdType);
            if (choice is ChooseCardsCommand pick && candidate.SelectionSteps is { } steps)
            {
                var ids = steps.Where(s => s.Required).Select(s => s.Choices[random.Next(s.Choices.Count)].Id).ToArray();
                var required = pick with { ChosenObjectIds = ids };
                if (await Legal(required)) return required;
            }
            if (choice is PayCostCommand pay)
                foreach (var option in (IEnumerable<ActionPromptChoiceDto>)candidate.Metadata!["paymentChoices"]!)
                {
                    var other = pay with { PaymentChoiceIds = [option.Id] };
                    if (await Legal(other)) return other;
                }
        }
        return choice;
    }

    private async Task<GameCommand?> ResumeAction(MatchState state, ActionPromptDto prompt)
    {
        var player = prompt.PlayerId;
        var hand = state.PlayerZones[player].Hand.Select(id => state.CardObjects[id]);
        var engine = new CoreRuleEngine();
        async Task<bool> Legal(GameCommand play) => (await engine.ResolveAsync(state,
            new("walk", player, play.CmdType), play, default)).Accepted;

        if (FocusedResume)
        {
            var runes = state.PlayerZones[player].Base.Select(id => state.CardObjects[id])
                .Where(c => !c.IsExhausted && c.Tags.Contains(CardObjectTags.RuneCard)).ToArray();
            // Let both players draw and channel to ten before racing in one single out of five.
            if (seed % 15 == 0 && state.TurnNumber <= 24 && state.ExtraTurnPlayerId is null
                && state.ResumeTurnPlayerId is null)
            {
                var warp = hand.FirstOrDefault(c => c.CardNo == "OGN·122/298");
                var blue = runes.Where(c => c.Tags.Contains("COLOR:blue", StringComparer.OrdinalIgnoreCase)).Take(4).ToArray();
                if (warp is not null && runes.Length >= 10 && blue.Length == 4)
                {
                    var costs = runes.Except(blue).Concat(blue).Take(10).Select(c => "TAP_RUNE:" + c.ObjectId)
                        .Concat(blue.Select(c => "RECYCLE_RUNE:" + c.ObjectId)).ToArray();
                    var play = new PlayCardCommand(warp.ObjectId, warp.CardNo!, [], OptionalCosts: costs);
                    if (await Legal(play)) return play;
                }
                return new EndTurnCommand();
            }
            if (runes.Length >= 5 && hand.FirstOrDefault(c => c.CardNo == "SFD·202/221") is { } take
                && runes.FirstOrDefault(c => c.Tags.Contains("COLOR:blue")) is { } blueRune
                && runes.FirstOrDefault(c => c.Tags.Contains("COLOR:yellow")) is { } yellowRune)
            {
                var costs = runes.Take(5).Select(c => "TAP_RUNE:" + c.ObjectId)
                    .Concat(["RECYCLE_RUNE:" + blueRune.ObjectId, "RECYCLE_RUNE:" + yellowRune.ObjectId]).ToArray();
                foreach (var unit in state.CardObjects.Values.Where(c => c.ControllerId != player && !c.IsFaceDown
                    && c.Tags.Contains(CardObjectTags.UnitCard) && state.ObjectLocations.GetValueOrDefault(c.ObjectId)?.Zone == "BATTLEFIELD"))
                {
                    var play = new PlayCardCommand(take.ObjectId, take.CardNo!, [unit.ObjectId], OptionalCosts: costs);
                    if (await Legal(play)) return play;
                }
            }
        }

        if (prompt.Candidates?.FirstOrDefault(c => c.Enabled && c.Action == CommandTypes.HideCard)
            is { Sources: { Count: > 0 } sources, Destinations: { Count: > 0 } places } hide
            && hide.OptionalCosts?.Any(c => c.Id == "STANDBY_A") == true)
        {
            var id = sources[0].Id;
            var fee = new List<string> { "STANDBY_A" };
            if (state.RunePools[player].TotalPower == 0 && prompt.Candidates.FirstOrDefault(c =>
                c.Enabled && c.Action == CommandTypes.RecycleRune)?.Sources?.FirstOrDefault() is { } rune)
                fee.Add("RECYCLE_RUNE:" + rune.Id);
            var play = new HideCardCommand(id, state.CardObjects[id].CardNo!, places[0].Id, fee);
            if (await Legal(play)) return play;
        }
        return null;
    }
}
