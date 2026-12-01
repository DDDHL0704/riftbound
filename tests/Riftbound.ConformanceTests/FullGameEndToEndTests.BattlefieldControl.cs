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
        var catalog = await OfficialCardCatalog.LoadDefaultAsync();
        var deck = BuildLowCurveOfficialDeck(catalog);
        // The opening seed starts P1 and selects slots 0 and 2 from the submitted decks.
        var initial = BuildSeatedInitialState(
            $"seat-of-power-{ownSeatOfPower}-{controlOtherBattlefield}", 7);
        var p1Deck = deck with
        {
            Battlefields = [ownSeatOfPower ? seatOfPower : otherBattlefield, "OGN·296/298", "OGN·297/298"]
        };
        var p2Deck = deck with
        {
            Battlefields = ["OGN·296/298", "OGN·297/298", ownSeatOfPower ? otherBattlefield : seatOfPower]
        };
        var journal = new RecordingMatchJournal();
        var session = new MatchSession(initial, new CoreRuleEngine(), journal);
        var intent = 0;

        foreach (var (player, submittedDeck) in new[] { ("P1", p1Deck), ("P2", p2Deck) })
        {
            Assert.Contains(CommandTypes.SubmitDeck, session.PromptFor(player).EnabledActions());
            AssertAccepted(await SubmitDeckAsync(session, player, submittedDeck, $"deck-{player}"));
        }

        ResolutionResult current = null!;
        foreach (var player in new[] { "P1", "P2" })
        {
            Assert.Contains(CommandTypes.Ready, session.PromptFor(player).EnabledActions());
            current = await session.ReadyAsync(player, $"ready-{player}", RawCommand(CommandTypes.Ready), default);
            AssertAccepted(current);
        }
        Assert.Equal("P1", current.State.ActivePlayerId);
        await Act("P1", new MulliganCommand([]));
        await Act("P2", new MulliganCommand([]));
        var target = BattlefieldObjectIdForCardNo(current.State, ownSeatOfPower ? "P1" : "P2", seatOfPower);
        var other = BattlefieldObjectIdForCardNo(current.State, ownSeatOfPower ? "P2" : "P1", otherBattlefield);
        Assert.All(current.State.BattlefieldStates.Values, field => Assert.Null(field.ControllerId));

        var firstUnit = await PlayUnitToBase();
        await Round();
        if (controlOtherBattlefield)
        {
            await MoveAndConquer(firstUnit, other);
            Assert.Equal("P1", current.State.BattlefieldStates[other].ControllerId);
            firstUnit = await PlayUnitToBase();
            await Round();
        }

        var handBefore = current.State.PlayerZones["P1"].Hand.Count;
        var firstConquestEvent = journal.Entries.Count;
        await MoveAndConquer(firstUnit, target);
        Assert.Equal("P1", current.State.BattlefieldStates[target].ControllerId);
        Assert.Equal(handBefore + (controlOtherBattlefield ? 1 : 0), current.State.PlayerZones["P1"].Hand.Count);
        var events = journal.Entries.Skip(firstConquestEvent).SelectMany(entry => entry.Events).ToArray();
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

        await AssertActionLogReplaysToFinalStateHashOnlyAsync(initial, journal, current);

        async Task Act(string player, GameCommand command)
        {
            var prompt = session.PromptFor(player);
            Assert.Contains(command.CmdType, prompt.EnabledActions());
            current = await session.SubmitAsync(player, $"act-{++intent}", command, RawCommand(command), default);
            AssertAccepted(current);
        }

        async Task Round()
        {
            await Act("P1", new EndTurnCommand());
            await Act("P2", new EndTurnCommand());
        }

        async Task<string> PlayUnitToBase()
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

        async Task MoveAndConquer(string unit, string field)
        {
            await Act("P1", new MoveUnitCommand(unit, "BASE", $"BATTLEFIELD:{field}"));
            while (current.State.FocusPlayerId is { } focused)
                await Act(focused, new PassFocusCommand());
            await PassResponses();
            Assert.Equal(field, current.State.ObjectLocations[unit].BattlefieldObjectId);
        }

        async Task PassResponses()
        {
            while (current.State.PriorityPlayerId is { } priority)
                await Act(priority, new PassPriorityCommand());
        }
    }
}
