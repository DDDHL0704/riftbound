using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using static Riftbound.ConformanceTests.RadGearTestPosition;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

public sealed class BlankObjectIdTests
{
    [Theory]
    [InlineData("""{"cmdType":"PAY_COST","paymentWindow":"PLAY_CARD","paymentChoiceIds":[]}""")]
    [InlineData("""{"cmdType":"PAY_COST","paymentId":42,"paymentWindow":"PLAY_CARD","paymentChoiceIds":[]}""")]
    public async Task MissingOrNonStringPaymentIdsRemainPayloadErrors(string json)
    {
        using var input = JsonDocument.Parse(json);
        var game = new Driver(Create());
        var session = new MatchSession(game.State, new CoreRuleEngine(), game);
        var hash = MatchStateHasher.Hash(game.State);
        var result = await session.SubmitAsync("P1", "pay", GameCommandJsonMapper.Map(input.RootElement), input.RootElement, default);
        Assert.False(result.Accepted);
        Assert.Equal(ErrorCodes.InvalidPayload, result.ErrorCode);
        Assert.Empty(result.Events);
        Assert.Equal(hash, MatchStateHasher.Hash(result.State));
        Assert.Empty(game.Commands());
    }

    [Theory]
    [InlineData("")]
    [InlineData(" \t ")]
    public async Task AnExplicitBlankInstanceCannotFallBackToThePrintedAbility(string blank)
    {
        var game = new Driver(EmpowerTests.Position("VEN·092"));
        await game.Act("P1", new PlayCardCommand("HOST", "VEN·092", []));
        var activate = new ActivateAbilityCommand("HOST", "SELF-MIGHT:0", []);
        var hash = MatchStateHasher.Hash(game.State);
        var invalid = activate with { AbilityInstanceId = blank };
        AssertInvalid(await new CoreRuleEngine().ResolveAsync(game.State, new("unit", "P1", invalid.CmdType), invalid, default), hash);
        AssertInvalid(await game.TryAct("P1", invalid), hash);
        Assert.Single(game.Commands());
        await game.Act("P1", activate);
        Assert.Equal(14, game.State.RunePools["P1"].Mana);
        await game.Top();
        await game.Replay();

        // LegendActCommand has no instance property, so check the original wire input.
        var legend = new Driver(LegendAttachmentTests.PositionFor());
        var session = new MatchSession(legend.State, new CoreRuleEngine(), legend);
        var command = LegendAttachmentTests.Command();
        var wire = JsonSerializer.SerializeToElement(new {
            command.CmdType, command.SourceObjectId, command.AbilityId, command.TargetObjectIds, command.OptionalCosts,
            abilityInstanceId = blank, promptId = session.PromptFor("P1").PromptId, snapshotTick = legend.State.Tick
        }, JsonSerializerOptions.Web);
        var before = MatchStateHasher.Hash(legend.State);
        AssertInvalid(await session.SubmitAsync("P1", "legend", GameCommandJsonMapper.Map(wire), wire, default), before);
        Assert.Empty(legend.Commands());
        await legend.Act("P1", command);
        await legend.Top();
        await legend.Replay();
    }

    [Theory]
    [InlineData("")]
    [InlineData(" \t ")]
    public async Task MovementDestinationsCannotLoseAnEntryBeforeSubmission(string blank)
    {
        var state = SequentialMovementTests.Position();
        state = state with {
            UntilEndOfTurnEffects = [EchoCostRules.GrantPrefix + "P1"],
            CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
                ["A2"] = state.CardObjects["A"] with { ObjectId = "A2" }
            }
        };
        var game = new Driver(LocalDestructionRecallTests.At(state, "A2", "P1", "BASE"));
        var play = new PlayCardCommand("AOE", SequentialMovementTests.Spell, ["A", "D"], OptionalCosts: ["ECHO"],
            RepeatChoices: [new("", ["A2", "D2"], ["BATTLEFIELD:BF", "BATTLEFIELD:BF2"], Destination: "")],
            MovementDestinations: ["BATTLEFIELD:BF2", "BASE:P2"]);
        var hash = MatchStateHasher.Hash(game.State);
        foreach (var invalid in new[] {
            play with { MovementDestinations = ["BATTLEFIELD:BF2", blank, "BASE:P2"] },
            play with { RepeatChoices = [new("", ["A2", "D2"], ["BATTLEFIELD:BF", blank, "BATTLEFIELD:BF2"])] }
        })
        {
            AssertInvalid(await game.TryAct("P1", invalid), hash);
            var quote = new CoreRuleEngine().PreviewPlayCard(game.State, "P1",
                new("movement", game.PromptFor("P1").PromptId!, game.State.Tick, invalid));
            Assert.False(quote.IsValid);
            Assert.Equal(ErrorCodes.InvalidTarget, quote.ErrorCode);
        }
        Assert.Empty(game.Commands());
        await game.Act("P1", play);
        await game.Top();
        Assert.Equal("BF2", game.State.ObjectLocations["A"].BattlefieldObjectId);
        Assert.Equal("BF", game.State.ObjectLocations["A2"].BattlefieldObjectId);
        await game.Replay();
    }

    [Fact]
    public async Task NullChoiceAndDamageRowsAreRejectedWithoutDereferencingThem()
    {
        var game = new Driver(Put(Create(), "UNIT", "OGN·219/298", "P1", "HAND"));
        var unit = new PlayCardCommand("UNIT", "OGN·219/298", []);
        var engine = new CoreRuleEngine();
        var session = new MatchSession(game.State, engine, game);
        var hash = MatchStateHasher.Hash(game.State);
        foreach (var play in new[] {
            unit with { ModeChoices = [null!] }, unit with { RepeatChoices = [null!] },
            unit with { RepeatChoices = [new("", [], ModeChoices: [null!])] }
        })
        {
            var quote = await session.PreviewPlayCardAsync("P1", new("quote", session.PromptFor("P1").PromptId!, game.State.Tick, play), default);
            Assert.False(quote.IsValid);
            Assert.False(quote.CanPay);
            Assert.Equal(ErrorCodes.InvalidTarget, quote.ErrorCode);
            Assert.Equal(hash, MatchStateHasher.Hash(game.State));
        }
        GameCommand[] damage = [new AssignCombatDamageCommand("battle:BF", "BF", [null!]),
            new AssignEffectDamageCommand("EFFECT", [null!])];
        foreach (var command in damage)
            AssertInvalid(await engine.ResolveAsync(game.State, new("damage", "P1", command.CmdType), command, default), hash);
        await game.PlayQuoted("P1", unit);
        await game.Replay();
    }

    private static void AssertInvalid(ResolutionResult result, string hash)
    {
        Assert.False(result.Accepted);
        Assert.Equal(ErrorCodes.InvalidTarget, result.ErrorCode);
        Assert.Empty(result.Events);
        Assert.Equal(hash, MatchStateHasher.Hash(result.State));
    }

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
            new ActivateAbilityCommand("ALLY", "SKILL", ["A"]) { RepeatTargetObjectIds = ["B", blank] },
            new ActivateAbilityCommand("ALLY", "SKILL", [blank]), new LegendActCommand("LEGEND", "SKILL", [blank]),
            new RevealCardCommand("UNIT", "OGN·219/298", [blank]), new HideCardCommand(blank, "OGN·219/298"),
            new MoveUnitCommand("ALLY", "", "BATTLEFIELD:BF", SourceObjectIds: ["ALLY", blank]),
            new TapRuneCommand("RUNE", ["RUNE", blank]), new RecycleRuneCommand("RUNE", ["RUNE", blank]),
            new AssembleEquipmentCommand("BLADE", blank), new DeclareBattleCommand("BF", ["ALLY"], [blank]),
            new MulliganCommand([blank]), new PayCostCommand("FEE", "RULE_REPLACEMENT", [blank]),
            new PayCostCommand(blank, "PLAY_CARD", []),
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
                AssertInvalid(result, hash);
        }
        Assert.Equal(count, game.Commands().Length);
        game = game.Fork();
        await game.ColdCheckpoint();
        await game.PlayQuoted("P1", unit with { TargetObjectIds = [] });
        Assert.Contains("UNIT", game.State.PlayerZones["P1"].Base);
        await game.Replay();
    }
}
