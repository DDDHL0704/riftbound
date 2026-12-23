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

    [Fact]
    public async Task AnEmpoweredBanishWithoutADefinition()
    {
        var game = new Driver(EmpoweredBanishBoundaryTests.Position());
        await EmpoweredBanishBoundaryTests.Empower(game);
        await EmpoweredBanishBoundaryTests.Choose(game, "TARGET");
        var skill = Skill(game);
        AssertNoLegalTarget(game, skill with { FieldContext = skill.FieldContext! with { CardNo = Nothing } });
    }

    [Fact]
    public async Task ABorrowedSkillWithoutADefinition()
    {
        var game = new Driver(VenBorrowedDependentAbilityFaqTests.BorrowedHookPosition());
        await game.Act("P1", VenBorrowedDependentAbilityFaqTests.BorrowedHook(game.State));
        var skill = Skill(game);
        AssertNoLegalTarget(game, skill with { BorrowedExhaust = skill.BorrowedExhaust! with {
            Donor = skill.BorrowedExhaust.Donor with { CardNo = Nothing } } });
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
    }
}
