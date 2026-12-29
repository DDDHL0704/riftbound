using System.Text.Json;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Run = Riftbound.ConformanceTests.SealedSubmittedOpeningTests.Run;

namespace Riftbound.ConformanceTests;

// Tournament rules 404, 407. Keep a single room, journal and random stream across all games.
public sealed class SeriesWalk(int seed)
{
    private static readonly string[] Players = ["alice", "bob"];
    private readonly Random random = new(seed);
    private readonly string format = (seed % 3) switch { 0 => "standard", 1 => "sealed", _ => "draft" };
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

    public async Task Play()
    {
        var set = new[] { "OGN", "SFD", "RAD" }[seed / 3 % 3];
        run = new(options: format == "standard" ? MatchSessionOptions.ForConstructedSeries()
            : MatchSessionOptions.ForSealed(set, null, 3, format == "draft"), seed: seed);
        foreach (var player in Players) await run.Join(player);
        var catalog = await OfficialCardCatalog.LoadRuntimeAsync();
        if (format == "draft")
        {
            for (var round = 1; round <= 52; round++)
            foreach (var player in Players)
            {
                var draft = run.Live.SnapshotFor(player).Draft!;
                var card = draft.Cards[random.Next(draft.Cards.Count)];
                var prompt = run.Live.PromptFor(player);
                var raw = JsonSerializer.SerializeToElement(new { cmdType = CommandTypes.DraftPick, pickNumber = round,
                    copyId = card.CopyId, promptId = prompt.PromptId, snapshotTick = prompt.SnapshotTick });
                await run.Act(player, new DraftPickCommand(round, card.CopyId), raw);
                picks++;
            }
            await Check();
        }
        foreach (var player in Players)
        {
            if (format == "standard")
                (decks[player], sideboards[player]) = Constructed(catalog, player == "alice");
            else
            {
                var pool = State.PlayerSealedPools![player];
                decks[player] = await SealedSubmittedOpeningTests.Deck(pool, false, false, 1);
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
        Assert.Equal(2, State.SeriesState!.Games.Count(g => g.WinnerPlayerId == State.WinnerPlayerId));
    }

    private async Task Act(string player, GameCommand command, bool cold = true)
    {
        last = $"{game}/{step} {player} {command.CmdType}";
        commands[command.CmdType] = commands.GetValueOrDefault(command.CmdType) + 1;
        await run.Act(player, command);
        if (cold) await Check();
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
                        Assert.False(objects.TryGetProperty(id, out _), id);
            }
            if (previousPrivate.TryGetValue(other, out var ids))
            {
                var json = JsonSerializer.Serialize(new { snapshot, prompt = run.Live.PromptFor(viewer) });
                foreach (var id in ids.Where(id => !State.CardObjects.ContainsKey(id)))
                    Assert.DoesNotContain(JsonSerializer.Serialize(id), json);
            }
        }
        checks++;
    }

    private (OfficialDecklist, string[]) Constructed(OfficialCardCatalog catalog, bool annie)
    {
        // Annie supplies a real end-step response window even when no other triggered skill is on the chain.
        var legend = annie ? "OGS·017/024" : "UNL-181/219";
        var champion = annie ? "OGS·001/024" : "UNL-022/219";
        var source = catalog.Cards.Single(c => c.CardNo == legend);
        var championName = catalog.Cards.Single(c => c.CardNo == champion).CardName;
        var legal = catalog.Cards.Where(c => ChinaStandardBanList.IsAllowed(c, OfficialDeckFormat.ChinaStandard20260724)
            && c.CardColorList.All(t => RuneTrait.IsNeutral(t) || source.CardColorList.Contains(t))).ToArray();
        var shuffled = legal.Where(c => c.CardCategoryName is "单位" or "英雄单位" or "装备" or "法术"
                && c.CardName != championName && c.CardGroupLimit != 1 && !c.CardEffect.Contains("{{唯我}}"))
            .DistinctBy(c => c.CardName).OrderBy(_ => random.Next()).ToArray();
        var cheap = shuffled.Where(c => c.CardCategoryName == "单位" && c.Energy <= 3 && (c.ReturnEnergy ?? 0) == 0);
        var names = cheap.Take(7).Concat(shuffled).Select(c => c.CardNo).Distinct().Take(17).ToArray();
        var runes = legal.First(c => SealedDeckRules.IsBasicRune(c) && c.CardColorList.Contains("red"));
        var fields = legal.Where(c => c.CardCategoryName == "战场").DistinctBy(c => c.CardName)
            .OrderBy(_ => random.Next()).OrderByDescending(c => annie && c.CardNo == "RAD·162/167")
            .Take(3).Select(c => c.CardNo).ToArray();
        var deck = new OfficialDecklist(legend, champion, [champion, .. names.Take(13).SelectMany(no => Enumerable.Repeat(no, 3))],
            Enumerable.Repeat(runes.CardNo, 12).ToArray(), fields);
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
            (main[index], board[incoming]) = (board[incoming], main[index]);
        }
        else
        {
            var pool = State.PlayerSealedPools![player];
            var context = SealedRoomPools.DeckContext(State.SessionOptions!, pool);
            var spare = pool.Pool.Where(pair => pair.Value > main.Count(no => no == pair.Key))
                .Select(pair => pair.Key).Order(StringComparer.Ordinal).OrderBy(_ => random.Next());
            var index = random.Next(main.Length);
            var old = main[index];
            foreach (var no in spare.Where(no => no != old))
            {
                main[index] = no;
                if (OfficialDeckValidator.Validate(deck with { MainDeck = main }, catalog, OfficialDeckFormat.Sealed, context).IsValid)
                    break;
                main[index] = old;
            }
            if (main[index] == old) return;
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
            deck.RuneDeck, deck.Battlefields, Sideboard: format == "standard" ? sideboards[player] : null));
        var after = run.Live.SnapshotFor(viewer);
        Assert.Equal(before.OpeningSetup?.Sideboard, after.OpeningSetup?.Sideboard);
        Assert.Equal(before.OpeningSetup?.OwnDeck?.MainDeck, after.OpeningSetup?.OwnDeck?.MainDeck);
        Assert.Equal(before.SealedPool?.Pool, after.SealedPool?.Pool);
        var exposed = JsonSerializer.Serialize(new { snapshot = after with { OpeningSetup = null, SealedPool = null },
            prompt = run.Live.PromptFor(viewer), events = run.Journal.Entries[^1].Events });
        foreach (var no in deck.MainDeck.Concat(sideboards[player]).Distinct())
            Assert.DoesNotContain(JsonSerializer.Serialize(no), exposed);
    }

    private async Task Open(OfficialCardCatalog catalog)
    {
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
            if (game > 1) Swap(catalog, player);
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
        Assert.Empty(State.MulliganCompletedPlayerIds);
        Assert.Empty(State.CardPlays.Finalized);
        Assert.Empty(State.CardPlays.Resolved);
        Assert.False(State.RuleTextModeUses is { Uses.Count: > 0 });
        Assert.DoesNotContain(State.UntilEndOfTurnEffects, marker => marker.StartsWith("NEXT_UNIT_PLAY_GRANT:", StringComparison.Ordinal));
        foreach (var player in new[] { first, Players.Single(p => p != first) })
        {
            var hand = State.PlayerZones[player].Hand;
            var replaced = hand.OrderBy(_ => random.Next()).Take(random.Next(3)).ToArray();
            await Act(player, new MulliganCommand(replaced));
            mulligans += replaced.Length;
        }
        Assert.Equal(Players, State.MulliganCompletedPlayerIds);
    }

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
        if (State.RuleTextModeUses is { Uses.Count: > 0 }) records.Add("mode");
        foreach (var marker in State.UntilEndOfTurnEffects)
            records.Add(marker.Split(':')[0]);
    }

    private async Task PlayGame()
    {
        // Split the first two games so both transitions are exercised.
        var loser = game == 1 ? Players[random.Next(2)] : game == 2 ? State.SeriesState!.Games[0].WinnerPlayerId! : Players[random.Next(2)];
        var target = new[] { "stack", "choice", "duel", "battle", "end", "opponent" }[(seed / 3 + game * 2) % 6];
        var minimum = random.Next(5, 12);
        while (State.Status == MatchStatuses.InProgress && State.SeriesState!.Games.Count == game)
        {
            Observe();
            var windows = new List<string>();
            if (State.StackItems.Count > 0) windows.Add("stack");
            if (State.PendingRuleChoice != null || State.PendingCardChoice != null || State.PendingHandChoice != null || State.PendingPayment != null) windows.Add("choice");
            if (State.BattleState.IsActive) windows.Add("battle");
            if (State.SpellDuelState.IsActive) windows.Add("duel");
            if (State.EndStep != null) windows.Add("end");
            if (State.TurnPlayerId != loser) windows.Add("opponent");
            if (step >= minimum && (windows.Contains(target) || step >= (target == "battle" ? 48 : 32)))
            {
                stops.Add(windows.Count == 0 ? "main" : string.Join("+", windows));
                stopRecords.Add(string.Join("+", State.UntilEndOfTurnEffects.Select(m => m.Split(':')[0]).Distinct().Order()));
                foreach (var p in Players)
                    previousPrivate[p] = State.PlayerZones[p].Hand.Concat(State.PlayerZones[p].MainDeck).ToArray();
                await Act(loser, new SurrenderCommand());
                return;
            }
            var prompt = Players.Select(run.Live.PromptFor).First(p => p.Actionable);
            last = $"{game}/{step} {prompt.PlayerId} {string.Join(",", prompt.EnabledActions())}";
            var command = await Next(prompt);
            step++;
            await Act(prompt.PlayerId, command, step % 6 == 0);
        }
        stops.Add("normal");
        await Check();
    }

    private async Task<GameCommand> Next(ActionPromptDto prompt)
    {
        var actions = prompt.EnabledActions();
        if (State.PendingHandChoice is { } hand)
            return new ChooseHandCardsCommand(hand.ChoiceId, hand.ChoiceWindow,
                hand.LegalObjectIds.OrderBy(_ => random.Next()).Take(hand.RequiredCount).ToArray());
        var moves = TokenRecoveryWalkTests.Moves(prompt).Where(m => m.Destination != "BASE").ToArray();
        if (actions.Contains(CommandTypes.EndTurn))
        {
            if (moves.Length > 0 && random.Next(4) != 0)
            {
                var attacks = moves.Where(m => State.BattlefieldStates.TryGetValue(m.Destination, out var field)
                    && field.OccupantControllerIds.Any(id => id != prompt.PlayerId)).ToArray();
                var choices = attacks.Length > 0 ? attacks : moves;
                return choices[random.Next(choices.Length)];
            }
            if (actions.Contains(CommandTypes.TapRune))
            {
                var runes = prompt.Candidates!.First(c => c.Action == CommandTypes.TapRune && c.Enabled).Sources!;
                if (runes.Count != 0) return new TapRuneCommand(runes[random.Next(runes.Count)].Id);
            }
            if (actions.Contains(CommandTypes.PlayCard))
            {
                var engine = new CoreRuleEngine();
                for (var i = 0; i < 5; i++)
                {
                    var candidate = TokenRecoveryWalkTests.Choose(prompt, random);
                    if (candidate is not PlayCardCommand) continue;
                    var legal = await engine.ResolveAsync(State, new("walk", prompt.PlayerId, candidate.CmdType), candidate, default);
                    if (legal.Accepted) return candidate;
                }
            }
        }
        return TokenRecoveryWalkTests.Finish(State, prompt, moves, random);
    }
}
