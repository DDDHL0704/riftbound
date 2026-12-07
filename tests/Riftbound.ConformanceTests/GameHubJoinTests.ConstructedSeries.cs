using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed partial class GameHubJoinTests
{
    [Fact]
    public async Task ConstructedSeriesListsBestOfAndRepairsFinalResultOnRetry()
    {
        var registry = new InMemoryMatchSessionRegistry(new CoreRuleEngine(), NoopMatchJournal.Instance);
        var directory = new InMemoryPublicMatchDirectory();
        var store = new SealedTournamentResultTests.Results { FailNext = true };
        var alice = CreateHub(new RecordingHubClients(), new RecordingGroupManager(), "bo3-alice", registry,
            publicMatches: directory, matchResultStore: store, authenticatedHandle: "alice");
        var bob = CreateHub(new RecordingHubClients(), new RecordingGroupManager(), "bo3-bob", registry,
            publicMatches: directory, matchResultStore: store, authenticatedHandle: "bob");

        var room = Assert.IsType<CreatePublicMatchResultDto>(await alice.CreatePublicMatchWithOptions("alice", new(BestOf: 3)));
        var id = room.Match.RoomId;
        Assert.Equal(MatchFormats.Constructed, room.Match.Format);
        Assert.Equal(3, Assert.Single(await alice.ListPublicMatches()).BestOf);
        var session = Assert.IsType<MatchSession>(await registry.FindAsync(id, default));
        Assert.Equal(3, session.SnapshotFor("alice").BestOf);
        Assert.Null(session.SnapshotFor("alice").Series);
        await bob.JoinRoom(id, "bob");
        Assert.Empty(await bob.ListPublicMatches());
        Assert.Equal(3, session.SnapshotFor("bob").Series!.BestOf);

        var (deck, _) = await CityDeck();
        var submit = CityRaw(new SubmitDeckCommand(deck.LegendCardNo, deck.ChampionCardNo,
            deck.MainDeck, deck.RuneDeck, deck.Battlefields));
        var surrender = CityRaw(new SurrenderCommand());
        for (var game = 1; game <= 2; game++)
        {
            var chooser = session.SnapshotFor("alice").Series!.PlayOrderChooserPlayerId!;
            var hub = chooser == "alice" ? alice : bob;
            Assert.True((await hub.SubmitIntent(id, chooser, $"order-{game}", CityRaw(new ChoosePlayOrderCommand(true)))).Accepted);
            foreach (var (player, connection) in new[] { ("alice", alice), ("bob", bob) })
            {
                if (game == 1) Assert.True((await connection.SubmitIntent(id, player, "deck", submit)).Accepted);
                var choice = new ChooseSeriesBattlefieldCommand(deck.Battlefields[game - 1]);
                Assert.True((await connection.SubmitIntent(id, player, $"field-{game}", CityRaw(choice))).Accepted);
                Assert.True((await connection.SubmitIntent(id, player, $"ready-{game}", CityRaw(new ReadyCommand()))).Accepted);
            }
            if (game == 1)
            {
                Assert.True((await bob.SubmitIntent(id, "bob", "first-surrender", surrender)).Accepted);
                Assert.Null(await store.GetMatchResultAsync(id, default));
            }
        }
        await Assert.ThrowsAsync<IOException>(() => bob.SubmitIntent(id, "bob", "last-surrender", surrender));
        Assert.Equal(MatchSeriesPhases.Finished, session.SnapshotFor("alice").Series!.Phase);
        Assert.True((await bob.SubmitIntent(id, "bob", "last-surrender", surrender)).Accepted);
        var result = Assert.IsType<MatchResultRecord>(await store.GetMatchResultAsync(id, default));
        Assert.Equal(new[] { 2, 0 }, result.Players.Select(player => player.Score));
        Assert.Equal(1, store.Writes);
    }
}
