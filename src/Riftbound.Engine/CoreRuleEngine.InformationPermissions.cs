using System.Text.Json.Serialization;
using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed record DeathRevealContext(string CardNo, string ControllerId, long SourceGeneration)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LastBreathRepetitionContext? Repetition { get; init; }
    // The attachment that carries the text, when the unit's own card is not where this skill comes from.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RuleTextInstanceBinding? Origin { get; init; }
}
public sealed record FaceDownLookPermission(string ViewerId, string SubjectId, int TurnNumber, string SourceId, DeathRevealContext Source);

public sealed partial class CoreRuleEngine
{
    internal const string DeathRevealEffect = "LAST_BREATH_REVEAL_HAND_LOOK_FACEDOWN";
    private static readonly RevealedHandChoiceSpec DeathRevealChoiceSpec = new(RevealedHandAction.RevealOnly, Optional: true);
    private static readonly Lazy<IReadOnlyList<string>> DeathRevealSources = new(() =>
        OfficialCardSourceIdentityGroups.BuildByRepresentativeCardNo(["UNL-053/219"])["UNL-053/219"]);

    private static bool IsDeathRevealSource(string? cardNo)
        => DeathRevealSources.Value.Contains(OfficialCardSourceIdentityGroups.NormalizeCardNo(cardNo), StringComparer.Ordinal);

    internal static bool ValidDeathReveal(DeathRevealContext? context, string effect, string controller, string? cardNo = null)
        => context is not null && effect == DeathRevealEffect && context.SourceGeneration >= 0
            && context.ControllerId == controller && IsDeathRevealSource(context.CardNo)
            && (cardNo is null || cardNo == context.CardNo);

    internal static bool ValidDeathRevealOccurrence(MatchState state, DeathRevealContext context, string source, string id)
        => AttachedRuleTextRules.ValidCaptured(state, context.Origin, source, context.SourceGeneration, context.CardNo)
            && (id.EndsWith(DeathRevealSuffix(context, source), StringComparison.Ordinal)
                || id.EndsWith(LegacyDeathRevealSuffix(context, source), StringComparison.Ordinal))
            && ValidLastBreathRepetition(state, context.Repetition, new(source, context.SourceGeneration),
                context.ControllerId, context.CardNo, DeathRevealInstanceId(context, source));

    private static string DeathRevealInstanceId(DeathRevealContext context, string source)
        => context.Origin is { } origin ? $"ATTACHED:{origin.Equipment.ObjectId}:{origin.Equipment.Generation}:{origin.Revision}"
            : $"PRINTED:{source}:{context.SourceGeneration}";

    private static string LegacyDeathRevealSuffix(DeathRevealContext context, string source)
        => "-" + source + (context.Origin is null ? "" : ":" + DeathRevealInstanceId(context, source))
            + LastBreathOccurrenceSuffix(context.Repetition);

    private static string DeathRevealSuffix(DeathRevealContext context, string source)
        => "-" + MatchStateHasher.HashValue(new { source, instance = DeathRevealInstanceId(context, source) })
            + LastBreathOccurrenceSuffix(context.Repetition);

    private static DeathRevealContext[] CaptureDeathReveals(MatchState state,
        IReadOnlyDictionary<string, PlayerZones> zones, IReadOnlyDictionary<string, CardObjectState> cards,
        CardObjectState unit, string controller)
    {
        if (unit.IsFaceDown) return [];
        // Its own text and what is attached to it, from before any of the same batch leaves (CN 383.2.c.3).
        var frame = RuleChoices.Value?.CurrentDestructionDrawFrame;
        var texts = AttachedRuleTextRules.Instances(frame?.PlayerZones ?? zones, frame?.CardObjects ?? cards, unit)
            .Where(text => IsDeathRevealSource(text.CardNo)).ToArray();
        if (texts.Length == 0) return [];
        var repetitions = CaptureLastBreathRepetitions(state, zones, cards, unit);
        return texts.SelectMany(text => repetitions.Select(repetition =>
            new DeathRevealContext(text.CardNo, controller, unit.ObjectGeneration) { Repetition = repetition, Origin = text.Origin })).ToArray();
    }

    internal static bool TryGetRevealedHandChoiceSpec(StackItemState item, out RevealedHandChoiceSpec spec)
    {
        if (item.UnitEvent is { } unit && SelectedUnitEventSpec(unit)?.Effect == BanishChosenOpponentHandEffect)
        { spec = new(RevealedHandAction.Banish); return true; }
        if (ValidDeathReveal(item.DeathRevealContext, item.EffectKind, item.ControllerId, item.CardNo))
        { spec = DeathRevealChoiceSpec; return true; }
        if (item.DeathRevealContext is null && CardBehaviorRegistry.TryGetByEffectKind(item.EffectKind, out var behavior)
            && behavior.CardNo == item.CardNo && behavior.HandChoice is not null
            && (!behavior.PlaysSourceToBaseAsUnit || item.SourceConfirmed))
        { spec = behavior.HandChoice; return true; }
        spec = null!; return false;
    }

    private static ResolutionResult QueueDeathRevealTriggers(ResolutionResult result)
    {
        if (!result.Accepted || result.State.Status != MatchStatuses.InProgress) return result;
        var queue = result.State.TriggerQueue.ToList(); var events = result.Events.ToList();
        for (var i = 0; i < result.Events.Count; i++)
        {
            var ev = result.Events[i];
            if (ev.Kind != "UNIT_DESTROYED" || !ev.Payload.TryGetValue("deathRevealContexts", out var raw)
                || raw is not IReadOnlyList<DeathRevealContext> contexts || !ev.Payload.TryGetValue("targetObjectId", out var target) || target is not string id) continue;
            foreach (var context in contexts)
            {
                var trigger = new TriggerQueueItemState($"death-reveal-{result.State.Tick}-{i}{DeathRevealSuffix(context, id)}",
                    context.ControllerId, id, DeathRevealEffect, "UNIT_DESTROYED") { DeathRevealContext = context };
                RecordDestructionPhase(trigger, contexts);
                queue.Add(trigger); events.Add(BuildTriggerQueuedEvent(trigger));
            }
        }
        if (queue.Count == result.State.TriggerQueue.Count) return result;
        var state = result.State with { TriggerQueue = queue };
        return result with { State = state, Events = events, Snapshots = ResolutionResult.BuildSnapshots(state), Prompts = BuildCorePrompts(state) };
    }

    private static MatchState GrantFaceDownLook(MatchState state, StackItemState item, string subject, List<GameEvent> events)
    {
        var permission = new FaceDownLookPermission(item.ControllerId, subject, state.TurnNumber, item.SourceObjectId,
            item.DeathRevealContext! with { Repetition = null, Origin = null });

        events.Add(new("FACEDOWN_LOOK_GRANTED", "本回合可查看所选对手场上正面朝下的卡牌", new Dictionary<string, object?> {
            ["playerId"] = item.ControllerId, ["subjectPlayerId"] = subject, ["turnNumber"] = state.TurnNumber, ["sourceObjectId"] = item.SourceObjectId }));
        var experience = GainExperience(state.PlayerExperience, item.ControllerId, 1, item, events);
        return state with { PlayerExperience = experience,
            UntilEndOfTurnEffects = MarkPlayersWhoGainedExperienceThisTurn(state.UntilEndOfTurnEffects, events),
            FaceDownLookPermissions = state.FaceDownLookPermissions.Append(permission).Distinct().ToArray() };
    }

    internal static bool CanInspectFaceDown(MatchState state, string objectId, string viewer)
    {
        if (!state.CardObjects.TryGetValue(objectId, out var card) || !card.IsFaceDown
            || !IsObjectOnField(state.PlayerZones, objectId)) return false;
        // CN129.4/422.4: show face-down field cards when the game ends.
        // This grants visibility without turning them face up or moving them.
        if (state.Status == MatchStatuses.Finished) return true;
        if (!state.Seats.ContainsKey(viewer) || string.IsNullOrWhiteSpace(card.ControllerId)) return false;
        var controller = card.ControllerId;
        return controller == viewer || state.FaceDownLookPermissions.Any(p => p.TurnNumber == state.TurnNumber
            && p.ViewerId == viewer && p.SubjectId == controller);
    }

    internal static bool ValidFaceDownLookPermission(MatchState state, FaceDownLookPermission p)
        => p.TurnNumber == state.TurnNumber && state.Seats.ContainsKey(p.ViewerId) && state.Seats.ContainsKey(p.SubjectId)
            && p.ViewerId != p.SubjectId && !string.IsNullOrWhiteSpace(p.SourceId)
            && ValidDeathReveal(p.Source, DeathRevealEffect, p.ViewerId);
}
