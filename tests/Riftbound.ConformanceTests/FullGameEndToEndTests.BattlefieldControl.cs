using System.Text.Json;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed partial class FullGameEndToEndTests
{
    [Fact]
    public async Task NoRewindColdRecoveryPreservesBothEventHistoriesAndContinuesPlaying()
    {
        var game = await BattlefieldOpening.Start("cold-history-registry", "OGN·276/298", "OGN·294/298");
        await game.PlayUnitToBase();
        await game.RestoreFromJournal();

        await game.Round();
        await game.PlayUnitToBase();
        Assert.Equal(MatchPhases.Main, game.State.Phase);
    }

    [Fact]
    public async Task ConqueringTheOtherSeatsBattlefieldKeepsItsZoneThroughRecoveryAndAnotherContest()
    {
        var game = await BattlefieldOpening.Start("conquest-zone", "OGN·276/298", "OGN·294/298");
        var field = game.Battlefield("P2", "OGN·294/298");
        var defender = await game.PlayUnitToBase();
        await game.Act("P1", new EndTurnCommand());
        var attacker = await game.PlayUnitToBase("P2");
        await game.Act("P2", new EndTurnCommand());
        await game.MoveToUncontrolledBattlefield(defender, field);
        await game.PassResponses();
        await game.RestoreFromJournal();

        // 控制权归 P1，战场牌仍在 P2 的区域，恢复后两种信息必须同时保留。
        foreach (var view in new[] { game.SnapshotFor("P1"), game.SnapshotFor("P2"), ResolutionResult.BuildSpectatorSnapshot(game.State) })
        {
            var shown = Assert.Single(view.Table!.Battlefields, b => b.BattlefieldObjectId == field);
            Assert.Equal("P2", shown.ZonePlayerId);
            Assert.Equal("P1", shown.ControllerId);
        }
        await game.Act("P1", new EndTurnCommand());
        await game.Act("P2", new MoveUnitCommand(attacker, "BASE", "BATTLEFIELD:" + field, []));
        Assert.True(game.State.BattlefieldStates[field].Contested);
        Assert.Equal("P2", game.State.PendingCleanupTasks.Single(t => t.Kind == "START_BATTLE").PlayerId);
        Assert.Contains(field, game.State.PlayerZones["P2"].Battlefields);
        Assert.DoesNotContain(field, game.State.PlayerZones["P1"].Battlefields);
        await game.RestoreFromJournal();
        await game.Replay();
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task SeatOfPowerCountsEveryOtherControlledBattlefieldFromOpening(
        bool ownSeatOfPower, bool controlOtherBattlefield)
    {
        const string seatOfPower = "SFD·217/221";
        const string otherBattlefield = "OGN·294/298";
        var game = await BattlefieldOpening.Start(
            $"seat-of-power-{ownSeatOfPower}-{controlOtherBattlefield}", ownSeatOfPower ? seatOfPower : otherBattlefield,
            ownSeatOfPower ? otherBattlefield : seatOfPower);
        var target = BattlefieldObjectIdForCardNo(game.State, ownSeatOfPower ? "P1" : "P2", seatOfPower);
        var other = BattlefieldObjectIdForCardNo(game.State, ownSeatOfPower ? "P2" : "P1", otherBattlefield);

        var firstUnit = await game.PlayUnitToBase();
        await game.Round();
        if (controlOtherBattlefield)
        {
            await game.MoveToUncontrolledBattlefield(firstUnit, other);
            Assert.Equal("P1", game.State.BattlefieldStates[other].ControllerId);
            firstUnit = await game.PlayUnitToBase();
            await game.Round();
        }

        var handBefore = game.State.PlayerZones["P1"].Hand.Count;
        var firstConquestEvent = game.Events.Count();
        await game.MoveToUncontrolledBattlefield(firstUnit, target);
        Assert.Equal("P1", game.State.BattlefieldStates[target].ControllerId);
        Assert.Equal(handBefore, game.State.PlayerZones["P1"].Hand.Count);
        Assert.True(HasPendingConquestEffect(game.State, TriggerKinds.BattlefieldConquerDrawForOtherBattlefields));
        await game.PassResponses();
        Assert.Equal(handBefore + (controlOtherBattlefield ? 1 : 0), game.State.PlayerZones["P1"].Hand.Count);
        var events = game.Events.Skip(firstConquestEvent).ToArray();
        var draw = events.Where(e => e.Kind == "BATTLEFIELD_TRIGGER_RESOLVED"
            && Equals(e.Payload.GetValueOrDefault("trigger"), TriggerKinds.BattlefieldConquerDrawForOtherBattlefields));
        if (controlOtherBattlefield)
        {
            var effect = Assert.Single(draw);
            Assert.Equal(target, effect.Payload["battlefieldObjectId"]);
            Assert.Equal(new[] { other }, Assert.IsAssignableFrom<IReadOnlyList<string>>(effect.Payload["otherBattlefieldObjectIds"]));
        }
        else
        {
            Assert.Empty(draw);
        }

        await game.Replay();
    }

    internal sealed class BattlefieldOpening
    {
        private readonly MatchState initial;
        private MatchSession session;
        private readonly RecordingMatchJournal journal = new();
        public IEnumerable<GameEvent> Events => journal.Entries.SelectMany(entry => entry.Events);
        public IReadOnlyList<GameEvent> LatestEvents => journal.Entries[^1].Events;
        private int intent;
        private ResolutionResult current = null!;
        public MatchState State => current.State;

        private BattlefieldOpening(MatchState initial)
        {
            this.initial = initial;
            session = new MatchSession(initial, new CoreRuleEngine(), journal);
        }

        public ActionPromptDto PromptFor(string player) => session.PromptFor(player);

        public SnapshotDto SnapshotFor(string player) => session.SnapshotFor(player);

        public ValueTask<PlayCostQuoteDto> Quote(string player, PlayCardCommand command)
        {
            var prompt = session.PromptFor(player);
            return session.PreviewPlayCardAsync(player,
                new($"quote-{command.SourceObjectId}", prompt.PromptId!, prompt.SnapshotTick!.Value, command), default);
        }

        public string Battlefield(string owner, string cardNo) => BattlefieldObjectIdForCardNo(State, owner, cardNo);

        // Same first player and battlefield slots as seed 7. The first three
        // p1MainCards are drawn at positions 4, 5 and 10 instead of 17, 32 and 35.
        internal const long EarlyDrawSeed = 24635;

        // Same starter and fields. By the sixth turn P1 sees two of each
        // of the first three playsets and P2 sees two of its first playset.
        internal const long EarlyPairsSeed = 193794;

        public static async Task<BattlefieldOpening> Start(string room, string p1Field, string p2Field,
            string firstPlayer = "P1", (string Legend, string Champion)? p1Roles = null,
            IReadOnlyList<string>? p1MainCards = null, IReadOnlyList<string>? p2MainCards = null,
            OfficialCardCatalog? catalog = null, (string Legend, string Champion)? p2Roles = null,
            string p2Id = "P2", long? seed = null)
        {
            catalog ??= await OfficialCardCatalog.LoadDefaultAsync();
            var deck = BuildLowCurveOfficialDeck(catalog);
            // These seeds assign opposite first players and select the same deck slots.
            var game = new BattlefieldOpening(MatchReplayInitialStateBuilder.FromSeats(room,
                new Dictionary<string, string> { ["P1"] = "P1", [p2Id] = "P2" }) with { Seed = seed ?? (firstPlayer == "P1" ? 7 : 20) });
            string[] reserves = ["OGN·296/298", "OGN·297/298", "OGN·276/298"];
            var (legend, champion) = p1Roles ?? (JhinLegendCardNo, JhinChampionCardNo);
            var p1Deck = (p1Roles is not null || p1MainCards is not null
                ? BuildLowCurveOfficialDeck(catalog, legend, champion, p1MainCards ?? [])
                : deck) with { Battlefields = [p1Field, ..reserves.Where(card => card != p1Field).Take(2)] };
            var (p2Legend, p2Champion) = p2Roles ?? (JhinLegendCardNo, JhinChampionCardNo);
            var p2Deck = (p2Roles is not null || p2MainCards is not null
                ? BuildLowCurveOfficialDeck(catalog, p2Legend, p2Champion, p2MainCards ?? []) : deck)
                with { Battlefields = [..reserves.Where(card => card != p2Field).Take(2), p2Field] };
            foreach (var (player, submittedDeck) in new[] { ("P1", p1Deck), (p2Id, p2Deck) })
            {
                Assert.Contains(CommandTypes.SubmitDeck, game.session.PromptFor(player).EnabledActions());
                AssertAccepted(await SubmitDeckAsync(game.session, player, submittedDeck, $"deck-{player}"));
            }
            foreach (var player in new[] { "P1", p2Id })
            {
                Assert.Contains(CommandTypes.Ready, game.session.PromptFor(player).EnabledActions());
                game.current = await game.session.ReadyAsync(player, $"ready-{player}", RawCommand(CommandTypes.Ready), default);
                AssertAccepted(game.current);
            }
            Assert.Equal(firstPlayer, game.State.ActivePlayerId);
            await game.Act(firstPlayer, new MulliganCommand([]));
            await game.Act(firstPlayer == "P1" ? p2Id : "P1", new MulliganCommand([]));
            Assert.All(game.State.BattlefieldStates.Values, field => Assert.Null(field.ControllerId));
            return game;
        }

        public ValueTask Replay() => AssertActionLogReplaysToFinalStateHashOnlyAsync(initial, journal, current);

        public async Task ReplayWithColdRestarts()
        {
            await Replay();
            var engine = new CoreRuleEngine();
            var cold = new MatchSession(initial, engine, NoopMatchJournal.Instance);
            var commands = new List<RecoveredCommand>(journal.Entries.Count);
            var events = new List<RecoveredEvent>();
            // Continue from the previous save instead of replaying the entire opening for every checkpoint.
            foreach (var entry in journal.Entries)
            {
                var raw = entry.RawCommand!.Value;
                var intent = entry.ClientIntentId;
                var player = entry.PlayerId;
                var result = GameCommandJsonMapper.Map(raw) switch
                {
                    SubmitDeckCommand deck => await cold.SubmitDeckAsync(player, intent, deck, raw, default),
                    ReadyCommand => await cold.ReadyAsync(player, intent, raw, default),
                    var command => await cold.SubmitAsync(player, intent, command, raw, default)
                };
                AssertAccepted(result);
                var expected = MatchStateHasher.Hash(entry.AuthoritativeState);
                Assert.Equal(expected, MatchStateHasher.Hash(result.State));
                commands.Add(ToRecoveredCommand(entry));
                events.AddRange(ToRecoveredEvents([entry]));
                var saved = JsonbObjectOrder.Stored(result.State, JsonSerializerOptions.Web);
                Assert.Equal(expected, MatchStateHasher.Hash(saved));
                cold = MatchSession.Restore(RecoveryFrame(entry, saved, commands, events), engine, NoopMatchJournal.Instance);
                foreach (var seat in entry.Prompts.Keys)
                    Assert.Equal(MatchStateHasher.HashValue(entry.Prompts[seat]), MatchStateHasher.HashValue(cold.PromptFor(seat)));
            }
        }

        private MatchRecoveryFrame RecoveryFrame(MatchJournalEntry last, MatchState saved,
            IReadOnlyList<RecoveredCommand> commands, IReadOnlyList<RecoveredEvent> events)
        {
            var views = last.Snapshots.ToDictionary(p => p.Key, p => new RecoveredPlayerView(
                p.Key, last.CompletedTick, last.CompletedEventSequence, p.Value,
                last.CompletedTick, last.CompletedEventSequence, last.Prompts[p.Key]));
            var frame = new MatchRecoveryFrame(session.RoomId, last.CompletedTick, last.CompletedEventSequence,
                commands, events, views,
                [], saved, initial) { OpeningSeed = last.OpeningSeed };
            // A mulligan can repair missing READY keywords, so only the journal check may skip a step.
            if (commands.Count % 5 == 0 || commands.Count == journal.Entries.Count)
                Assert.Empty(MatchRecoveryValidator.Validate(frame.RoomId, frame.LastEventSequence, frame.Commands,
                    frame.Events, views, frame.AuthoritativeState, frame.CurrentTick));
            else
                Assert.Empty(MatchRecoveryValidator.ValidateComponentStateAndViews(saved,
                    views.ToDictionary(p => p.Key, p => p.Value with { SnapshotEventSequence = 0, PromptEventSequence = 0 })));
            return frame;
        }

        public async Task RestoreFromJournal()
        {
            var last = journal.Entries[^1];
            var frame = RecoveryFrame(last, last.AuthoritativeState,
                journal.Entries.Select(ToRecoveredCommand).ToArray(), ToRecoveredEvents(journal.Entries));
            var engine = new CoreRuleEngine();
            Assert.Empty(await MatchActionLogReplayer.ValidateRecoveryFrameAsync(frame, engine, default));
            var restored = await new InMemoryMatchSessionRegistry(engine, journal,
                new SingleFrameRecoveryStore(frame)).GetOrCreateAsync(session.RoomId, default);
            foreach (var player in State.Seats.Keys)
            {
                long afterStep = 0;
                EventHistoryPageDto originalPage;
                do
                {
                    originalPage = await session.ReadEventHistoryAsync(player, afterStep, 7, default);
                    var restoredPage = await restored.ReadEventHistoryAsync(player, afterStep, 7, default);
                    Assert.NotEmpty(originalPage.Batches);
                    Assert.Equal(JsonSerializer.Serialize(originalPage), JsonSerializer.Serialize(restoredPage));
                    afterStep = originalPage.NextAfterStep ?? afterStep;
                } while (originalPage.NextAfterStep is not null);
                Assert.Equal(JsonSerializer.Serialize(session.PromptFor(player)),
                    JsonSerializer.Serialize(restored.PromptFor(player)));
            }
            session = Assert.IsType<MatchSession>(restored);
        }

        private sealed class SingleFrameRecoveryStore(MatchRecoveryFrame frame) : IMatchRecoveryStore
        {
            public ValueTask<MatchRecoveryFrame?> LoadAsync(string roomId, CancellationToken cancellationToken) =>
                ValueTask.FromResult<MatchRecoveryFrame?>(string.Equals(roomId, frame.RoomId, StringComparison.Ordinal)
                    ? frame : null);
        }

        public async Task Act(string player, GameCommand command, bool verifyColdRetry = false)
        {
            var prompt = session.PromptFor(player);
            Assert.Contains(command.CmdType, prompt.EnabledActions());
            var raw = command is ChooseHandCardsCommand hand
                ? JsonSerializer.SerializeToElement(new
                {
                    cmdType = hand.CmdType,
                    choiceId = hand.ChoiceId,
                    choiceWindow = hand.ChoiceWindow,
                    chosenObjectIds = hand.ChosenObjectIds ?? []
                })
                : RawCommand(command);
            var fields = raw.EnumerateObject().ToDictionary(property => property.Name, property => property.Value);
            if (command is PlayCardCommand { RepeatChoices: { } repeats })
                fields["repeatChoices"] = JsonSerializer.SerializeToElement(repeats, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            fields["promptId"] = JsonSerializer.SerializeToElement(prompt.PromptId);
            fields["snapshotTick"] = JsonSerializer.SerializeToElement(prompt.SnapshotTick);
            var clientIntentId = $"act-{++intent}";
            var wire = JsonSerializer.SerializeToElement(fields);
            current = await session.SubmitAsync(player, clientIntentId, command, wire, default);
            AssertAccepted(current);
            if (verifyColdRetry)
            {
                await RestoreFromJournal();
                var journalCount = journal.Entries.Count;
                var duplicate = await session.SubmitAsync(player, clientIntentId, command, wire, default);
                AssertAccepted(duplicate);
                Assert.Equal(journalCount, journal.Entries.Count);
                Assert.Equal(MatchStateHasher.Hash(current.State), MatchStateHasher.Hash(duplicate.State));
            }
        }

        public async Task Round()
        {
            await Act("P1", new EndTurnCommand());
            await Act("P2", new EndTurnCommand());
        }

        public async Task<string> PlayUnitToBase(string player = "P1")
        {
            var state = current.State;
            var prompt = session.PromptFor(player);
            var taps = state.PlayerZones[player].Base
                .Where(id => state.CardObjects[id].Tags.Contains(CardObjectTags.RuneCard)
                    && !state.CardObjects[id].IsExhausted)
                .Select(id => "TAP_RUNE:" + id)
                .ToArray();
            foreach (var id in state.PlayerZones[player].Hand)
            {
                var card = state.CardObjects[id];
                if (!card.Tags.Contains(CardObjectTags.UnitCard))
                    continue;

                var play = new PlayCardCommand(id, card.CardNo!, [], Destination: "BASE");
                var quote = await session.PreviewPlayCardAsync(player,
                    new($"quote-{id}", prompt.PromptId!, prompt.SnapshotTick!.Value, play), default);
                if (!quote.IsValid || quote.Cost is not { } cost || cost.MissingMana > taps.Length)
                    continue;
                if (cost.MissingMana > 0)
                {
                    play = play with { OptionalCosts = taps.Take(cost.MissingMana).ToArray() };
                    quote = await session.PreviewPlayCardAsync(player,
                        new($"with-taps-{id}", prompt.PromptId!, prompt.SnapshotTick.Value, play), default);
                }
                if (!quote.CanPay || quote.RequiresTargetSelection)
                    continue;

                await Act(player, play);
                await PassResponses();
                Assert.Contains(id, current.State.PlayerZones[player].Base);
                return id;
            }
            throw new InvalidOperationException("The opening hand has no affordable unit.");
        }

        public async Task MoveToUncontrolledBattlefield(string unit, string field, string player = "P1")
        {
            await Act(player, new MoveUnitCommand(unit, "BASE", $"BATTLEFIELD:{field}"));
            while (current.State.FocusPlayerId is { } focused)
                await Act(focused, new PassFocusCommand());
            Assert.Equal(field, current.State.ObjectLocations[unit].BattlefieldObjectId);
        }

        public async Task PassResponses()
        {
            for (var pass = 0; pass < 20; pass++)
            {
                if (State.PriorityPlayerId is { } priority)
                {
                    await Act(priority, new PassPriorityCommand());
                    continue;
                }

                var ordering = State.Seats.Keys.Select(session.PromptFor)
                    .SingleOrDefault(prompt => prompt.EnabledActions().Contains(CommandTypes.OrderTriggers));
                if (ordering is null)
                {
                    Assert.Empty(State.StackItems);
                    Assert.Empty(State.TriggerQueue);
                    return;
                }
                var candidate = Assert.Single(ordering.Candidates!, option => option.Action == CommandTypes.OrderTriggers);
                var metadata = JsonSerializer.SerializeToElement(candidate.Metadata);
                var ids = metadata.GetProperty("orderedTriggerIds").EnumerateArray().Select(id => id.GetString()!).ToArray();
                await Act(ordering.PlayerId, new OrderTriggersCommand(OrderedTriggerIds: ids));
            }
            throw new InvalidOperationException("The response chain did not finish.");
        }
    }
}
