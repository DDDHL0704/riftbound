using Riftbound.Contracts;

namespace Riftbound.Engine;

// As I enter changes the initial object. Only When I enter earns a skill.
// Test definitions are local to the async game, including restore and replay.
internal sealed record EntryAdjustment(int MightBonus = 0, bool? IsExhausted = null, int MightCounters = 0,
    int MightCountersPerFriendlyEquipmentDeath = 0);
internal sealed record EntryDefinition(string CardNo, EntryAdjustment? AsIEnter = null, UnitEventAbilitySpec? Trigger = null);

internal sealed class EntryTimingScope : IDisposable
{
    internal const string WhenEnter = "WHEN_ENTER";
    private static readonly AsyncLocal<EntryTimingScope?> Active = new();
    private readonly EntryTimingScope? previous = Active.Value;
    private readonly Dictionary<string, EntryDefinition> definitions;
    internal static EntryTimingScope? Current => Active.Value;

    internal EntryTimingScope(params EntryDefinition[] definitions)
    {
        this.definitions = definitions.ToDictionary(d => d.CardNo, StringComparer.Ordinal);
        TracksEquipmentDeaths = definitions.Any(d => d.AsIEnter?.MightCountersPerFriendlyEquipmentDeath > 0);
        Active.Value = this;
    }

    public void Dispose() => Active.Value = previous;

    internal bool TracksEquipmentDeaths { get; }

    internal int CountersPerFriendlyEquipmentDeath(string no)
        => definitions.GetValueOrDefault(no)?.AsIEnter?.MightCountersPerFriendlyEquipmentDeath ?? 0;

    internal UnitEventAbilitySpec? Trigger(string no)
        => definitions.GetValueOrDefault(no)?.Trigger is { Timing: WhenEnter } skill ? skill : null;

    internal CardObjectState Adjust(CardObjectState entering, StackItemState item)
        => item.PlayedFromStandby is null ? Adjust(entering, item.CardNo) : entering;

    internal CardObjectState Adjust(CardObjectState entering, string cardNo)
    {
        if (definitions.GetValueOrDefault(cardNo)?.AsIEnter is not { } change) return entering;
        var adjusted = entering with { Power = entering.Power + change.MightBonus,
            IsExhausted = change.IsExhausted ?? entering.IsExhausted };
        return change.MightCounters > 0 && adjusted.Tags.Contains(CardObjectTags.UnitCard)
            ? MightCounterRules.Put(adjusted, change.MightCounters) : adjusted;
    }
}

public sealed partial class CoreRuleEngine
{
    // Attach to the single placement event, never a later move or play receipt.
    // Standby reveals and token creation are separate instructions.
    private static GameEvent CaptureWhenEntered(EntryTimingScope scope, GameEvent ev, StackItemState item, CardObjectState entered)
    {
        if (entered.MightCounterCount > 0)
            ev = ev with { Payload = new Dictionary<string, object?>(ev.Payload) { ["mightCounterCount"] = entered.MightCounterCount } };
        if (item.PlayedFromStandby is not null || scope.Trigger(item.CardNo) is null)
            return ev;
        var here = IsStackItemBattlefieldDestination(item)
            ? new ObjectLocationState(item.ControllerId, "BATTLEFIELD", PreciseBattlefieldLocationObjectId(item.Destination))
            : new ObjectLocationState(item.ControllerId, "BASE");
        return CaptureWhenEntered(ev, entered, item.CardNo, here);
    }

    private static GameEvent CaptureWhenEntered(GameEvent ev, CardObjectState entered, string cardNo, ObjectLocationState here)
    {
        var context = new UnitEventContext(cardNo, entered.ObjectGeneration,
            entered.CopyFaceTransitions?.Count ?? 0, 0, EntryTimingScope.WhenEnter, entered.TokenFactoryCardNo, Here: here);
        return WithUnitEvents(ev, [new(entered.ObjectId, here.PlayerId, context)]);
    }
}
