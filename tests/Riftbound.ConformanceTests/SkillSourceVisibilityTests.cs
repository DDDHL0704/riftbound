using System.Reflection;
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
                    Assert.Equal(expected, row["sourceObjectId"]);
                    Assert.Equal(viewer == "P1" ? "VISIBLE" : "HIDDEN", row["sourceVisibility"]);
                    Assert.Equal(item.EffectKind, row["effectKind"]);
                    Assert.Equal("P2", row["controllerId"]);
                }
                var stack = ResolutionResult.BuildStackItemSnapshotView(state, item, viewer);
                Check(stack);
                Assert.Equal(Fox, stack["cardNo"]);
                Check(ResolutionResult.BuildTriggerQueueItemSnapshotView(queued, trigger, viewer));
                var order = Assert.Single(ResolutionResult.OrderTriggerViews(queued, viewer));
                Check(order);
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
        foreach (var (snapshot, expected) in new[] { (game.SnapshotFor("P1"), "FOX"), (game.SnapshotFor("P2"), "HIDDEN"),
            (ResolutionResult.BuildSpectatorSnapshot(game.State), "HIDDEN") })
        {
            var row = Assert.IsType<Dictionary<string, object?>>(Assert.Single(snapshot.Stack));
            Assert.Equal(expected, row["sourceObjectId"]);
            Assert.Equal("HOLD_EXPERIENCE", row["effectKind"]);
            Assert.Equal(Fox, row["cardNo"]);
            Assert.Equal("P1", row["controllerId"]);
        }
        await game.Top();
        Assert.Equal(2, game.State.PlayerExperience["P1"]);
        Assert.Equal(game.Commands().Length, game.ReplayAuditCount);
    }
}
