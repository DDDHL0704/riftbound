using System.Text.Json;
using Riftbound.Contracts;

namespace Riftbound.Engine;

internal static class CommandObjectIds
{
    internal const string Message = "对象编号不能为空。";

    // 只检查提交的编号。空列表可以表示不选，结算中失效目标的占位也不属于新命令。
    internal static bool HasBlank(GameCommand command) => command switch
    {
        PlayCardCommand c => Blank(c.SourceObjectId) || Any(c.TargetObjectIds) || Any(c.MovementDestinations)
            || Modes(c.ModeChoices) || c.RepeatChoices?.Any(r => r is null || Any(r.TargetObjectIds)
                || Any(r.MovementDestinations) || Modes(r.ModeChoices)) == true,
        RefusePlayPaymentCommand c => HasBlank(c.AsPlayCard()),
        ActivateAbilityCommand c => Blank(c.SourceObjectId) || Blank(c.AbilityId) || Any(c.TargetObjectIds)
            || Any(c.RepeatTargetObjectIds) || c.AbilityInstanceId is not null && Blank(c.AbilityInstanceId),
        LegendActCommand c => Blank(c.SourceObjectId) || Blank(c.AbilityId) || Any(c.TargetObjectIds),
        HideCardCommand c => Blank(c.SourceObjectId),
        RevealCardCommand c => Blank(c.SourceObjectId) || Any(c.TargetObjectIds),
        MoveUnitCommand c => Blank(c.SourceObjectId) || Any(c.SourceObjectIds),
        TapRuneCommand c => Blank(c.SourceObjectId) || Any(c.SourceObjectIds),
        RecycleRuneCommand c => Blank(c.SourceObjectId) || Any(c.SourceObjectIds),
        AssembleEquipmentCommand c => Blank(c.SourceObjectId) || Blank(c.TargetObjectId),
        DeclareBattleCommand c => Blank(c.BattlefieldId) || Any(c.AttackerObjectIds) || Any(c.DefenderObjectIds),
        AssignCombatDamageCommand c => Blank(c.BattleId) || Blank(c.BattlefieldId) || Damage(c.Assignments),
        AssignEffectDamageCommand c => Blank(c.StackItemId) || Damage(c.Assignments),
        OrderTriggersCommand c => Any(c.TriggerIds) || Any(c.OrderedTriggerIds),
        MulliganCommand c => Any(c.HandObjectIds),
        ChooseCardsCommand c => Blank(c.ChoiceId) || Any(c.ChosenObjectIds),
        ChooseHandCardsCommand c => Blank(c.ChoiceId) || Any(c.ChosenObjectIds),
        PayCostCommand c => c.PaymentId is not null && Blank(c.PaymentId) || Any(c.PaymentChoiceIds),
        _ => false
    };

    private static bool Blank(string? id) => string.IsNullOrWhiteSpace(id);
    private static bool Any(IReadOnlyList<string>? ids) => ids?.Any(Blank) == true;
    private static bool Modes(IReadOnlyList<SpellModeChoice>? modes) => modes?.Any(m => m is null || Any(m.TargetObjectIds)) == true;
    private static bool Damage(IReadOnlyList<CombatDamageAssignmentDto>? rows)
        => rows?.Any(r => r is null || Blank(r.SourceObjectId) || Blank(r.TargetObjectId)) == true;

    // 旧协议映射会滤掉空项或令整个数组变成 null，必须在写入日志前核对原始选择。
    internal static bool HasBlank(JsonElement input)
    {
        if (input.ValueKind != JsonValueKind.Object) return false;
        foreach (var field in input.EnumerateObject())
        {
            var value = field.Value;
            switch (field.Name)
            {
                case "sourceObjectId" or "targetObjectId" or "battleId" or "battlefieldId" or "stackItemId"
                    or "abilityId" or "abilityInstanceId" or "choiceId" or "paymentId":
                    if (BlankString(value)) return true;
                    break;
                case "sourceObjectIds" or "targetObjectIds" or "repeatTargetObjectIds" or "movementDestinations" or "attackerObjectIds" or "defenderObjectIds"
                    or "triggerIds" or "orderedTriggerIds" or "handObjectIds" or "chosenObjectIds" or "paymentChoiceIds":
                    if (value.ValueKind == JsonValueKind.Array && value.EnumerateArray().Any(BlankString)) return true;
                    break;
                case "repeatChoices" or "modeChoices" or "assignments":
                    if (value.ValueKind == JsonValueKind.Array && value.EnumerateArray().Any(HasBlank)) return true;
                    break;
            }
        }
        return false;

        static bool BlankString(JsonElement value) => value.ValueKind == JsonValueKind.String && Blank(value.GetString());
    }
}
