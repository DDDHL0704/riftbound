using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;
using static Riftbound.ConformanceTests.RadGearTestPosition;

namespace Riftbound.ConformanceTests;

public sealed class CopiedFieldTriggerTests
{
    private static async Task<Driver> ConfirmBothGemSkills(bool withResponse)
    {
        var state = Put(OriannaLegendEquipmentUnitTests.Position(), "GEM", "UNL-074/219", "P1", "BASE");
        state = Put(state, "SONG", "SFD·059/221", "P1", "BASE");
        if (withResponse)
        {
            state = Put(state, "RETURN", "OGN·104/298", "P1", "HAND");
            state = Put(state, "RUNE-4", "UNL-R03", "P1", "BASE");
        }
        var game = new Driver(Put(state, "DRAW", "OGN·083/298", "P1", "HAND"));
        await OriannaLegendEquipmentUnitTests.BeginMain(game);
        await OriannaLegendEquipmentUnitTests.Select(game, "GEM");
        await OriannaLegendEquipmentUnitTests.Pay(game);
        await game.Top();
        await game.TapRunes("P1", ["RUNE-1", "RUNE-2", "RUNE-3", "RED", "GREEN"]);
        await game.Act("P1", new RecycleRuneCommand("GREEN"));
        await Attach(game, "GEM");
        await game.Act("P1", new PlayCardCommand("DRAW", "OGN·083/298", []));
        await game.Top();
        await Order(game, "GEM", "SECOND_DRAW");
        await Confirm(game, ["ALLY"]);
        await Confirm(game, ["ALLY"]);
        return game;
    }

    [Fact]
    public async Task ReturningTheAnimatedGemKeepsBothPublicSkillsButHidesTheHandObject()
    {
        var game = await ConfirmBothGemSkills(withResponse: true);
        await game.TapRunes("P1", ["RUNE-4"]);
        await game.Act("P1", new PlayCardCommand("RETURN", "OGN·104/298", ["GEM"]));
        await game.Top();
        Assert.Contains("GEM", game.State.PlayerZones["P1"].Hand);
        Assert.Equal(2, game.State.StackItems.Count);
        Assert.Contains(game.State.StackItems, i => i.FieldContext?.Origin is not null);
        Check(game.SnapshotFor("P1"), "GEM");
        Check(game.SnapshotFor("P2"), "HIDDEN");
        Check(ResolutionResult.BuildSpectatorSnapshot(game.State), "HIDDEN");
        await game.Top();
        await game.Top();
        Assert.Equal(4, game.State.CardObjects["ALLY"].UntilEndOfTurnPowerModifier);
        await game.Replay();

        void Check(SnapshotDto snapshot, string source)
        {
            var stack = System.Text.Json.JsonSerializer.SerializeToElement(snapshot.Stack);
            Assert.Equal(2, stack.GetArrayLength());
            foreach (var row in stack.EnumerateArray())
            {
                var skill = Assert.Single(game.State.StackItems, i => i.StackItemId == row.GetProperty("stackItemId").GetString());
                Assert.Equal(skill.EffectKind, row.GetProperty("effectKind").GetString());
                Assert.Equal(skill.CardNo, row.GetProperty("cardNo").GetString());
                Assert.Equal(source, row.GetProperty("sourceObjectId").GetString());
                Assert.Equal(source == "HIDDEN" ? "HIDDEN" : "VISIBLE", row.GetProperty("sourceVisibility").GetString());
            }
        }
    }

    [Fact]
    public async Task SecondDrawGrantsTwoBonusesFromOneAnimatedGem()
    {
        var game = await ConfirmBothGemSkills(withResponse: false);
        await game.Top();
        await game.Top();
        Assert.Equal(4, game.State.CardObjects["ALLY"].UntilEndOfTurnPowerModifier);
        Assert.Empty(game.State.StackItems);
        await game.Replay();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DefendingFanCanDeclineOneInstanceButCanOnlyPayOnce(bool declineFirst)
    {
        var state = Put(Create(), "FAN", "SFD·128/221", "P1", "BATTLEFIELD", "BF");
        var game = new Driver(Put(state, "SONG", "SFD·059/221", "P1", "BASE"));
        await Attach(game, "FAN");
        await game.Act("P1", new EndTurnCommand());
        await game.Act("P2", new MoveUnitCommand("ENEMY", "BASE", "BATTLEFIELD:BF", []));
        await Order(game, "FAN", "DEFEND");
        if (declineFirst) await Confirm(game, []);
        await Confirm(game, ["ENEMY"]);
        Assert.Contains("FAN", game.State.PlayerZones["P1"].Graveyard);
        Assert.Null(game.State.PendingCardChoice);
        var paid = Assert.Single(game.State.StackItems, i => i.FieldContext?.Kind == "DEFEND");
        Assert.Equal(!declineFirst, paid.FieldContext!.Origin is not null);
        await game.Top();
        Assert.Contains("ENEMY", game.State.PlayerZones["P2"].Base);
        await game.Replay();
    }

    private static async Task Attach(Driver game, string host)
    {
        await game.Act("P1", new AssembleEquipmentCommand("SONG", host, ["ASSEMBLE_GREEN"]));
        await game.Top();
        Assert.Equal(host, game.State.CardObjects["SONG"].AttachedRuleText!.Unit.ObjectId);
    }

    private static async Task Order(Driver game, string source, string kind)
    {
        var triggers = game.State.TriggerQueue.ToArray();
        Assert.Equal(2, triggers.Length);
        Assert.All(triggers, t => Assert.Equal(("P1", source, kind), (t.ControllerId, t.SourceObjectId, t.FieldContext!.Kind)));
        var printed = Assert.Single(triggers, t => t.FieldContext!.Origin is null);
        var copy = Assert.Single(triggers, t => t.FieldContext!.Origin?.Equipment.ObjectId == "SONG");
        Assert.NotEqual(printed.TriggerId, copy.TriggerId);
        await game.Act("P1", new OrderTriggersCommand(OrderedTriggerIds: [printed.TriggerId, copy.TriggerId]));
    }

    private static Task Confirm(Driver game, string[] targets)
    {
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        return game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, targets));
    }
}
