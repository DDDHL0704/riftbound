using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed partial class CoreRuleEngine
{
    private static StackResolutionResult CreateUnitTokenBatch(MatchState state, StackItemState item,
        string factoryCardNo, int count, bool entersReady, string? battlefieldId = null, string? abilityId = null,
        bool? instructionAllowsLocationChoice = null, string? tokenIdentitySeed = null)
    {
        if (battlefieldId is not null && BattlefieldLocalRules.PreventsUnitPlay(state, "BATTLEFIELD:" + battlefieldId))
            return NoopStackResolutionResult(state);
        var zones = NormalizeZonesForSeats(state);
        var locations = state.ObjectLocations.ToDictionary(e => e.Key, e => e.Value, StringComparer.Ordinal);
        var cards = state.CardObjects.ToDictionary(e => e.Key, e => e.Value, StringComparer.Ordinal);
        var pools = state.RunePools.ToDictionary(e => e.Key, e => e.Value, StringComparer.Ordinal);
        var events = new List<GameEvent>();
        if (!P6TokenFactoryCatalog.TryGetByCardNo(factoryCardNo, out var factory))
            throw new InvalidOperationException($"Missing official unit token factory: {factoryCardNo}");
        var create = TokenCreationScope.Creates(item, factory.CardNo);
        var visibleSource = ResolutionResult.VisibleObjectIdForViewer(state, item.SourceObjectId, ProjectionViewers.Spectator);
        if (battlefieldId is not null && !UnitPlayPermittedByFieldRules(zones, cards, item.ControllerId, "BATTLEFIELD:" + battlefieldId))
            return NoopStackResolutionResult(state) with { Events = [PreventedUnitPlay(item.ControllerId, visibleSource, "BATTLEFIELD:" + battlefieldId)] };
        for (var i = 0; i < count; i++)
        {
            var id = NextTokenObjectId(zones, cards, tokenIdentitySeed ?? (visibleSource == "HIDDEN" ? item.ControllerId + "-PUBLIC" : visibleSource), i + 1);
            var token = factory.CreateObject(id, item.ControllerId, item.ControllerId, isExhausted: !entersReady);
            token = ApplyUnitTokenFactoryReplacement(item, i, token);
            var actualFactory = P6TokenFactoryCatalog.TryGetByCardNo(token.TokenFactoryCardNo ?? token.CardNo!, out var actual) ? actual : factory;
            token = token with { Tags = ApplyAzirSandSoldierTemperedTags(zones, cards, item.ControllerId, token.Tags) };
            var hastePaid = !create && ChooseTokenHaste(state, item.ControllerId, item.SourceObjectId, token, zones, cards, pools, events);
            if (hastePaid) token = token with { IsExhausted = false };
            var entryField = battlefieldId;
            if (!create && entryField is null
                && (instructionAllowsLocationChoice ?? UnitTokenInstructionAllowsLocationChoice(item.CardNo, factory.TokenFamilyName)))
                entryField = ChooseUnitTokenBattlefield(state, item.ControllerId, factory.TokenFamilyName,
                    zones, cards, locations, pools, state.UntilEndOfTurnEffects, token);
            token = ApplyUnitTokenEntryStaticAbility(state.PlayerExperience, zones, cards, item.ControllerId, id, token,
                out var ready, out var staticSourceId, out var staticSourceCardNo, out var staticAbility, entryField, countsAsPlay: !create);
            cards[id] = token;
            var destination = entryField is null ? "BASE" : "BATTLEFIELD";
            zones[item.ControllerId] = entryField is null
                ? zones[item.ControllerId] with { Base = zones[item.ControllerId].Base.Append(id).ToArray() }
                : zones[item.ControllerId] with { Battlefields = zones[item.ControllerId].Battlefields.Append(id).ToArray() };
            locations[id] = new(item.ControllerId, destination, entryField);
            var payload = new Dictionary<string, object?> {
                ["playerId"] = item.ControllerId, ["sourceObjectId"] = visibleSource,
                ["abilityId"] = abilityId, ["tokenObjectId"] = id, ["tokenCardNo"] = token.CardNo,
                ["tokenName"] = actualFactory.TokenFamilyName, ["power"] = token.Power, ["destinationZone"] = destination, ["battlefieldId"] = entryField, ["tokenFactoryCardNo"] = token.TokenFactoryCardNo,
                ["tokenTags"] = token.Tags.ToArray(), ["isExhausted"] = token.IsExhausted, ["azirTempered"] = token.Tags.Contains(CardEquipmentKeywordNames.Tempered) };
            AddEntryStaticAbilityPayload(payload, ready ? staticAbility : null, staticSourceId, staticSourceCardNo);
            AddTokenHastePayload(payload, hastePaid);
            if (create)
            {
                events.Add(CaptureTokenCreation(payload, token, locations[id], zones, cards));
                continue;
            }
            events.Add(CaptureUnitEntry(new("UNIT_TOKEN_CREATED", $"{GameEventText.ObjectName(state, item.SourceObjectId, "技能")}打出{actualFactory.TokenFamilyName}", payload), zones, cards, state.UntilEndOfTurnEffects));
        }
        return NoopStackResolutionResult(state) with { PlayerZones = zones, CardObjects = cards, RunePools = pools,
            ObjectLocations = ReconcileObjectLocations(locations, zones), Events = events };
    }
}
