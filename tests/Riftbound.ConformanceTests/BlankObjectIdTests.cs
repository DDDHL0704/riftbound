using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using static Riftbound.ConformanceTests.RadGearTestPosition;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

public sealed class BlankObjectIdTests
{
    [Theory]
    [InlineData("")]
    [InlineData(" \t ")]
    public async Task ABlankEntryCannotDisappearDuringMappingOrTargetNormalization(string blank)
    {
        var state = Put(Create(), "UNIT", "OGN·219/298", "P1", "HAND");
        state = Put(state, "RUNE", "UNL-R06", "P1", "BASE");
        var game = new Driver(state);
        await game.Act("P1", new TapRuneCommand("RUNE"));
        var hash = MatchStateHasher.Hash(game.State);
        var count = game.Commands().Length;
        var engine = new CoreRuleEngine();
        var unit = new PlayCardCommand("UNIT", "OGN·219/298", [blank]);
        var prompt = game.PromptFor("P1");
        var quote = engine.PreviewPlayCard(game.State, "P1", new("quote", prompt.PromptId!, game.State.Tick, unit));
        Assert.False(quote.IsValid);
        Assert.Equal(ErrorCodes.InvalidTarget, quote.ErrorCode);

        GameCommand[] commands = [
            unit, unit with { TargetObjectIds = [], RepeatChoices = [new("", [blank])] },
            unit with { TargetObjectIds = [], ModeChoices = [new("FIRST", ["ALLY", blank])] },
            unit with { TargetObjectIds = [], RepeatChoices = [new("", [], ModeChoices: [new("FIRST", [blank])])] },
            new RefusePlayPaymentCommand("UNIT", "OGN·219/298", [blank]),
            new ActivateAbilityCommand("ALLY", "SKILL", [blank]), new LegendActCommand("LEGEND", "SKILL", [blank]),
            new RevealCardCommand("UNIT", "OGN·219/298", [blank]), new HideCardCommand(blank, "OGN·219/298"),
            new MoveUnitCommand("ALLY", "", "BATTLEFIELD:BF", SourceObjectIds: ["ALLY", blank]),
            new TapRuneCommand("RUNE", ["RUNE", blank]), new RecycleRuneCommand("RUNE", ["RUNE", blank]),
            new AssembleEquipmentCommand("BLADE", blank), new DeclareBattleCommand("BF", ["ALLY"], [blank]),
            new MulliganCommand([blank]), new PayCostCommand("FEE", "RULE_REPLACEMENT", [blank]),
            new ChooseCardsCommand("PICK", "EFFECT_PLAY", [blank]), new ChooseHandCardsCommand("PICK", "HAND", [blank]),
            new OrderTriggersCommand(["FIRST", blank]), new OrderTriggersCommand(OrderedTriggerIds: [blank]),
            new AssignCombatDamageCommand("battle:BF", "BF", [new("ALLY", blank, 1)]),
            new AssignEffectDamageCommand("EFFECT", [new(blank, "ENEMY", 1)])
        ];
        foreach (var command in commands)
        {
            var direct = await engine.ResolveAsync(game.State, new("direct", "P1", command.CmdType), command, default);
            var submitted = await game.TryAct("P1", command);
            foreach (var result in new[] { direct, submitted })
            {
                Assert.False(result.Accepted);
                Assert.Equal(ErrorCodes.InvalidTarget, result.ErrorCode);
                Assert.Empty(result.Events);
                Assert.Equal(hash, MatchStateHasher.Hash(result.State));
            }
        }
        Assert.Equal(count, game.Commands().Length);
        game = game.Fork();
        await game.ColdCheckpoint();
        await game.PlayQuoted("P1", unit with { TargetObjectIds = [] });
        Assert.Contains("UNIT", game.State.PlayerZones["P1"].Base);
        await game.Replay();
    }
}
