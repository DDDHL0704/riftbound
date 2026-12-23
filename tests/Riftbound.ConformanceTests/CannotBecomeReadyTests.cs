using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using static Riftbound.ConformanceTests.OfficialGraveyardRecastTests;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

// 守门者马杜里：「我无法变为活跃状态。」 CN 054.1: "cannot" wins over an instruction to ready it.
// It can still be chosen, and the cost is still paid.
public sealed class CannotBecomeReadyTests
{
    private const string Maduli = "UNL-144/219";

    [Fact]
    public async Task ThePiltoverEnforcerDoesNotReadyGatekeeperMaduli()
    {
        var state = OfficialLegendConquestTests.CombatPosition();
        state = state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            ["TARGET"] = OfficialGarenConquestBattlefieldCountTests.Printed("TARGET", Maduli, "P1") with { IsExhausted = true } } };
        var opened = await OfficialLegendConquestTests.CombatConquer(state);
        var confirmed = await OfficialLegendConquestTests.Choose(opened.State, "TARGET");
        Assert.True(confirmed.State.CardObjects["LEGEND"].IsExhausted);
        var done = await Top(confirmed.State);
        Assert.True(done.State.CardObjects["TARGET"].IsExhausted);
        Assert.DoesNotContain(done.Events, e => e.Kind == "UNIT_READIED");
        Restore(done.State);
    }

    // 公开行动消耗增益，菲奥娜支付黄色；两边都是「以此让其变为活跃状态」。
    [Fact]
    public async Task NeitherOpenActionNorFioraReadiesGatekeeperMaduli()
    {
        var state = MightyInstructionEventTests.OpenActionPosition();
        state = state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            ["HOST"] = state.CardObjects["HOST"] with { CardNo = Maduli } } };
        var done = await Top((await Act(state, "P1", new PlayCardCommand("SPELL", "OGN·153/298", ["HOST"]))).State);
        Assert.Contains(done.Events, e => e.Kind == "BOON_CONSUMED");
        Assert.Contains(CardObjectTags.Boon, done.State.CardObjects["HOST"].Tags);
        Assert.True(done.State.CardObjects["HOST"].IsExhausted);
        var fiora = Assert.IsType<PendingPaymentState>(done.State.PendingPayment);
        var paid = await Act(done.State, "P1", new PayCostCommand(fiora.PaymentId, fiora.PaymentWindow, ["SPEND_POWER:yellow:1"]));
        var resolved = await Top(paid.State);
        Assert.Empty(resolved.State.StackItems);
        Assert.True(resolved.State.CardObjects["HOST"].IsExhausted);
        Assert.DoesNotContain(done.Events.Concat(paid.Events).Concat(resolved.Events), e => e.Kind == "UNIT_READIED");
        Restore(resolved.State);
    }

    // CN 369.3, 805.6: entering active is not becoming active, so the dragon still helps him. His next turn does not.
    [Fact]
    public async Task HeMayEnterActiveButDoesNotWakeUp()
    {
        var state = RadGearTestPosition.Put(RadGearTestPosition.Create(), "DRAGON", "OGN·011/298", "P1", "BASE");
        var game = new Driver(Exhaust(RadGearTestPosition.Put(state, "MADULI", Maduli, "P1", "HAND"), "DRAGON"));
        await game.Act("P1", new PlayCardCommand("MADULI", Maduli, []));
        Assert.False(game.State.CardObjects["MADULI"].IsExhausted);
        await game.Act("P1", new MoveUnitCommand("MADULI", "BASE", "BATTLEFIELD:BF", []));
        while (game.State.FocusPlayerId is { } focus) await game.Act(focus, new PassFocusCommand());
        await NextTurn(game);
        Assert.True(game.State.CardObjects["MADULI"].IsExhausted); Assert.False(game.State.CardObjects["DRAGON"].IsExhausted);
        await game.Replay();
    }

    // The song keeps his text on the unit after the spectacles have turned it into another card.
    [Fact]
    public async Task AnotherCardWithHisTextDoesNotWakeUp()
    {
        var state = RadGearTestPosition.Create();
        foreach (var (id, card) in new[] { ("HOST", Maduli), ("SONG", "SFD·059/221"), ("SPECTACLES", "VEN·137") })
            state = RadGearTestPosition.Put(state, id, card, "P1", "BASE");
        var game = new Driver(Exhaust(state, "HOST", "ALLY"));
        await game.Act("P1", new AssembleEquipmentCommand("SONG", "HOST", ["ASSEMBLE_GREEN"])); await game.Top();
        await game.Act("P1", new AssembleEquipmentCommand("SPECTACLES", "HOST", ["ASSEMBLE_YELLOW"])); await game.Top();
        await game.Act("P1", new PayCostCommand(game.State.PendingRuleChoice!.Request.Id, "RULE_REPLACEMENT", ["COPY:ALLY"]));
        Assert.Equal("OGN·219/298", game.State.CardObjects["HOST"].CardNo);
        await NextTurn(game);
        Assert.True(game.State.CardObjects["HOST"].IsExhausted); Assert.False(game.State.CardObjects["ALLY"].IsExhausted);
        await game.Replay();
    }

    private static MatchState Exhaust(MatchState state, params string[] ids) => state with {
        CardObjects = state.CardObjects.ToDictionary(p => p.Key, p => ids.Contains(p.Key) ? p.Value with { IsExhausted = true } : p.Value) };

    private static async Task NextTurn(Driver game)
    {
        await game.Act("P1", new EndTurnCommand()); await game.Act("P2", new EndTurnCommand());
        Assert.Equal("P1", game.State.TurnPlayerId); Assert.Equal(MatchPhases.Main, game.State.Phase);
    }
}
