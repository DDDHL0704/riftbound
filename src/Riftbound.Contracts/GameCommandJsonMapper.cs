using System.Text.Json;

namespace Riftbound.Contracts;

public static class GameCommandJsonMapper
{
    private static long RewindStep(JsonElement cmd, string field)
        => cmd.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.Number
            && value.TryGetInt64(out var step) ? step : 0;

    public static GameCommand Map(JsonElement cmd)
    {
        var cmdType = "UNKNOWN";
        if (cmd.ValueKind == JsonValueKind.Object
            && cmd.TryGetProperty("cmdType", out var cmdTypeProperty)
            && cmdTypeProperty.ValueKind == JsonValueKind.String
            && !string.IsNullOrWhiteSpace(cmdTypeProperty.GetString()))
        {
            cmdType = cmdTypeProperty.GetString()!;
        }

        return cmdType switch
        {
            "READY" => new ReadyCommand(),
            CommandTypes.Unready => new UnreadyCommand(),
            CommandTypes.SetStopAtEveryWindow => cmd.TryGetProperty("enabled", out var enabled)
                && enabled.ValueKind is JsonValueKind.True or JsonValueKind.False
                    ? new SetStopAtEveryWindowCommand(enabled.GetBoolean())
                    : new UnsupportedCommand(CommandTypes.SetStopAtEveryWindow, cmd.Clone()),
            CommandTypes.RequestRewind => new RequestRewindCommand(RewindStep(cmd, "targetStep")),
            CommandTypes.AcceptRewind => new AcceptRewindCommand(RewindStep(cmd, "requestStep")),
            CommandTypes.RejectRewind => new RejectRewindCommand(RewindStep(cmd, "requestStep")),
            CommandTypes.CancelRewind => new CancelRewindCommand(RewindStep(cmd, "requestStep")),
            CommandTypes.DraftPick => (GameCommand?)DraftPickCommand.Read(cmd)
                ?? new UnsupportedCommand(CommandTypes.DraftPick, cmd.Clone()),
            CommandTypes.ChoosePlayOrder => cmd.TryGetProperty("goFirst", out var goFirst)
                && goFirst.ValueKind is JsonValueKind.True or JsonValueKind.False
                    ? new ChoosePlayOrderCommand(goFirst.GetBoolean())
                    : new UnsupportedCommand(CommandTypes.ChoosePlayOrder, cmd.Clone()),
            CommandTypes.ChooseSeriesBattlefield => new ChooseSeriesBattlefieldCommand(Text(cmd, "cardNo")),
            "SUBMIT_DECK" => new SubmitDeckCommand(
                Text(cmd, "legendCardNo"),
                Text(cmd, "championCardNo"),
                TextArray(cmd, "mainDeck"),
                TextArray(cmd, "runeDeck"),
                TextArray(cmd, "battlefields"),
                cmd.TryGetProperty("additionalLegendCardNos", out _) ? TextArray(cmd, "additionalLegendCardNos") : null,
                cmd.TryGetProperty("sideboard", out _) ? TextArray(cmd, "sideboard") : null),
            "MULLIGAN" => new MulliganCommand(TextArray(cmd, "handObjectIds")),
            "PASS_PRIORITY" => new PassPriorityCommand(),
            "PASS_FOCUS" => new PassFocusCommand(),
            "PASS" => new PassCommand(),
            "END_TURN" => new EndTurnCommand(),
            "SURRENDER" => new SurrenderCommand(),
            "PLAY_CARD" => MapPlayCard(cmd),
            CommandTypes.RefusePlayPayment => MapPlayCard(cmd, refusePayment: true),
            "ACTIVATE_ABILITY" => new ActivateAbilityCommand(
                Text(cmd, "sourceObjectId"),
                Text(cmd, "abilityId"),
                TextArray(cmd, "targetObjectIds"),
                TextArray(cmd, "optionalCosts")) {
                    RepeatTargetObjectIds = HasProperty(cmd, "repeatTargetObjectIds")
                        ? StrictTextArray(cmd, "repeatTargetObjectIds") ?? [] : null,
                    AbilityInstanceId = cmd.TryGetProperty("abilityInstanceId", out var instanceField)
                        && instanceField.ValueKind != JsonValueKind.Null ? instanceField.GetString() : null },
            "LEGEND_ACT" => new LegendActCommand(
                Text(cmd, "sourceObjectId"),
                Text(cmd, "abilityId"),
                TextArray(cmd, "targetObjectIds"),
                TextArray(cmd, "optionalCosts")),
            "HIDE_CARD" => new HideCardCommand(
                Text(cmd, "sourceObjectId"),
                Text(cmd, "cardNo"),
                Text(cmd, "destination"),
                TextArray(cmd, "optionalCosts")),
            "TAP_RUNE" => new TapRuneCommand(Text(cmd, "sourceObjectId"), RuneSourceIds(cmd)),
            "RECYCLE_RUNE" => new RecycleRuneCommand(Text(cmd, "sourceObjectId"), RuneSourceIds(cmd)),
            "REVEAL_CARD" => new RevealCardCommand(
                Text(cmd, "sourceObjectId"),
                Text(cmd, "cardNo"),
                TextArray(cmd, "targetObjectIds"),
                Text(cmd, "mode"),
                TextArray(cmd, "optionalCosts"),
                Text(cmd, "destination")),
            "MOVE_UNIT" => new MoveUnitCommand(
                Text(cmd, "sourceObjectId"),
                Text(cmd, "origin"),
                Text(cmd, "destination"),
                TextArray(cmd, "optionalCosts"),
                TextArray(cmd, "sourceObjectIds")),
            "ASSEMBLE_EQUIPMENT" => new AssembleEquipmentCommand(
                Text(cmd, "sourceObjectId"),
                Text(cmd, "targetObjectId"),
                TextArray(cmd, "optionalCosts")),
            "DECLARE_BATTLE" => new DeclareBattleCommand(
                Text(cmd, "battlefieldId"),
                TextArray(cmd, "attackerObjectIds"),
                TextArray(cmd, "defenderObjectIds"),
                TextArray(cmd, "optionalCosts"),
                TextArray(cmd, "battlefieldTargetObjectIds")),
            "PAY_COST" => new PayCostCommand(
                Text(cmd, "paymentId"),
                Text(cmd, "paymentWindow"),
                StrictTextArray(cmd, "paymentChoiceIds")),
            "ASSIGN_COMBAT_DAMAGE" => new AssignCombatDamageCommand(
                Text(cmd, "battleId"),
                Text(cmd, "battlefieldId"),
                CombatDamageAssignments(cmd)),
            "ASSIGN_EFFECT_DAMAGE" => new AssignEffectDamageCommand(Text(cmd, "stackItemId"), CombatDamageAssignments(cmd)),
            "ORDER_TRIGGERS" => OrderTriggers(cmd),
            "CHOOSE_HAND_CARDS" => new ChooseHandCardsCommand(
                Text(cmd, "choiceId"),
                Text(cmd, "choiceWindow"),
                StrictTextArray(cmd, "chosenObjectIds")),
            "CHOOSE_CARDS" => new ChooseCardsCommand(
                Text(cmd, "choiceId"),
                Text(cmd, "choiceWindow"),
                StrictTextArray(cmd, "chosenObjectIds")),
            _ => new UnsupportedCommand(cmdType, cmd.Clone())
        };
    }

    private static GameCommand MapPlayCard(JsonElement cmd, bool refusePayment = false)
    {
        static bool ValidMoves(JsonElement value) => !value.TryGetProperty("movementDestinations", out var moves)
            || moves.ValueKind == JsonValueKind.Null
            || moves.ValueKind == JsonValueKind.Array && moves.EnumerateArray().All(m => m.ValueKind == JsonValueKind.String);
        static IReadOnlyList<string>? Moves(JsonElement value) => value.TryGetProperty("movementDestinations", out var moves)
            && moves.ValueKind == JsonValueKind.Array ? TextArray(value, "movementDestinations") : null;
        static bool Modes(JsonElement value, out IReadOnlyList<SpellModeChoice>? result)
        {
            result = null;
            if (!value.TryGetProperty("modeChoices", out var modes) || modes.ValueKind == JsonValueKind.Null) return true;
            if (modes.ValueKind != JsonValueKind.Array) return false;
            var rows = new List<SpellModeChoice>();
            foreach (var row in modes.EnumerateArray())
            {
                if (row.ValueKind != JsonValueKind.Object
                    || !row.TryGetProperty("mode", out var id) || id.ValueKind != JsonValueKind.String
                    || !row.TryGetProperty("targetObjectIds", out var ids) || ids.ValueKind != JsonValueKind.Array
                    || ids.EnumerateArray().Any(v => v.ValueKind != JsonValueKind.String)) return false;
                rows.Add(new(id.GetString()!, TextArray(row, "targetObjectIds")));
            }
            result = rows.ToArray();
            return true;
        }
        if (!ValidMoves(cmd) || !Modes(cmd, out var modeChoices)) return new UnsupportedCommand("MALFORMED_PLAY_CARD");
        SpellRepeatChoice[]? choices = null;
        if (cmd.TryGetProperty("repeatChoices", out var repeats) && repeats.ValueKind != JsonValueKind.Null)
        {
            if (repeats.ValueKind != JsonValueKind.Array) return new UnsupportedCommand("MALFORMED_PLAY_CARD");
            var list = new List<SpellRepeatChoice>();
            foreach (var repeat in repeats.EnumerateArray())
            {
                if (repeat.ValueKind != JsonValueKind.Object
                    || repeat.TryGetProperty("mode", out var mode) && mode.ValueKind != JsonValueKind.String
                    || !repeat.TryGetProperty("targetObjectIds", out var targets) || targets.ValueKind != JsonValueKind.Array
                    || targets.EnumerateArray().Any(target => target.ValueKind != JsonValueKind.String) || !ValidMoves(repeat)
                    || repeat.TryGetProperty("destination", out var destination) && destination.ValueKind is not (JsonValueKind.String or JsonValueKind.Null)
                    || !Modes(repeat, out _))
                    return new UnsupportedCommand("MALFORMED_PLAY_CARD");
                Modes(repeat, out var repeatedModes);
                list.Add(new(Text(repeat, "mode"), TextArray(repeat, "targetObjectIds"), Moves(repeat),
                    repeat.TryGetProperty("destination", out var declared) && declared.ValueKind == JsonValueKind.String ? declared.GetString() : null, repeatedModes));
            }
            choices = list.ToArray();
        }
        var play = new PlayCardCommand(Text(cmd, "sourceObjectId"), Text(cmd, "cardNo"), TextArray(cmd, "targetObjectIds"),
            Text(cmd, "mode"), TextArray(cmd, "optionalCosts"), Text(cmd, "destination"), choices, Moves(cmd), modeChoices);
        return refusePayment ? new RefusePlayPaymentCommand(play.SourceObjectId, play.CardNo, play.TargetObjectIds,
            play.Mode, play.OptionalCosts, play.Destination, play.RepeatChoices, play.MovementDestinations, play.ModeChoices) : play;
    }

    private static string Text(JsonElement cmd, string propertyName)
    {
        return cmd.ValueKind == JsonValueKind.Object
            && cmd.TryGetProperty(propertyName, out var property)
            && property.ValueKind == JsonValueKind.String
                ? property.GetString() ?? string.Empty
                : string.Empty;
    }

    private static IReadOnlyList<string> TextArray(JsonElement cmd, string propertyName)
    {
        if (cmd.ValueKind != JsonValueKind.Object
            || !cmd.TryGetProperty(propertyName, out var property)
            || property.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        return property
            .EnumerateArray()
            .Where(item => item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString()))
            .Select(item => item.GetString()!.Trim())
            .ToArray();
    }

    private static IReadOnlyList<string>? RuneSourceIds(JsonElement cmd)
    {
        if (!cmd.TryGetProperty("sourceObjectIds", out var ids) || ids.ValueKind == JsonValueKind.Null) return null;
        // An explicitly malformed batch must not silently turn into a single action.
        return StrictTextArray(cmd, "sourceObjectIds") ?? [];
    }

    private static IReadOnlyList<string>? StrictTextArray(JsonElement cmd, string propertyName)
    {
        if (cmd.ValueKind != JsonValueKind.Object
            || !cmd.TryGetProperty(propertyName, out var property)
            || property.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var values = new List<string>();
        foreach (var item in property.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String
                || string.IsNullOrWhiteSpace(item.GetString()))
            {
                return null;
            }

            values.Add(item.GetString()!.Trim());
        }

        return values.ToArray();
    }

    private static IReadOnlyList<string>? OrderedTriggerIds(JsonElement cmd)
    {
        return HasProperty(cmd, "orderedTriggerIds")
            ? StrictTextArray(cmd, "orderedTriggerIds")
            : StrictTextArray(cmd, "triggerIds");
    }

    private static OrderTriggersCommand OrderTriggers(JsonElement cmd)
    {
        var orderedTriggerIds = OrderedTriggerIds(cmd);
        return new OrderTriggersCommand(orderedTriggerIds, orderedTriggerIds);
    }

    private static bool HasProperty(JsonElement cmd, string propertyName)
    {
        return cmd.ValueKind == JsonValueKind.Object
            && cmd.TryGetProperty(propertyName, out _);
    }

    private static IReadOnlyList<CombatDamageAssignmentDto>? CombatDamageAssignments(JsonElement cmd)
    {
        if (cmd.ValueKind != JsonValueKind.Object
            || !cmd.TryGetProperty("assignments", out var property)
            || property.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var assignments = new List<CombatDamageAssignmentDto>();
        foreach (var item in property.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object
                || !item.TryGetProperty("damage", out var damageProperty)
                || damageProperty.ValueKind != JsonValueKind.Number
                || !damageProperty.TryGetInt32(out var damage))
            {
                return null;
            }

            assignments.Add(new CombatDamageAssignmentDto(
                Text(item, "sourceObjectId"),
                Text(item, "targetObjectId"),
                damage));
        }

        return assignments.ToArray();
    }
}
