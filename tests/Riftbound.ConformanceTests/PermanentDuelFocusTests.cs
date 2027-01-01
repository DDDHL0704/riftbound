using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;
using static Riftbound.ConformanceTests.RadGearTestPosition;

namespace Riftbound.ConformanceTests;

public sealed class PermanentDuelFocusTests
{
    private static async Task<Driver> Defend(string card, bool evelynn = true)
    {
        var state = RadUnitEffectTestFixture.Place(Create(), "ALLY", "P1", "BATTLEFIELD", "BF");
        if (evelynn) state = Put(state, "LEGEND", "RAD·153/167", "P1", "LEGEND");
        state = Put(state, "STANDBY", card, "P1", "HAND");
        state = Put(state, "SONG", "RAD·098/167", "P1", "HAND");
        state = Put(state, "RETURN", "OGN·104/298", "P1", "HAND");
        state = Put(state, "R1", "UNL-R03", "P1", "BASE");
        state = Put(state, "R2", "UNL-R03", "P1", "BASE");
        var game = new Driver(state);
        await game.Act("P1", new HideCardCommand("STANDBY", card, "BATTLEFIELD:BF", ["STANDBY_A"]));
        await game.Act("P1", new EndTurnCommand());
        await game.Act("P2", new MoveUnitCommand("ENEMY", "BASE", "BATTLEFIELD:BF", []));
        await game.Act("P2", new PassFocusCommand());
        Assert.Equal("P1", game.State.FocusPlayerId);
        await game.Act("P1", new RevealCardCommand("STANDBY", card, [], "STANDBY_REACTION", ["STANDBY_REVEAL_0"], "STACK"));
        return game;
    }

    // CN 340.2.a, 347.1.b, 190.3.b: the duel outlives the attacker and the last item's discard.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LastDiscardRestoresFocusEvenIfSongRemovedTheAttacker(bool removeAttacker)
    {
        var game = await Defend("RAD·095/167");
        await ResolveStandbyFirst(game);
        if (removeAttacker)
        {
            await game.Act("P1", new PlayCardCommand("SONG", "RAD·098/167", ["ENEMY"], Destination: "BASE:P2",
                OptionalCosts: ["TAP_RUNE:R1", "TAP_RUNE:R2"]));
            await game.Top();
            Assert.Contains("ENEMY", game.State.PlayerZones["P2"].Base);
        }
        await game.Top();
        Assert.Contains(CardObjectTags.Ephemeral, game.State.CardObjects["STANDBY"].Tags);
        await DiscardAndPassFocus(game);
        Assert.Equal(!removeAttacker, game.State.BattleState.IsActive);
        Assert.Contains(removeAttacker ? CommandTypes.EndTurn : CommandTypes.DeclareBattle, game.PromptFor("P2").EnabledActions());
        await game.ColdCheckpoint();
    }

    [Fact]
    public async Task StandbyEquipmentKeepsTheDuelUntilBothPassEvenAfterTheLastDefenderLeaves()
    {
        var game = await Defend("SFD·139/221");
        await ResolveStandbyFirst(game);
        var attach = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        await game.Act("P1", new ChooseCardsCommand(attach.ChoiceId, attach.ChoiceWindow, ["ALLY"]));
        await game.Top();
        Assert.Equal("ALLY", game.State.CardObjects["STANDBY"].AttachedToObjectId);
        await game.Act("P1", new PlayCardCommand("RETURN", "OGN·104/298", ["ALLY"], OptionalCosts: ["TAP_RUNE:R1"]));
        await game.Top();
        Assert.Contains("ALLY", game.State.PlayerZones["P1"].Hand);
        await DiscardAndPassFocus(game);
        Assert.False(game.State.BattleState.IsActive);
        Assert.Equal("P2", game.State.CardObjects["BF"].ControllerId);
        await game.ColdCheckpoint();
    }

    [Fact]
    public async Task StandbySkillPassesFocusOnlyAfterTargetAndPayment()
    {
        var game = await Defend("VEN·135", evelynn: false);
        var target = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Equal("P2", game.State.DuelChainFocus?.FocusPlayerId);
        await game.Act("P1", new ChooseCardsCommand(target.ChoiceId, target.ChoiceWindow, ["ENEMY"]));
        var payment = Assert.IsType<PendingPaymentState>(game.State.PendingPayment);
        Assert.Null(game.State.FocusPlayerId);
        await game.Act("P1", new PayCostCommand(payment.PaymentId, payment.PaymentWindow, ["DECLINE"]));
        Assert.Equal(TimingStates.SpellDuelOpen, game.State.TimingState);
        Assert.Equal("P2", game.State.FocusPlayerId);
        await game.ColdCheckpoint();
    }

    private static async Task ResolveStandbyFirst(Driver game)
    {
        string Trigger(string source) => Assert.Single(game.State.TriggerQueue, t => t.SourceObjectId == source).TriggerId;
        await game.Act("P1", new OrderTriggersCommand(OrderedTriggerIds: [Trigger("STANDBY"), Trigger("LEGEND")]));
    }

    private static async Task DiscardAndPassFocus(Driver game)
    {
        Assert.Equal("LEGEND", Assert.Single(game.State.StackItems).SourceObjectId);
        await game.Top();
        var choice = Assert.IsType<PendingHandChoiceState>(game.State.PendingHandChoice);
        Assert.Empty(game.State.StackItems);
        Assert.Equal(TimingStates.SpellDuelClosed, game.State.TimingState);
        Assert.Equal("P2", game.State.DuelChainFocus?.FocusPlayerId);
        await game.ColdCheckpoint();
        await game.Act("P1", new ChooseHandCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["P1-D0"]));
        Assert.Contains("P1-D0", game.State.PlayerZones["P1"].Graveyard);
        Assert.Equal(TimingStates.SpellDuelOpen, game.State.TimingState);
        Assert.Equal("P2", game.State.FocusPlayerId);
        Assert.Empty(game.State.PassedFocusPlayerIds);
        await game.Act("P2", new PassFocusCommand());
        await game.Act("P1", new PassFocusCommand());
        Assert.False(game.State.SpellDuelState.IsActive);
    }
}
