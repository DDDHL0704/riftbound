using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class BattlefieldHoldOpeningTests
{
    [Fact]
    public async Task ConfettiTreeChannelsInTurnOrderWhenTheSecondSeatHolds()
    {
        const string tree = "SFD·219/221";
        var game = await BattlefieldOpening.Start("hold-channels", tree, "OGN·294/298", seed: BattlefieldOpening.EarlyDrawSeed);
        var field = game.Battlefield("P1", tree);
        await game.Act("P1", new EndTurnCommand());
        var unit = await game.PlayUnitToBase("P2");
        await game.Act("P2", new EndTurnCommand());
        await game.Act("P1", new EndTurnCommand());
        await game.MoveToUncontrolledBattlefield(unit, field, "P2");
        await game.PassResponses();
        await game.Act("P2", new EndTurnCommand());
        await game.Act("P1", new EndTurnCommand());
        Assert.Equal("P2", game.State.TurnPlayerId);
        Assert.Equal(field, Assert.Single(game.State.StackItems).SourceObjectId);
        await game.RestoreFromJournal();
        var nextRunes = new[] { "P2", "P1" }.Select(id => game.State.PlayerZones[id].RuneDeck[0]).ToArray();
        await game.PassResponses();

        var calls = game.Events.Where(e => e.Kind == "RUNES_CALLED" && Equals(e.Payload.GetValueOrDefault("sourceObjectId"), field));
        Assert.Equal(new[] { "P2", "P1" }, calls.Select(e => (string)e.Payload["playerId"]!));
        Assert.All(nextRunes, id => Assert.True(game.State.CardObjects[id].IsExhausted));
        await game.Replay();
    }

    [Theory]
    [InlineData("OGN·280/298", "HOLD_DRAW", 2, 0, 0, 0)]
    [InlineData("SFD·219/221", "HOLD_CHANNEL_ALL", 1, 0, 1, 1)]
    [InlineData("VEN·165", "HOLD_BURN", 1, 3, 0, 0)]
    public async Task BattlefieldHoldEffectsResolveBeforeNormalChannelAndDrawFromOpening(
        string cardNo, string effect, int handGain, int burned, int ownExtraRunes, int opponentExtraRunes)
    {
        var (game, field, _) = await ConquerForHold(cardNo);
        var before = game.State.PlayerZones;
        await game.Round();

        AssertHeldAtTurnStart(game, field, effect);
        Assert.Equal(before["P1"].Hand, game.State.PlayerZones["P1"].Hand);
        Assert.Equal(before["P1"].RuneDeck, game.State.PlayerZones["P1"].RuneDeck);
        await game.PassResponses();

        Assert.Equal(MatchPhases.Main, game.State.Phase);
        Assert.Equal(before["P1"].Hand.Count + handGain, game.State.PlayerZones["P1"].Hand.Count);
        Assert.Equal(before["P1"].Graveyard.Concat(before["P1"].MainDeck.Take(burned)),
            game.State.PlayerZones["P1"].Graveyard);
        Assert.Equal(before["P1"].RuneDeck.Skip(ownExtraRunes + 2), game.State.PlayerZones["P1"].RuneDeck);
        if (ownExtraRunes > 0)
        {
            Assert.True(game.State.CardObjects[before["P1"].RuneDeck[0]].IsExhausted);
            var opponentRune = before["P2"].RuneDeck[2]; // P2 channels two before P1 begins its hold.
            Assert.Contains(opponentRune, game.State.PlayerZones["P2"].Base);
            Assert.True(game.State.CardObjects[opponentRune].IsExhausted);
            Assert.Equal(before["P2"].RuneDeck.Skip(2 + opponentExtraRunes), game.State.PlayerZones["P2"].RuneDeck);
        }
        await game.Replay();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StarPeakOffersARealHoldConfirmationFromOpening(bool accept)
    {
        var (game, field, _) = await ConquerForHold("OGN·288/298");
        var before = game.State.PlayerZones["P1"];
        await game.Round();

        AssertHeldAtTurnStart(game, field, "HOLD_CHANNEL_OPTIONAL");
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Equal("TRIGGER_OPTIONAL_CONFIRMATION", choice.ChoiceWindow);
        Assert.Equal(0, choice.RequiredCount);
        Assert.Equal(field, Assert.Single(choice.LegalObjectIds));
        Assert.Equal(before.RuneDeck, game.State.PlayerZones["P1"].RuneDeck);
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, accept ? [field] : []));
        if (accept)
        {
            Assert.Equal(before.RuneDeck, game.State.PlayerZones["P1"].RuneDeck);
            await game.PassResponses();
        }

        Assert.Equal(MatchPhases.Main, game.State.Phase);
        Assert.Equal(before.RuneDeck.Skip(accept ? 3 : 2), game.State.PlayerZones["P1"].RuneDeck);
        Assert.Equal(accept, game.State.CardObjects[before.RuneDeck[0]].IsExhausted);
        Assert.Equal(before.Hand.Count + 1, game.State.PlayerZones["P1"].Hand.Count);
        await game.Replay();
    }

    [Theory]
    [InlineData("OGN·283/298", "HOLD_BOON")]
    [InlineData("UNL-207/219", "HOLD_MOVE_BASE")]
    public async Task BattlefieldHoldTargetsUseThePrintedLocationFromOpening(string cardNo, string effect)
    {
        var game = await BattlefieldOpening.Start($"battlefield-hold-targets-{cardNo}", "OGN·294/298", cardNo);
        var field = game.Battlefield("P2", cardNo);
        var otherField = game.Battlefield("P1", "OGN·294/298");
        var unit = await game.PlayUnitToBase();
        await game.Act("P1", new EndTurnCommand());
        var opponentUnit = await game.PlayUnitToBase("P2");
        await game.Act("P2", new EndTurnCommand());

        await game.MoveToUncontrolledBattlefield(unit, field);
        await game.PassResponses();
        var baseUnit = await game.PlayUnitToBase();
        await game.Act("P1", new EndTurnCommand());
        await game.MoveToUncontrolledBattlefield(opponentUnit, otherField, "P2");
        await game.PassResponses();
        await game.Act("P2", new EndTurnCommand());

        AssertHeldAtTurnStart(game, field, effect);
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Equal("TRIGGER_CONFIRMATION", choice.ChoiceWindow);
        Assert.DoesNotContain(baseUnit, choice.LegalObjectIds);
        if (effect == "HOLD_BOON")
        {
            Assert.Equal(unit, Assert.Single(choice.LegalObjectIds));
            await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, [unit]));
            Assert.DoesNotContain(CardObjectTags.Boon, game.State.CardObjects[unit].Tags);
            await game.PassResponses();
            Assert.Contains(CardObjectTags.Boon, game.State.CardObjects[unit].Tags);
            Assert.DoesNotContain(CardObjectTags.Boon, game.State.CardObjects[opponentUnit].Tags);
        }
        else
        {
            Assert.Equal(new[] { unit, opponentUnit }.Order(StringComparer.Ordinal), choice.LegalObjectIds);
            await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, [opponentUnit]));
            Assert.Equal(otherField, game.State.ObjectLocations[opponentUnit].BattlefieldObjectId);
            await game.PassResponses();
            Assert.Contains(opponentUnit, game.State.PlayerZones["P2"].Base);
            Assert.Equal(field, game.State.ObjectLocations[unit].BattlefieldObjectId);
        }
        Assert.Equal(MatchPhases.Main, game.State.Phase);
        await game.Replay();
    }

    private static async Task<(BattlefieldOpening Game, string Field, string Unit)> ConquerForHold(string cardNo)
    {
        var game = await BattlefieldOpening.Start($"battlefield-hold-{cardNo}", "OGN·294/298", cardNo);
        var field = game.Battlefield("P2", cardNo);
        var unit = await game.PlayUnitToBase();
        await game.Round();
        await game.MoveToUncontrolledBattlefield(unit, field);
        await game.PassResponses();
        Assert.Equal("P1", game.State.BattlefieldStates[field].ControllerId);
        Assert.DoesNotContain(game.Events,
            e => e.Kind == "BATTLEFIELD_HELD" && Equals(e.Payload.GetValueOrDefault("battlefieldObjectId"), field));
        return (game, field, unit);
    }

    private static void AssertHeldAtTurnStart(BattlefieldOpening game, string field, string effect)
    {
        Assert.Equal(MatchPhases.TurnStart, game.State.Phase);
        Assert.Equal("CHANNEL", game.State.TurnStartStep);
        var trigger = Assert.Single(game.State.StackItems, item => item.EffectKind == effect);
        Assert.Equal(field, trigger.SourceObjectId);
        Assert.Equal("P1", trigger.ControllerId);
        Assert.Contains(game.LatestEvents, e => e.Kind == "BATTLEFIELD_HELD"
            && Equals(e.Payload.GetValueOrDefault("battlefieldObjectId"), field));
    }
}
