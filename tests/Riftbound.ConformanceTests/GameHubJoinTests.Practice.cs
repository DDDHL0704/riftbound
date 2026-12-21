using Riftbound.Api;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed partial class GameHubJoinTests
{
    [Theory]
    [InlineData(true, "bob", MatchModes.Practice)]
    [InlineData(false, "ai_guest", MatchModes.Friend)]
    public async Task PracticeModeUsesRoomOptionsThroughColdRecoveryReplayAndRecentMatches(
        bool practice, string opponent, string expectedMode)
    {
        var run = await CityRun.Create(OpeningRules.Standard, practice, legacyCreate: !practice, opponent: opponent);
        var snapshotMode = practice ? MatchModes.Practice : null;
        Assert.Equal(snapshotMode, run.Live.SnapshotFor("alice").Mode);
        Assert.Equal(snapshotMode, run.Live.SnapshotFor(opponent).Mode);
        Assert.True(run.Live.RewindAllowed);

        var results = new InMemoryMatchResultStore();
        var identities = new InMemoryPlayerIdentityStore();
        var publisher = PlazaHub(identities, new(), results, "practice-publisher");
        await Register(publisher, "alice");
        var deck = await SaveLegalDeck(publisher);
        Assert.True((await publisher.PublishDeck("practice-deck", deck.Id, "Practice deck", null)).Accepted);
        foreach (var player in new[] { "alice", opponent })
        {
            await run.Act(player, new SubmitDeckCommand(deck.LegendCardNo, deck.ChampionCardNo,
                deck.MainDeck, deck.RuneDeck, deck.Battlefields, deck.AdditionalLegendCardNos));
            await run.Act(player, new ReadyCommand());
        }

        await run.Cold();
        Assert.Equal(snapshotMode, run.Live.MatchMode);
        Assert.Equal(snapshotMode, ResolutionResult.BuildSpectatorSnapshot(run.Frame().AuthoritativeState!).Mode);
        Assert.Equal(snapshotMode, MatchReplayRedactor.BuildSpectatorFrame(run.Journal.Entries[^1]).SpectatorSnapshot.Mode);

        var clients = new RecordingHubClients();
        var hub = CreateHub(clients, new RecordingGroupManager(), "practice-finish", run.Registry,
            matchResultStore: results, authenticatedHandle: opponent);
        var roomId = run.Live.RoomId;
        Assert.True((await hub.SubmitIntent(roomId, opponent, "surrender", CityRaw(new SurrenderCommand()))).Accepted);

        var recent = Assert.Single(await PlayerProfileEndpoints.GetPlayerMatchesAsync("alice", null, results, default));
        Assert.Equal((roomId, expectedMode, opponent), (recent.RoomId, recent.Mode, recent.Opponent));
        Assert.Null(recent.RatingDelta);
        Assert.Empty(clients.GroupClient.Ratings);
        Assert.Empty((await PlayerProfileEndpoints.GetLadderAsync(null, "alice", results, TimeProvider.System,
            identities, default)).Entries);
        Assert.Equal(0, Assert.Single((await PlazaPage(results, "new")).Items).Matches);
    }
}
