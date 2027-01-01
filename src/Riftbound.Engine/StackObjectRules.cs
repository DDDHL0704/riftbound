namespace Riftbound.Engine;

// A captured ability and its source card are independent objects. Unknown rule
// actions are not made counterable merely because they occupy the stack.
internal static class StackObjectRules
{
    // 技能可在来源回手后继续被指定。编号仍绑定原激活，不能把对象编号交给对手。
    internal static string ActivationId(long tick, string source, string kind)
        => $"STACK-{tick}-{MatchStateHasher.HashValue(new { tick, source, kind })}-{kind}";

    // 旧存档的链项仍绑定原步号、来源和技能种类，不改写已经发布的编号。
    internal static bool MatchesActivationId(string id, long tick, string source, string kind)
        => id == ActivationId(tick, source, kind) || id == $"STACK-{tick}-{source}-{kind}";

    // 打出技能沿用打出记录的编号，来源回手后该编号仍然公开。
    internal const string PermanentPlayOrderPrefix = "permanent-play-order-";
    internal static string PermanentPlayId(long tick, string source) => ActivationId(tick, source, "PLAY");

    internal static bool MatchesPlayId(string id, long throughTick, string source, bool permanent)
        => ActivationTick(id) is { } tick && tick > 0 && tick <= throughTick
            && (id == $"STACK-{tick}-{source}" || permanent && id == PermanentPlayId(tick, source));

    // 触发编号还会出现在排序提示、链项和后续日志中，生成时就隔离实例编号。
    internal static string TriggerId(string kind, long tick, object occurrence)
        => $"{kind}-{tick}-{MatchStateHasher.HashValue(occurrence)}";

    // 无效化后仍可能在结算洞察。此时目标是原法术的链号，编号权限随法术本体换区。
    internal static string ReferencedCardId(MatchState state, string id)
    {
        if (ActivationTick(id) is null || state.CardObjects.ContainsKey(id)) return id;
        var source = id[(id.IndexOf('-', "STACK-".Length) + 1)..];
        return state.CardObjects.ContainsKey(source) ? source : id;
    }

    internal static long? ActivationTick(StackItemState item)
        => ActivationTick(item.StackItemId);

    internal static long? ActivationTick(string id)
    {
        const string prefix = "STACK-";
        if (!id.StartsWith(prefix, StringComparison.Ordinal)) return null;
        var split = id.IndexOf('-', prefix.Length);
        return split > prefix.Length && long.TryParse(id.AsSpan(prefix.Length, split - prefix.Length), out var tick)
            ? tick : null;
    }

    // 355.9.a.2：待打出的卡牌只是占位，即使已知牌面，也还不是可指定的法术或技能。
    private static bool IsPendingInstruction(StackItemState item)
        => item.ObservedDeckPlay is not null || item.ObservedPlayPermission is not null || item.DeckPlayPendingCard is not null;

    // 377、383、393：按确认的技能上下文识别，不依赖来源当前的牌面或区域。
    private static bool HasAbilityContext(StackItemState item)
        => item.EndAbility is not null || item.BombRebuild is not null || item.DestroyDeckPlay is not null
            || item.TurnUnitPlayBoon is not null || item.NextUnitPlayGrant is not null || item.TurnUnitPlayDraw is not null
            || item.DeckPlayReflexive is not null || item.StandbyObserver is not null || item.LastBreathMight is not null
            || item.LastBreathUnitCreation is not null || item.LastBreathRuneCall is not null || item.LastBreathDraw is not null
            || item.LastBreathBattlefieldDamage is not null || item.DelayedEmpower is not null || item.DelayedControlLoss is not null
            || item.EmpowerOtherObserver is not null || item.OutsideHandPlayObserver is not null || item.HighCostPlayObserver is not null
            || item.DelayedDestruction is not null || item.DamageDestruction is not null || item.GraveyardPlay is not null
            || item.MightySkill is not null || item.BattlefieldConquestMight is not null || item.BattlefieldConquestMill is not null
            || item.BattlefieldConquest is not null || item.UnitConquestReturn is not null || item.BattlefieldConquestConsumeBoon is not null
            || item.BattlefieldConquestDiscardDraw is not null || item.BattlefieldConquestReadyEquipment is not null || item.TargetedPowerAbility is not null
            || item.SimpleActivation is not null || item.NativeUnitActivation is not null || item.SourceBoonMight is not null
            || item.EmpowerActivation is not null || item.TemporaryActivation is not null || item.BorrowedExhaust is not null
            || item.SelfMovement is not null || item.SelfMightActivation is not null || item.RecycleMightActivation is not null
            || item.DamageDistribution is not null || item.AttachmentObserver is not null || item.Tempered is not null
            || item.LegendAttachment is not null || item.LegendDuelMovement is not null || item.LegendFieldEffect is not null
            || item.LegendUnitKeyword is not null || item.LegendUnitEffect is not null || item.LegendEquipmentReady is not null
            || item.LegendDiscardDraw is not null || item.NamedUnitSwap is not null || item.AzirMovement is not null
            || item.Equip is not null || item.CreatedTokenReady is not null || item.ReflexiveCopy is not null
            || item.UnitEntryContext is not null || item.UnitPlayMight is not null || item.SourcePlayDraw is not null
            || item.EmpowerInteraction is not null || item.ReadyObjectTrigger is not null || item.SourceReadied is not null
            || item.UnitEvent is not null || item.SourceUnitTokens is not null || item.UnitBattleWinDraw is not null
            || item.LegendBattleWinDraw is not null || item.KhazixBattleWin is not null || item.DravenBattleWinScore is not null
            || item.DravenBattleDeathScore is not null || item.DrawHandThreshold is not null || item.SivirRuneRecycle is not null
            || item.ConquestToken is not null || item.ConquestSource is not null || item.ConquestFlow is not null
            || item.RecastContext is not null || item.SpellContext is not null || item.HeldContext is not null
            || item.InsightContext is not null || item.DeathRevealContext is not null || item.HandDiscardObserver is not null
            || item.DeathObserver is not null || item.MovementObserver is not null || item.FieldContext is not null
            || item.LegendConquest is not null || item.ReflexiveDuel is not null || item.BattlefieldStart is not null
            || item.EphemeralStart is not null || item.BeginningRecycle is not null || item.BeginningRune is not null
            || item.BeginningDraw is not null || item.LocationDamage is not null || item.UnitConquest is not null;

    internal static bool IsAbility(StackItemState item)
        => !IsPendingInstruction(item) && (HasAbilityContext(item)
            || P4ActivatedAbilityCatalog.TryGetByEffectKind(item.EffectKind, out _)
            || item.SourceConfirmed && CardBehaviorRegistry.TryGetByEffectKind(item.EffectKind, out var permanent)
                && (permanent.PlaysSourceToBaseAsUnit || permanent.PlaysSourceToBaseAsEquipment));

    internal static bool IsSpell(StackItemState item)
        => !item.SourceConfirmed && !IsPendingInstruction(item) && !IsAbility(item)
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
