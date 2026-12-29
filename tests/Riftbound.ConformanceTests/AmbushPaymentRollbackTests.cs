using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using static Riftbound.ConformanceTests.RadGearTestPosition;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

public sealed class AmbushPaymentRollbackTests
{
    private static MatchState Setup(bool spare)
    {
        var state = Put(OriannaLegendEquipmentUnitTests.Position(), "GLASS", "OGN·077/298", "P1", "BASE");
        if (spare) state = Put(state, "SPARE", "OGN·077/298", "P1", "BASE");
        state = Put(state, "YELLOW", "UNL-R06", "P1", "BASE");
        return Put(state, "DOG", "UNL-075/219", "P1", "BASE");
    }

    private static async Task<Driver> Animate(MatchState state)
    {
        var game = new Driver(state);
        await OriannaLegendEquipmentUnitTests.BeginMain(game);
        await OriannaLegendEquipmentUnitTests.Select(game, "GLASS");
        await OriannaLegendEquipmentUnitTests.Pay(game);
        await game.Top();
        return game;
    }

    private static async Task<Driver> AmbushPosition(bool spare, string attacker = "GLASS")
    {
        var game = await Animate(Put(Setup(spare), "WOLF", "UNL-166/219", "P1", "HAND"));
        await game.Act("P1", new MoveUnitCommand(attacker, "BASE", "BATTLEFIELD:BF"));
        await game.TapRunes("P1", ["RUNE-1", "RUNE-2", "RUNE-3", "RED"]);
        return game;
    }

    private static PlayCardCommand Ambush() => new("WOLF", "UNL-166/219", [], Mode: "AMBUSH",
        OptionalCosts: ["RECYCLE_RUNE:YELLOW", "DESTROY_FRIENDLY_TRAIT_UNIT:DOG"], Destination: "BATTLEFIELD:BF");

    [Fact]
    public async Task AutomaticReplacementCannotAdvanceTheClockWithAnIllegalAmbush()
    {
        var game = await AmbushPosition(false);
        var hash = MatchStateHasher.Hash(game.State);
        var result = await new CoreRuleEngine().ResolveAsync(game.State, new("ambush", "P1", CommandTypes.PlayCard), Ambush(), default);
        Assert.False(result.Accepted);
        Assert.Equal(ErrorCodes.InvalidTarget, result.ErrorCode);
        Assert.Equal("费用支付后伏击的入场位置或反应权限已不合法。", result.ErrorMessage);
        Assert.Empty(result.Events);
        Assert.Equal(hash, MatchStateHasher.Hash(result.State));
        Assert.Equal(hash, MatchStateHasher.Hash(game.State));
        await game.ColdCheckpoint();
    }

    [Fact]
    public async Task TheSacrificesOriginalFieldStillAllowsTheWolfAfterRecall()
    {
        var game = await AmbushPosition(false, "DOG");
        await game.Act("P1", Ambush());
        Assert.Contains("DOG", game.State.PlayerZones["P1"].Base);
        Assert.Contains("GLASS", game.State.PlayerZones["P1"].Graveyard);
        Assert.Equal("BF", game.State.ObjectLocations["WOLF"].BattlefieldObjectId);
        await game.ColdCheckpoint();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ArcaneShiftKeepsItsRecastAndPooledPowerWhenTheAmbushLocationIsLost(bool decline)
    {
        var state = Put(Setup(true), "OTHER", "VEN·160", "P2", "BATTLEFIELD", "OTHER");
        state = RadUnitEffectTestFixture.Place(state, "ENEMY", "P2", "BATTLEFIELD", "OTHER");
        state = Put(Put(state, "SHIFT", "SFD·200/221", "P2", "HAND"), "WOLF", "UNL-166/219", "P2", "BASE");
        state = state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            ["WOLF"] = state.CardObjects["WOLF"] with { OwnerId = "P1" } } };
        foreach (var id in new[] { "BLUE1", "BLUE2", "BLUE3" }) state = Put(state, id, "UNL-R03", "P2", "BASE");
        var game = await Animate(state);
        await game.Act("P1", new MoveUnitCommand("GLASS", "BASE", "BATTLEFIELD:OTHER"));
        await game.Act("P1", new PassFocusCommand());
        await game.TapRunes("P2", ["BLUE1", "BLUE2", "BLUE3"]);
        await game.Act("P2", new PlayCardCommand("SHIFT", "SFD·200/221", ["WOLF", "GLASS"], OptionalCosts: ["RECYCLE_RUNE:BLUE1"]));
        await game.Top();
        var pending = Assert.IsType<PendingEffectPlayState>(game.State.PendingEffectPlay);
        Assert.Equal("P1", pending.PlayerId);
        await game.Act("P1", new RecycleRuneCommand("YELLOW"));
        var before = game.State;
        var play = new PlayCardCommand("WOLF", "UNL-166/219", [], OptionalCosts: ["DESTROY_FRIENDLY_TRAIT_UNIT:DOG"],
            Destination: "BATTLEFIELD:OTHER");
        await game.Act("P1", play);
        await ReplaceWith(game, "GLASS");
        Assert.Equal("AMBUSH_CANCELLED", game.Events()[^1].Event.Kind);
        Assert.Equal(MatchStateHasher.Hash(before with { Tick = game.State.Tick }), MatchStateHasher.Hash(game.State));
        Assert.Equal(pending.ChoiceId, game.State.PendingEffectPlay!.ChoiceId);
        Assert.Contains("WOLF", game.State.PlayerZones["P1"].Banished);
        Assert.Contains("YELLOW", game.State.PlayerZones["P1"].RuneDeck);
        await game.ColdCheckpoint();
        if (decline)
        {
            await game.Act("P1", new ChooseCardsCommand(pending.ChoiceId, "EFFECT_PLAY", []));
            // 放弃重打后奥术跃迁仍造成 3 点伤害，两只沙漏都能替代这次摧毁。
            await ReplaceWith(game, "SPARE", "GLASS");
            Assert.Contains("GLASS", game.State.PlayerZones["P1"].Base);
            Assert.Contains("WOLF", game.State.PlayerZones["P1"].Banished);
        }
        else
        {
            await game.Act("P1", play with { Destination = "BASE" });
            await ReplaceWith(game, "SPARE");
            Assert.Contains("WOLF", game.State.PlayerZones["P1"].Base);
        }
        Assert.Null(game.State.PendingEffectPlay);
        Assert.Contains("SHIFT", game.State.PlayerZones["P2"].Banished);
        await game.ColdCheckpoint();
    }

    [Fact]
    public async Task ReplacingTheSacrificeWithTheOnlyOccupantRestoresThePlayAndAllowsAnotherChoice()
    {
        var game = await AmbushPosition(true);
        var before = game.State;
        var ambush = Ambush();
        await game.Act("P1", ambush);
        await ReplaceWith(game, "GLASS");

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
        await ReplaceWith(game, "SPARE");
        Assert.Equal("BF", game.State.ObjectLocations["WOLF"].BattlefieldObjectId);
        Assert.Contains("SPARE", game.State.PlayerZones["P1"].Graveyard);
        await game.ColdCheckpoint();
    }

    private static async Task ReplaceWith(Driver game, string gear, string victim = "DOG")
    {
        var request = game.State.PendingRuleChoice!.Request;
        var option = $"GEAR:{victim}:{gear}";
        Assert.Contains(request.Options, o => o.Id == option);
        await game.Act("P1", new PayCostCommand(request.Id, "RULE_REPLACEMENT", [option]));
    }
}
