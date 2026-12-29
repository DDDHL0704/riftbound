using Riftbound.Contracts;

namespace Riftbound.Engine;

// The producing instruction opts in. Old effects can contain "CREATE" in
// their internal name and still instruct their controller to play a token.
internal sealed record CreateTokenInstruction(string CardNo, string EffectKind, string FactoryCardNo,
    string? TriggerTiming = null, string? AbilityId = null, string? Mode = null);

internal sealed class TokenCreationScope : IDisposable
{
    private static readonly AsyncLocal<TokenCreationScope?> Active = new();
    private readonly TokenCreationScope? previous = Active.Value;
    private readonly HashSet<CreateTokenInstruction> instructions;
    private readonly string[] scrapPrints;
    internal static IReadOnlyList<string> ScrapPrints => Active.Value?.scrapPrints ?? [];

    internal TokenCreationScope(params CreateTokenInstruction[] instructions)
    {
        this.instructions = instructions.ToHashSet();
        scrapPrints = instructions.Select(i => i.FactoryCardNo).Where(P6TokenFactoryCatalog.IsScrapPrint)
            .Distinct(StringComparer.Ordinal).ToArray();
        Active.Value = this;
    }

    public void Dispose() => Active.Value = previous;

    internal static bool UsesFactory(string key)
        => Active.Value?.instructions.Any(i => i.FactoryCardNo == key) == true;

    internal static bool Creates(StackItemState item, string factoryCardNo)
        => Active.Value?.instructions.Contains(new(item.UnitEvent?.CardNo ?? item.CardNo,
            item.EffectKind, factoryCardNo, item.UnitEvent?.Timing,
            item.UnitEvent?.FinalizedPlay?.AbilityId, item.UnitEvent?.Mode)) == true;
}

public sealed partial class CoreRuleEngine
{
    // Keep the placement event for entry and recovery. Consumers of the
    // recorded event must distinguish Create even outside the preview scope.
    private static bool IsTokenCreation(GameEvent ev)
        => ev.Payload.GetValueOrDefault("tokenInstruction")?.ToString() == "CREATE";

    private static GameEvent CaptureTokenCreation(Dictionary<string, object?> payload, CardObjectState token,
        ObjectLocationState here, IReadOnlyDictionary<string, PlayerZones> zones,
        IReadOnlyDictionary<string, CardObjectState> cards)
    {
        payload["tokenInstruction"] = "CREATE";
        payload["isExhausted"] = token.IsExhausted;
        if (token.MightCounterCount > 0) payload["mightCounterCount"] = token.MightCounterCount;
        var unit = token.Tags.Contains(CardObjectTags.UnitCard);
        var ev = new GameEvent(unit ? "UNIT_TOKEN_CREATED" : "EQUIPMENT_TOKEN_CREATED",
            $"创建{payload["tokenName"]}", payload);
        if (EntryTimingScope.Current?.Trigger(token.CardNo!) is not null)
            ev = CaptureWhenEntered(ev, token, token.CardNo!, here);
        return unit ? CaptureEnemyUnitEntry(ev, zones, cards, token, here.PlayerId) : ev;
    }
}
