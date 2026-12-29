using Riftbound.CardCatalog;
using Riftbound.Contracts;
namespace Riftbound.Engine;

internal sealed record ArmamentMightContribution(string SourceId, string SourceCardNo, int BaseBonus, int Multiplier)
{
    public int Delta => BaseBonus * Multiplier;
}

public sealed partial class CoreRuleEngine
{
    private static int ArmamentMultiplier(string? no)
        => CardStaticAbilitySpecRules.TryGetStaticAbility(no,
            a => a.Kind == StaticAbilityKinds.AttachedArmamentBaseMightMultiplier && a.Amount > 0, out var ability) ? ability.Amount : 1;

    // 479.3.c、479.4.d：同一件武装只提供一份基础加成，换面后仍可由贴附的文字指定倍数。
    private static int CurrentArmamentMultiplier(MatchState state, IReadOnlyDictionary<string, PlayerZones> zones, CardObjectState host)
    {
        var printed = ArmamentMultiplier(host.CardNo);
        if (printed != 1 || host.CopyFaceTransitions is not { Count: > 0 }) return printed;
        return AttachedRuleTextRules.Copies(zones, state.CardObjects, host)
            .Select(rule => ArmamentMultiplier(rule.CardNo)).FirstOrDefault(value => value != 1, 1);
    }

    internal static IReadOnlyList<ArmamentMightContribution> ArmamentMightContributions(
        MatchState state, IReadOnlyDictionary<string, PlayerZones> zones, CardObjectState host)
    {
        if (host.IsFaceDown || !host.Tags.Contains(CardObjectTags.UnitCard)
            || !IsObjectOnField(zones, host.ObjectId)) return [];
        var multiplier = CurrentArmamentMultiplier(state, zones, host);
        return state.CardObjects.Values.Where(gear => gear.ObjectId != host.ObjectId && gear.AttachedToObjectId == host.ObjectId
            && !gear.IsFaceDown && gear.Tags.Contains(CardObjectTags.EquipmentCard)
            && IsObjectOnField(zones, gear.ObjectId))
            .OrderBy(gear => gear.ObjectId, StringComparer.Ordinal)
            .Select(gear => (gear, definition: OfficialArmamentCatalog.Find(gear.CardNo)))
            .Where(pair => pair.definition is not null)
            .Select(pair => new ArmamentMightContribution(pair.gear.ObjectId, pair.gear.CardNo!, pair.definition!.BaseMightBonus, multiplier)).ToArray();
    }
}
