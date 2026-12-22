namespace Riftbound.Engine;

public sealed partial class CoreRuleEngine
{
    private static bool HasValidFieldObjectIdentity(MatchState state,
        IReadOnlyDictionary<string, PlayerZones> zones,
        IReadOnlyDictionary<string, CardObjectState> cards, string objectId)
        => IsFieldObjectControlledByZonePlayer(zones, cards, objectId)
            || HasValidFieldEquipmentAttachment(state with { PlayerZones = zones, CardObjects = cards }, objectId);

    // CN 107.1.c.1: an attached non-unit equipment can be in its host's
    // base while another player controls it. Location does not change control.
    // DOC-17 (Orianna): it stays attached when an equipment host stops being a unit.
    private static bool HasValidFieldEquipmentAttachment(MatchState state, string objectId)
    {
        if (!state.CardObjects.TryGetValue(objectId, out var gear) || gear.IsFaceDown
            || !gear.Tags.Contains(CardObjectTags.EquipmentCard) || FieldObjectTypeRules.HasUnitType(gear)
            || gear.AttachedToObjectId is not { Length: > 0 } hostId
            || !state.CardObjects.TryGetValue(hostId, out var host) || host.IsFaceDown
            || !FieldObjectTypeRules.HasUnitType(host) && !host.Tags.Contains(CardObjectTags.EquipmentCard)
            || !string.IsNullOrWhiteSpace(host.AttachedToObjectId)
            || FindFieldObjectLocation(state.PlayerZones, objectId) is not { } location
            || FindFieldObjectLocation(state.PlayerZones, hostId) is not { } hostLocation
            || location.Zone != hostLocation.Zone
            || !state.Seats.ContainsKey(hostLocation.PlayerId)
            || !SourceObjectControlledByPlayerOrLegacyOwned(host, hostLocation.PlayerId)
            || !state.Seats.ContainsKey(EffectiveFieldControllerId(state.PlayerZones, objectId, gear))) return false;
        if (location.Zone == "BASE") return location.PlayerId == hostLocation.PlayerId;
        return state.ObjectLocations.TryGetValue(objectId, out var equipmentAt)
            && state.ObjectLocations.TryGetValue(hostId, out var hostAt)
            && equipmentAt.Zone == "BATTLEFIELD" && hostAt.Zone == "BATTLEFIELD"
            && !string.IsNullOrWhiteSpace(equipmentAt.BattlefieldObjectId)
            && equipmentAt.BattlefieldObjectId == hostAt.BattlefieldObjectId;
    }
}
