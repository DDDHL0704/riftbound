using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed partial class GameHubJoinTests
{
    [Fact]
    public async Task RewindMetadataOnReadyWithoutEventsMatchesRequestedSnapshotsForBothSeats()
    {
        var journal = new TournamentRoomJournal();
        var fixture = new SocialLobbyFixture(journal);
        var alice = await fixture.Register("alice");
        var bob = await fixture.Register("bob");
        var room = (await alice.Hub.CreatePublicMatch("alice"))!.Match.RoomId;
        await bob.Hub.JoinRoom(room, "bob");
        var seats = new[] { ("alice", alice), ("bob", bob) };
        var deck = await QueueDeckAsync();
        var raw = CityRaw(new SubmitDeckCommand(deck.LegendCardNo, deck.ChampionCardNo,
            deck.MainDeck, deck.RuneDeck, deck.Battlefields));
        foreach (var (name, seat) in seats)
            Assert.True((await seat.Hub.SubmitIntent(room, name, "deck", raw)).Accepted);
        Assert.True((await alice.Hub.Ready(room, "alice", "ready")).Accepted);
        await CheckReady("ready-again", started: false);
        Assert.True((await bob.Hub.Ready(room, "bob", "ready")).Accepted);
        await CheckReady("ready-after-start", started: true);

        async Task CheckReady(string intent, bool started)
        {
            var entries = journal.Entries.Count;
            fixture.Events.Snapshots.Clear();
            Assert.True((await alice.Hub.Ready(room, "alice", intent)).Accepted);
            Assert.Equal(entries, journal.Entries.Count);
            var registry = await RecoverTournamentRegistry(journal.Entries, journal);
            var cold = await registry.RequirePlayerRoomAsync(room, "alice", default);
            foreach (var (name, seat) in seats)
            {
                var push = Assert.IsType<SnapshotDto>(Assert.Single(fixture.Events.Snapshots, m => m.PlayerId == name).Payload);
                await seat.Hub.RequestSnapshot(room, name);
                var snapshot = Assert.IsType<SnapshotDto>(seat.Clients.CallerClient.Snapshots[^1].Payload);
                var expected = (snapshot.RewindTargetCount, snapshot.LastRewindTargetStep);
                Assert.NotNull(snapshot.RewindTargetCount);
                Assert.Equal(started, snapshot.LastRewindTargetStep.HasValue);
                Assert.Equal(expected, (push.RewindTargetCount, push.LastRewindTargetStep));
                var restored = cold.SnapshotFor(name);
                Assert.Equal(expected, (restored.RewindTargetCount, restored.LastRewindTargetStep));
            }
        }
    }

    [Fact]
    public async Task RewindAgreementIsBroadcastOnceAndCannotBeSubmittedForAnotherSeat()
    {
        const string room = "RB-REWIND";
        var registry = new InMemoryMatchSessionRegistry(new PlaceholderRuleEngine(), NoopMatchJournal.Instance);
        var alice = CreateHub(new RecordingHubClients(), new RecordingGroupManager(), "alice", registry, authenticatedHandle: "alice");
        var bob = CreateHub(new RecordingHubClients(), new RecordingGroupManager(), "bob", registry, authenticatedHandle: "bob");
        await registry.GetOrCreateAsync(room, registry.PlayerRoomDefaults with { AllowSpectators = false }, default);
        await alice.JoinRoom(room, "alice");
        await bob.JoinRoom(room, "bob");
        Assert.True((await alice.Ready(room, "alice", "ready")).Accepted);
        Assert.True((await bob.Ready(room, "bob", "ready")).Accepted);
        Assert.True((await alice.EndTurn(room, "alice", "end")).Accepted);
        var session = (await registry.FindAsync(room, default))!;
        var before = session.SnapshotFor("bob");
        var target = before.RewindTargets!.Last().Step;
        var original = await bob.RequestRewindTargets(room);
        Assert.Null(original.Error);
        Assert.Equal(before.RewindTargets!, original.Targets);
        Assert.Equal(original.Targets.Count, before.RewindTargetCount);
        Assert.Equal(target, before.LastRewindTargetStep);
        Assert.True((await alice.SubmitIntent(room, "alice", "request",
            JsonSerializer.SerializeToElement(new { cmdType = CommandTypes.RequestRewind, targetStep = target }))).Accepted);

        var pending = session.SnapshotFor("bob");
        var request = pending.RewindRequest!;
        Assert.Equal(before.RewindTargetCount, pending.RewindTargetCount);
        Assert.Equal(target, pending.LastRewindTargetStep);
        Assert.Equal(original.Targets, (await bob.RequestRewindTargets(room)).Targets);
        var accept = JsonSerializer.SerializeToElement(new { cmdType = CommandTypes.AcceptRewind, requestStep = request.RequestStep });
        var spoof = await alice.SubmitIntent(room, "bob", "accept", accept);
        Assert.Equal(ErrorCodes.IdentityMismatch, spoof.ErrorCode);
        Assert.Equal(request, session.SnapshotFor("bob").RewindRequest);

        var bobClients = new RecordingHubClients();
        var answerHub = CreateHub(bobClients, new RecordingGroupManager(), "bob", registry, authenticatedHandle: "bob");
        var agreed = await answerHub.SubmitIntent(room, "bob", "accept", accept);
        Assert.True(agreed.Accepted, agreed.Message);
        Assert.False(session.AllowSpectators);
        Assert.Equal(session.SnapshotFor("alice").Tick, agreed.ServerTick);
        Assert.Contains(EventsFor(bobClients), item => item.Kind == "MATCH_REWOUND");
        var after = await alice.RequestRewindTargets(room);
        var snapshot = SnapshotFor(bobClients, "alice");
        Assert.Equal(agreed.ServerTick, after.Tick);
        Assert.Equal(snapshot.RewindTargets!, after.Targets);
        Assert.Equal(original.Targets.Count + 1, snapshot.RewindTargetCount);
        Assert.Equal(RewindTargetKinds.UndoRewind, after.Targets[^1].Kind);
        Assert.Equal(after.Targets[^1].Step, snapshot.LastRewindTargetStep);
        var count = bobClients.GroupClient.Snapshots.Count;
        var retry = await answerHub.SubmitIntent(room, "bob", "accept", accept);
        Assert.Equal(agreed.ServerTick, retry.ServerTick);
        Assert.Equal(agreed.Followup?.EventCount, retry.Followup?.EventCount);
        Assert.Equal(count, bobClients.GroupClient.Snapshots.Count);
        Assert.Single(EventsFor(bobClients), item => item.Kind == "MATCH_REWOUND");
    }
}
