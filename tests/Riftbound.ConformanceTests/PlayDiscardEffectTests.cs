using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;
using static Riftbound.ConformanceTests.RadGearTestPosition;

namespace Riftbound.ConformanceTests;

public sealed class PlayDiscardEffectTests
{
    private const string Bully = "OGN·020/298";
    private const string Sigil = "SFD·222/221";
    private const string Pleasure = "OGN·008/298";

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(3, 2)]
    public async Task EncouragedBullyDiscardsAsManyAsPossibleThenDrawsTwo(int otherCards, int required)
    {
        var initial = Put(Position(Bully), "FIRST", Sigil, "P1", "HAND");
        var others = Enumerable.Range(1, otherCards).Select(i => $"OTHER-{i}").ToArray();
        foreach (var id in others)
            initial = Put(initial, id, "OGN·048/298", "P1", "HAND");
        var game = new Driver(initial);
        await game.Act("P1", new PlayCardCommand("FIRST", Sigil, []));

        AssertTargets(game, 0, 0);
        if (required > 0)
            await Reject(game.State, "P1", new PlayCardCommand("SOURCE", Bully, others.Take(required).ToArray()));

        var selected = others.TakeLast(required).ToArray();
        await game.PlayQuoted("P1", new("SOURCE", Bully, [], Destination: "BASE"));
        await game.Top();
        await ChooseDiscards(game, otherCards - required);
        var zones = game.State.PlayerZones["P1"];
        Assert.Contains("SOURCE", zones.Base);
        Assert.Equal(selected, zones.Graveyard);
        Assert.Equal(others.Except(selected).Concat(["P1-D0", "P1-D1"]), zones.Hand);
        Assert.Equal(required, game.Events().Count(e => e.Event.Kind == "CARD_DISCARDED"));
        await game.Replay();
    }

    [Fact]
    public async Task BullyWithoutEncourageNeitherDiscardsNorDraws()
    {
        var game = new Driver(Put(Position(Bully), "OTHER-CARD", Sigil, "P1", "HAND"));
        AssertTargets(game, 0, 0);
        await game.PlayQuoted("P1", new("SOURCE", Bully, [], Destination: "BASE"));
        Assert.Empty(game.State.StackItems);
        Assert.Equal(["OTHER-CARD"], game.State.PlayerZones["P1"].Hand);
        Assert.Empty(game.State.PlayerZones["P1"].Graveyard);
    }

    [Theory]
    [InlineData(1, "ALLY", true)]
    [InlineData(1, "SOURCE", false)]
    [InlineData(0, "ALLY", false)]
    [InlineData(2, "ALLY", true)]
    public async Task EncouragedBullyAndRengarValidateAndResolveTheirOwnTargets(int count, string target, bool legendFirst)
    {
        var initial = RengarUnitPlayConfirmationTests.WithLegend(Put(Position(Bully), "FIRST", Sigil, "P1", "HAND"));
        var discards = Enumerable.Range(1, count).Select(i => $"SPARE-{i}").ToArray();
        foreach (var id in discards)
            initial = Put(initial, id, "OGN·048/298", "P1", "HAND");
        var game = new Driver(initial);
        await game.Act("P1", new PlayCardCommand("FIRST", Sigil, []));
        AssertTargets(game, 0, 0);
        await Reject(game.State, "P1", new PlayCardCommand("SOURCE", Bully, [..discards, "FIRST"]));
        if (count > 0)
            await Reject(game.State, "P1", new PlayCardCommand("SOURCE", Bully, [..discards, target]));

        await game.PlayQuoted("P1", new("SOURCE", Bully, [target], Destination: "BASE"));
        var legend = Assert.Single(game.State.TriggerQueue, t => t.SourceObjectId == "LEGEND");
        var bully = Assert.Single(game.State.TriggerQueue, t => t.SourceObjectId == "SOURCE");
        Assert.Equal(target, legend.UnitPlayMight!.RequestedTarget!.ObjectId);
        await game.Act("P1", new OrderTriggersCommand(OrderedTriggerIds: legendFirst
            ? [legend.TriggerId, bully.TriggerId] : [bully.TriggerId, legend.TriggerId]));
        Assert.Null(game.State.PendingCardChoice);
        Assert.Empty(Assert.Single(game.State.StackItems, i => i.SourceObjectId == "SOURCE").TargetObjectIds);
        Assert.Equal([target], Assert.Single(game.State.StackItems, i => i.SourceObjectId == "LEGEND").TargetObjectIds);
        var power = game.State.CardObjects[target].Power;
        await game.Top();
        await ChooseDiscards(game);
        await game.Top();
        await ChooseDiscards(game);
        Assert.Equal(power + 1, game.State.CardObjects[target].Power);
        Assert.Equal(discards, game.State.PlayerZones["P1"].Graveyard);
        Assert.Equal(["P1-D0", "P1-D1"], game.State.PlayerZones["P1"].Hand);
        await game.Replay();
    }

    [Theory]
    [InlineData("OGN·030/298")]
    [InlineData("OGN·030a/298")]
    [InlineData("VEN·168")]
    public async Task JinxMustDiscardHerOnlyOtherCard(string card)
    {
        var game = new Driver(Put(Position(card), "SPARE", Sigil, "P1", "HAND"));
        AssertTargets(game, 0, 0);
        await Reject(game.State, "P1", new PlayCardCommand("SOURCE", card, ["SPARE"]));
        await game.PlayQuoted("P1", new("SOURCE", card, [], Destination: "BASE"));
        await game.Top();
        await ChooseDiscards(game);
        Assert.Contains("SOURCE", game.State.PlayerZones["P1"].Base);
        Assert.Equal(["SPARE"], game.State.PlayerZones["P1"].Graveyard);
        Assert.Empty(game.State.PlayerZones["P1"].Hand);
    }

    [Theory]
    [InlineData("OGN·003/298", 0)]
    [InlineData("UNL-123/219", 1)]
    [InlineData("SFD·149/221", 2)]
    [InlineData("SFD·149a/221", 2)]
    [InlineData("VEN·SP5", 2)]
    [InlineData("UNL-125/219", 2)]
    public async Task LastCardSkipsOnlyTheDiscard(string card, int draws)
    {
        var game = new Driver(Position(card));
        AssertTargets(game, 0, 0);
        await game.PlayQuoted("P1", new("SOURCE", card, []));
        await game.Top();
        Assert.Equal(Enumerable.Range(0, draws).Select(i => $"P1-D{i}"), game.State.PlayerZones["P1"].Hand);
        Assert.DoesNotContain(game.Events(), e => e.Event.Kind == "CARD_DISCARDED");
    }

    [Fact]
    public async Task SinfulPleasureStillNeedsAUnitAndCannotUseItsManaCostForDamage()
    {
        var initial = Position(Pleasure);
        AssertBlocked(initial, "NO_TARGET");
        var game = new Driver(RadUnitEffectTestFixture.Place(initial, "ENEMY", "P2", "BATTLEFIELD", "OTHER"));
        var requirement = AssertTargets(game, 1, 1);
        var byIndex = requirement.GetProperty("targetChoicesByIndex");
        var choices = byIndex.GetProperty("0");
        Assert.Equal("ENEMY", Assert.Single(choices.EnumerateArray()).GetProperty("id").GetString());
        Assert.False(byIndex.TryGetProperty("1", out _));
        await Reject(game.State, "P1", new PlayCardCommand("SOURCE", Pleasure, []));
        await game.PlayQuoted("P1", new("SOURCE", Pleasure, ["ENEMY"]));
        await game.Top();
        Assert.Equal(["SOURCE"], game.State.PlayerZones["P1"].Graveyard);
        Assert.True(game.State.CardObjects["ENEMY"].ManaCost > 0);
        Assert.Equal(0, game.State.CardObjects["ENEMY"].Damage);
        Assert.DoesNotContain(game.Events(), e => e.Event.Kind == "CARD_DISCARDED");
    }

    [Fact]
    public async Task SinfulPleasureOnlyTargetsTheUnitAndAsksForTheDiscardOnResolution()
    {
        var initial = Put(Position(Pleasure), "SPARE", Bully, "P1", "HAND");
        var game = new Driver(RadUnitEffectTestFixture.Place(initial, "ENEMY", "P2", "BATTLEFIELD", "OTHER"));
        AssertTargets(game, 1, 1);
        await Reject(game.State, "P1", new PlayCardCommand("SOURCE", Pleasure, ["SPARE", "ENEMY"]));
        await Reject(game.State, "P1", new PlayCardCommand("SOURCE", Pleasure, ["SPARE"]));
        await Reject(game.State, "P1", new PlayCardCommand("SOURCE", Pleasure, ["SPARE", "OTHER"]));
        await game.PlayQuoted("P1", new("SOURCE", Pleasure, ["ENEMY"]));
        await game.Top();
        await SpellResolutionRegressionTests.ChooseDiscard(game, "SPARE");
        Assert.Equal(["SPARE", "SOURCE"], game.State.PlayerZones["P1"].Graveyard);
        Assert.Contains("ENEMY", game.State.PlayerZones["P2"].Graveyard);
    }

    [Theory]
    [InlineData("OGN·002/298", 4)] // The pirate's discount requires an actual additional cost.
    [InlineData("UNL-125/219", 2)]
    public async Task InsufficientManaWithNoOtherHandCardReportsCost(string card, int mana)
    {
        var initial = Position(card);
        var state = initial with { RunePools = new Dictionary<string, RunePool>(initial.RunePools) { ["P1"] = new(mana, 20) } };
        AssertBlocked(state, "COST");
        await Reject(state, "P1", new PlayCardCommand("SOURCE", card, []));
    }

    private static MatchState Position(string card) => Put(Create(), "SOURCE", card, "P1", "HAND");

    private static JsonElement PlayMetadata(Driver game)
    {
        var play = Assert.Single(game.PromptFor("P1").Candidates!, c => c.Action == CommandTypes.PlayCard);
        return JsonSerializer.SerializeToElement(play.Metadata, JsonSerializerOptions.Web);
    }

    internal static async Task ChooseDiscards(Driver game, int index = 0)
    {
        while (game.State.PendingRuleChoice?.Request is { Kind: "PRIVATE_HAND_DISCARD" } choice)
            await game.Act(choice.PlayerId, new PayCostCommand(choice.Id, "RULE_REPLACEMENT", [$"HAND:{index}"]));
    }

    private static JsonElement AssertTargets(Driver game, int min, int max)
    {
        var metadata = PlayMetadata(game);
        var source = Assert.Single(metadata.GetProperty("sourceRequirements").EnumerateArray(),
            entry => entry.GetProperty("sourceObjectId").GetString() == "SOURCE");
        Assert.Equal(min, source.GetProperty("minTargetCount").GetInt32());
        Assert.Equal(max, source.GetProperty("maxTargetCount").GetInt32());
        return source;
    }

    private static void AssertBlocked(MatchState state, string code)
    {
        var reasons = PlayMetadata(new Driver(state)).GetProperty("unplayableSources");
        Assert.Equal(code, Assert.Single(reasons.EnumerateArray()).GetProperty("code").GetString());
    }
}
