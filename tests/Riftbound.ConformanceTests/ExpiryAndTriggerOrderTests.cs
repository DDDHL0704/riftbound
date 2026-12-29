using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using static Riftbound.ConformanceTests.RadGearTestPosition;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

public sealed class ExpiryAndTriggerOrderTests
{
    private const string Fiora = "SFD·180/221";

    [Fact]
    public async Task BothFiorasConfirmInTheOrderOfTheEndingTurn()
    {
        var state = Create();
        foreach (var player in new[] { "P1", "P2" })
        {
            state = Put(state, "F-" + player, Fiora, player, "BASE");
            state = Put(state, "Z-" + player, "UNL-086/219", player, "BASE");
            state = Put(state, "S-" + player, "OGN·093/298", "P1", "HAND");
        }
        var game = new Driver(state);
        foreach (var player in new[] { "P1", "P2" })
        {
            await game.Act("P1", new PlayCardCommand("S-" + player, "OGN·093/298", ["Z-" + player]));
            await game.Top();
        }
        await game.Act("P1", new EndTurnCommand());
        if (ResolutionResult.HasOpenOrderTriggersWindow(game.State))
            await game.Act(ResolutionResult.OrderTriggersOrderingPlayerId(game.State)!,
                new OrderTriggersCommand(OrderedTriggerIds: CoreRuleEngine.TriggerResolutionOrderIds(game.State)));
        Assert.Equal(new[] { "P1", "P2" }, game.State.StackItems.Select(item => item.ControllerId));
        foreach (var player in new[] { "P1", "P2" })
        {
            Assert.Equal(("P1", MatchPhases.TurnEnd, player), (game.State.TurnPlayerId, game.State.Phase, game.State.PendingPayment!.PlayerId));
            await game.Act(player, new PayCostCommand(game.State.PendingPayment.PaymentId, "MIGHTY_SKILL_COST", ["DECLINE"]));
        }
        Assert.Equal(("P2", MatchPhases.Main), (game.State.TurnPlayerId, game.State.Phase));
    }

    [Fact]
    public async Task SmokePlayedInResponseWearsOffAgainBeforeTheTurnChanges()
    {
        var state = Put(Put(Create(), "F", Fiora, "P1", "BASE"), "Z", "UNL-086/219", "P1", "BASE");
        foreach (var id in new[] { "A", "B" })
        {
            state = Put(state, id, "OGN·093/298", "P1", "HAND");
            state = Put(state, "BLUE-" + id, "SFD·R03", "P1", "BASE");
        }
        var game = new Driver(Put(state, "YELLOW", "SFD·R06", "P1", "BASE"));
        await game.Act("P1", new PlayCardCommand("A", "OGN·093/298", ["Z"]));
        await game.Top();
        await game.Act("P1", new EndTurnCommand());
        await game.Act("P1", new PayCostCommand(game.State.PendingPayment!.PaymentId, "MIGHTY_SKILL_COST",
            ["RECYCLE_RUNE:YELLOW", "SPEND_POWER:yellow:1"]));
        await game.TapRunes("P1", ["BLUE-A", "BLUE-B"]);
        await game.Act("P1", new RecycleRuneCommand("BLUE-A"));
        await game.Act("P1", new PlayCardCommand("B", "OGN·093/298", ["Z"]));
        await game.Top();
        Assert.Equal(1, game.State.CardObjects["Z"].Power);
        await game.Top();
        Assert.Equal(5, game.State.CardObjects["Z"].Power);
        Assert.Equal(2, game.Events().Count(e => e.Event.Kind == "POWER_MODIFIER_EXPIRED"));
        Assert.Equal(1, Assert.Single(game.State.StackItems).MightySkill!.BeforeMight);
        await game.Act("P1", new PayCostCommand(game.State.PendingPayment!.PaymentId, "MIGHTY_SKILL_COST", ["DECLINE"]));
        Assert.Equal(("P2", MatchPhases.Main), (game.State.TurnPlayerId, game.State.Phase));
        Assert.Single(game.Events(), e => e.Event.Kind == "TURN_PLAYER_ADVANCED");
    }
}
