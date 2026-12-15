using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed partial class GameHubJoinTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TournamentRoomLocksRegistrationAndRecordsOneResultWithoutLadderPoints(bool bestOfThree)
    {
        var journal = new TournamentRoomJournal();
        var run = await CreateTournamentRoom(bestOfThree, journal);
        var session = run.Session;
        var roomId = session.RoomId;
        var results = new InMemoryMatchResultStore();
        var players = session.Players;
        var player = players[0];
        var opponent = players[1];
        var room = new TournamentRoomService(run.Store, run.Registry);
        Assert.Same(session, await room.OpenConstructedAsync(run.TournamentId, run.PairingId, 1, default));
        Assert.Equal(2, journal.Entries.Count);
        var rejected = await Assert.ThrowsAsync<MatchSessionException>(() => session.EnsurePlayerAsync("visitor", default).AsTask());
        Assert.Equal(ErrorCodes.PlayerNotInRoom, rejected.Code);
        var seed = await Assert.ThrowsAsync<MatchSessionException>(() =>
            session.SeedScenarioAsync(player, "seed", "test", null, default).AsTask());
        Assert.Equal(ErrorCodes.UnsupportedCommand, seed.Code);
        Assert.Equal(MatchModes.Tournament, session.SnapshotFor(player).Mode);
        Assert.Equal(run.Deck.MainDeck, session.SnapshotFor(player).QueuedDeck!.MainDeck);
        var spectator = ResolutionResult.BuildSpectatorSnapshot(journal.Entries[^1].AuthoritativeState);
        Assert.Null(spectator.QueuedDeck);
        Assert.Null(spectator.OpeningSetup?.OwnDeck);

        var hubs = players.ToDictionary(handle => handle, handle => CreateHub(new RecordingHubClients(),
            new RecordingGroupManager(), "tournament-" + handle, run.Registry, matchResultStore: results, authenticatedHandle: handle));
        foreach (var (handle, hub) in hubs)
            await hub.JoinRoom(roomId, handle);

        async Task<CommandReceiptDto> Submit(string handle, string id, GameCommand command) =>
            await hubs[handle].SubmitIntent(roomId, handle, id, CityRaw(command));

        var incoming = run.Reserve[0];
        var outgoing = run.Deck.MainDeck[1];
        var swapped = run.Deck with { MainDeck = [run.Deck.MainDeck[0], incoming, .. run.Deck.MainDeck.Skip(2)] };
        var swappedReserve = run.Reserve.Skip(1).Append(outgoing).ToArray();
        for (var game = 1; game <= (bestOfThree ? 2 : 1); game++)
        {
            if (bestOfThree)
            {
                var chooser = session.SnapshotFor(player).Series!.PlayOrderChooserPlayerId!;
                Assert.True((await Submit(chooser, $"order-{game}", new ChoosePlayOrderCommand(true))).Accepted);
                foreach (var handle in players)
                    Assert.True((await Submit(handle, $"field-{game}", new ChooseSeriesBattlefieldCommand(run.Deck.Battlefields[game - 1]))).Accepted);
            }
            if (game == 1)
            {
                var attempt = await Submit(player, "replace-registration", CityCommand(swapped, swappedReserve));
                Assert.False(attempt.Accepted);
                Assert.Equal(bestOfThree ? ErrorCodes.InvalidDeck : ErrorCodes.DeckLocked, attempt.ErrorCode);
            }
            else
            {
                Assert.False((await Submit(player, "change-pool", CityCommand(swapped, run.Reserve))).Accepted);
                Assert.True((await Submit(player, "exchange-sideboard", CityCommand(swapped, swappedReserve))).Accepted);
                Assert.Equal(run.Deck.MainDeck, session.SnapshotFor(player).QueuedDeck!.MainDeck);
                Assert.Equal(swapped.MainDeck, session.SnapshotFor(player).OpeningSetup!.OwnDeck!.MainDeck);
                Assert.Equal(run.Deck.MainDeck, session.SnapshotFor(opponent).OpeningSetup!.OwnDeck!.MainDeck);
                Assert.DoesNotContain(incoming, JsonSerializer.Serialize(
                    ResolutionResult.BuildSpectatorSnapshot(journal.Entries[^1].AuthoritativeState), CityJson));
            }
            foreach (var handle in players)
                Assert.True((await Submit(handle, $"ready-{game}", new ReadyCommand())).Accepted);
            Assert.True((await Submit(opponent, $"surrender-{game}", new SurrenderCommand())).Accepted);
            if (bestOfThree && game == 1)
                Assert.Null(await results.GetMatchResultAsync(roomId, default));
        }
        var saved = Assert.IsType<MatchResultRecord>(await results.GetMatchResultAsync(roomId, default));
        Assert.Equal(player, saved.WinnerPlayerId);
        Assert.Equal(MatchModes.Tournament, saved.Mode);
        if (bestOfThree) Assert.Equal(2, Assert.Single(saved.Players, entry => entry.Won).Score);
        Assert.True((await Submit(opponent, bestOfThree ? "surrender-2" : "surrender-1", new SurrenderCommand())).Accepted);
        Assert.Equal(saved, await results.GetMatchResultAsync(roomId, default));
        Assert.Equal(1, (await results.GetPlayerMatchStatsAsync(player, default)).TotalMatches);
        Assert.Empty((await results.GetLadderAsync(LadderRules.SeasonAt(saved.FinishedAtUtc), 10, null, default)).Entries);
        await RecoverTournamentRoom(run, journal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TournamentRoomForfeitIsReplayableAndRetainsCompletedGameScores(bool bestOfThree)
    {
        var journal = new TournamentRoomJournal();
        var run = await CreateTournamentRoom(bestOfThree, journal);
        var session = run.Session;
        var winner = session.Players[0];
        var loser = session.Players[1];
        var results = new InMemoryMatchResultStore();
        var adjudicator = new MatchTournamentAdjudicationService(results);
        if (bestOfThree)
        {
            var chooser = session.SnapshotFor(winner).Series!.PlayOrderChooserPlayerId!;
            var order = new ChoosePlayOrderCommand(true);
            Assert.True((await session.SubmitAsync(chooser, "order", order, CityRaw(order), default)).Accepted);
            foreach (var handle in session.Players)
            {
                var field = new ChooseSeriesBattlefieldCommand(run.Deck.Battlefields[0]);
                Assert.True((await session.SubmitAsync(handle, "field", field, CityRaw(field), default)).Accepted);
                Assert.True((await session.ReadyAsync(handle, "ready", CityRaw(new ReadyCommand()), default)).Accepted);
            }
            var surrender = new SurrenderCommand();
            Assert.True((await session.SubmitAsync(winner, "surrender", surrender, CityRaw(surrender), default)).Accepted);
        }

        var decision = new TournamentGameLossDecision(bestOfThree ? 2 : 1, loser, ForfeitReason: TournamentResultReason.Withdrawal);
        var applied = await adjudicator.ApplyGameLossAsync(Assert.IsType<MatchSession>(session), "withdrawal", decision, default);
        Assert.True(applied.Accepted, applied.ErrorMessage);
        Assert.Equal(winner, applied.State.WinnerPlayerId);
        var saved = Assert.IsType<MatchResultRecord>(await results.GetMatchResultAsync(session.RoomId, default));
        Assert.Equal("TOURNAMENT_WITHDRAWAL", saved.FinishReason);
        Assert.Equal(0, Assert.Single(saved.Players, player => player.Won).Score);
        Assert.Equal(bestOfThree ? 1 : 0, Assert.Single(saved.Players, player => !player.Won).Score);
        var cold = await RecoverTournamentRoom(run, journal);
        var retried = await adjudicator.ApplyGameLossAsync(cold, "withdrawal", decision, default);
        Assert.True(retried.IsDuplicate);
        Assert.Equal(saved, await results.GetMatchResultAsync(session.RoomId, default));
    }

    private static async Task<TournamentRoomRun> CreateTournamentRoom(bool bestOfThree, TournamentRoomJournal journal)
    {
        var accounts = new InMemoryPlayerIdentityStore();
        var decks = new InMemoryAccountDeckStore();
        var store = new InMemoryTournamentStore();
        var clock = TimeProvider.System;
        var tournament = new TournamentService(store, accounts, decks, clock);
        var handles = new[] { "alice", "bob", "cathy", "david" };
        foreach (var handle in handles)
            Assert.Equal(PlayerIdentityStatus.Registered, await accounts.RegisterAsync(handle, "test-hash", default));
        var state = await tournament.CreateAsync(handles[0], new("构筑测试", TournamentFormat.Swiss,
            bestOfThree ? TournamentGameFormat.ConstructedBestOfThree : TournamentGameFormat.Constructed, 4), default);
        var (deck, reserve) = await CityDeck();
        var saved = new DeckDto("registration", "报名卡组", deck.LegendCardNo, deck.ChampionCardNo, deck.Battlefields,
            deck.RuneDeck, deck.MainDeck, reserve, deck.AdditionalLegendCardNos);
        foreach (var handle in handles)
        {
            Assert.True((await decks.SaveAsync(handle, [saved], clock.GetUtcNow(), default)).Accepted);
            await tournament.RegisterAsync(state.Id, handle, saved.Id, default);
            Assert.True((await decks.SaveAsync(handle, [saved with { Sideboard = [] }], clock.GetUtcNow(), default)).Accepted);
        }
        state = await tournament.StartAsync(state.Id, handles[0], default);
        var pairingId = state.Pairings[0].Id;
        await tournament.SaveRoomAsync(state.Id, new(pairingId, 1, "RB-TOUR-TEST"), default);
        var registry = new InMemoryMatchSessionRegistry(new CoreRuleEngine(), journal);
        var rooms = new TournamentRoomService(store, registry);
        var opened = await Task.WhenAll(rooms.OpenConstructedAsync(state.Id, pairingId, 1, default).AsTask(),
            rooms.OpenConstructedAsync(state.Id, pairingId, 1, default).AsTask());
        Assert.Same(opened[0], opened[1]);
        return new(store, registry, state.Id, pairingId, opened[0], deck, reserve);
    }

    private static async Task<MatchSession> RecoverTournamentRoom(TournamentRoomRun run, TournamentRoomJournal journal)
    {
        var first = journal.Entries[0];
        var last = journal.Entries[^1];
        var commands = journal.Entries.Select(entry => new RecoveredCommand(entry.PlayerId, entry.ClientIntentId,
            entry.CommandType, entry.RawCommand, entry.StartedTick, entry.CompletedTick, entry.StartedEventSequence,
            entry.CompletedEventSequence, entry.Accepted, entry.ErrorMessage) { ErrorCode = entry.ErrorCode, TypedCommand = entry.TypedCommand }).ToArray();
        var events = journal.Entries.SelectMany(entry => entry.Events.Select((item, index) =>
            new RecoveredEvent(entry.StartedEventSequence + index + 1, entry.CompletedTick, index, item))).ToArray();
        var views = last.Snapshots.ToDictionary(view => view.Key, view => new RecoveredPlayerView(view.Key, last.CompletedTick,
            last.CompletedEventSequence, view.Value, last.CompletedTick, last.CompletedEventSequence, last.Prompts[view.Key]));
        var opening = MatchState.Create(last.RoomId) with { Seed = first.OpeningSeed, SessionOptions = last.AuthoritativeState.SessionOptions };
        var frame = new MatchRecoveryFrame(last.RoomId, last.CompletedTick, last.CompletedEventSequence, commands, events,
            views, [], last.AuthoritativeState, opening) { OpeningSeed = first.OpeningSeed };
        frame = JsonSerializer.Deserialize<MatchRecoveryFrame>(JsonSerializer.Serialize(frame, CityJson), CityJson)!;
        var engine = new CoreRuleEngine();
        Assert.Empty(await MatchActionLogReplayer.ValidateRecoveryFrameAsync(frame, engine, default));
        var registry = new InMemoryMatchSessionRegistry(engine, journal, new CityRecovery(frame));
        var cold = Assert.IsType<MatchSession>(await new TournamentRoomService(run.Store, registry)
            .OpenConstructedAsync(run.TournamentId, run.PairingId, 1, default));
        Assert.Equal(run.Session.Status, cold.Status);
        Assert.Equal(last.CompletedEventSequence, cold.EventSequence);
        Assert.Equal(run.Session.Players, cold.Players);
        return cold;
    }

    private sealed record TournamentRoomRun(InMemoryTournamentStore Store, InMemoryMatchSessionRegistry Registry, Guid TournamentId,
        TournamentPairingId PairingId, IMatchSession Session, OfficialDecklist Deck, string[] Reserve);

    private sealed class TournamentRoomJournal : IMatchRoomSeatJournal
    {
        public List<MatchJournalEntry> Entries { get; } = [];

        public ValueTask RecordAsync(MatchJournalEntry entry, CancellationToken cancellationToken)
        {
            Entries.Add(entry);
            return ValueTask.CompletedTask;
        }

        public ValueTask RecordRoomSeatAsync(MatchJournalEntry entry, string reconnectTokenHash,
            CancellationToken cancellationToken) => RecordAsync(entry, cancellationToken);

        public ValueTask RecordRoomSeatsAsync(IReadOnlyList<RoomSeatWrite> seats, CancellationToken cancellationToken)
        {
            Entries.AddRange(seats.Select(seat => seat.Entry));
            return ValueTask.CompletedTask;
        }
    }
}
