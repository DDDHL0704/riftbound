using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using Riftbound.CardCatalog;
using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed partial record MatchState
{
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal PassDraft? Draft { get; init; }

    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal CompletedDraft? CompletedDraft { get; init; }
}

// Once play starts retain only the allocation. Card faces come from the private
// opening seed when verifying a resumed room without its original command log.
internal sealed record CompletedDraft(ImmutableArray<ImmutableArray<int>> Picks);

internal static class DraftRoom
{
    internal static string? OptionError(MatchSessionOptions options, SealedSetConfiguration configuration)
    {
        if (options.TwoPlayerDraftVersion != PassDraft.Version) return "不支持该轮抽版本。";
        if (options.DeckFormat != OfficialDeckFormat.Sealed || options.SealedBestOf != 3
            || options.EffectiveMode != MatchModes.Sealed || options.SealedPoolOverridesByPlayer is not null
            || options.OpeningRule is not (null or OpeningRules.Standard) || options.MatchmakingDecks is not null
            || options.AllowLegacyReadyWithoutDeck || !options.HideSubmittedDeckIdentities)
            return "轮抽只支持标准开局、全新卡池的三局两胜现开房。";
        if (options.SealedPacks is not null || options.DraftSets is not { Count: PassDraft.Rounds } sets
            || sets.Any(code => !configuration.TryGet(code, out var set) || !set.Enabled || code != set.SetCode
                || options.SealedSetCode is not null && code != options.SealedSetCode))
            return "请选一个已开放系列，或按顺序指定四包。";
        return null;
    }

    internal static MatchState Seat(MatchState state, OfficialCardCatalog catalog)
    {
        if (state.Seats.Count == 2)
            return state with { Draft = state.Draft! with { HandStartTick = state.Tick } };
        var options = state.SessionOptions!;
        var draft = PassDraft.Deal(catalog, state.Seed, options.DraftSets!, state.Tick, options.SealedConfiguration!);
        if (!draft.Playable(PassDeck.Current.StandaloneMain))
            throw new MatchSessionException(ErrorCodes.DraftPoolUnplayable, "本桌无法保证组出合法主牌，请重新建房。");
        return state with { Draft = draft };
    }

    private static int Index(string seat) => seat == "P1" ? 0 : 1;

    internal static DraftDto? ViewFor(MatchState state, string? viewer)
    {
        if (state.Draft is not { } draft || state.Seats.Count != 2
            || viewer is null || !state.Seats.TryGetValue(viewer, out var seat)) return null;
        var i = Index(seat);
        var sets = state.SessionOptions!.DraftSets!;
        var hand = draft.Hand(i).Select((slot, j) => new DraftCardDto(draft.CopyId(j), draft.Cards[slot].CardNo,
            sets[draft.Round - 1], draft.Cards[slot].Foil)).ToArray();
        var picked = draft.Picks[i].Select((slot, j) => new DraftPickedCardDto(draft.Cards[slot].CardNo,
            sets[j / PassDraft.PackSize], draft.Cards[slot].Foil)).ToArray();
        var size = PassDeck.Current.Count(picked.Select(c => c.CardNo), false);
        return new(draft.Round, draft.InPack, draft.Number, PassDraft.PerSeat, draft.Confirmed(i),
            draft.Confirmed(1 - i), size.MaxMainDeckCount, hand, picked);
    }

    private static string PromptId(MatchState state, PassDraft draft, string seat) =>
        FormattableString.Invariant($"{state.RoomId}:{seat}:{draft.Number}:{draft.HandStartTick}");

    internal static IReadOnlyDictionary<string, ActionPromptDto> Prompts(MatchState state, PassDraft draft) =>
        state.Seats.ToDictionary(entry => entry.Key, entry =>
        {
            var seat = Index(entry.Value);
            var active = !draft.Confirmed(seat);
            var action = active ? CommandTypes.DraftPick : "WAIT";
            var message = active ? $"第 {draft.Number} / {PassDraft.PerSeat} 手，请选 1 张" : "已确认，等待对方选牌";
            var sources = active ? draft.Hand(seat).Select((slot, j) =>
                new ActionPromptChoiceDto(draft.CopyId(j), draft.Cards[slot].CardNo)).ToArray() : null;
            return new ActionPromptDto(entry.Key, active, message, [action],
                PromptId(state, draft, entry.Value), state.Tick,
                [new(action, active ? "选牌" : "等待", active, message, sources)]);
        }, StringComparer.Ordinal);

    internal static ResolutionResult Pick(MatchState state, string playerId, DraftPickCommand command, JsonElement? raw)
    {
        if (state.Status != MatchStatuses.Seating || state.Seats.Count != 2 || state.Draft is not { } draft)
            return ResolutionResult.Rejected(state, "当前不能选牌。", ErrorCodes.PhaseNotAllowed);
        if (raw is not { } input) return ResolutionResult.Rejected(state, "缺少选牌提示。", ErrorCodes.InvalidPayload);
        var seat = state.Seats[playerId];
        // The other seat's confirmation advances the room tick without changing
        // this hand. Never relax prompt freshness outside DRAFT_PICK.
        var tick = input.GetProperty("snapshotTick").GetInt64();
        if (command.PickNumber != draft.Number || !input.GetProperty("promptId").ValueEquals(PromptId(state, draft, seat))
            || tick < draft.HandStartTick || tick > state.Tick)
            return ResolutionResult.Rejected(state, "请按最新选牌提示操作。", ErrorCodes.PromptExpired);
        if (draft.Confirmed(Index(seat)))
            return ResolutionResult.Rejected(state, "本手已确认。", ErrorCodes.PhaseNotAllowed);
        if (draft.Confirm(Index(seat), command.CopyId, state.Tick + 1) is not { } picked)
            return ResolutionResult.Rejected(state, "这张牌当前不可选", ErrorCodes.InvalidTarget);

        var events = new List<GameEvent>
        {
            new("DRAFT_PICKED", "已确认选牌", new Dictionary<string, object?>
                { ["pickNumber"] = command.PickNumber, ["seat"] = seat })
        };
        var next = state with { Tick = state.Tick + 1, Draft = picked };
        if (picked.Complete)
        {
            next = next with
            {
                Draft = null, CompletedDraft = new(picked.Picks),
                PlayerSealedPools = state.Seats.ToImmutableSortedDictionary(entry => entry.Key,
                    entry => Pool(picked, entry.Value, state.SessionOptions!), StringComparer.Ordinal)
            };
            events.Add(new("DRAFT_COMPLETED", "轮抽结束，双方卡池已确定", new Dictionary<string, object?>()));
        }
        return new(true, null, next, events, ResolutionResult.BuildSnapshots(next), ResolutionResult.BuildPrompts(next));
    }

    private static SealedPoolGeneration Pool(PassDraft draft, string seat, MatchSessionOptions options)
    {
        var counts = draft.Picks[Index(seat)].Select(slot => draft.Cards[slot].CardNo)
            .CountBy(no => no, StringComparer.Ordinal).ToImmutableSortedDictionary(StringComparer.Ordinal);
        var configuration = options.SealedConfiguration!;
        return new(options.SealedSetCode ?? string.Empty, string.Empty, configuration.Version, configuration.Sha256,
            PassDraft.Version, [], counts);
    }

    internal static IReadOnlyList<string> Validate(MatchState state)
    {
        if (state.Seats.Count == 0)
            return state.Draft is null && state.CompletedDraft is null && state.PlayerSealedPools is null
                ? [] : ["empty draft room contains cards"];
        var options = state.SessionOptions!;
        var catalog = OfficialCardCatalog.LoadRuntimeAsync().GetAwaiter().GetResult();
        var opening = PassDraft.Deal(catalog, state.Seed, options.DraftSets!, 0, options.SealedConfiguration!);
        if (state.Draft is { } draft)
        {
            if (state.CompletedDraft is not null || state.PlayerSealedPools is not null
                || state.Status != MatchStatuses.Seating || state.PlayerDecklists.Count != 0 || state.ReadyPlayerIds.Count != 0
                || state.Seats.Count == 2 && state.SeriesState?.Games is not [{ FirstPlayerId: null, Started: false }])
                return ["draft room has advanced before picking is complete"];
            if (draft.Cards.IsDefault || !draft.Cards.SequenceEqual(opening.Cards)
                || !PassDraft.ValidPicks(draft.Picks) || draft.Complete
                || state.Seats.Count == 1 && draft.Picks.Any(p => p.Length != 0)
                || draft.HandStartTick <= 0 || draft.HandStartTick > state.Tick)
                return ["draft cards or picks disagree with the opening"];
            return [];
        }

        if (state.CompletedDraft is not { } done || state.Seats.Count != 2 || state.PlayerSealedPools is not { Count: 2 } pools
            || !PassDraft.ValidPicks(done.Picks) || done.Picks.Any(p => p.Length != PassDraft.PerSeat))
            return ["completed draft disagrees with the opening"];
        var final = opening with { Picks = done.Picks };
        foreach (var (player, seat) in state.Seats)
        {
            var expected = Pool(final, seat, options);
            if (!pools.TryGetValue(player, out var pool)
                || MatchStateHasher.HashValue(pool) != MatchStateHasher.HashValue(expected))
                return ["draft pool disagrees with selected copies"];
            if (state.PlayerDecklists.TryGetValue(player, out var deck)
                && (deck is null || !OfficialDeckValidator.Validate(deck, catalog, OfficialDeckFormat.Sealed,
                    SealedRoomPools.DeckContext(options, expected)).IsValid))
                return ["submitted deck is invalid for its draft pool"];
        }
        return [];
    }
}
