using System.Text.Json;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed partial class FullGameEndToEndTests
{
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
        var firstConquestEvent = game.Journal.Entries.Count;
        await game.MoveToUncontrolledBattlefield(firstUnit, target);
        Assert.Equal("P1", game.State.BattlefieldStates[target].ControllerId);
        Assert.Equal(handBefore, game.State.PlayerZones["P1"].Hand.Count);
        Assert.True(HasPendingConquestEffect(game.State, TriggerKinds.BattlefieldConquerDrawForOtherBattlefields));
        await game.PassResponses();
        Assert.Equal(handBefore + (controlOtherBattlefield ? 1 : 0), game.State.PlayerZones["P1"].Hand.Count);
        var events = game.Journal.Entries.Skip(firstConquestEvent).SelectMany(entry => entry.Events).ToArray();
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

    [Fact]
    public async Task ThunderSigilLetsTheConquerorChooseARuneAfterBothResponsesFromOpening()
    {
        const string cardNo = "OGN·287/298";
        var game = await BattlefieldOpening.Start("thunder-sigil-conquest", "OGN·294/298", cardNo);
        var field = BattlefieldObjectIdForCardNo(game.State, "P2", cardNo);
        var unit = await game.PlayUnitToBase();
        await game.Round();
        var runes = game.State.PlayerZones["P1"].Base.Where(id => game.State.CardObjects[id].Tags.Contains(CardObjectTags.RuneCard)).ToArray();
        Assert.True(runes.Length > 1);
        var deckBefore = game.State.PlayerZones["P1"].RuneDeck;
        await game.MoveToUncontrolledBattlefield(unit, field);
        Assert.Equal("P1", game.State.BattlefieldStates[field].ControllerId);
        Assert.Equal(deckBefore, game.State.PlayerZones["P1"].RuneDeck);
        Assert.True(HasPendingConquestEffect(game.State, TriggerKinds.BattlefieldConquerRecycleRune));

        await game.Act(game.State.PriorityPlayerId!, new PassPriorityCommand());
        Assert.Null(game.State.PendingRuleChoice);
        Assert.Equal(deckBefore, game.State.PlayerZones["P1"].RuneDeck);
        await game.Act(game.State.PriorityPlayerId!, new PassPriorityCommand());
        var choice = Assert.IsType<RuleChoiceContinuation>(game.State.PendingRuleChoice);
        Assert.Equal("P1", choice.Request.PlayerId);
        Assert.Equal(runes.Order(StringComparer.Ordinal), choice.Request.Options.Select(option => option.Id));
        Assert.Equal(deckBefore, game.State.PlayerZones["P1"].RuneDeck);
        await game.Act("P1", new PayCostCommand(choice.Request.Id, CoreRuleEngine.RuleChoiceWindow, [runes[^1]]));

        Assert.Equal(deckBefore.Append(runes[^1]), game.State.PlayerZones["P1"].RuneDeck);
        Assert.Contains(runes[0], game.State.PlayerZones["P1"].Base);
        Assert.Equal("RUNE_DECK", game.State.ObjectLocations[runes[^1]].Zone);
        await game.Replay();
    }

    private sealed class BattlefieldOpening(MatchState initial, RecordingMatchJournal journal)
    {
        private readonly MatchSession session = new(initial, new CoreRuleEngine(), journal);
        public RecordingMatchJournal Journal { get; } = journal;
        private int intent;
        private ResolutionResult current = null!;
        public MatchState State => current.State;

        public static async Task<BattlefieldOpening> Start(string room, string p1Field, string p2Field)
        {
            var catalog = await OfficialCardCatalog.LoadDefaultAsync();
            var deck = BuildLowCurveOfficialDeck(catalog);
            // The opening seed starts P1 and selects slots 0 and 2 from the submitted decks.
            var game = new BattlefieldOpening(BuildSeatedInitialState(room, 7), new RecordingMatchJournal());
            var p1Deck = deck with { Battlefields = [p1Field, "OGN·296/298", "OGN·297/298"] };
            var p2Deck = deck with { Battlefields = ["OGN·296/298", "OGN·297/298", p2Field] };
            foreach (var (player, submittedDeck) in new[] { ("P1", p1Deck), ("P2", p2Deck) })
            {
                Assert.Contains(CommandTypes.SubmitDeck, game.session.PromptFor(player).EnabledActions());
                AssertAccepted(await SubmitDeckAsync(game.session, player, submittedDeck, $"deck-{player}"));
            }
            foreach (var player in new[] { "P1", "P2" })
            {
                Assert.Contains(CommandTypes.Ready, game.session.PromptFor(player).EnabledActions());
                game.current = await game.session.ReadyAsync(player, $"ready-{player}", RawCommand(CommandTypes.Ready), default);
                AssertAccepted(game.current);
            }
            Assert.Equal("P1", game.State.ActivePlayerId);
            await game.Act("P1", new MulliganCommand([]));
            await game.Act("P2", new MulliganCommand([]));
            Assert.All(game.State.BattlefieldStates.Values, field => Assert.Null(field.ControllerId));
            return game;
        }

        public ValueTask Replay() => AssertActionLogReplaysToFinalStateHashOnlyAsync(initial, Journal, current);

        public async Task Act(string player, GameCommand command)
        {
            var prompt = session.PromptFor(player);
            Assert.Contains(command.CmdType, prompt.EnabledActions());
            current = await session.SubmitAsync(player, $"act-{++intent}", command, RawCommand(command), default);
            AssertAccepted(current);
        }

        public async Task Round()
        {
            await Act("P1", new EndTurnCommand());
            await Act("P2", new EndTurnCommand());
        }

        public async Task<string> PlayUnitToBase()
        {
            var state = current.State;
            var prompt = session.PromptFor("P1");
            var taps = state.PlayerZones["P1"].Base
                .Where(id => state.CardObjects[id].Tags.Contains(CardObjectTags.RuneCard)
                    && !state.CardObjects[id].IsExhausted)
                .Select(id => "TAP_RUNE:" + id)
                .ToArray();
            foreach (var id in state.PlayerZones["P1"].Hand)
            {
                var card = state.CardObjects[id];
                if (!card.Tags.Contains(CardObjectTags.UnitCard))
                    continue;

                var play = new PlayCardCommand(id, card.CardNo!, [], Destination: "BASE");
                var quote = await session.PreviewPlayCardAsync("P1",
                    new($"quote-{id}", prompt.PromptId!, prompt.SnapshotTick!.Value, play), default);
                if (!quote.IsValid || quote.Cost is not { } cost || cost.MissingMana > taps.Length)
                    continue;
                if (cost.MissingMana > 0)
                {
                    play = play with { OptionalCosts = taps.Take(cost.MissingMana).ToArray() };
                    quote = await session.PreviewPlayCardAsync("P1",
                        new($"with-taps-{id}", prompt.PromptId!, prompt.SnapshotTick.Value, play), default);
                }
                if (!quote.CanPay || quote.RequiresTargetSelection)
                    continue;

                await Act("P1", play);
                await PassResponses();
                Assert.Contains(id, current.State.PlayerZones["P1"].Base);
                return id;
            }
            throw new InvalidOperationException("The opening hand has no affordable unit.");
        }

        public async Task MoveToUncontrolledBattlefield(string unit, string field)
        {
            await Act("P1", new MoveUnitCommand(unit, "BASE", $"BATTLEFIELD:{field}"));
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
