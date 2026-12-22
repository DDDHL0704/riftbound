using System.Text.Encodings.Web;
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
    private const string OtherReplacement = "P2-OTHER-PRIVATE-DISCARD";

    [Theory]
    [InlineData("UNL-125/219")]
    [InlineData("OGN·008/298")]
    public async Task ReversalShowsOnlyTheNewControllersOwnDiscardDuringRemake(string spell)
    {
        var initial = RadUnitEffectTestFixture.Place(Create(), "ENEMY", "P2", "BATTLEFIELD", "OTHER");
        if (spell == "OGN·008/298") initial = Put(initial, "SECOND", "OGN·082/298", "P1", "BATTLEFIELD", "BF");
        initial = Put(initial, "SPELL", spell, "P1", "HAND");
        initial = Put(initial, Original, "OGN·020/298", "P1", "HAND");
        initial = Put(initial, "REVERSAL", ReversalTargetChoiceTests.Card, "P2", "HAND");
        initial = Put(initial, Replacement, "OGN·003/298", "P2", "HAND");
        var game = new Driver(initial);
        await game.Act("P1", new PlayCardCommand("SPELL", spell,
            spell == "UNL-125/219" ? [Original] : ["ENEMY"]));
        await game.Act("P1", new PassPriorityCommand());
        await game.Act("P2", new PlayCardCommand("REVERSAL", ReversalTargetChoiceTests.Card,
            [Assert.Single(game.State.StackItems).StackItemId]));
        await game.Top();

        AssertPrivateViews(game);
        var request = game.State.PendingRuleChoice!.Request;
        Assert.Equal("SPELL_CHOICE_REMAKE", request.Kind);
        var target = spell == "OGN·008/298" ? "SECOND" : Replacement;
        var edit = Assert.Single(request.Options, o => o.ObjectIds?.Contains(target) == true);
        if (target == Replacement) Assert.Contains("炼金太保", edit.Label);
        await game.Act("P2", new PayCostCommand(request.Id, "RULE_REPLACEMENT", [edit.Id]));

        AssertPrivateViews(game);
        Assert.Contains(target == Replacement ? "炼金太保" : "SECOND", game.PromptFor("P2").Reason);
        await game.Act("P2", new PayCostCommand(game.State.PendingRuleChoice!.Request.Id, "RULE_REPLACEMENT", ["CONFIRM"]));
        AssertPrivateViews(game);
        Assert.Equal([target], Assert.Single(game.State.StackItems).TargetObjectIds);
        await game.Top();
        if (spell == "OGN·008/298")
        {
            AssertPrivateViews(game);
            Assert.Equal("P2", game.State.PendingRuleChoice!.Request.PlayerId);
            await SpellResolutionRegressionTests.ChooseDiscard(game, Replacement);
        }
        Assert.Contains(Original, game.State.PlayerZones["P1"].Hand);
        Assert.Contains(Replacement, game.State.PlayerZones["P2"].Graveyard);
        await game.Replay();
    }

    [Theory]
    [InlineData("UNL-125/219")]
    [InlineData("OGN·008/298")]
    public async Task EchoRemakeHidesHandTargetGenerationKeysAfterJournalRoundTrip(string spell)
    {
        var initial = Create() with { UntilEndOfTurnEffects = EchoCostRules.AddBaseCostGrant([], "P1") };
        initial = RadUnitEffectTestFixture.Place(initial, "ENEMY", "P2", "BATTLEFIELD", "OTHER");
        if (spell == "OGN·008/298") initial = Put(initial, "SECOND", "OGN·082/298", "P1", "BATTLEFIELD", "BF");
        initial = Put(initial, "SPELL", spell, "P1", "HAND");
        initial = Put(initial, Original, "OGN·020/298", "P1", "HAND");
        initial = Put(initial, "REVERSAL", ReversalTargetChoiceTests.Card, "P2", "HAND");
        initial = Put(initial, Replacement, "OGN·003/298", "P2", "HAND");
        initial = Put(initial, OtherReplacement, "OGN·003/298", "P2", "HAND");
        var game = new Driver(initial);
        string[] targets = spell == "UNL-125/219" ? [Original] : ["ENEMY"];
        await game.Act("P1", new PlayCardCommand("SPELL", spell, targets, OptionalCosts: ["ECHO"],
            RepeatChoices: [new("", targets)]));
        await game.Act("P1", new PassPriorityCommand());
        await game.Act("P2", new PlayCardCommand("REVERSAL", ReversalTargetChoiceTests.Card,
            [Assert.Single(game.State.StackItems).StackItemId]));
        await game.Top();

        var first = spell == "OGN·008/298" ? "SECOND" : Replacement;
        var second = spell == "OGN·008/298" ? "SECOND" : OtherReplacement;
        await Choose("第 1 次", first);
        await Choose("第 2 次", second);
        var request = game.State.PendingRuleChoice!.Request;
        await game.Act("P2", new PayCostCommand(request.Id, "RULE_REPLACEMENT", ["CONFIRM"]));
        var checkpoint = game.State;
        var executions = Assert.Single(checkpoint.StackItems).RepeatExecutions!;
        Assert.Equal(2, executions.Count);
        Assert.Contains(first, executions[0].TargetGenerations.Keys);
        Assert.Contains(second, executions[1].TargetGenerations.Keys);
        var remake = Assert.Single(game.Events(), e => e.Event.Kind == "SPELL_CHOICES_REMADE");
        Assert.Equal(checkpoint.Tick, remake.Tick);
        Check(GameEventObjectRefProjector.ProjectEvents([remake.Event], checkpoint, "P1"), "P1");
        Check(GameEventObjectRefProjector.ProjectEvents([remake.Event], checkpoint));

        // PostgreSQL writes events and command checkpoints using camel-case JSONB.
        // On read, the untyped event payload becomes nested JsonElements.
        var writeOptions = new JsonSerializerOptions
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        };
        var readOptions = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        T ReadStored<T>(T value) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value, writeOptions), readOptions)!;
        var storedEvent = ReadStored(remake.Event);
        var storedCheckpoint = ReadStored(checkpoint);
        Assert.IsType<JsonElement>(storedEvent.Payload["repeatExecutions"]);
        var opponent = GameEventObjectRefProjector.ProjectEvents([storedEvent], storedCheckpoint, "P1");
        var spectator = GameEventObjectRefProjector.ProjectEvents([storedEvent], storedCheckpoint);
        Check(opponent, "P1");
        Check(spectator);

        var controller = Assert.Single(GameEventObjectRefProjector.ProjectEvents([storedEvent], storedCheckpoint, "P2"));
        var repeats = JsonSerializer.SerializeToElement(controller.Payload["repeatExecutions"], writeOptions);
        Assert.True(repeats[0].GetProperty("targetGenerations").TryGetProperty(first, out _));
        Assert.True(repeats[1].GetProperty("targetGenerations").TryGetProperty(second, out _));
        if (spell == "OGN·008/298")
        {
            var visible = JsonSerializer.SerializeToElement(Assert.Single(spectator).Payload["repeatExecutions"], writeOptions);
            Assert.All(visible.EnumerateArray(), repeat => Assert.True(repeat.GetProperty("targetGenerations").TryGetProperty("SECOND", out _)));
        }

        await game.Top();
        if (spell == "OGN·008/298")
        {
            AssertPrivateViews(game);
            await SpellResolutionRegressionTests.ChooseDiscard(game, Replacement);
            await SpellResolutionRegressionTests.ChooseDiscard(game, OtherReplacement);
        }
        Assert.Contains(Replacement, game.State.PlayerZones["P2"].Graveyard);
        Assert.Contains(OtherReplacement, game.State.PlayerZones["P2"].Graveyard);
        // Recovery projects each command at its own checkpoint before attaching
        // history to the latest board, where these cards have since been revealed.
        var replay = MatchReplayRedactor.BuildProjectedSpectatorFrame(game.State.RoomId, game.State.Tick,
            game.Events()[^1].Sequence, spectator, ReadStored(game.State));
        Check(Assert.Single(replay.Events));
        await game.Replay();

        async Task Choose(string execution, string card)
        {
            var choice = game.State.PendingRuleChoice!.Request;
            var edit = Assert.Single(choice.Options, o => o.Label.Contains(execution, StringComparison.Ordinal)
                && o.ObjectIds?.Contains(card) == true);
            await game.Act("P2", new PayCostCommand(choice.Id, "RULE_REPLACEMENT", [edit.Id]));
        }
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
        if (viewer != "P2") Hidden(Replacement, OtherReplacement, "OGN·003/298", "炼金太保");

        void Hidden(params string[] values)
        {
            foreach (var value in values)
                Assert.DoesNotContain(JsonSerializer.Serialize(value)[1..^1], json, StringComparison.Ordinal);
        }
    }
}
