using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Riftbound.CardCatalog;
using Riftbound.Contracts;

namespace Riftbound.Engine;
public sealed partial class MatchSession
{
    private PromptFreshnessCache? promptFreshnessCache;

    // When each seat last changed its own step. Restored from the recorded commands.
    private Dictionary<string, long> lastActedTicks = new(StringComparer.Ordinal);

    internal const string ExpiredPromptMessage = "行动窗口已过期，请按最新提示重新提交。";

    // Rooms written before answers could cross hold refusals that would be accepted now. They stay refused.
    internal bool ReplayingExpiredPrompt { get; set; }

    // A repeat READY records a receipt but must not expire the player's outstanding UNREADY prompt.
    private static bool CountsAsOwnStep(string commandType, long startedSequence, long completedSequence) =>
        commandType != CommandTypes.Ready || completedSequence > startedSequence;

    private void NoteOwnStep(string commandType, string playerId, long tick)
    {
        // A ruling ends the game for both, so neither may answer for the game before it.
        foreach (var (player, seat) in state.Seats)
            if (player == playerId || commandType == TournamentGameLossDecision.CommandType)
                lastActedTicks[seat] = tick;
    }

    private static readonly IReadOnlyList<string> MainOpenSourceDrivenActions =
    [
        CommandTypes.PlayCard,
        CommandTypes.ActivateAbility,
        CommandTypes.AssembleEquipment,
        CommandTypes.MoveUnit,
        CommandTypes.DeclareBattle,
        CommandTypes.HideCard,
        CommandTypes.RevealCard,
        CommandTypes.TapRune,
        CommandTypes.RecycleRune,
        CommandTypes.LegendAct
    ];
    internal static readonly IReadOnlyList<string> MainOpenActions =
        [.. MainOpenSourceDrivenActions, CommandTypes.EndTurn, CommandTypes.Surrender];

    private sealed record PromptFreshnessCache(
        MatchState State,
        RewindFrame? Rewind,
        IReadOnlyDictionary<string, ActionPromptDto>? UnprojectedPrompts = null)
    {
        public Dictionary<string, IReadOnlyList<ActionPromptDto>> ByPlayer { get; } = new(StringComparer.Ordinal);
    }

    private ResolutionResult ResolveUnready(string playerId)
    {
        if (state.Status == MatchStatuses.Finished)
            return Rejected(state, "对局已经结束，不能取消准备。", ErrorCodes.MatchFinished);

        if (state.Status != MatchStatuses.Seating || !state.ReadyPlayerIds.Contains(playerId, StringComparer.Ordinal))
            return Rejected(state, "只能在开局前取消自己的准备。", ErrorCodes.PhaseNotAllowed);

        // READY starts the game as soon as both seats are ready. Under the same
        // command lock, cancellation only clears readiness for the current game.
        var next = state with
        {
            Tick = state.Tick + 1,
            ReadyPlayerIds = state.ReadyPlayerIds.Where(ready => ready != playerId).ToArray()
        };
        return new(true, null, next, [new GameEvent("PLAYER_UNREADY", $"{playerId} 已取消准备",
            new Dictionary<string, object?> { ["playerId"] = playerId })],
            ResolutionResult.BuildSnapshots(next), ResolutionResult.BuildPrompts(next));
    }

    // Match the existing recovery envelope rules before any uncached request can be journaled.
    // Nullable-absent raw remains a separate typed-caller contract; do not fabricate wire JSON.
    private static bool HasCanonicalPresentRawEnvelope(JsonElement? rawCommand, string expectedCommandType)
    {
        if (rawCommand is null) return true;
        var raw = rawCommand.Value;
        if (raw.ValueKind != JsonValueKind.Object) return false;
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in raw.EnumerateObject())
            if (string.IsNullOrWhiteSpace(property.Name) || property.Name != property.Name.Trim()
                || !names.Add(property.Name)) return false;
        if (!raw.TryGetProperty("cmdType", out var type) || type.ValueKind != JsonValueKind.String)
            return false;
        var value = type.GetString();
        if (string.IsNullOrWhiteSpace(value) || value != value.Trim()
            || !string.Equals(value, expectedCommandType, StringComparison.Ordinal)) return false;
        if (raw.TryGetProperty("promptId", out var prompt) && prompt.ValueKind != JsonValueKind.Null)
        {
            if (prompt.ValueKind != JsonValueKind.String) return false;
            var text = prompt.GetString()!;
            if (text.Length > 0 && (string.IsNullOrWhiteSpace(text) || text != text.Trim())) return false;
        }
        return !raw.TryGetProperty("snapshotTick", out var tick)
            || tick.ValueKind == JsonValueKind.Number && tick.TryGetInt64(out var number) && number >= 0;
    }

    private static bool HasCanonicalRequiredText(JsonElement raw, string field)
        => raw.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.String
            && value.GetString() is { Length: > 0 } text && !string.IsNullOrWhiteSpace(text) && text == text.Trim();

    private static bool HasCanonicalRequiredStringArray(JsonElement raw, string field)
    {
        return raw.TryGetProperty(field, out var value)
            && value.ValueKind == JsonValueKind.Array
            && HasCanonicalOptionalStringArray(raw, field);
    }

    private static bool HasCanonicalOptionalCosts(GameCommand command, JsonElement? rawCommand)
    {
        if (command is not (PlayCardCommand or RefusePlayPaymentCommand or ActivateAbilityCommand or LegendActCommand or HideCardCommand
                or RevealCardCommand or MoveUnitCommand or AssembleEquipmentCommand or DeclareBattleCommand)
            || rawCommand is not { ValueKind: JsonValueKind.Object } raw)
            return true;

        return HasCanonicalOptionalStringArray(raw, "optionalCosts");
    }

    private static bool HasCanonicalOptionalStringArray(JsonElement raw, string field)
    {
        var seen = false;
        foreach (var property in raw.EnumerateObject())
        {
            if (!string.Equals(property.Name.Trim(), field, StringComparison.Ordinal)) continue;
            if (seen || property.Name != field || property.Value.ValueKind != JsonValueKind.Array) return false;
            seen = true;
            foreach (var choice in property.Value.EnumerateArray())
            {
                if (choice.ValueKind != JsonValueKind.String) return false;
                var value = choice.GetString()!;
                if (string.IsNullOrWhiteSpace(value) || value != value.Trim()) return false;
            }
        }
        return true;
    }

    private static bool IntentConflicts(CachedResolution cached, string commandType, string? rawCommandHash)
    {
        if (!string.Equals(cached.CommandType, commandType, StringComparison.Ordinal))
        {
            return true;
        }

        return !string.Equals(cached.InputHash, rawCommandHash, StringComparison.Ordinal);
    }

    private string? InputFingerprint(JsonElement? rawCommand, TypedCommandInput? typedInput)
    {
        if (rawCommand is not { } command) return typedInput?.Fingerprint;
        if (command.ValueKind == JsonValueKind.Undefined) return "raw:undefined";
        var canonical = command.ValueKind == JsonValueKind.Object
            && command.TryGetProperty("cmdType", out var type) && type.ValueKind == JsonValueKind.String
            && MatchRecoveryValidator.HasCanonicalRawPayload(type.GetString()!, command,
                allowAbsentDeckRoles: options.DeckFormat == OfficialDeckFormat.Sealed);
        // Invalid numeric field forms must still conflict before ordinary payload
        // validation when an intent already belongs to a different valid input.
        return canonical ? "raw:canonical:" + CommandInputFingerprint.Hash(command)
            : "raw:malformed:" + MatchStateHasher.HashValue(command);
    }

    private bool MatchesPresentInput(JsonElement? rawCommand, string commandType, TypedCommandInput typedInput)
        => !string.IsNullOrWhiteSpace(commandType) && commandType == commandType.Trim()
            && (rawCommand is null || MatchRecoveryValidator.HasCanonicalRawPayload(commandType, rawCommand.Value,
                    allowAbsentDeckRoles: options.DeckFormat == OfficialDeckFormat.Sealed)
                && typedInput.MatchesWire(rawCommand.Value));

    // Only the full current main-window id names a fixed action list. Old ids encode enabled actions,
    // and rewinds can change the id, so those still go through the full prompt comparison.
    private bool IsCurrentReplayWindow(MatchState position, string player, string id, long tick) =>
        DeferredResolutionViews.Replaying && tick == ServerTick && tick == position.Tick
        && position.Draft is null && position.PendingEffectPlay is null
        && IsOrdinaryMainOpenPromptState(position, player) && RoomMatchSeries.ChoosingPrompts(position) is null
        && id == ActionPromptBuilder.PromptIdFor(position, player, MainOpenActions);

    private bool TryRejectStalePrompt(
        MatchState state,
        string playerId,
        JsonElement? rawCommand,
        out ResolutionResult rejection)
    {
        rejection = default!;
        if (rawCommand is not { ValueKind: JsonValueKind.Object } command)
        {
            return false;
        }

        var hasPromptId = TryReadStringProperty(command, "promptId", out var submittedPromptId);
        var hasSnapshotTick = TryReadLongProperty(command, "snapshotTick", out var submittedSnapshotTick);
        if (!hasPromptId && !hasSnapshotTick)
        {
            return false;
        }

        if (hasPromptId && hasSnapshotTick && IsCurrentReplayWindow(state, playerId, submittedPromptId, submittedSnapshotTick))
            return false;

        var currentPrompts = AnswerablePrompts(state, playerId, command);
        if (hasPromptId
            && !currentPrompts.Any(currentPrompt => string.Equals(submittedPromptId, currentPrompt.PromptId, StringComparison.Ordinal)))
        {
            rejection = ResolutionResult.Rejected(
                state,
                ExpiredPromptMessage,
                ErrorCodes.PromptExpired);
            return true;
        }

        if (hasSnapshotTick
            && !currentPrompts.Any(currentPrompt => submittedSnapshotTick == currentPrompt.SnapshotTick))
        {
            rejection = ResolutionResult.Rejected(
                state,
                "行动快照已过期，请按最新状态重新提交。",
                ErrorCodes.PromptExpired);
            return true;
        }

        return false;
    }

    private bool TryRejectUnavailablePromptAction(
        MatchState state,
        string playerId,
        GameCommand command,
        JsonElement? rawCommand,
        out ResolutionResult rejection,
        bool replayAcceptedCommand = false)
    {
        rejection = default!;
        if (ActionPromptBuilder.IsPrematureTriggerResource(state, command.CmdType))
        {
            // Older logs can contain an accepted resource action here. Replay it through the original resolver.
            if (replayAcceptedCommand) return false;
            rejection = ResolutionResult.Rejected(state, "请先确认触发技能的目标，再支付费用。", ErrorCodes.PhaseNotAllowed);
            return true;
        }
        if (rawCommand is not { ValueKind: JsonValueKind.Object } raw)
        {
            return false;
        }

        var hasPromptId = TryReadStringProperty(raw, "promptId", out var submittedPromptId);
        var hasSnapshotTick = TryReadLongProperty(raw, "snapshotTick", out var submittedSnapshotTick);
        if (!hasPromptId && !hasSnapshotTick)
        {
            return false;
        }

        if (hasPromptId && hasSnapshotTick && IsCurrentReplayWindow(state, playerId, submittedPromptId, submittedSnapshotTick)
            && MainOpenActions.Contains(command.CmdType, StringComparer.Ordinal))
        {
            // Candidate enablement is independent of the other actions and their display text.
            using var cache = new ActionPromptBuilder.PromptBuildCacheScope(state);
            if (ActionPromptBuilder.BuildCandidate(state, playerId, command.CmdType, true, "当前玩家普通开环行动").Enabled)
                return false;
        }

        // TryRejectStalePrompt has already accepted each supplied freshness
        // component. Match the components together here so a prompt id and a
        // snapshot tick that belong to different current prompt variants do
        // not authorize an action accidentally.
        var currentPrompts = AnswerablePrompts(state, playerId, raw)
            .Where(currentPrompt =>
                (!hasPromptId || string.Equals(submittedPromptId, currentPrompt.PromptId, StringComparison.Ordinal))
                && (!hasSnapshotTick || submittedSnapshotTick == currentPrompt.SnapshotTick))
            .ToArray();
        // Snapshot-only envelopes are also used by legacy native callers for
        // phase-level validation. A prompt id is the client-side commitment
        // that identifies the exact candidate list; without it, retain the
        // old wait-prompt behavior while still protecting an actionable prompt.
        if (!hasPromptId && !currentPrompts.Any(currentPrompt => currentPrompt.Actionable))
        {
            return false;
        }
        if (currentPrompts.Any(currentPrompt =>
                currentPrompt.Candidates?.Any(candidate =>
                    string.Equals(candidate.Action, command.CmdType, StringComparison.Ordinal)
                    && candidate.Enabled) == true))
        {
            return false;
        }

        // 已接受的旧装配可能停在替换选择上。只让原本列出的来源继续走完整结算校验。
        if (replayAcceptedCommand && command is AssembleEquipmentCommand equip
            && ActionPromptBuilder.AssemblyResourceViews(state, playerId).Any(row => Equals(row["sourceObjectId"], equip.SourceObjectId)))
            return false;

        rejection = ResolutionResult.Rejected(
            state,
            "当前操作未在行动提示中提供，请按最新提示重新提交。",
            ErrorCodes.PromptExpired);
        return true;
    }

    // Both players prepare at the same time, and either may concede at any moment. What the opponent did
    // meanwhile leaves that step as it was, so the prompt that asked for it counts until this player acts.
    private IReadOnlyList<ActionPromptDto> AnswerablePrompts(MatchState state, string playerId, JsonElement command)
    {
        var prompts = BuildPromptFreshnessCandidates(state, playerId);
        var conceding = state.Status == MatchStatuses.InProgress
            && TryReadStringProperty(command, "cmdType", out var type) && type == CommandTypes.Surrender;
        if (ReplayingExpiredPrompt || state.Status != MatchStatuses.Seating && !conceding
            || !TryReadStringProperty(command, "promptId", out var promptId)
            || !TryReadLongProperty(command, "snapshotTick", out var tick)
            || tick >= ServerTick || tick < lastActedTicks.GetValueOrDefault(state.Seats[playerId]))
            return prompts;

        // The id that this step had then. Conceding is part of every window, so its id may name any of them.
        var asked = state with { Tick = state.Tick - (ServerTick - tick) };
        var earlier = ProjectRewindPrompt(prompts[0] with
        {
            PromptId = ActionPromptBuilder.PromptIdFor(asked, playerId, conceding ? [] : prompts[0].Actions),
            SnapshotTick = asked.Tick
        }, rewindFrame is { } frame ? (frame with { State = asked }).Summary : null);
        return promptId == earlier.PromptId || conceding && promptId!.StartsWith(earlier.PromptId!, StringComparison.Ordinal)
            ? [earlier with { PromptId = promptId }] : prompts;
    }

    private IReadOnlyList<ActionPromptDto> BuildPromptFreshnessCandidates(MatchState state, string playerId)
    {
        // The serial gate covers validation and state changes. Rewind can
        // return to the same state with a new timeline position.
        var frame = rewindFrame;
        var cache = promptFreshnessCache;
        if (cache is null || !ReferenceEquals(cache.State, state) || !ReferenceEquals(cache.Rewind, frame))
        {
            cache = new PromptFreshnessCache(state, frame);
            promptFreshnessCache = cache;
        }

        if (!cache.ByPlayer.TryGetValue(playerId, out var prompts))
        {
            prompts = BuildPromptFreshnessCandidates(state, playerId, frame, cache.UnprojectedPrompts);
            cache.ByPlayer.Add(playerId, prompts);
        }
        return prompts;
    }

    private static IReadOnlyList<ActionPromptDto> BuildPromptFreshnessCandidates(
        MatchState state,
        string playerId,
        RewindFrame? frame,
        IReadOnlyDictionary<string, ActionPromptDto>? unprojectedPrompts = null)
    {
        var unprojectedPrompt = unprojectedPrompts is not null
            && unprojectedPrompts.TryGetValue(playerId, out var cachedPrompt)
                ? cachedPrompt
                : ResolutionResult.BuildPrompts(state)[playerId];
        var currentPrompt = ProjectRewindPrompt(unprojectedPrompt, frame?.Summary);
        if (!IsOrdinaryMainOpenPromptState(state, playerId))
        {
            return [currentPrompt];
        }

        const string mainOpenReason = "当前玩家普通开环行动";
        ActionPromptDto implementedPrompt;
        if (unprojectedPrompt.Actionable && unprojectedPrompt.Candidates is { } candidates
            && candidates.Select(candidate => candidate.Action).SequenceEqual(MainOpenActions, StringComparer.Ordinal))
        {
            // The older window ID contains only enabled actions. Candidate
            // availability depends on the action and state, not its siblings.
            var enabled = candidates.Where(candidate => candidate.Enabled).ToArray();
            var actions = enabled.Select(candidate => candidate.Action).ToArray();
            implementedPrompt = unprojectedPrompt with
            {
                PromptId = ActionPromptBuilder.PromptIdFor(state, playerId, actions),
                Actions = actions,
                Candidates = enabled
            };
        }
        else
        {
            implementedPrompt = ActionPromptBuilder.Build(state, playerId, true, mainOpenReason,
                ImplementedMainOpenActions(state, playerId, mainOpenReason));
        }

        implementedPrompt = ProjectRewindPrompt(implementedPrompt, frame?.Summary);
        return string.Equals(currentPrompt.PromptId, implementedPrompt.PromptId, StringComparison.Ordinal)
            ? [currentPrompt]
            : [currentPrompt, implementedPrompt];
    }

    internal static bool IsOrdinaryMainOpenPromptState(MatchState state, string playerId)
    {
        return string.Equals(state.Status, MatchStatuses.InProgress, StringComparison.Ordinal)
            && string.Equals(state.Phase, MatchPhases.Main, StringComparison.Ordinal)
            && string.Equals(state.TimingState, TimingStates.NeutralOpen, StringComparison.Ordinal)
            && string.Equals(state.ActivePlayerId, playerId, StringComparison.Ordinal)
            && string.Equals(state.TurnPlayerId, playerId, StringComparison.Ordinal)
            // A suspended action keeps the original phase, but only its pending question can be answered.
            && state.PendingRuleChoice is null
            && state.PendingPayment is null
            && state.PendingHandChoice is null
            && state.PendingCardChoice is null
            && string.IsNullOrWhiteSpace(state.PriorityPlayerId)
            && string.IsNullOrWhiteSpace(state.FocusPlayerId)
            && state.StackItems.Count == 0
            && !ResolutionResult.HasOpenOrderTriggersWindow(state)
            && !ResolutionResult.HasOpenBattleDamageAssignmentWindow(state)
            && ResolutionResult.ActiveStartBattleTask(state) is null
            && !ResolutionResult.HasBlockingPendingTaskQueue(state);
    }

    private static IReadOnlyList<string> ImplementedMainOpenActions(MatchState state, string playerId, string reason)
    {
        var actions = MainOpenSourceDrivenActions
            .Where(action =>
            {
                var prompt = ActionPromptBuilder.Build(state, playerId, true, reason, [action]);
                var candidate = prompt.Candidates?.FirstOrDefault();
                return candidate?.Enabled == true;
            })
            .ToList();

        actions.Add(CommandTypes.EndTurn);
        actions.Add(CommandTypes.Surrender);
        return actions;
    }

    private static bool TryReadStringProperty(JsonElement element, string propertyName, out string value)
    {
        value = string.Empty;
        if (!element.TryGetProperty(propertyName, out var property)
            || property.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        value = property.GetString()?.Trim() ?? string.Empty;
        return !string.IsNullOrWhiteSpace(value);
    }

    private static bool TryReadLongProperty(JsonElement element, string propertyName, out long value)
    {
        value = 0;
        if (!element.TryGetProperty(propertyName, out var property))
        {
            return false;
        }

        if (property.ValueKind == JsonValueKind.Number
            && property.TryGetInt64(out value))
        {
            return true;
        }

        if (property.ValueKind == JsonValueKind.String
            && long.TryParse(property.GetString(), out value))
        {
            return true;
        }

        return false;
    }
}
