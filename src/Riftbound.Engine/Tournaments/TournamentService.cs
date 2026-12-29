using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
using Riftbound.CardCatalog;
using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed class TournamentService(
    ITournamentStore store, IPlayerIdentityStore accounts, IAccountDeckStore decks, TimeProvider clock)
{
    public async ValueTask<TournamentState> CreateAsync(string organizer, TournamentSettings settings, CancellationToken cancellationToken)
    {
        organizer = await RequireAccountAsync(organizer, cancellationToken).ConfigureAwait(false);
        var title = settings.Title?.Trim() ?? "";
        if (title.Length is < 1 or > 80 || settings.Capacity is < 4 or > 16
            || !Enum.IsDefined(settings.Format) || !Enum.IsDefined(settings.GameFormat))
            throw new TournamentException(TournamentError.InvalidInput, "比赛名称、赛制或人数上限无效。");

        var setCode = settings.SealedSetCode;
        if (settings.GameFormat == TournamentGameFormat.Sealed)
        {
            if (!SealedSetCatalog.TryGet(setCode, out var set) || !set.Enabled)
                throw new TournamentException(TournamentError.InvalidInput, "请选择已开放的现开系列。");
            setCode = set.SetCode;
        }
        else if (setCode is not null)
            throw new TournamentException(TournamentError.InvalidInput, "构筑比赛无需指定现开系列。");

        return await store.CreateAsync(new(Guid.NewGuid(), organizer, settings with
        {
            Title = title, SealedSetCode = setCode,
            SealedConfigurationVersion = setCode is null ? null : SealedSetCatalog.Version
        },
            clock.GetUtcNow(), TournamentStatus.Registration, 0, null, 0, null, [], [], [], [], []),
            cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<TournamentState> RegisterAsync(
        Guid id, string handle, string? deckId, CancellationToken cancellationToken)
    {
        handle = await RequireAccountAsync(handle, cancellationToken).ConfigureAwait(false);
        deckId = deckId?.Trim();
        var initial = await store.FindAsync(id, cancellationToken).ConfigureAwait(false)
            ?? throw new TournamentException(TournamentError.NotFound, "找不到比赛。");
        if (FindRegistration(initial) is { } previous)
            return RequireSameDeck(initial, previous);

        DeckDto? deck = null;
        if (initial.Settings.GameFormat == TournamentGameFormat.Sealed)
        {
            if (deckId is not null)
                throw new TournamentException(TournamentError.InvalidInput, "现开比赛使用赛事卡池。");
        }
        else
        {
            deck = deckId is null ? null : await decks.FindAsync(handle, deckId, cancellationToken).ConfigureAwait(false);
            if (deck is null)
                throw new TournamentException(TournamentError.InvalidInput, "请选择自己保存的卡组。");
            var official = new OfficialDecklist(deck.LegendCardNo, deck.ChampionCardNo,
                deck.MainDeck, deck.RuneDeck, deck.Battlefields, deck.AdditionalLegendCardNos);
            var catalog = await OfficialCardCatalog.LoadRuntimeAsync(cancellationToken).ConfigureAwait(false);
            var errors = initial.Settings.GameFormat == TournamentGameFormat.ConstructedBestOfThree || deck.Sideboard.Count > 0
                ? CityOpeningRules.RegisteredSideboardErrors(official, deck.Sideboard, catalog, OfficialDeckFormat.ChinaStandard20260724)
                : OfficialDeckValidator.Validate(official, catalog, OfficialDeckFormat.ChinaStandard20260724).Errors;
            if (errors.Count != 0)
                throw new TournamentException(TournamentError.InvalidInput, string.Join(" ", errors));
            deck = deck with
            {
                MainDeck = deck.MainDeck.ToImmutableArray(), RuneDeck = deck.RuneDeck.ToImmutableArray(),
                Battlefields = deck.Battlefields.ToImmutableArray(), Sideboard = deck.Sideboard.ToImmutableArray(),
                AdditionalLegendCardNos = deck.AdditionalLegendCardNos is null
                    ? null : deck.AdditionalLegendCardNos.ToImmutableArray()
            };
        }

        var entry = new TournamentEntry(Guid.NewGuid(), handle, clock.GetUtcNow(), deck);
        return await store.UpdateAsync(id, state =>
        {
            if (FindRegistration(state) is { } registered) return RequireSameDeck(state, registered);
            if (state.Status != TournamentStatus.Registration)
                throw new TournamentException(TournamentError.RegistrationClosed, "比赛已截止报名。");
            if (state.Entries.Count(item => item.WithdrawnAt is null) >= state.Settings.Capacity)
                throw new TournamentException(TournamentError.Full, "比赛报名人数已满。");
            return state with { Entries = state.Entries.Add(entry) };
        }, cancellationToken, registeringHandle: handle).ConfigureAwait(false);

        TournamentEntry? FindRegistration(TournamentState state) => state.Entries
            .FirstOrDefault(item => item.Handle == handle && item.WithdrawnAt is null);
        TournamentState RequireSameDeck(TournamentState state, TournamentEntry registered)
            => registered.Deck?.Id == deckId
                ? state : throw new TournamentException(TournamentError.AlreadyEnrolled, "报名时锁定的卡组无法更换。");
    }

    public ValueTask<TournamentState> WithdrawAsync(Guid id, string handle, CancellationToken cancellationToken)
    {
        handle = PlayerIdentityService.NormalizeHandle(handle);
        return UpdatePairingsAsync(id, state =>
        {
            if (state.Status == TournamentStatus.Finished)
                throw new TournamentException(TournamentError.InvalidRound, "比赛已结束。");
            var entry = state.Entries.LastOrDefault(item => item.Handle == handle)
                ?? throw new TournamentException(TournamentError.InvalidInput, "你尚未报名此比赛。");
            if (entry.WithdrawnAt is not null) return state;

            var now = clock.GetUtcNow();
            var pairing = state.Status == TournamentStatus.Running
                ? state.Pairings.SingleOrDefault(pair => pair.Id.Round == state.CurrentRound && pair.Contains(entry.Id)
                    && state.Results.All(result => result.PairingId != pair.Id))
                : null;
            if (pairing is not null)
            {
                var opponent = pairing.FirstEntryId == entry.Id ? pairing.SecondEntryId : pairing.FirstEntryId;
                return TournamentRounds.Record(state, pairing.Id,
                    new(TournamentOutcome.Win, opponent, TournamentResultReason.Withdrawal), now);
            }

            return state with { Entries = state.Entries.Replace(entry, entry with { WithdrawnAt = now }) };
        }, cancellationToken);
    }

    public ValueTask<TournamentState> CancelAsync(Guid id, string organizer, CancellationToken cancellationToken)
    {
        organizer = PlayerIdentityService.NormalizeHandle(organizer);
        return store.UpdateAsync(id, state =>
        {
            if (state.Organizer != organizer)
                throw new TournamentException(TournamentError.NotOrganizer, "只有发起人可以取消比赛。");
            if (state.Status == TournamentStatus.Cancelled) return state;
            if (state.Status != TournamentStatus.Registration)
                throw new TournamentException(TournamentError.InvalidRound, "比赛已经开始，不能取消比赛。");

            // Release all registrations in the same write, without adjudicating any games.
            var now = clock.GetUtcNow();
            return state with
            {
                Status = TournamentStatus.Cancelled,
                Entries = state.Entries.Select(entry => entry.WithdrawnAt is null
                    ? entry with { WithdrawnAt = now } : entry).ToImmutableArray()
            };
        }, cancellationToken);
    }

    public ValueTask<TournamentState> StartAsync(Guid id, string organizer, CancellationToken cancellationToken)
    {
        organizer = PlayerIdentityService.NormalizeHandle(organizer);
        var seed = BinaryPrimitives.ReadInt64LittleEndian(RandomNumberGenerator.GetBytes(sizeof(long)));
        return UpdatePairingsAsync(id, state =>
        {
            if (state.Organizer != organizer)
                throw new TournamentException(TournamentError.NotOrganizer, "只有发起人可以开始比赛。");
            return TournamentRounds.Start(state, seed, clock.GetUtcNow());
        }, cancellationToken);
    }

    public ValueTask<TournamentState> RecordResultAsync(
        Guid id, TournamentPairingId pairingId, TournamentDecision decision, CancellationToken cancellationToken)
        => UpdatePairingsAsync(id, state => TournamentRounds.Record(state, pairingId, decision, clock.GetUtcNow()), cancellationToken);

    // Withdrawal and the last result of a round can both create new pairings in the same commit.
    private async ValueTask<TournamentState> UpdatePairingsAsync(Guid id, Func<TournamentState, TournamentState> edit,
        CancellationToken cancellationToken)
    {
        using var pairing = await TournamentQueueRules.BeginPairingAsync(cancellationToken).ConfigureAwait(false);
        return await store.UpdateAsync(id, edit, cancellationToken).ConfigureAwait(false);
    }

    public ValueTask<TournamentState> SaveRoomAsync(Guid id, TournamentRoom room, CancellationToken cancellationToken,
        TournamentRoom? expected = null)
    {
        room = room with { RoomId = RoomIdentifiers.Normalize(room.RoomId) };
        return store.UpdateAsync(id, state =>
        {
            var previous = state.Rooms.SingleOrDefault(item => item.PairingId == room.PairingId && item.Attempt == room.Attempt);
            if (previous == room) return state;
            var pairing = TournamentRounds.RequireOpenPairing(state, room.PairingId);
            if (pairing.FirstEntryId is null || pairing.SecondEntryId is null || room.Attempt <= 0
                || previous != expected
                || previous is { OpenedAt: not null } && previous.RoomId != room.RoomId
                || previous is null && room.Attempt != state.Rooms.Count(item => item.PairingId == room.PairingId) + 1
                || state.Rooms.Any(item => item.RoomId == room.RoomId && item != previous))
                throw new TournamentException(TournamentError.RoomAlreadyReserved, "该对阵的房号或开房次数无效。");

            var rooms = previous is null ? state.Rooms.Add(room) : state.Rooms.Replace(previous, room);
            return state with { Rooms = rooms.OrderBy(item => item.PairingId.Round).ThenBy(item => item.PairingId.Table)
                .ThenBy(item => item.Attempt).ToImmutableArray() };
        }, cancellationToken);
    }

    public static IReadOnlyList<TournamentStanding> Standings(TournamentState state)
        => state.Settings.Format == TournamentFormat.Swiss
            ? TournamentPairingRules.SwissStandings(state)
            : TournamentRounds.EliminationStandings(state);

    private async ValueTask<string> RequireAccountAsync(string handle, CancellationToken cancellationToken)
    {
        handle = PlayerIdentityService.NormalizeHandle(handle);
        if (handle.Length == 0 || !await accounts.IsRegisteredAsync(handle, cancellationToken).ConfigureAwait(false))
            throw new TournamentException(TournamentError.InvalidInput, "需要注册账号。");
        return handle;
    }
}
