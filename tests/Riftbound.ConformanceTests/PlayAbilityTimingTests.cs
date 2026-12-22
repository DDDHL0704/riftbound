using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;
using static Riftbound.ConformanceTests.RadGearTestPosition;

namespace Riftbound.ConformanceTests;

public sealed class PlayAbilityTimingTests
{
    private static MatchState Position(string no) => Put(Create(), "UNIT", no, "P1", "HAND");

    [Theory]
    [InlineData("OGN·020/298")]
    [InlineData("OGN·217/298")]
    [InlineData("OGN·218/298")]
    [InlineData("SFD·098/221")]
    [InlineData("UNL-040/219")]
    [InlineData("OGN·061/298")]
    [InlineData("OGN·044/298")]
    [InlineData("SFD·160/221")]
    [InlineData("OGN·016/298")]
    [InlineData("OGN·243/298")]
    [InlineData("SFD·013/221")]
    [InlineData("SFD·067/221")]
    [InlineData("SFD·072/221")]
    [InlineData("SFD·079/221")]
    [InlineData("SFD·109/221")]
    [InlineData("UNL-028/219")]
    [InlineData("UNL-052/219")]
    [InlineData("UNL-097/219")]
    [InlineData("UNL-116/219")]
    [InlineData("VEN·023")]
    [InlineData("VEN·037")]
    [InlineData("VEN·058")]
    [InlineData("VEN·101")]
    [InlineData("VEN·120")]
    [InlineData("RAD·014/167")]
    [InlineData("RAD·060/167")]
    [InlineData("RAD·066/167")]
    [InlineData("RAD·095/167")]
    [InlineData("RAD·103/167")]
    public async Task UnmetConditionGivesNoAbilityOrResponseWindow(string no)
    {
        var game = new Driver(Position(no));
        await game.Act("P1", new PlayCardCommand("UNIT", no, []));
        Assert.Contains("UNIT", game.State.PlayerZones["P1"].Base);
        Assert.Empty(game.State.StackItems);
        Assert.Empty(game.State.TriggerQueue);
        Assert.True(CardBehaviorRegistry.TryGetByCardNo(no, out var unit));
        Assert.DoesNotContain(game.Events(), e => e.Event.Kind == "TRIGGER_QUEUED"
            && Equals(e.Event.Payload.GetValueOrDefault("effectKind"), unit.EffectKind));
        Assert.Null(game.State.PendingCardChoice);
        Assert.Null(game.State.PriorityPlayerId);
        Assert.Empty(game.State.PlayerZones["P1"].Hand);
        Assert.DoesNotContain(CardObjectTags.Boon, game.State.CardObjects["UNIT"].Tags);
        await game.Replay();
    }

    // CN 727.1.c.1.b: the level has to hold when the ability triggers, not when it resolves.
    [Fact]
    public async Task LosingTheLevelInResponseDoesNotStopTheDraw()
    {
        const string no = "UNL-040/219";
        var state = Put(Position(no), "HOST", "OGN·219/298", "P1", "BATTLEFIELD", "BF");
        state = Put(state, "POPPY", "UNL-178/219", "P1", "HAND") with {
            PlayerExperience = new Dictionary<string, int> { ["P1"] = 6, ["P2"] = 0 } };
        var game = new Driver(state);
        await game.Act("P1", new PlayCardCommand("UNIT", no, []));
        await game.Act("P1", new PlayCardCommand("POPPY", "UNL-178/219", [], Destination: "BATTLEFIELD:BF",
            OptionalCosts: ["SPEND_EXPERIENCE:3"]));
        Assert.Equal(3, game.State.PlayerExperience["P1"]);
        Assert.Empty(game.State.PlayerZones["P1"].Hand);
        await game.Top();
        Assert.Equal(["P1-D0"], game.State.PlayerZones["P1"].Hand);
        await game.Replay();
    }

    [Fact]
    public async Task PaidGuardianDrawWaitsForResponses()
    {
        const string no = "OGN·044/298";
        var game = new Driver(Put(Position(no), "RETURN", "OGN·104/298", "P1", "HAND"));
        await game.Act("P1", new PlayCardCommand("UNIT", no, [], OptionalCosts: ["SPEND_POWER:green:1"]));
        Assert.Equal(29, game.State.RunePools["P1"].TotalPower);
        Assert.Equal(["RETURN"], game.State.PlayerZones["P1"].Hand);
        Assert.True(Assert.Single(game.State.StackItems).SourceConfirmed);
        await game.Act("P1", new PlayCardCommand("RETURN", "OGN·104/298", ["UNIT"]));
        await game.Top();
        await game.Top();
        Assert.Equal(["UNIT", "P1-D0"], game.State.PlayerZones["P1"].Hand);
        await game.Replay();
    }

    [Theory]
    [InlineData("OGN·061/298", "PORO")]
    [InlineData("OGN·061/298", "UNIT")]
    [InlineData("SFD·098/221", "UNIT")]
    [InlineData("OGN·217/298", "UNIT")]
    public async Task AReturnDoesNotCancelTheDrawOrBuffAHandCard(string no, string returned)
    {
        var state = Put(Position(no), "RETURN", "OGN·104/298", "P1", "HAND");
        if (no == "OGN·061/298") state = Put(state, "PORO", "OGN·052/298", "P1", "BASE");
        if (no == "OGN·217/298") state = Put(state, "FIRST", "SFD·222/221", "P1", "HAND");
        var game = new Driver(state);
        if (no == "OGN·217/298") await game.Act("P1", new PlayCardCommand("FIRST", "SFD·222/221", []));
        await game.Act("P1", new PlayCardCommand("UNIT", no, [],
            OptionalCosts: no == "SFD·098/221" ? ["SPEND_MANA:1"] : []));
        Assert.True(Assert.Single(game.State.StackItems).SourceConfirmed);
        await game.Act("P1", new PlayCardCommand("RETURN", "OGN·104/298", [returned]));
        await game.Top();
        Assert.Contains(returned, game.State.PlayerZones["P1"].Hand);
        var before = game.State.CardObjects[returned];
        await game.Top();
        Assert.Equal(before.Power, game.State.CardObjects[returned].Power);
        Assert.Equal(returned == "PORO", game.State.CardObjects["UNIT"].Tags.Contains(CardObjectTags.Boon));
        Assert.Equal(no == "OGN·061/298", game.State.PlayerZones["P1"].Hand.Contains("P1-D0"));
        await game.Replay();
    }

    [Theory]
    [InlineData("OGN·197/298")]
    [InlineData("OGN·164/298")]
    public async Task DeadSourceGetsNoMightOrBoon(string no)
    {
        var game = new Driver(Put(Position(no), "KILL", "SFD·163/221", "P1", "HAND"));
        await game.Act("P1", new PlayCardCommand("UNIT", no, []));
        await game.Act("P1", new PlayCardCommand("KILL", "SFD·163/221", ["UNIT", "ALLY"]));
        await game.Top();
        Assert.Contains("UNIT", game.State.PlayerZones["P1"].Graveyard);
        var dead = game.State.CardObjects["UNIT"];
        await game.Top();
        Assert.Equal(dead.Power, game.State.CardObjects["UNIT"].Power);
        Assert.DoesNotContain(CardObjectTags.Boon, game.State.CardObjects["UNIT"].Tags);
        await game.Replay();
    }

    [Theory]
    [InlineData("OGN·199/298")]
    [InlineData("OGN·149/298")]
    public async Task OldPlayCannotMoveOrFightWithARevivedSource(string no)
    {
        var swap = no == "OGN·199/298";
        var state = Put(Position(no), "KILL", "SFD·163/221", "P1", "HAND");
        state = Put(state, "REVIVE", "UNL-142/219", "P1", "HAND");
        state = Put(state, "COST", "UNL-057/219", "P1", "BASE");
        var target = swap ? "FRIEND" : "FOE";
        state = Put(state, target, "OGN·088/298", swap ? "P1" : "P2", "BATTLEFIELD", swap ? "BF" : "OTHER");
        if (!swap) state = Put(state, "SECOND", "OGN·139/298", "P2", "BATTLEFIELD", "OTHER");
        var game = new Driver(state);
        await game.Act("P1", new PlayCardCommand("UNIT", no, [target]));
        var generation = game.State.CardObjects["UNIT"].ObjectGeneration;
        await game.Act("P1", new PlayCardCommand("KILL", "SFD·163/221", ["UNIT", "ALLY"]));
        await game.Top();
        await game.Act("P1", new PlayCardCommand("REVIVE", "UNL-142/219", ["UNIT"],
            OptionalCosts: ["DESTROY_FRIENDLY_UNIT:COST"]));
        await game.Top();
        await game.Act("P1", new PlayCardCommand("UNIT", no, []));
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, swap ? [] : ["SECOND"]));
        if (!swap || game.State.StackItems.Count > 1) await game.Top();
        Assert.True(game.State.CardObjects["UNIT"].ObjectGeneration > generation);
        Assert.Single(game.State.StackItems);
        await game.Top();
        Assert.Equal(0, game.State.CardObjects[target].Damage);
        Assert.Equal(swap ? "BF" : "OTHER", game.State.ObjectLocations[target].BattlefieldObjectId);
        Assert.Contains("UNIT", game.State.PlayerZones["P1"].Base);
        await game.Replay();
    }

    [Theory]
    [InlineData("SFD·160/221", "GEAR")]
    [InlineData("RAD·014/167", "ENEMY")]
    public async Task AnUnpaidPermanentDestructionCannotCarryATarget(string no, string target)
    {
        var state = Put(Position(no), "GEAR", "SFD·022/221", "P2", "BASE");
        await Reject(state, "P1", new PlayCardCommand("UNIT", no, [target]));
        var game = new Driver(state);
        await game.Act("P1", new PlayCardCommand("UNIT", no, []));
        Assert.Equal(0, game.State.CardObjects["ENEMY"].Damage);
        Assert.Contains("GEAR", game.State.PlayerZones["P2"].Base);
        Assert.Empty(game.State.StackItems);
        await game.Replay();
    }

    [Theory]
    [InlineData("OGN·003/298", 1, 0)]
    [InlineData("OGN·020/298", 2, 2)]
    [InlineData("OGN·030/298", 2, 0)]
    [InlineData("SFD·149/221", 1, 2)]
    [InlineData("VEN·168", 2, 0)]
    [InlineData("VEN·SP5", 1, 2)]
    [InlineData("UNL-123/219", 1, 1)]
    public async Task DiscardUsesTheCurrentPrivateHandAfterAResponse(string no, int count, int draws)
    {
        var state = Put(Position(no), "RESPONSE", "OGN·048/298", "P1", "HAND");
        state = Put(state, "SECRET-A", "OGN·219/298", "P1", "HAND");
        state = Put(state, "SECRET-B", "OGN·219/298", "P1", "HAND");
        if (no == "OGN·020/298") state = Put(state, "FIRST", "SFD·222/221", "P1", "HAND");
        var game = new Driver(state);
        if (no == "OGN·020/298") await game.Act("P1", new PlayCardCommand("FIRST", "SFD·222/221", []));
        await game.Act("P1", new PlayCardCommand("UNIT", no, []));
        Assert.Empty(Assert.Single(game.State.StackItems).TargetObjectIds);
        await game.Act("P1", new PlayCardCommand("RESPONSE", "OGN·048/298", []));
        await game.Top();
        await game.Top();
        for (var i = 0; i < count; i++)
        {
            var request = Assert.IsType<RuleChoiceContinuation>(game.State.PendingRuleChoice).Request;
            Assert.Equal("PRIVATE_HAND_DISCARD", request.Kind);
            Assert.Equal("P1", request.PlayerId);
            Assert.DoesNotContain("SECRET-", JsonSerializer.Serialize(game.PromptFor("P2")));
            Assert.Equal(3 - i, request.Options.Count);
            await game.Act("P1", new PayCostCommand(request.Id, "RULE_REPLACEMENT", ["HAND:0"]));
        }
        Assert.Contains("P1-D0", game.State.PlayerZones["P1"].Graveyard);
        Assert.Equal(count == 2, game.State.PlayerZones["P1"].Graveyard.Contains("SECRET-A"));
        Assert.Equal(3 - count + draws, game.State.PlayerZones["P1"].Hand.Count);
        Assert.Empty(game.State.StackItems);
        await game.Replay();
    }
}
