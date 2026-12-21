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
    public static CompletedDraft From(TwoPlayerDraft draft)
    {
        var byId = draft.Cards.ToDictionary(card => card.CopyId, card => card.CardNo, StringComparer.Ordinal);
        return new(draft.FirstPickSeat, draft.Picks, draft.Picks.Select(id => byId[id]).ToImmutableArray());
    }

    internal bool MatchesOpening(TwoPlayerDraft opening) =>
        FirstPickSeat == opening.FirstPickSeat && !Picks.IsDefault && !CardNos.IsDefault
        && Picks.Length == TwoPlayerDraft.TotalPicks && opening.ReplayPicks(Picks) is { } final
        && CardNos.SequenceEqual(From(final).CardNos);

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
            var completed = CompletedDraft.From(picked);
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
        // A resumed room starts at a copied checkpoint and has no earlier commands
        // to audit. Recover the physical slots from the original seed and pack order.
        var catalog = OfficialCardCatalog.LoadRuntimeAsync().GetAwaiter().GetResult();
        TwoPlayerDraft opening;
        try { opening = TwoPlayerDraft.Create(catalog, state.Seed, options); }
        catch (MatchSessionException exception) when (exception.Code == ErrorCodes.DraftPoolUnplayable)
        {
            return ["draft opening cannot be reconstructed"];
        }

        if (state.Draft is { } draft)
        {
            if (state.CompletedDraft is not null || state.PlayerSealedPools is not null
                || state.Status != MatchStatuses.Seating || state.PlayerDecklists.Count != 0 || state.ReadyPlayerIds.Count != 0
                || state.Seats.Count == 1 && draft.Picks.Length != 0
                || state.Seats.Count == 2 && state.SeriesState?.Games is not [{ FirstPlayerId: null, Started: false }])
                return ["draft room has advanced before picking is complete"];
            if (draft.FirstPickSeat != opening.FirstPickSeat || !draft.Cards.SequenceEqual(opening.Cards)
                || draft.Picks.Length >= TwoPlayerDraft.TotalPicks || opening.ReplayPicks(draft.Picks) is not { } replayed
                || !draft.LegalCopyIds.SetEquals(replayed.LegalCopyIds))
                return ["draft cards, picks or candidates disagree with the opening"];
            return [];
        }

        if (state.CompletedDraft is not { } done || state.Seats.Count != 2 || state.PlayerSealedPools is not { Count: 2 } pools
            || !done.MatchesOpening(opening))
            return ["completed draft disagrees with the opening"];
        foreach (var (player, seat) in state.Seats)
        {
            var expected = done.PoolFor(seat, options.SealedSetCode);
            if (!pools.TryGetValue(player, out var pool)
                || MatchStateHasher.HashValue(pool) != MatchStateHasher.HashValue(expected))
                return ["draft pool disagrees with selected copies"];
            if (state.PlayerDecklists.TryGetValue(player, out var deck)
                && (deck is null || !OfficialDeckValidator.Validate(deck, catalog, OfficialDeckFormat.Sealed,
                    new(expected.Pool, options.SealedBestOf)).IsValid))
                return ["submitted deck is invalid for its draft pool"];
        }
        return [];
    }
}
