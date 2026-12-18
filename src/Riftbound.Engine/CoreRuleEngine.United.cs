using System.Text.Json.Serialization;

namespace Riftbound.Engine;

// LGC 223, fest-11.jpg. Only the opening condition is known here.
// No live ability registers it or gains an Echo from this record.
internal sealed class UnitedScope : IDisposable
{
    private static readonly AsyncLocal<UnitedScope?> Active = new();
    private readonly UnitedScope? previous = Active.Value;
    private readonly HashSet<(string CardNo, string AbilityId)> abilities;

    internal UnitedScope(params (string CardNo, string AbilityId)[] definitions)
    {
        abilities = [.. definitions];
        Active.Value = abilities.Count == 0 ? null : this;
    }

    public void Dispose() => Active.Value = previous;

    internal static bool Enabled => Active.Value is not null;

    internal static bool MetAtOpening(MatchState state, string player, string cardNo, string abilityId)
        => Active.Value?.abilities.Contains((cardNo, abilityId)) == true
            && state.UnitedOpening?.ControllerIds.Contains(player) == true;
}

internal sealed record UnitedOpening(string BattlefieldId, IReadOnlyList<string> ControllerIds);

public sealed partial record MatchState
{
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal UnitedOpening? UnitedOpening { get; init; }
}

public sealed partial class CoreRuleEngine
{
    private static UnitedOpening CaptureUnitedOpening(MatchState state, BattlefieldState battlefield)
    {
        // Occupants are the face-up units at this field. Capture before any
        // combat roles or triggers, including a showdown without a defender.
        var controllers = battlefield.OccupantObjectIds
            .CountBy(id => EffectiveFieldControllerId(state.PlayerZones, id, state.CardObjects[id]))
            .Where(pair => pair.Value >= 2)
            .Select(pair => pair.Key).Order(StringComparer.Ordinal).ToArray();
        return new(battlefield.BattlefieldObjectId, controllers);
    }
}
