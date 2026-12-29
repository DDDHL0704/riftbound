namespace Riftbound.Engine;

// A captured ability and its source card are independent objects. Unknown rule
// actions are not made counterable merely because they occupy the stack.
internal static class StackObjectRules
{
    internal static bool IsAbility(StackItemState item)
        => item.DrawHandThreshold is not null || item.UnitEvent is not null || item.TemporaryActivation is not null || item.BorrowedExhaust is not null || item.EmpowerInteraction is not null || item.DeckPlayReflexive is not null || item.DamageDestruction is not null || item.GraveyardPlay is not null
            || item.EndAbility is not null || item.StandbyObserver is not null || item.EmpowerActivation is not null || item.SelfMightActivation is not null || item.RecycleMightActivation is not null || item.AzirMovement is not null || item.Equip is not null || item.Tempered is not null
            || item.AttachmentObserver is not null || item.LegendAttachment is not null || item.LegendDuelMovement is not null || item.LegendFieldEffect is not null || item.LegendUnitKeyword is not null || item.LegendUnitEffect is not null || item.LegendEquipmentReady is not null || item.LegendDiscardDraw is not null || item.EmpowerOtherObserver is not null || item.OutsideHandPlayObserver is not null || item.HighCostPlayObserver is not null
            || item.ReadyObjectTrigger is not null || item.SourceReadied is not null || item.UnitEntryContext is not null || item.ReflexiveCopy is not null || item.CreatedTokenReady is not null
            || item.DeathRevealContext is not null || item.RecastContext is not null || item.LastBreathBattlefieldDamage is not null
            || item.SpellContext is not null || item.FieldContext is not null || item.InsightContext is not null
            || item.SivirRuneRecycle is not null || item.ConquestToken is not null || item.SourceBoonMight is not null || item.ConquestSource is not null || item.NamedUnitSwap is not null || item.SourceUnitTokens is not null || item.ConquestFlow is not null
            || item.HandDiscardObserver is not null || item.MovementObserver is not null || item.DeathObserver is not null
            || item.DamageDistribution is not null || item.LocationDamage is not null || item.ReflexiveDuel is not null
            || item.UnitConquest is not null || item.LegendConquest is not null
            || item.BeginningRecycle is not null || item.BeginningDraw is not null
            || item.EphemeralStart is not null || item.BattlefieldStart is not null || item.HeldContext is not null
            || P4ActivatedAbilityCatalog.TryGetByEffectKind(item.EffectKind, out _)
            || item.SourceConfirmed && CardBehaviorRegistry.TryGetByEffectKind(item.EffectKind, out var permanent)
                && (permanent.PlaysSourceToBaseAsUnit || permanent.PlaysSourceToBaseAsEquipment);

    internal static bool IsSpell(StackItemState item)
        => !IsAbility(item) && !item.SourceConfirmed
            && CardBehaviorRegistry.TryGetByEffectKind(item.EffectKind, out var behavior)
            && !behavior.PlaysSourceToBaseAsUnit && !behavior.PlaysSourceToBaseAsEquipment;

    internal static bool CanChoose(MatchState state, string id, bool allowAbilities)
        => state.StackItems.FirstOrDefault(item => item.StackItemId == id) is { } item
            && item.DeckPlayReflexive is not { Confirmed: false }
            && (IsSpell(item) || allowAbilities && IsAbility(item));

    // A reentered card has the same transport ID but is a different game object
    // (124). Invalid targets that merely moved within the field still count
    // under 359.3.e.9.a; an object that departed to a nonfield zone does not.
    internal static bool ReferencesCurrentObject(MatchState state, StackItemState item, string id)
        => item.TargetObjectIds.Contains(id, StringComparer.Ordinal) && IsCurrentObject(state, item.TargetGenerations, id);

    // Repeating a spell is still one play (820.3.a), so a question about this spell's targets reads the choices of
    // every execution (820.2.a). The stack item itself only mirrors the first one.
    internal static string[] CurrentTargets(MatchState state, StackItemState item)
        => (item.ModeExecutions?.Select(mode => mode.Execution) ?? item.RepeatExecutions)?
                .SelectMany(execution => execution.TargetObjectIds.Where(id => IsCurrentObject(state, execution.TargetGenerations, id)))
                .ToArray()
            ?? item.TargetObjectIds.Where(id => IsCurrentObject(state, item.TargetGenerations, id)).ToArray();

    private static bool IsCurrentObject(MatchState state, IReadOnlyDictionary<string, long>? generations, string id)
        => generations is null || generations.TryGetValue(id, out var generation)
            && state.CardObjects.TryGetValue(id, out var card) && card.ObjectGeneration == generation;
}
