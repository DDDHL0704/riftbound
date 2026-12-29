using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;
using static Riftbound.ConformanceTests.HandDiscardObserverTests;

namespace Riftbound.ConformanceTests;

public sealed class LastBreathCounterTests
{
    [Theory]
    [InlineData("SFD·045/221", false)]
    [InlineData("UNL-106/219", false)]
    [InlineData("SFD·045/221", true)]
    [InlineData("UNL-106/219", true)]
    public async Task ConfirmedLastBreathCanBeCounteredAfterItsSourceHasDied(string card, bool echo)
    {
        var state = VenUnitEntryBasicTests.Position("RAD·126/167");
        state = LocalDestructionRecallTests.At(state, "ENEMY", "P2", "BATTLEFIELD", "BF");
        state = state with {
            CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
                ["BF"] = state.CardObjects["BF"] with { ControllerId = "P2" } },
            PlayerZones = new Dictionary<string, PlayerZones>(state.PlayerZones) {
                ["P1"] = state.PlayerZones["P1"] with { Hand = [], Base = ["ALLY", "GEAR", "UNIT"] } },
            ObjectLocations = new Dictionary<string, ObjectLocationState>(state.ObjectLocations) { ["UNIT"] = new("P1", "BASE") } };
        state = Put(state, "RAY", "OGN·009/298", "P1", "HAND");
        state = Put(state, "WALL", "OGN·064/298", "P2", "HAND");
        state = Put(state, "COUNTER", card, "P2", "HAND");
        if (echo) state = Put(state, "BOOST", "SFD·034/221", "P1", "HAND") with {
            UntilEndOfTurnEffects = [EchoCostRules.GrantPrefix + "P2"] };
        var game = new Driver(state);
        await game.Act("P1", new MoveUnitCommand("UNIT", "BASE", "BATTLEFIELD:BF"));
        await game.PlayQuoted("P1", new("RAY", "OGN·009/298", ["UNIT"]));
        await game.Top();
        var choice = game.State.PendingCardChoice!;
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["ENEMY"]));
        var trigger = Assert.Single(game.State.StackItems);
        Assert.Contains("UNIT", game.State.PlayerZones["P1"].Graveyard);
        Assert.Equal("ENEMY", Assert.Single(trigger.TargetObjectIds));
        if (echo) await game.PlayQuoted("P1", new("BOOST", "SFD·034/221", ["ENEMY"]));
        if (game.State.PriorityPlayerId == "P1") await game.Act("P1", new PassPriorityCommand());
        await RadGearTestPosition.Reject(game.State, "P2", new PlayCardCommand("WALL", "OGN·064/298", [trigger.StackItemId]));
        string[] Targets(string id) => card == "UNL-106/219" ? ["ENEMY", id] : [id];
        await game.PlayQuoted("P2", new("COUNTER", card, Targets(game.State.StackItems[^1].StackItemId),
            OptionalCosts: echo ? ["ECHO"] : [], RepeatChoices: echo ? [new("", Targets(trigger.StackItemId))] : null));
        await game.Top();
        Assert.Empty(game.State.StackItems);
        var countered = Assert.Single(game.Events(), e => e.Event.Kind == "STACK_ITEM_COUNTERED"
            && Equals(e.Event.Payload["stackItemId"], trigger.StackItemId));
        Assert.Equal("ABILITY", countered.Event.Payload["stackObjectKind"]);
        Assert.Equal(true, countered.Event.Payload["abilitySourcePreserved"]);
        Assert.Contains("ENEMY", game.State.PlayerZones["P2"].Battlefields);
        Assert.Single(game.State.PlayerZones["P1"].Graveyard, id => id == "UNIT");
        await game.Replay();
    }
}
