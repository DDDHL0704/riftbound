using System.Text.Json.Serialization;
using Riftbound.CardCatalog;
using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed partial record UnitEventAbilitySpec
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ExemptsControllerIfExperiencePaid { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RequiredUnitDestructionScope { get; init; }
}

public sealed partial class CoreRuleEngine
{
    internal const string EachPlayerDestroyUnitEffect = "EACH_PLAYER_DESTROY_OWN_UNIT";
    internal const string OpponentsDestructionScope = "OPPONENTS";
    internal const string DefendingPlayerHereDestructionScope = "DEFENDING_PLAYER_HERE";

    private static IEnumerable<string> RequiredDestructionPlayerOrder(MatchState state)
        => new[] { state.TurnPlayerId }.Concat(PlayerIdsStartingAfter(state, state.TurnPlayerId)
            .Where(player => player != state.TurnPlayerId));

    private static StackResolutionResult ResolveEachPlayerDestroyUnit(MatchState state, StackItemState item,
        UnitEventAbilitySpec spec)
    {
        var origin = item.UnitEvent!.RequiredUnitDestruction;
        var players = RequiredDestructionPlayerOrder(state).Where(player => spec.RequiredUnitDestructionScope switch {
            OpponentsDestructionScope => player != item.ControllerId,
            DefendingPlayerHereDestructionScope => player == origin!.DefendingPlayerId,
            _ => !(player == item.ControllerId && spec.ExemptsControllerIfExperiencePaid
                && item.UnitEvent.SourceOptionalExperiencePaid) });
        return ResolveRequiredUnitDestructions(state, item, players,
            spec.RequiredUnitDestructionScope == DefendingPlayerHereDestructionScope ? origin!.Battlefield : null);
    }

    internal const string KingsEdictEffect = "KINGS_EDICT_DESTROY_OTHER_PLAYER_CHOSEN_ENEMY_UNIT";
    internal const string HurricaneSweepEffect = "HURRICANE_SWEEP_EACH_PLAYER_MAY_RETURN_UNIT";

    private static StackResolutionResult ResolveEachPlayerUnitSpell(MatchState state, StackItemState item,
        CardBehaviorDefinition behavior, bool deferCompletion)
    {
        var result = behavior.EffectKind switch
        {
            KingsEdictEffect => ResolveKingsEdict(state, item),
            HurricaneSweepEffect => ResolveHurricaneSweep(state, item, behavior.DisplayName),
            _ => ResolveRequiredUnitDestructions(state, item, RequiredDestructionPlayerOrder(state))
        };
        var zones = result.PlayerZones.ToDictionary(); var cards = result.CardObjects.ToDictionary();
        var events = result.Events.ToList();
        if (!deferCompletion) CompleteSpellSource(zones, cards, item, behavior, events);
        return result with { PlayerZones = zones, CardObjects = cards, Events = events,
            ObjectLocations = ReconcileObjectLocations(result.ObjectLocations ?? state.ObjectLocations, zones) };
    }

    private static RuleChoiceOption UnitResolutionOption(CardObjectState card) =>
        new(card.ObjectId, card.CardNo is { } no ? OfficialCardSourceIdentityGroups.DisplayName(no) : "单位", [card.ObjectId]);

    private static StackResolutionResult ResolveKingsEdict(MatchState state, StackItemState item)
    {
        // Players choose without targeting. The spell itself performs one simultaneous destruction.
        var zones = NormalizeZonesForSeats(state);
        var cards = state.CardObjects.ToDictionary();
        // CN 820.1.d.1 / 370.1.a.1: Echo repeats the same spell. A replacement
        // cancels the destruction, but the unit was still chosen by this spell.
        var frame = RuleChoices.Value!;
        var remaining = GetFieldUnitObjectIds(zones, cards)
            .Where(id => !frame.KingsEdictChosenUnits.Contains(id)
                && EffectiveFieldControllerId(zones, id, cards[id]) != item.ControllerId)
            .Select(id => UnitResolutionOption(cards[id])).ToList();
        var selected = new HashSet<string>(StringComparer.Ordinal);
        foreach (var player in PlayerIdsStartingAfter(state, item.ControllerId))
        {
            if (player == item.ControllerId || remaining.Count == 0) break;
            var id = frame.Choose(player, "选择一名不受施法者控制、尚未被选中的单位。",
                remaining.ToArray(), kind: "KINGS_EDICT_CHOOSE_UNIT", preview: state);
            frame.KingsEdictChosenUnits.Add(id);
            selected.Add(id);
            remaining.RemoveAll(option => option.Id == id);
        }
        if (selected.Count == 0) return NoopStackResolutionResult(state);
        var removal = ResolveFieldDestructions(state, zones, cards, item, new HashSet<string>(),
            state.DestroyedUnitOwnerIdsThisTurn.ToHashSet(), state.RunePools, objectLocations: state.ObjectLocations,
            explicitDestroyObjectIds: selected, explicitDestroyReason: "SPELL_EFFECT");
        return NoopStackResolutionResult(state) with { PlayerZones = zones, CardObjects = cards,
            RunePools = removal.RunePools, Events = removal.Events, TriggerQueue = removal.TriggerQueue,
            DestroyedUnitOwnerIds = removal.DestroyedUnitOwnerIds };
    }

    private static StackResolutionResult ResolveHurricaneSweep(MatchState state, StackItemState item, string name)
    {
        var zones = NormalizeZonesForSeats(state);
        var cards = state.CardObjects.ToDictionary();
        var events = new List<GameEvent>();
        foreach (var player in PlayerIdsStartingAfter(state, item.ControllerId))
        {
            // Each return changes both the next player's choices and their projected board.
            var units = GetFieldUnitObjectIds(zones, cards);
            if (units.Count == 0) break;
            var options = units.Select(id => UnitResolutionOption(cards[id])).Append(new("SKIP", "不返手")).ToArray();
            var current = state with { PlayerZones = zones, CardObjects = cards,
                ObjectLocations = ReconcileObjectLocations(state.ObjectLocations, zones) };
            var id = RuleChoices.Value!.Choose(player, "可以选择一名单位返回其拥有者手牌。",
                options, kind: "HURRICANE_SWEEP_RETURN_UNIT", preview: current);
            if (id != "SKIP" && TryReturnTargetToHand(current.ObjectLocations, zones, cards, id, out var owner, out var equipment))
            {
                events.Add(BuildReturnedToHandEvent(name, item, id, owner, equipment));
                ReturnSourceStolenEquipmentForMissingSources(zones, cards, events);
            }
        }
        return NoopStackResolutionResult(state) with { PlayerZones = zones, CardObjects = cards, Events = events };
    }

    private static StackResolutionResult ResolveRequiredUnitDestructions(MatchState state, StackItemState item,
        IEnumerable<string> players, ObjectBinding? battlefield = null)
    {
        if (battlefield is not null
            && BattlefieldLocalRules.Battlefield(state, battlefield.ObjectId)?.ObjectGeneration != battlefield.Generation)
            return NoopStackResolutionResult(state);
        var zones = NormalizeZonesForSeats(state); var cards = state.CardObjects.ToDictionary();
        var pools = state.RunePools; var events = new List<GameEvent>(); var triggers = new List<TriggerQueueItemState>();
        var destroyedOwners = new List<string>();
        // CN303.2.a /355.10.e /412.1: each player chooses during resolution,
        // in turn order, and is responsible for their own destruction action.
        foreach (var player in players)
        {
            var current = state with { PlayerZones = zones, CardObjects = cards, RunePools = pools,
                ObjectLocations = ReconcileObjectLocations(state.ObjectLocations, zones) };
            var legal = FriendlyDestructionChoices(current, player, CardObjectTags.UnitCard)
                .Where(card => battlefield is null || IsObjectLocatedAtBattlefield(zones, current.ObjectLocations,
                    card.ObjectId, battlefield.ObjectId)).ToArray();
            if (legal.Length == 0) continue;
            var id = RuleChoices.Value!.Choose(player, "选择必须摧毁的一名自己控制的单位。",
                legal.Select(card => new RuleChoiceOption(card.ObjectId,
                    card.CardNo is { } no ? OfficialCardSourceIdentityGroups.DisplayName(no) : "单位", [card.ObjectId])).ToArray(),
                kind: EachPlayerDestroyUnitEffect, preview: current);
            var removal = ResolveFieldDestructions(current, zones, cards, item, new HashSet<string>(),
                state.DestroyedUnitOwnerIdsThisTurn.Concat(destroyedOwners).ToHashSet(), pools,
                objectLocations: current.ObjectLocations, explicitDestroyObjectIds: new HashSet<string> { id },
                explicitDestroyReason: "SKILL_EFFECT", responsiblePlayers: new Dictionary<string, string> { [id] = player });
            events.AddRange(removal.Events); triggers.AddRange(removal.TriggerQueue);
            pools = removal.RunePools; destroyedOwners.AddRange(removal.DestroyedUnitOwnerIds);
        }
        return NoopStackResolutionResult(state) with { PlayerZones = zones, CardObjects = cards, RunePools = pools,
            TriggerQueue = triggers, DestroyedUnitOwnerIds = destroyedOwners, Events = events,
            ObjectLocations = ReconcileObjectLocations(state.ObjectLocations, zones) };
    }
}
