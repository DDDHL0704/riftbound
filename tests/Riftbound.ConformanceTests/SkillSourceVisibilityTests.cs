using System.Reflection;
using System.Text.Json;
using static Riftbound.ConformanceTests.RadGearTestPosition;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

public sealed class SkillSourceVisibilityTests
{
    private const string Fox = "UNL-075/219";

    [Fact]
    public void EveryEffectIncludingAnUnregisteredOneUsesTheViewersCurrentSourcePermission()
    {
        var state = RadGearTestPosition.Put(RadGearTestPosition.Create(), "PRIVATE-FOX", Fox, "P1", "HAND");
        var effects = new[] { typeof(TriggerKinds), typeof(CoreRuleEngine), typeof(P4ActivatedAbilityCatalog) }
            .SelectMany(type => type.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
            .Where(f => f.IsLiteral && f.FieldType == typeof(string)
                && (f.DeclaringType == typeof(TriggerKinds) || f.Name.Contains("Effect", StringComparison.Ordinal)))
            .Select(f => (string)f.GetRawConstantValue()!)
            .Concat(CardBehaviorRegistry.GetAll().Select(d => d.EffectKind))
            .Append("FUTURE_UNREGISTERED_SKILL").Distinct();
        foreach (var effect in effects)
        {
            // 故意不附任何专用上下文，隐私规则不能依赖某类技能已登记。
            var item = new StackItemState("stack", "P2", "PRIVATE-FOX", effect, Fox);
            var trigger = new TriggerQueueItemState("trigger", "P2", "PRIVATE-FOX", effect, "UNIT_MOVED_TO_BASE") { SourceCardNo = Fox };
            var queued = state with { TriggerQueue = [trigger] };
            foreach (var viewer in new[] { "P1", "P2", ProjectionViewers.Spectator })
            {
                var expected = viewer == "P1" ? "PRIVATE-FOX" : "HIDDEN";
                void Check(IReadOnlyDictionary<string, object?> row)
                {
                    if (expected == "HIDDEN") Assert.DoesNotContain("PRIVATE-FOX", JsonSerializer.Serialize(row));
                    Assert.Equal(expected, row["sourceObjectId"]);
                    Assert.Equal(viewer == "P1" ? "VISIBLE" : "HIDDEN", row["sourceVisibility"]);
                    Assert.Equal(item.EffectKind, row["effectKind"]);
                    Assert.Equal("P2", row["controllerId"]);
                }
                var stack = ResolutionResult.BuildStackItemSnapshotView(state, item, viewer);
                Check(stack);
                Assert.Equal(Fox, stack["cardNo"]);
                Check(ResolutionResult.BuildTriggerQueueItemSnapshotView(queued, trigger, viewer));
                var choices = new List<ActionPromptChoiceDto>();
                var order = Assert.Single(ResolutionResult.OrderTriggerViews(queued, viewer, choices));
                Check(order);
                var choice = Assert.Single(choices);
                if (expected == "HIDDEN") Assert.DoesNotContain("PRIVATE-FOX", JsonSerializer.Serialize(choice));
                Assert.Equal(viewer == "P1", ((string)order["visibleText"]!).Contains("PRIVATE-FOX", StringComparison.Ordinal));
            }
        }
    }

    [Fact]
    public async Task WindrunnerFoxReturnedByGustKeepsItsHuntThroughEveryColdRestoreAndReplay()
    {
        var initial = RadGearTestPosition.Put(RadGearTestPosition.Create(), "FOX", Fox, "P1", "HAND");
        initial = RadGearTestPosition.Put(initial, "READY", "UNL-009/219", "P1", "HAND");
        var game = new Driver(RadGearTestPosition.Put(initial, "GUST", "OGN·169/298", "P1", "HAND"));
        await game.Act("P1", new PlayCardCommand("FOX", Fox, [], Destination: "BASE"));
        await game.Act("P1", new PlayCardCommand("READY", "UNL-009/219", ["FOX"]));
        await game.Top();
        await game.Act("P1", new MoveUnitCommand("FOX", "BASE", "BATTLEFIELD:BF", []));
        await KatoMovementKeywordGrantTests.Close(game);
        var hunt = Assert.Single(game.State.StackItems);
        Assert.Equal("HOLD_EXPERIENCE", hunt.EffectKind);
        Assert.Null(hunt.FieldContext);
        await game.Act("P1", new PlayCardCommand("GUST", "OGN·169/298", ["FOX"]));
        await game.Top();
        Assert.Contains("FOX", game.State.PlayerZones["P1"].Hand);
        Assert.Equal(hunt.StackItemId, Assert.Single(game.State.StackItems).StackItemId);
        CheckPublicSkill(game, "FOX", Fox, "HOLD_EXPERIENCE");
        await game.Top();
        Assert.Equal(2, game.State.PlayerExperience["P1"]);
        Assert.Equal(game.Commands().Length, game.ReplayAuditCount);
    }

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private static void CheckPublicSkill(Driver game, string id, string no, string effect, bool inDeck = false)
    {
        var command = game.Commands()[^1];
        var events = game.Events().Where(e => e.Sequence > command.StartedEventSequence).Select(e => e.Event).ToArray();
        foreach (var viewer in new string?[] { "P1", "P2", null })
        {
            var authorized = viewer == "P1" && !inDeck;
            var live = viewer is null ? ResolutionResult.BuildSpectatorSnapshot(game.State) : game.SnapshotFor(viewer);
            var frame = ResolutionResult.BuildViewingFrame(game.State, events, 1, game.State.Tick, selfPlayerId: viewer);
            foreach (var (stack, isLive) in new[] { (live.Stack, true), (frame.Snapshot!.Stack, false) })
            {
                Assert.Equal(game.State.StackItems.Count, stack.Count);
                Assert.NotEmpty(stack);
                foreach (var entry in stack)
                {
                    var row = JsonSerializer.SerializeToElement(entry, Json);
                    Assert.Equal(authorized ? id : "HIDDEN", row.GetProperty("sourceObjectId").GetString());
                    Assert.Equal(no, row.GetProperty("cardNo").GetString());
                    Assert.Equal(effect, row.GetProperty("effectKind").GetString());
                    Assert.Equal("P1", row.GetProperty("controllerId").GetString());
                    if (!authorized) Assert.DoesNotContain(id, row.GetRawText());
                    // 回放用槽位编号，只投影牌面和效果，不携带结算绑定。
                    if (!isLive)
                    {
                        Assert.False(row.TryGetProperty("beginningRecycle", out _));
                        continue;
                    }
                    var item = game.State.StackItems.Single(i => i.StackItemId == row.GetProperty("stackItemId").GetString());
                    if (item.BeginningRecycle is { } context)
                    {
                        var recycle = row.GetProperty("beginningRecycle");
                        Assert.Equal(authorized ? context.SourceGeneration : -1, recycle.GetProperty("sourceGeneration").GetInt64());
                        if (context.Origin is null) continue;
                        var unit = recycle.GetProperty("origin").GetProperty("unit");
                        Assert.Equal(authorized ? id : "HIDDEN", unit.GetProperty("objectId").GetString());
                        Assert.Equal(authorized ? context.Origin.Unit.Generation : -1, unit.GetProperty("generation").GetInt64());
                    }
                }
            }
        }
        Assert.Equal(game.Commands().Length, game.ReplayAuditCount);
    }

    private static async Task Recycle(Driver game, string id)
    {
        if (game.State.PriorityPlayerId == "P1") await game.Act("P1", new PassPriorityCommand());
        await game.Act("P2", new PlayCardCommand("DISPOSE", "UNL-103/219", [id], "RECYCLE_OPPONENT_GRAVEYARD_UP_TO_3"));
        await game.Top();
        Assert.Contains(id, game.State.PlayerZones["P1"].MainDeck);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DelayedControlRemainsPublicAfterTheSpellIsRecycledDrawnAndHidden(bool keepControl)
    {
        const string id = "TAKEOVER-PRIVATE", no = "SFD·202/221";
        var initial = RadUnitEffectTestFixture.Place(Create("OGN·275/298"), "ENEMY", "P2", "BATTLEFIELD", "BF");
        foreach (var card in initial.PlayerZones["P1"].MainDeck)
            initial = RadUnitEffectTestFixture.Place(initial, card, "P1", "HAND");
        initial = Put(Put(initial, id, no, "P1", "HAND"), "SHOW", "UNL-061/219", "P1", "HAND");
        var game = new Driver(Put(initial, "DISPOSE", "UNL-103/219", "P2", "HAND"));
        await game.Act("P1", new PlayCardCommand(id, no, ["ENEMY"]));
        await game.Top();
        var grant = Assert.Single(game.State.CardObjects["ENEMY"].UnitControl!.Grants);
        Assert.DoesNotContain(id, grant.InstanceId);
        await HostileTakeoverDelayedControlTests.ToMain(game);
        Assert.Empty(game.State.PlayerZones["P1"].MainDeck);
        await game.Act("P1", new PlayCardCommand("SHOW", "UNL-061/219", []));
        await Recycle(game, id);
        await game.Top();
        await game.Act("P1", new HideCardCommand(id, no, "BATTLEFIELD:BF", ["STANDBY_A"]));
        Assert.True(game.State.CardObjects[id].IsFaceDown);
        // 107.3.d、323.6.a：留守时待命牌继续盖着。空场失控时清理将它移入公开废牌堆。
        if (keepControl)
            await game.Act("P1", new MoveUnitCommand("ALLY", "BASE", "BATTLEFIELD:BF", []));
        await game.Act("P1", new EndTurnCommand());
        if (ResolutionResult.HasOpenOrderTriggersWindow(game.State))
        {
            foreach (var viewer in new[] { "P2", ProjectionViewers.Spectator })
                Assert.DoesNotContain(id, JsonSerializer.Serialize(ResolutionResult.OrderTriggerViews(game.State, viewer), Json));
            await game.Act("P1", new OrderTriggersCommand(OrderedTriggerIds: CoreRuleEngine.TriggerResolutionOrderIds(game.State)));
        }
        CheckPublicSkill(game, id, no, CoreRuleEngine.DelayedControlLossEffect);
        Assert.True(ResolutionResult.IsPublicPingTarget(game.State, Assert.Single(game.State.StackItems).StackItemId));
        Assert.False(ResolutionResult.IsPublicPingTarget(game.State, id));
        var headline = Assert.Single(game.PromptFor("P2").ServerFlow!.Lanes, l => l.Key == "stack").Headline;
        Assert.Contains(no, headline);
        Assert.DoesNotContain(id, headline);
        await HostileTakeoverDelayedControlTests.FinishEnd(game, "P1");
        Assert.Contains("ENEMY", game.State.PlayerZones["P2"].Base);
        Assert.Equal(keepControl, game.State.CardObjects[id].IsFaceDown);
        if (!keepControl) Assert.Contains(id, game.State.PlayerZones["P1"].Graveyard);
        var resolved = Assert.Single(game.Events(), e => e.Event.Kind == "STACK_ITEM_RESOLVED"
            && Equals(e.Event.Payload.GetValueOrDefault("effectKind"), CoreRuleEngine.DelayedControlLossEffect)).Event;
        foreach (var viewer in new string?[] { "P1", "P2", null })
        {
            var line = Assert.Single(GameEventObjectRefProjector.ProjectEvents([resolved], game.State, viewer));
            Assert.Equal(no, line.Payload["cardNo"]);
            Assert.Equal(CoreRuleEngine.DelayedControlLossEffect, line.Payload["effectKind"]);
            var hidden = keepControl && viewer != "P1";
            Assert.Equal(hidden ? "HIDDEN" : id, line.Payload["sourceObjectId"]);
            if (hidden) Assert.DoesNotContain(id, JsonSerializer.Serialize(line, Json));
        }
    }

    [Fact]
    public async Task CopiedRecycleSharesOrderTextAndHidesTheReturnedUnitBinding()
    {
        const string id = "MUNDO-PRIVATE", no = "OGN·109/298";
        var initial = Put(Put(Create(), id, no, "P1", "HAND"), "SONG", "SFD·059/221", "P1", "HAND");
        initial = Put(Put(initial, "R1", "UNL-R03", "P1", "BASE"), "R2", "UNL-R03", "P1", "BASE");
        var game = new Driver(Put(initial, "RETURN", "OGN·104/298", "P1", "HAND"));
        await game.Act("P1", new PlayCardCommand(id, no, [], Destination: "BASE"));
        await game.Act("P1", new PlayCardCommand("SONG", "SFD·059/221", [], Destination: "BASE"));
        await game.Act("P1", new AssembleEquipmentCommand("SONG", id, ["ASSEMBLE_GREEN"]));
        await game.Top();
        await game.Act("P1", new EndTurnCommand());
        await HostileTakeoverDelayedControlTests.FinishEnd(game, "P1");
        await HostileTakeoverDelayedControlTests.ToMain(game);
        await game.Act("P2", new EndTurnCommand());
        await HostileTakeoverDelayedControlTests.FinishEnd(game, "P2");
        if (!ResolutionResult.HasOpenOrderTriggersWindow(game.State))
            await game.Act("P1", new PassPriorityCommand());
        var metadata = Assert.Single(game.PromptFor("P1").Candidates!, c => c.Action == CommandTypes.OrderTriggers).Metadata!;
        var order = JsonSerializer.SerializeToElement(metadata, Json);
        var rows = order.GetProperty("triggers");
        Assert.Equal(2, rows.GetArrayLength());
        foreach (var choice in order.GetProperty("triggerChoices").EnumerateArray())
        {
            var row = Assert.Single(rows.EnumerateArray(), r => r.GetProperty("triggerId").GetString() == choice.GetProperty("id").GetString());
            Assert.Equal(row.GetProperty("summary").GetString(), choice.GetProperty("label").GetString());
            Assert.Equal(row.GetProperty("visibleText").GetString(), choice.GetProperty("reason").GetString());
        }
        await game.Act("P1", new OrderTriggersCommand(OrderedTriggerIds: CoreRuleEngine.TriggerResolutionOrderIds(game.State)));
        await game.TapRunes("P1", ["R1", "R2"]);
        await game.Act("P1", new PlayCardCommand("RETURN", "OGN·104/298", [id]));
        await game.Top();
        Assert.Equal(2, game.State.StackItems.Count);
        Assert.Single(game.State.StackItems, i => i.BeginningRecycle?.Origin is not null);
        CheckPublicSkill(game, id, no, CoreRuleEngine.BeginningRecycleEffect);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InsightNamesItsRecycledSourceOnlyWhileInspectingThatCard(bool onlyCard)
    {
        const string id = "VISIONARY-PRIVATE", no = "UNL-062/219";
        var initial = Put(Put(Create("OGN·278/298"), id, no, "P1", "HAND"), "KILL", "OGN·229/298", "P1", "HAND");
        if (onlyCard)
            foreach (var card in initial.PlayerZones["P1"].MainDeck)
                initial = RadUnitEffectTestFixture.Place(initial, card, "P1", "HAND");
        var game = new Driver(Put(initial, "DISPOSE", "UNL-103/219", "P2", "HAND"));
        await game.Act("P1", new PlayCardCommand(id, no, [], Destination: "BATTLEFIELD:BF"));
        await game.Act("P1", new PlayCardCommand("KILL", "OGN·229/298", [id]));
        await game.Top();
        await Recycle(game, id);
        await PrivateObjectIdAuditTests.Resolve(game);
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Equal(onlyCard, choice.ContextObjectIds.Contains(id));
        var select = Assert.Single(game.PromptFor("P1").Candidates!, c => c.Action == CommandTypes.ChooseCards);
        Assert.Equal(onlyCard ? id : "HIDDEN", select.Metadata!["sourceObjectId"]);
        CheckPublicSkill(game, id, no, choice.EffectKind, inDeck: true);
        foreach (var player in new[] { "P1", "P2" })
        {
            var viewing = onlyCard && player == "P1";
            if (!viewing) Assert.DoesNotContain(id, JsonSerializer.Serialize(game.PromptFor(player), Json));
            var pending = JsonSerializer.SerializeToElement(game.SnapshotFor(player).Timing["pendingCardChoice"], Json);
            Assert.Equal(viewing ? id : "HIDDEN", pending.GetProperty("sourceObjectId").GetString());
        }
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, []));
    }
}
