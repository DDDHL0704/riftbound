using System.Text.Json;
using Riftbound.Contracts;

namespace Riftbound.Engine;

internal static class RoomSeatRecoveryValidator
{
    public static void Validate(IReadOnlyList<RecoveredCommand> commands, IReadOnlyList<RecoveredEvent> events, List<string> errors,
        string openingRule, IReadOnlyDictionary<string, string>? initialSeats = null,
        IReadOnlyDictionary<string, string>? finalSeats = null)
    {
        var registeredPlayers = initialSeats is null
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            : new Dictionary<string, string>(initialSeats, StringComparer.Ordinal);
        var registeredSeats = registeredPlayers.Values.ToHashSet(StringComparer.Ordinal);
        var registrations = commands.Where(c => c.Accepted && c.CommandType == MatchSession.RoomSeatCommandType).ToArray();
        var validateOrder = initialSeats is not null
            || commands.FirstOrDefault() is { Accepted: true, CommandType: MatchSession.RoomSeatCommandType };
        foreach (var command in registrations)
        {
            var label = "recorded room seat " + command.ClientIntentId;
            if (command.RawCommand is not { ValueKind: JsonValueKind.Object } raw
                || raw.EnumerateObject().Count() != 3
                || !raw.TryGetProperty("cmdType", out var type) || type.ValueKind != JsonValueKind.String || type.GetString() != "ROOM_SEAT"
                || !raw.TryGetProperty("playerId", out var player) || player.ValueKind != JsonValueKind.String || player.GetString() != command.PlayerId
                || !raw.TryGetProperty("seat", out var seat) || seat.ValueKind != JsonValueKind.String || seat.GetString() is not ("P1" or "P2"))
            { errors.Add(label + " payload is invalid"); continue; }
            var slot = seat.GetString()!;
            if (validateOrder && slot != (registeredSeats.Contains("P1") ? "P2" : "P1"))
                errors.Add(label + " assigned seat order is invalid");
            if (string.IsNullOrWhiteSpace(command.PlayerId) || command.PlayerId != command.PlayerId.Trim()
                || !registeredPlayers.TryAdd(command.PlayerId, slot) || !registeredSeats.Add(slot)
                || command.ClientIntentId != "room-seat:" + slot || !command.Accepted || command.ErrorMessage is not null
                || command.CompletedTick != command.StartedTick + 1 || command.CompletedEventSequence != command.StartedEventSequence + 1)
                errors.Add(label + " identity or transition is invalid");
            var span = events.Where(e => e.Sequence > command.StartedEventSequence && e.Sequence <= command.CompletedEventSequence).ToArray();
            if (span.Length != 1 || span[0].Sequence != command.CompletedEventSequence || span[0].Tick != command.CompletedTick
                || span[0].Order != 0 || span[0].Event.Kind != "PLAYER_SEATED"
                || span[0].Event.Payload is null
                || span[0].Event.Payload.Count != (openingRule == OpeningRules.Standard ? 2 : 3)
                || openingRule != OpeningRules.Standard && Text(span[0].Event.Payload.GetValueOrDefault("openingRule")) != openingRule
                || Text(span[0].Event.Payload.GetValueOrDefault("playerId")) != command.PlayerId
                || Text(span[0].Event.Payload.GetValueOrDefault("seat")) != slot)
                errors.Add(label + " event does not match the original input");
        }
        if (events.Count(e => e.Event.Kind == "PLAYER_SEATED") != registrations.Length)
            errors.Add("room seat event has no matching original registration input");
        if (initialSeats is not null && finalSeats is not null
            && (finalSeats.Count != registeredPlayers.Count
                || finalSeats.Any(seat => registeredPlayers.GetValueOrDefault(seat.Key) != seat.Value)))
            errors.Add("development resume baseline and recorded room seats do not match final seats");
    }

    private static string? Text(object? value) => value is string text ? text
        : value is JsonElement { ValueKind: JsonValueKind.String } json ? json.GetString() : null;
}
