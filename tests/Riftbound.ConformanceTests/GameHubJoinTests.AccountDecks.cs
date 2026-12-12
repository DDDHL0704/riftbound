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
        Assert.True((await hub.SaveDecks([Deck("first", "After")])).Accepted);
        Assert.Single((await hub.ListMyDecks()).Decks);
    }

    [Fact]
    public async Task AccountDeckLimitRejectsWholeBatchAndQueueLockRejectsEdits()
    {
        var store = new InMemoryAccountDeckStore();
        var initial = Enumerable.Range(0, DeckLimits.MaximumDecksPerAccount).Select(index => Deck($"deck-{index}")).ToArray();
        Assert.True((await store.SaveAsync("alice", initial[..100], DateTimeOffset.UtcNow, default)).Accepted);
        Assert.True((await store.SaveAsync("alice", initial[100..], DateTimeOffset.UtcNow, default)).Accepted);
        var result = await store.SaveAsync("alice", [Deck("deck-0", "replacement"), Deck("new")], DateTimeOffset.UtcNow, default);
        Assert.False(result.Accepted);
        Assert.Equal(ErrorCodes.DeckLimit, result.ErrorCode);
        Assert.Equal("Name", Assert.Single(await store.ListAsync("alice", default), deck => deck.Id == "deck-0").Name);

        var lockState = new InMemoryDeckQueueLock();
        lockState.Lock("alice");
        var hub = DeckHub("alice", store, lockState);
        Assert.Equal(ErrorCodes.DeckLocked, (await hub.SaveDecks([Deck("deck-0", "blocked")])).ErrorCode);
        Assert.Equal(ErrorCodes.DeckLocked, (await hub.DeleteDeck("deck-0")).ErrorCode);
        lockState.Unlock("alice");
        Assert.True((await hub.DeleteDeck("missing")).Accepted);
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

    private static GameHub DeckHub(string handle, IAccountDeckStore store, IDeckQueueLock? queueLock = null)
    {
        var hub = CreateHub(new RecordingHubClients(), new RecordingGroupManager(), handle,
            accountDeckStore: store, deckQueueLock: queueLock);
        if (handle != "guest")
        {
            hub.Context.Items["riftbound:registeredAccount"] = handle;
            hub.Context.Items["riftbound:deckAccount"] = handle;
        }
        return hub;
    }

    private static DeckDto Deck(string id, string name = "Name", string legend = "") => new(
        id, name, legend, string.Empty, [], [], [], [], []);
}
