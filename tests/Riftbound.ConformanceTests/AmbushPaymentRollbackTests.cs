using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using static Riftbound.ConformanceTests.RadGearTestPosition;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

public sealed class AmbushPaymentRollbackTests
{
    [Fact]
    public async Task ReplacingTheSacrificeWithTheOnlyOccupantRestoresThePlayAndAllowsAnotherChoice()
    {
        var state = Put(OriannaLegendEquipmentUnitTests.Position(), "GLASS", "OGN·077/298", "P1", "BASE");
        state = Put(Put(state, "SPARE", "OGN·077/298", "P1", "BASE"), "YELLOW", "UNL-R06", "P1", "BASE");
        state = Put(Put(state, "DOG", "UNL-075/219", "P1", "BASE"), "WOLF", "UNL-166/219", "P1", "HAND");
        var game = new Driver(state);
        await OriannaLegendEquipmentUnitTests.BeginMain(game);
        await OriannaLegendEquipmentUnitTests.Select(game, "GLASS");
        await OriannaLegendEquipmentUnitTests.Pay(game);
        await game.Top();
        await game.Act("P1", new MoveUnitCommand("GLASS", "BASE", "BATTLEFIELD:BF"));
        await game.TapRunes("P1", ["RUNE-1", "RUNE-2", "RUNE-3", "RED"]);
        var before = game.State;
        var ambush = new PlayCardCommand("WOLF", "UNL-166/219", [], Mode: "AMBUSH",
            OptionalCosts: ["RECYCLE_RUNE:YELLOW", "DESTROY_FRIENDLY_TRAIT_UNIT:DOG"], Destination: "BATTLEFIELD:BF");
        await game.Act("P1", ambush);
        await ReplaceWith("GLASS");

        Assert.Null(game.State.PendingRuleChoice);
        Assert.Equal(MatchStateHasher.Hash(before with { Tick = game.State.Tick }), MatchStateHasher.Hash(game.State));
        var cancelled = Assert.Single(game.Events(), e => e.Tick == game.State.Tick).Event;
        Assert.Equal("AMBUSH_CANCELLED", cancelled.Kind);
        Assert.Equal(new[] { "destination", "playerId" }, cancelled.Payload.Keys.Order());
        var shown = Assert.Single(ResolutionResult.BuildViewingFrame(game.State, [cancelled], 1, game.State.Tick).Events);
        Assert.Equal(cancelled.Kind, shown.Kind);
        Assert.Contains("伏击取消", shown.Description);
        Assert.Equal("playerId", Assert.Single(shown.Payload).Key);
        await game.ColdCheckpoint();

        await game.Act("P1", ambush);
        await ReplaceWith("SPARE");
        Assert.Equal("BF", game.State.ObjectLocations["WOLF"].BattlefieldObjectId);
        Assert.Contains("SPARE", game.State.PlayerZones["P1"].Graveyard);
        await game.ColdCheckpoint();

        async Task ReplaceWith(string gear)
        {
            var request = game.State.PendingRuleChoice!.Request;
            var option = "GEAR:DOG:" + gear;
            Assert.Contains(request.Options, o => o.Id == option);
            await game.Act("P1", new PayCostCommand(request.Id, "RULE_REPLACEMENT", [option]));
        }
    }
}
