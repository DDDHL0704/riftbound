using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;
using static Riftbound.ConformanceTests.RadGearTestPosition;

namespace Riftbound.ConformanceTests;

public sealed class SpellRemakeHandPrivacyTests
{
    private const string Original = "P1-PRIVATE-DISCARD";
    private const string Replacement = "P2-PRIVATE-DISCARD";

    [Theory]
    [InlineData("UNL-125/219")]
    [InlineData("OGN·008/298")]
    public async Task ReversalShowsOnlyTheNewControllersOwnDiscardDuringRemake(string spell)
    {
        var initial = RadUnitEffectTestFixture.Place(Create(), "ENEMY", "P2", "BATTLEFIELD", "OTHER");
        initial = Put(initial, "SPELL", spell, "P1", "HAND");
        initial = Put(initial, Original, "OGN·020/298", "P1", "HAND");
        initial = Put(initial, "REVERSAL", ReversalTargetChoiceTests.Card, "P2", "HAND");
        initial = Put(initial, Replacement, "OGN·003/298", "P2", "HAND");
        var game = new Driver(initial);
        await game.Act("P1", new PlayCardCommand("SPELL", spell,
            spell == "UNL-125/219" ? [Original] : [Original, "ENEMY"]));
        await game.Act("P1", new PassPriorityCommand());
        await game.Act("P2", new PlayCardCommand("REVERSAL", ReversalTargetChoiceTests.Card,
            [Assert.Single(game.State.StackItems).StackItemId]));
        await game.Top();

        AssertPrivateViews(game);
        var request = game.State.PendingRuleChoice!.Request;
        Assert.Equal("SPELL_CHOICE_REMAKE", request.Kind);
        var edit = Assert.Single(request.Options, o => o.ObjectIds?.Contains(Replacement) == true);
        Assert.Contains("炼金太保", edit.Label);
        await game.Act("P2", new PayCostCommand(request.Id, "RULE_REPLACEMENT", [edit.Id]));

        AssertPrivateViews(game);
        Assert.Contains("炼金太保", game.PromptFor("P2").Reason);
        if (spell == "OGN·008/298") Assert.Contains("ENEMY", game.PromptFor("P2").Reason);
        await game.Act("P2", new PayCostCommand(game.State.PendingRuleChoice!.Request.Id, "RULE_REPLACEMENT", ["CONFIRM"]));
        AssertPrivateViews(game);
        Assert.Contains(Replacement, Assert.Single(game.State.StackItems).TargetObjectIds);
        await game.Top();
        Assert.Contains(Original, game.State.PlayerZones["P1"].Hand);
        Assert.Contains(Replacement, game.State.PlayerZones["P2"].Graveyard);
        await game.Replay();
    }

    private static void AssertPrivateViews(Driver game)
    {
        var state = game.State;
        var history = game.Events();
        var events = history.Where(e => e.Tick == state.Tick).Select(e => e.Event).ToArray();
        Assert.Contains(events, e => e.Kind == (state.PendingRuleChoice is null ? "SPELL_CHOICES_REMADE" : "RULE_CHOICE_REQUESTED"));
        foreach (var player in new[] { "P1", "P2" })
        {
            var projected = GameEventObjectRefProjector.ProjectEvents(events, state, player);
            Check(new { Prompt = game.PromptFor(player), Snapshot = game.SnapshotFor(player), Events = projected }, player);
        }
        Check(events.Where(e => e.Kind == "RULE_CHOICE_REQUESTED"));
        Check(ResolutionResult.BuildSpectatorSnapshot(state));
        Check(MatchReplayRedactor.BuildSpectatorFrame(state.RoomId, state.Tick, history[^1].Sequence, events, state));
    }

    private static void Check(object view, string? viewer = null)
    {
        var json = JsonSerializer.Serialize(view, JsonSerializerOptions.Web);
        if (viewer != "P1") Hidden(Original, "OGN·020/298", "垃圾场小霸王");
        if (viewer != "P2") Hidden(Replacement, "OGN·003/298", "炼金太保");

        void Hidden(params string[] values)
        {
            foreach (var value in values)
                Assert.DoesNotContain(JsonSerializer.Serialize(value)[1..^1], json, StringComparison.Ordinal);
        }
    }
}
