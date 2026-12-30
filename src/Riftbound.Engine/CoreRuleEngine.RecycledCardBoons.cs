using Riftbound.CardCatalog;
using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed record CeasedRecycledBoonSource(ObjectBinding Source, string FactoryCardNo, long Tick,
    string CardNo, long FaceRevision, long CapturedTick);
public sealed record RecycledCardBoonOrigin(string PlayerId, int CardCount, long CapturedTick, long FaceRevision)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public CeasedRecycledBoonSource? CeasedSource { get; init; }
}

public sealed partial class CoreRuleEngine
{
    private static readonly Lazy<IReadOnlySet<string>> RecycledCardBoonFaces = new(() =>
        OfficialCardCatalog.LoadDefaultAsync().GetAwaiter().GetResult().Cards
            .Where(c => c.CardEffect.Contains("每当你将任意数量的卡牌回收到自己的主牌堆时，给予一名友方单位增益", StringComparison.Ordinal))
            .Select(c => c.CardNo).ToHashSet(StringComparer.Ordinal));
    private static bool HasRecycledCardBoon(string? cardNo) => cardNo is not null && RecycledCardBoonFaces.Value.Contains(cardNo);
    private sealed record CapturedRecycleBoon(string SourceId, string Controller, FieldTriggerContext Context);

    private static GameEvent CaptureRecycledCardBoons(GameEvent ev, IReadOnlyDictionary<string, PlayerZones> zones,
        IReadOnlyDictionary<string, CardObjectState> cards, IReadOnlyList<string>? recycledIds,
        IReadOnlyDictionary<string, PlayerZones>? sourceZones = null,
        IReadOnlyDictionary<string, CardObjectState>? sourceCards = null)
    {
        if (ev.Kind != "CARDS_RECYCLED" || ev.Payload.GetValueOrDefault("playerId") is not string player
            || !zones.TryGetValue(player, out var own)) return ev;
        sourceZones ??= zones; sourceCards ??= cards;
        var ids = (recycledIds ?? PayloadStringValues(ev, "cardIds")).Where(id => own.MainDeck.Contains(id));
        return WithRecycledCardBoons(ev, RecycledCardBoonSources(player, ids, cards, sourceZones, sourceCards));
    }

    private static CapturedRecycleBoon[] RecycledCardBoonSources(string player, IEnumerable<string> ids,
        IReadOnlyDictionary<string, CardObjectState> cards, IReadOnlyDictionary<string, PlayerZones> sourceZones,
        IReadOnlyDictionary<string, CardObjectState> sourceCards)
    {
        var count = ids.Distinct(StringComparer.Ordinal).Count(id => cards.TryGetValue(id, out var card)
            && card.OwnerId == player && !card.Tags.Contains(CardObjectTags.RuneCard) && !IsTokenObject(card));
        if (count == 0) return [];
        return sourceCards.Values.Where(c => !c.IsFaceDown && c.Tags.Contains(CardObjectTags.UnitCard)
            && c.ControllerId == player && IsObjectOnField(sourceZones, c.ObjectId))
            .OrderBy(c => c.ObjectId, StringComparer.Ordinal)
            .SelectMany(c => AttachedRuleTextRules.Instances(sourceZones, sourceCards, c).Where(i => HasRecycledCardBoon(i.CardNo))
                .Select(i => new CapturedRecycleBoon(c.ObjectId, player,
                    new(i.CardNo, "RECYCLE_BOON", c.ObjectGeneration) { Origin = i.Origin,
                        SourceTokenFactoryCardNo = c.TokenFactoryCardNo,
                        RecycledBoon = new(player, count, 0, c.CopyFaceTransitions?.Count ?? 0) }))).ToArray();
    }

    private static GameEvent WithRecycledCardBoons(GameEvent ev, CapturedRecycleBoon[] sources)
    {
        return sources.Length == 0 ? ev : ev with { Payload = new Dictionary<string, object?>(ev.Payload) {
            ["recycledCardBoonSources"] = sources } };
    }

    private static ResolutionResult QueueRecycledCardBoons(ResolutionResult result)
    {
        if (!result.Accepted || !result.Events.Any(e => e.Payload.ContainsKey("recycledCardBoonSources"))) return result;
        var queue = result.State.TriggerQueue.ToList(); var events = new List<GameEvent>();
        foreach (var (ev, index) in result.Events.Select((e, i) => (e, i)))
        {
            events.Add(ev with { Payload = ev.Payload.Where(p => p.Key != "recycledCardBoonSources").ToDictionary(p => p.Key, p => p.Value) });
            if (ev.Payload.GetValueOrDefault("recycledCardBoonSources") is not CapturedRecycleBoon[] sources) continue;
            if (ev.Kind == "BURNOUT_APPLIED" && result.State.Status == MatchStatuses.Finished) continue;
            // CN 383.3.d：先回收再抽牌是两条指令。同一次回收的所有来源仍同时触发。
            var beforeDraw = ev.Kind == "CARDS_RECYCLED" && result.Events.Skip(index + 1).Any(e => e.Kind == "CARD_DRAWN"
                && e.Payload.GetValueOrDefault("count") is int count && count > 0);
            foreach (var (source, ordinal) in sources.Select((s, i) => (s, i)))
            {
                var trigger = new TriggerQueueItemState($"recycle-boon-{result.State.Tick}-{index}-{ordinal}",
                    source.Controller, source.SourceId, FieldTriggerEffect, "CARDS_RECYCLED") {
                    InstructionOrder = beforeDraw ? BeforeDrawMoment : null,
                    FieldContext = source.Context with { RecycledBoon = source.Context.RecycledBoon! with { CapturedTick = result.State.Tick } } };
                queue.Add(trigger); events.Add(BuildTriggerQueuedEvent(trigger));
            }
        }
        if (queue.Count == result.State.TriggerQueue.Count) return result with { Events = events };
        var state = result.State with { TriggerQueue = queue };
        return result with { State = state, Events = events, Snapshots = ResolutionResult.BuildSnapshots(state), Prompts = BuildCorePrompts(state) };
    }

    private static bool ValidRecycledBoonSource(MatchState state, FieldTriggerContext context, string id, string controller)
        => context.RecycledBoon is { CardCount: > 0, CapturedTick: >= 0, FaceRevision: >= 0 } origin
            && origin.PlayerId == controller && state.Seats.ContainsKey(controller) && origin.CapturedTick <= state.Tick
            && (context.SourceCeasedToExist
                ? origin.CeasedSource is { } ceased && ceased.Source == new ObjectBinding(id, context.SourceGeneration)
                    && ceased.FactoryCardNo == context.SourceTokenFactoryCardNo && ceased.Tick >= origin.CapturedTick && ceased.Tick <= state.Tick
                    && ceased.CardNo == context.CardNo
                    && ceased.FaceRevision == (context.Origin?.FaceRevision ?? origin.FaceRevision)
                    && ceased.CapturedTick == (context.Origin?.CapturedTick ?? origin.CapturedTick)
                    && state.WasUnitToken(id, ceased.CardNo, ceased.Source.Generation, ceased.FactoryCardNo, ceased.Tick, origin.CapturedTick)
                : origin.CeasedSource is null)
            && (!state.CardObjects.TryGetValue(id, out var source) || source.TokenFactoryCardNo == context.SourceTokenFactoryCardNo)
            && (context.Origin is null
                ? PredictBindingMatches(state, new(id, context.SourceGeneration), context.CardNo, origin.FaceRevision,
                    origin.CapturedTick, context.SourceTokenFactoryCardNo)
                : AttachedRuleTextRules.ValidCaptured(state, context.Origin, id, context.SourceGeneration, context.CardNo));
}
