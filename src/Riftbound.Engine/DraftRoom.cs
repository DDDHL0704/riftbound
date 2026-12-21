using System.Collections.Immutable;
using System.Text.Json.Serialization;
using Riftbound.CardCatalog;
using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed partial record MatchState
{
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal TwoPlayerDraft? Draft { get; init; }

    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal CompletedDraft? CompletedDraft { get; init; }
}

// The full pack faces and unpicked copies are not needed in any gameplay checkpoint.
internal sealed record CompletedDraft(string FirstPickSeat, ImmutableArray<string> Picks, ImmutableArray<string> CardNos)
{
    public SealedPoolGeneration PoolFor(string seat, string? setCode)
    {
        var counts = CardNos.Where((_, index) => TwoPlayerDraft.SeatAt(FirstPickSeat, index + 1) == seat)
            .CountBy(no => no, StringComparer.Ordinal).ToImmutableSortedDictionary(StringComparer.Ordinal);
        return new(setCode ?? string.Empty, string.Empty, SealedSetCatalog.Version, SealedSetCatalog.Sha256,
            TwoPlayerDraft.Version, [], counts);
    }
}

internal static class DraftRoom
{
    internal static MatchState Seat(MatchState state, OfficialCardCatalog catalog) =>
        state.Seats.Count == 1
            ? state with { Draft = TwoPlayerDraft.Create(catalog, state.Seed, state.SessionOptions!) }
            : state;

    internal static DraftDto? ViewFor(MatchState state, string? viewer)
    {
        if (state.Draft is not { ActiveSeat: { } active } draft || state.Seats.Count != 2
            || viewer is null || !state.Seats.ContainsKey(viewer)) return null;
        var picks = draft.Picks.Select((id, index) => new DraftPickDto(index + 1, draft.SeatAt(index + 1), id)).ToArray();
        return new(draft.FirstPickSeat, active, picks.Length + 1, TwoPlayerDraft.PicksPerPlayer, draft.Cards, picks,
            draft.LegalCopyIds.Count + picks.Length < draft.Cards.Length ? TwoPlayerDraft.BlockedPickMessage : null);
    }

    internal static IReadOnlyDictionary<string, ActionPromptDto> Prompts(MatchState state, TwoPlayerDraft draft)
    {
        var number = draft.Picks.Length + 1;
        var again = number > 1 && draft.SeatAt(number - 1) == draft.ActiveSeat;
        var reason = $"第 {number} / {TwoPlayerDraft.TotalPicks} 选，{(again ? "仍" : "")}由你选 1 张";
        // A copy is a pack slot, not a game object. Keep pack order and do not
        // generate battlefield object contexts for every available slot.
        var sources = draft.Cards.Where(card => draft.LegalCopyIds.Contains(card.CopyId))
            .Select(card => new ActionPromptChoiceDto(card.CopyId, card.CardNo)).ToArray();
        return state.Seats.ToDictionary(entry => entry.Key, entry =>
        {
            var active = entry.Value == draft.ActiveSeat;
            var action = active ? CommandTypes.DraftPick : "WAIT";
            var message = active ? reason : "等待对方选牌";
            return new ActionPromptDto(entry.Key, active, message, [action],
                ActionPromptBuilder.PromptIdFor(state, entry.Key, [action]), state.Tick,
                [new(action, active ? "选牌" : "等待", active, message, active ? sources : null)]);
        }, StringComparer.Ordinal);
    }

    internal static ResolutionResult Pick(MatchState state, string playerId, DraftPickCommand command)
    {
        if (state.Status != MatchStatuses.Seating || state.Seats.Count != 2 || state.Draft is not { } draft)
            return ResolutionResult.Rejected(state, "当前不能执行此操作", ErrorCodes.PhaseNotAllowed);
        if (command.PickNumber < 1 || string.IsNullOrWhiteSpace(command.CopyId))
            return ResolutionResult.Rejected(state, "请检查选牌参数", ErrorCodes.InvalidPayload);
        var seat = state.Seats[playerId];
        if (draft.TryPick(seat, command.PickNumber, command.CopyId, out var picked) is { } error)
            return ResolutionResult.Rejected(state, error.Message, error.Code);

        var card = draft.Cards.First(card => card.CopyId == command.CopyId);
        var events = new List<GameEvent>
        {
            new("DRAFT_PICKED", "已选取一张牌", new Dictionary<string, object?>
            {
                ["pickNumber"] = command.PickNumber, ["seat"] = seat, ["copyId"] = card.CopyId, ["cardNo"] = card.CardNo
            })
        };
        var next = state with { Tick = state.Tick + 1, Draft = picked };
        if (picked.ActiveSeat is null)
        {
            // Install both pools in this command, before deriving either player's next view.
            var byId = picked.Cards.ToDictionary(item => item.CopyId, item => item.CardNo, StringComparer.Ordinal);
            var completed = new CompletedDraft(picked.FirstPickSeat, picked.Picks,
                picked.Picks.Select(id => byId[id]).ToImmutableArray());
            next = next with
            {
                Draft = null, CompletedDraft = completed,
                PlayerSealedPools = state.Seats.ToImmutableSortedDictionary(entry => entry.Key,
                    entry => completed.PoolFor(entry.Value, state.SessionOptions!.SealedSetCode), StringComparer.Ordinal)
            };
            events.Add(new("DRAFT_COMPLETED", "轮抽结束，双方卡池已确定", new Dictionary<string, object?>()));
        }
        return new(true, null, next, events, ResolutionResult.BuildSnapshots(next), ResolutionResult.BuildPrompts(next));
    }

    internal static IReadOnlyList<string> Validate(MatchState state)
    {
        if (state.Seats.Count == 0)
            return state.Draft is null && state.CompletedDraft is null && state.PlayerSealedPools is null
                ? [] : ["empty draft room contains cards"];
        var options = state.SessionOptions!;
        var sets = (options.SealedPacks ?? [new SealedPackChoiceDto(options.SealedSetCode!, TwoPlayerDraft.DefaultPackCount)])
            .SelectMany(choice => Enumerable.Repeat(choice.SetCode, choice.Count)).ToArray();
        var slots = new Dictionary<string, (string SetCode, bool Foil)>(StringComparer.Ordinal);
        for (var pack = 0; pack < sets.Length; pack++)
        {
            if (!SealedSetCatalog.TryGet(sets[pack], out var set)) return ["unknown draft set"];
            var ordinary = set.Booster.CommonSlots + set.Booster.UncommonSlots;
            for (var slot = 1; slot <= ordinary + set.Booster.RareSlots + set.Booster.FoilSlots; slot++)
                slots.Add(FormattableString.Invariant($"p{pack + 1:D2}-s{slot:D2}"), (set.SetCode, slot > ordinary));
        }

        bool ValidCard(string id, string no) => !string.IsNullOrEmpty(id) && !string.IsNullOrEmpty(no)
            && slots.TryGetValue(id, out var slot) && SealedSetCatalog.TryGet(slot.SetCode, out var set)
            && SealedRoomPools.IsCardNoInSet(no, set);
        if (state.Draft is { } draft)
        {
            if (state.CompletedDraft is not null || state.PlayerSealedPools is not null
                || state.Status != MatchStatuses.Seating || state.PlayerDecklists.Count != 0 || state.ReadyPlayerIds.Count != 0
                || state.Seats.Count == 1 && draft.Picks.Length != 0
                || state.Seats.Count == 2 && state.SeriesState?.Games is not [{ FirstPlayerId: null, Started: false }])
                return ["draft room has advanced before picking is complete"];
            if (draft.FirstPickSeat is not ("P1" or "P2") || draft.Picks.Length >= TwoPlayerDraft.TotalPicks
                || !draft.Cards.Select(card => card.CopyId).SequenceEqual(slots.Keys)
                || draft.Cards.Any(card => !ValidCard(card.CopyId, card.CardNo) || slots[card.CopyId] != (card.SetCode, card.Foil))
                || draft.Picks.Distinct().Count() != draft.Picks.Length || draft.Picks.Any(id => !slots.ContainsKey(id))
                || draft.LegalCopyIds.Count == 0)
                return ["invalid draft cards or picks"];
            return [];
        }

        if (state.CompletedDraft is not { } done || state.Seats.Count != 2 || state.PlayerSealedPools is not { Count: 2 } pools
            || done.FirstPickSeat is not ("P1" or "P2") || done.Picks.IsDefault || done.CardNos.IsDefault
            || done.Picks.Length != TwoPlayerDraft.TotalPicks
            || done.CardNos.Length != done.Picks.Length || done.Picks.Distinct().Count() != done.Picks.Length
            || !done.Picks.Zip(done.CardNos, ValidCard).All(valid => valid))
            return ["invalid completed draft"];
        foreach (var (player, seat) in state.Seats)
            if (!pools.TryGetValue(player, out var pool)
                || MatchStateHasher.HashValue(pool) != MatchStateHasher.HashValue(done.PoolFor(seat, options.SealedSetCode)))
                return ["draft pool disagrees with selected copies"];
        return [];
    }
}
