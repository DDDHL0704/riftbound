using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed partial class CoreRuleEngine
{
    internal static ManaPaymentPurpose ManaPurposeForActivatedAbility(MatchState state, string sourceId)
        // CN 178.2: use the type at activation, not a type the object had earlier this turn.
        => state.CardObjects.TryGetValue(sourceId, out var source) && !source.IsFaceDown
            && state.HadType(sourceId, source.ObjectGeneration, atTick: state.Tick)
            && IsObjectOnField(state.PlayerZones, sourceId) ? ManaPaymentPurpose.UnitAbility : ManaPaymentPurpose.Other;

    internal static PowerPaymentPurpose PowerPurposeForActivatedAbility(P4ActivatedAbilityDefinition ability)
        => ability.RequiresBaseEquipmentSource || ability.SourceRequiredTag == CardObjectTags.EquipmentCard
            ? PowerPaymentPurpose.Equipment : PowerPaymentPurpose.Other;

    // For abilities outside that catalog: Empower and those gained from another card.
    internal static PowerPaymentPurpose PowerPurposeForActivatedAbility(CardObjectState source)
        => source.Tags.Contains(CardObjectTags.EquipmentCard) ? PowerPaymentPurpose.Equipment : PowerPaymentPurpose.Other;

    private sealed record EquipmentCostAmounts(int Mana, int GenericPower,
        IReadOnlyDictionary<string, int> PowerByTrait, int Experience);

    // Equip and effects referencing Equip use the same adjusted amounts. Weaponmaster takes off one power of any
    // trait, so a colored power too (CN 821.1.c, 356.4.f.1). A cost without power stays as it is (821.1.c.3).
    private static EquipmentCostAmounts EquipmentCosts(MatchState state,
        AssembleEquipmentProfile profile, CardObjectState host, int powerReduction = 0, bool exhaustUnitInstead = false)
    {
        if (exhaustUnitInstead) return new(0, 0, new Dictionary<string, int>(), 0);
        // An Equip cost has one kind of power, any or one color, so there is one way to reduce it.
        var power = ReduceSpellPower(AssembleEquipmentAnyPowerCost(profile), AssembleEquipmentPowerCostByTrait(profile), powerReduction)[0];
        return new(AssembleEquipmentManaCost(state, profile, host), power.GenericPower, power.TypedPower, profile.ExperienceCost);
    }

    private static PaymentCostRules.PaymentPlan EquipmentPaymentPlan(EquipmentCostAmounts amounts,
        AssembleEquipmentProfile profile, string paymentId, string paymentWindow, string player,
        string sourceId, IReadOnlyList<string> costIds, IReadOnlyList<string> resourceActions,
        ManaPaymentPurpose manaPurpose, IReadOnlyDictionary<string, int>? selectedMana = null)
        => new(paymentId, paymentWindow, player,
            baseManaCost: profile.ManaCost, totalManaCost: amounts.Mana,
            genericPowerCost: amounts.GenericPower,
            totalPowerCost: amounts.GenericPower + amounts.PowerByTrait.Values.Sum(),
            powerCostByTrait: amounts.PowerByTrait, experienceCost: amounts.Experience,
            optionalCostIds: costIds, paymentResourceActionIds: resourceActions,
            reason: paymentWindow, sourceObjectId: sourceId, manaPurpose: manaPurpose,
            powerPurpose: PowerPaymentPurpose.Equipment, manaSourceSelection: selectedMana);

    internal static bool CanExhaustUnitForEquipmentCost(MatchState state, string player, string id)
        => IsPlayerControlledFieldUnitObject(state, player, id)
            && state.CardObjects.TryGetValue(id, out var unit) && !unit.IsFaceDown && !unit.IsExhausted;

    internal static string[] EquipmentExhaustCostChoices(MatchState state, string player)
        => state.CardObjects.Keys.Where(id => CanExhaustUnitForEquipmentCost(state, player, id))
            .Order(StringComparer.Ordinal).Select(id => ExhaustFriendlyUnitOptionalCostPrefix + id).ToArray();

    private static string? SelectedEquipmentExhaustCost(AssembleEquipmentProfile profile, IReadOnlyList<string> costs)
        => profile.HasExhaustUnitAlternative && costs.Count == 1
            && TryParseExhaustFriendlyUnitOptionalCost(costs[0], out var id) ? id : null;

    private static GameEvent ExhaustEquipmentCost(IReadOnlyDictionary<string, PlayerZones> zones, Dictionary<string, CardObjectState> cards, string id, string source, string player)
    {
        cards[id] = ExhaustForInstruction(zones, cards, cards[id]);
        return new("UNIT_EXHAUSTED", "支付装配费用，让友方单位变为休眠状态", new Dictionary<string, object?> {
            ["playerId"] = player, ["sourceObjectId"] = source, ["targetObjectId"] = id,
            ["wasExhausted"] = false, ["isExhausted"] = true, ["reason"] = "ASSEMBLE_COST" });
    }
}
