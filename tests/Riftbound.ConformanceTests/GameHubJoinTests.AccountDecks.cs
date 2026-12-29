using Riftbound.CardCatalog;
using Riftbound.Api.Hubs;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed partial class GameHubJoinTests
{
    [Fact]
    public async Task AccountDeckHubRequiresRegisteredAccountAndKeepsDecksPrivate()
    {
        var store = new InMemoryAccountDeckStore();
        var guest = DeckHub("guest", store);
        Assert.Equal(ErrorCodes.AccountRequired, (await guest.ListMyDecks()).ErrorCode);
        Assert.Equal(ErrorCodes.AccountRequired, (await guest.SaveDecks([Deck("one")])).ErrorCode);
        Assert.Equal(ErrorCodes.AccountRequired, (await guest.DeleteDeck("one")).ErrorCode);

        var alice = DeckHub("alice", store);
        var bob = DeckHub("bob", store);
        Assert.True((await alice.SaveDecks([Deck("local", "  My list  ")])).Accepted);
        Assert.True((await bob.SaveDecks([Deck("local", "Bob list")])).Accepted);
        Assert.Equal("My list", Assert.Single((await alice.ListMyDecks()).Decks).Name);
        Assert.Equal("Bob list", Assert.Single((await bob.ListMyDecks()).Decks).Name);
        Assert.True((await alice.DeleteDeck("missing")).Accepted);
    }

    [Fact]
    public async Task AccountDeckSavesAllowIncompleteDecksAndReplaceDuplicateIds()
    {
        var store = new InMemoryAccountDeckStore();
        var hub = DeckHub("alice", store);
        var incomplete = Deck("first", "New") with { MainDeck = [], RuneDeck = [], Battlefields = [] };
        var result = await hub.SaveDecks([incomplete]);
        Assert.True(result.Accepted);
        Assert.Empty(Assert.Single(result.Decks).MainDeck);

        var replaced = await hub.SaveDecks([Deck("first", "Before"), Deck("first", "After")]);
        Assert.True(replaced.Accepted);
        Assert.Equal("After", Assert.Single(replaced.Decks).Name);
        var originalUpdatedAt = Assert.Single((await hub.ListMyDecks()).Decks).UpdatedAtUtc;
        Assert.True((await hub.SaveDecks([Deck("first", "After")])).Accepted);
        Assert.Equal(originalUpdatedAt, Assert.Single((await hub.ListMyDecks()).Decks).UpdatedAtUtc);
    }

    [Fact]
    public async Task AccountDeckTimestampIsReadWhileTheAccountOperationIsHeld()
    {
        var registry = new InMemoryMatchSessionRegistry(new PlaceholderRuleEngine(), NoopMatchJournal.Instance);
        var clock = new AccountLockObservingTimeProvider(registry.AccountOperations);
        var store = new InMemoryAccountDeckStore();
        var hub = DeckHub("alice", store, registry, clock: clock);
        var expected = new DateTimeOffset(2026, 12, 13, 8, 0, 0, TimeSpan.Zero);

        var result = await hub.SaveDecks([Deck("timestamp")]);

        Assert.True(result.Accepted);
        Assert.False(clock.CouldAcquireAccountOperationDuringRead);
        Assert.Equal(expected, Assert.Single(result.Decks).UpdatedAtUtc);
    }

    [Fact]
    public async Task AccountDeckLimitRejectsWholeBatchAndQueueLifecycleLocksEdits()
    {
        var store = new InMemoryAccountDeckStore();
        var initial = Enumerable.Range(0, DeckLimits.MaximumDecksPerAccount).Select(index => Deck($"deck-{index}")).ToArray();
        Assert.True((await store.SaveAsync("alice", initial[..100], DateTimeOffset.UtcNow, default)).Accepted);
        Assert.True((await store.SaveAsync("alice", initial[100..], DateTimeOffset.UtcNow, default)).Accepted);
        var result = await store.SaveAsync("alice", [Deck("deck-0", "replacement"), Deck("new")], DateTimeOffset.UtcNow, default);
        Assert.False(result.Accepted);
        Assert.Equal(ErrorCodes.DeckLimit, result.ErrorCode);
        Assert.Equal("Name", Assert.Single(await store.ListAsync("alice", default), deck => deck.Id == "deck-0").Name);

        var registry = new InMemoryMatchSessionRegistry(new PlaceholderRuleEngine(), NoopMatchJournal.Instance);
        var quick = new InMemoryMatchmakingQueue(registry, () => "DECK-QUEUE");
        var alice = DeckHub("alice", store, registry, quick);
        var bob = DeckHub("bob", store, registry, quick);
        Assert.Equal(MatchmakingStates.Queued, (await alice.EnqueueMatchmaking("alice", await QueueDeckAsync())).State);
        Assert.Equal(ErrorCodes.DeckLocked, (await alice.SaveDecks([Deck("deck-0", "blocked")])).ErrorCode);
        Assert.Equal(MatchmakingStates.Matched, (await bob.EnqueueMatchmaking("bob", await QueueDeckAsync())).State);
        Assert.True((await alice.SaveDecks([Deck("deck-0", "after-match")])).Accepted);

        var carol = DeckHub("carol", store, registry, quick);
        Assert.Equal(MatchmakingStates.Queued, (await carol.EnqueueMatchmaking("carol", await QueueDeckAsync())).State);
        Assert.Equal(ErrorCodes.DeckLocked, (await carol.DeleteDeck("deck-0")).ErrorCode);
        Assert.Equal(MatchmakingStates.Cancelled, (await carol.CancelMatchmaking("carol")).State);
        Assert.True((await carol.DeleteDeck("missing")).Accepted);

        var rankedStore = new InMemoryMatchResultStore();
        var ranked = new RankedMatchmakingQueue(registry, rankedStore, TimeProvider.System,
            roomIdFactory: () => "RANKED-DECK-QUEUE");
        Assert.Equal(MatchmakingStates.Queued, (await carol.EnqueueMatchmaking("carol", await QueueDeckAsync())).State);
        Assert.Equal(MatchmakingStates.Cancelled, (await carol.CancelMatchmaking("carol")).State);
        carol = DeckHub("carol", store, registry, quick, ranked);
        Assert.Equal(MatchmakingStates.Queued, (await carol.EnqueueRankedMatchmaking("carol", await QueueDeckAsync())).State);
        var dave = DeckHub("dave", store, registry, quick);
        Assert.Equal(MatchmakingStates.Queued, (await dave.EnqueueMatchmaking("dave", await QueueDeckAsync())).State);
        Assert.Equal(ErrorCodes.DeckLocked, (await carol.SaveDecks([Deck("deck-0", "while-queued")])).ErrorCode);
        Assert.Equal(MatchmakingStates.Cancelled, (await carol.CancelRankedMatchmaking("carol")).State);
        Assert.True((await carol.SaveDecks([Deck("deck-0", "unlocked")])).Accepted);
    }

    [Fact]
    public async Task AccountDeckWriteAndQueueEntryAreMutuallyExclusive()
    {
        var store = new BlockingAccountDeckStore(new InMemoryAccountDeckStore());
        var registry = new InMemoryMatchSessionRegistry(new PlaceholderRuleEngine(), NoopMatchJournal.Instance);
        var quick = new InMemoryMatchmakingQueue(registry, () => "DECK-EDIT-RACE");
        var hub = DeckHub("alice", store, registry, quick);

        var save = hub.SaveDecks([Deck("race")]);
        await store.SaveStarted.Task;
        var enqueue = hub.EnqueueMatchmaking("alice", await QueueDeckAsync());
        await Task.Yield();
        Assert.False(enqueue.IsCompleted);

        store.AllowSave.SetResult();
        Assert.True((await save).Accepted);
        Assert.Equal(MatchmakingStates.Queued, (await enqueue).State);
    }

    [Fact]
    public async Task QuickMatchCreationFailureLeavesOpponentQueuedAndCancellable()
    {
        var store = new InMemoryAccountDeckStore();
        var registry = new FailingQuickMatchRegistry();
        var queue = new InMemoryMatchmakingQueue(registry, () => "FAILED-ROOM");
        var alice = DeckHub("alice", store, registry, queue);
        var bob = DeckHub("bob", store, registry, queue);

        Assert.Equal(MatchmakingStates.Queued, (await alice.EnqueueMatchmaking("alice", await QueueDeckAsync())).State);
        Assert.Equal(MatchmakingStates.Rejected, (await bob.EnqueueMatchmaking("bob", await QueueDeckAsync())).State);
        Assert.Equal(ErrorCodes.DeckLocked, (await alice.SaveDecks([Deck("one", "locked")])).ErrorCode);
        Assert.Equal(MatchmakingStates.Cancelled, (await alice.CancelMatchmaking("alice")).State);
        Assert.True((await alice.SaveDecks([Deck("one", "unlocked")])).Accepted);
    }

    [Fact]
    public async Task PairedSeatFailureNotifiesOpponentWhenEnqueueingPlayerIsRevoked()
    {
        var connections = new PlayerConnections();
        connections.Register("bob-connection", "bob");
        var lobby = new SocialLobby(TimeProvider.System);
        var clients = new RecordingHubClients();
        await lobby.ConnectAsync("alice", "alice-connection", clients);
        await lobby.ConnectAsync("bob", "bob-connection", clients);
        await lobby.ApplyMatchmakingAsync(new MatchmakingQueueResult(MatchmakingStates.Queued, "bob"),
            ranked: false, session: null);
        await GameHub.RefreshRoomPresenceAsync(lobby, clients, ["bob"]);
        clients.GroupClient.PresenceMessages.Clear();
        var queue = new RevokingRejectedQueue(connections, new MatchmakingQueueResult(
            MatchmakingStates.Rejected, "bob", OpponentPlayerId: "alice",
            ErrorCode: ErrorCodes.MatchmakingFailed, Message: "双人房间入座失败，请重新排队。"));
        var hub = CreateHub(clients, new RecordingGroupManager(), "bob-connection", matchmakingQueue: queue,
            playerConnections: connections, authenticatedHandle: "bob", socialLobby: lobby);

        var result = await hub.EnqueueMatchmaking("bob", await QueueDeckAsync());

        Assert.Equal(ErrorCodes.AuthenticationRequired, result.ErrorCode);
        var notice = Assert.IsType<MatchmakingStatusDto>(
            Assert.Single(clients.GroupClient.MatchmakingMessages).Payload);
        Assert.Equal(MatchmakingStates.Rejected, notice.State);
        Assert.Equal(ErrorCodes.MatchmakingFailed, notice.ErrorCode);
        Assert.Equal("alice", notice.PlayerId);
        Assert.Empty(clients.CallerClient.MatchmakingMessages);
        Assert.Contains(new PresenceDto("bob", "LOBBY"), clients.GroupClient.PresenceMessages);
    }

    [Fact]
    public async Task AccountDeckValidationRejectsUnknownCardsWithoutWriting()
    {
        var store = new InMemoryAccountDeckStore();
        var hub = DeckHub("alice", store);
        var invalid = Deck("invalid") with { MainDeck = ["NOT-A-CARD"] };
        var result = await hub.SaveDecks([invalid]);
        Assert.False(result.Accepted);
        Assert.Equal(ErrorCodes.DeckInvalid, result.ErrorCode);
        Assert.Empty((await hub.ListMyDecks()).Decks);
    }

    private static GameHub DeckHub(string handle, IAccountDeckStore store, IMatchSessionRegistry? registry = null,
        IMatchmakingQueue? matchmakingQueue = null, RankedMatchmakingQueue? rankedQueue = null,
        TimeProvider? clock = null)
    {
        var hub = CreateHub(new RecordingHubClients(), new RecordingGroupManager(), handle,
            registry, accountDeckStore: store, matchmakingQueue: matchmakingQueue,
            rankedQueue: rankedQueue,
            authenticatedHandle: handle, clock: clock);
        if (handle != "guest")
        {
            hub.Context.Items["riftbound:registeredAccount"] = handle;
            hub.Context.Items["riftbound:deckAccount"] = handle;
        }
        return hub;
    }

    private static async Task<MatchmakingDeckDto> QueueDeckAsync(string id = "lillia-lowcurve")
    {
        var catalog = await OfficialCardCatalog.LoadRuntimeAsync();
        var deck = PreconstructedDeckCatalog.Build(catalog, OfficialDeckFormat.ChinaStandard20260724)
            .Single(candidate => candidate.Id == id).Decklist;
        return new(deck.LegendCardNo, deck.ChampionCardNo, deck.MainDeck, deck.RuneDeck, deck.Battlefields,
            deck.AdditionalLegendCardNos);
    }

    private static DeckDto Deck(string id, string name = "Name", string legend = "") => new(
        id, name, legend, string.Empty, [], [], [], []);

    private sealed class AccountLockObservingTimeProvider(AccountOperations operations) : TimeProvider
    {
        internal bool CouldAcquireAccountOperationDuringRead { get; private set; }
        private readonly DateTimeOffset now = new(2026, 12, 13, 8, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow()
        {
            var operation = operations.TryBegin("alice");
            CouldAcquireAccountOperationDuringRead = operation is not null;
            operation?.Dispose();
            return now;
        }
    }

    private sealed class BlockingAccountDeckStore(IAccountDeckStore inner) : IAccountDeckStore
    {
        public ValueTask<DeckDto?> FindAsync(string accountHandle, string deckId, CancellationToken cancellationToken) =>
            inner.FindAsync(accountHandle, deckId, cancellationToken);

        public TaskCompletionSource SaveStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource AllowSave { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ValueTask<IReadOnlyList<DeckDto>> ListAsync(string accountHandle, CancellationToken cancellationToken) =>
            inner.ListAsync(accountHandle, cancellationToken);

        public async ValueTask<SaveDecksResultDto> SaveAsync(string accountHandle, IReadOnlyList<DeckDto> decks,
            DateTimeOffset updatedAtUtc, CancellationToken cancellationToken)
        {
            SaveStarted.SetResult();
            await AllowSave.Task.WaitAsync(cancellationToken);
            return await inner.SaveAsync(accountHandle, decks, updatedAtUtc, cancellationToken);
        }

        public ValueTask<DeleteDeckResultDto> DeleteAsync(string accountHandle, string deckId, CancellationToken cancellationToken) =>
            inner.DeleteAsync(accountHandle, deckId, cancellationToken);
    }

    private sealed class FailingQuickMatchRegistry : IMatchSessionRegistry
    {
        public AccountOperations AccountOperations { get; } = new();
        public RoomOperations RoomOperations { get; } = new();

        public ValueTask<IMatchSession?> FindAsync(string roomId, CancellationToken cancellationToken) =>
            ValueTask.FromResult<IMatchSession?>(null);

        public ValueTask<PairedRoom> CreateQuickPairAsync(string roomId, string firstPlayer, string secondPlayer,
            IReadOnlyDictionary<string, MatchmakingDeckDto>? decks, CancellationToken cancellationToken) =>
            ValueTask.FromException<PairedRoom>(new InvalidOperationException("Test room creation failure."));

        public ValueTask<IMatchSession> GetOrCreateAsync(string roomId, CancellationToken cancellationToken) =>
            ValueTask.FromException<IMatchSession>(new InvalidOperationException("Unexpected room creation."));
    }

    private sealed class RevokingRejectedQueue(PlayerConnections connections, MatchmakingQueueResult rejection)
        : IMatchmakingQueue
    {
        public async ValueTask<MatchmakingQueueResult> EnqueueAsync(string playerId, string connectionId,
            CancellationToken cancellationToken,
            Func<MatchmakingQueueResult, IMatchSession?, ValueTask>? apply = null, Func<bool>? isCurrentConnection = null,
            MatchmakingDeckDto? deck = null)
        {
            if (apply is not null) await apply(rejection, null);
            connections.Revoke(playerId);
            return rejection;
        }

        public ValueTask<MatchmakingQueueResult> CancelAsync(string playerId, CancellationToken cancellationToken,
            Func<MatchmakingQueueResult, IMatchSession?, ValueTask>? apply = null, Func<bool>? isCurrentConnection = null) =>
            ValueTask.FromResult(new MatchmakingQueueResult(MatchmakingStates.Idle, playerId));

        public void ForgetWaiting(string playerId) { }
        public bool IsWaiting(string playerId) => false;
        public ValueTask LeaveAsync(string playerId, string connectionId, CancellationToken cancellationToken,
            Func<MatchmakingQueueResult, IMatchSession?, ValueTask>? apply = null) => ValueTask.CompletedTask;
        public bool LeaveWaitingConnection(string playerId, string connectionId) => false;
    }
}
