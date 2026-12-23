using System.Text.Json;
using System.Text.Json.Nodes;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

// The board of a damaged save is drawn before its errors are reported. A skill whose record names no player or no
// known definition has no legal target there, and drawing it may not fail.
public sealed class DamagedSkillRecordTests
{
    private const string Nobody = "P3", Nothing = "NONE";

    [Fact]
    public async Task ASkillWithoutAController()
    {
        var game = new Driver(AhriCombatMightTests.Board());
        await game.Act("P1", new MoveUnitCommand("HOST", "BASE", "BATTLEFIELD:F", []));
        await Choose(game, "ENEMY1");
        AssertNoLegalTarget(game, Skill(game) with { ControllerId = Nobody });
    }

    [Fact]
    public async Task AnEmpowerSkillWithoutADefinition()
    {
        var initial = LocalDestructionRecallTests.At(EmpowerTests.Runes(VenUnitEntryBasicTests.Position("VEN·037"), 7), "GEAR", "P2", "BASE");
        var game = new Driver(initial);
        await game.Act("P1", new PlayCardCommand("UNIT", "VEN·037", []));
        await Choose(game, "GEAR");
        var skill = Skill(game);
        AssertNoLegalTarget(game, skill with { EmpowerInteraction = skill.EmpowerInteraction! with { CardNo = Nothing } });
    }

    [Fact]
    public async Task AnEmpowerSkillWithoutAnOpponent()
    {
        var game = new Driver(VenEmpowerInteractionTests.KarloxPosition("OGN·219/298", 3));
        await VenEmpowerInteractionTests.EmpowerKarlox(game, 3);
        await Choose(game, "OLD");
        var skill = Skill(game);
        AssertNoLegalTarget(game, skill with { EmpowerInteraction = skill.EmpowerInteraction! with { Opponent = Nobody } });
    }

    [Fact]
    public async Task APaidStunWithoutADefinition()
    {
        var game = new Driver(VenUnitEntryBasicTests.Position("VEN·135"));
        await game.Act("P1", new PlayCardCommand("UNIT", "VEN·135", [], Destination: "BASE"));
        await Choose(game, "ENEMY");
        await game.Act("P1", new PayCostCommand(game.State.PendingPayment!.PaymentId, game.State.PendingPayment.PaymentWindow, ["PAY"]));
        var skill = Skill(game);
        AssertNoLegalTarget(game, skill with { FieldContext = skill.FieldContext! with { CardNo = Nothing } });
    }

    [Theory]
    [InlineData(Nothing)]
    [InlineData(null)]
    public async Task AnEmpoweredBanishWithoutADefinition(string? cardNo)
    {
        var game = new Driver(EmpoweredBanishBoundaryTests.Position());
        await EmpoweredBanishBoundaryTests.Empower(game);
        await EmpoweredBanishBoundaryTests.Choose(game, "TARGET");
        var skill = Skill(game);
        AssertNoLegalTarget(game, skill with { FieldContext = skill.FieldContext! with { CardNo = cardNo! } });
    }

    [Theory]
    [InlineData(Nothing)]
    [InlineData(null)]
    public async Task ABorrowedHookWithoutADefinition(string? cardNo)
    {
        var game = new Driver(VenBorrowedDependentAbilityFaqTests.BorrowedHookPosition());
        await game.Act("P1", VenBorrowedDependentAbilityFaqTests.BorrowedHook(game.State));
        AssertNoLegalTarget(game, WithDonor(Skill(game), cardNo));
    }

    [Theory]
    [InlineData(Nothing)]
    [InlineData(null)]
    public async Task ABorrowedSkillWithoutADefinition(string? cardNo)
    {
        var game = await VenBorrowedDependentAbilityFaqTests.WithTemplate("OGN·184/298", "EQUIPMENT");
        await game.Act("P1", new ActivateAbilityCommand("HOST",
            VenBorrowedDependentAbilityFaqTests.TemplateId(game.State, "移动到基地"), ["ALLY"]));
        AssertNoLegalTarget(game, WithDonor(Skill(game), cardNo));
    }

    private static StackItemState WithDonor(StackItemState skill, string? cardNo) => skill with { BorrowedExhaust =
        skill.BorrowedExhaust! with { Donor = skill.BorrowedExhaust.Donor with { CardNo = cardNo! } } };

    [Fact]
    public async Task ACopySkillWithoutRecipients()
    {
        var game = await ChainTargetValidityTests.LeblancCopiesAlly();
        var skill = Skill(game);
        AssertNoLegalTarget(game, skill with { ReflexiveCopy = skill.ReflexiveCopy! with { Recipients = null! } });
    }

    // The target has been chosen and its Ward cost is still to be paid.
    [Fact]
    public async Task APlaySkillWithoutADefinition()
    {
        var state = LocalDestructionRecallTests.At(VendettaAmbushTests.Position("VEN·017"), "HOST", "P2", "BASE");
        var game = new Driver(state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            ["HOST"] = state.CardObjects["HOST"] with { OwnerId = "P2", ControllerId = "P2",
                Tags = [CardObjectTags.UnitCard, CardObjectTags.Spellshield] } } });
        await game.Act("P1", new PlayCardCommand("UNIT", "VEN·017", []));
        await Choose(game, "HOST");
        Assert.NotNull(game.State.PendingPayment);
        AssertNoLegalTarget(game, Skill(game) with { EffectKind = Nothing });
    }

    [Fact]
    public async Task AReadySkillWithoutAnyOneField()
    {
        var game = new Driver(JayceReadyOtherObjectTests.Position("VEN·068"));
        await game.Act("P1", new PlayCardCommand("HOST", "VEN·068", []));
        await Choose(game, "GEAR");
        AssertDrawnWithoutAnyOneField(game.State);
    }

    [Fact]
    public async Task ABattlefieldSkillWithoutAnyOneField()
    {
        var game = new Driver(WorkshopBattlefieldUnitPlayTests.Position("UNL-215/219"));
        await game.Act("P1", new PlayCardCommand("BORN", "OGN·219/298", [], Destination: "BATTLEFIELD:BF"));
        if (game.State.PendingCardChoice is null) await game.Top();
        await Choose(game, "ALLY");
        AssertDrawnWithoutAnyOneField(game.State);
    }

    // The record says that 妖异狐火 was hidden at the battlefield of its target.
    [Fact]
    public async Task AHiddenSpellWithoutAnyOneField()
    {
        var game = new Driver(RadGearTestPosition.Put(RadGearTestPosition.Put(RadGearTestPosition.Create(),
            "ELITE", "OGN·219/298", "P2", "BATTLEFIELD", "OTHER"), "FIRE", GroupedTargetTests.Spell, "P1", "HAND"));
        await game.Act("P1", new PlayCardCommand("FIRE", GroupedTargetTests.Spell, ["ELITE"]));
        var state = game.State with { StackItems = [Skill(game) with { PlayedFromStandby =
            new("FIRE", 0, GroupedTargetTests.Spell, "P1", new("OTHER", 0), 1, 0, "STANDBY_A", "HASH") }] };
        ChainTargetValidityTests.AssertMarked(state, "FIRE", true);
        AssertDrawnWithoutAnyOneField(state);
    }

    private static StackItemState Skill(Driver game) => Assert.Single(game.State.StackItems);

    private static Task Choose(Driver game, string target)
    {
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        return game.Act(choice.PlayerId, new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, [target]));
    }

    private static void AssertNoLegalTarget(Driver game, StackItemState damaged)
    {
        ChainTargetValidityTests.AssertMarked(game.State, damaged.SourceObjectId, true);
        var state = game.State with { StackItems = [damaged] };
        ChainTargetValidityTests.AssertMarked(state, damaged.SourceObjectId, false);
        Assert.NotEmpty(ArmamentGrantedCombatTriggerTests.Errors(game, state));
        AssertDrawnWithoutAnyOneField(game.State);
    }

    // Takes one field after another out of the saved skill and draws the board each time.
    private static void AssertDrawnWithoutAnyOneField(MatchState state)
    {
        var web = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var saved = JsonSerializer.SerializeToNode(Assert.Single(state.StackItems), web)!;
        Remove(saved, "skill");

        void Remove(JsonNode node, string path)
        {
            if (node is JsonObject fields)
                foreach (var name in fields.Select(field => field.Key).ToArray())
                {
                    if (fields[name] is not { } value) continue;
                    fields[name] = null; Draw($"{path}.{name}"); fields[name] = value;
                    Remove(value, $"{path}.{name}");
                }
            else if (node is JsonArray { Count: > 0 } list && list[0] is { } first)
            {
                list[0] = null; Draw($"{path}[0]"); list[0] = first;
                Remove(first, $"{path}[0]");
            }
        }

        void Draw(string missing)
        {
            StackItemState damaged;
            try { damaged = saved.Deserialize<StackItemState>(web)!; }
            catch (Exception) { return; } // This save cannot be read at all.
            var board = state with { StackItems = [damaged] };
            var error = Record.Exception(() => { ResolutionResult.BuildSnapshots(board); ResolutionResult.BuildSpectatorSnapshot(board); });
            Assert.True(error is null, $"{missing}: {error}");
        }
    }
}
