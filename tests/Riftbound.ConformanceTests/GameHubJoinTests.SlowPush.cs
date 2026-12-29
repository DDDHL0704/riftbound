using System.Text.Json;
using Riftbound.Api.Hubs;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed partial class GameHubJoinTests
{
    [Fact]
    public async Task SlowPushDoesNotReserveEitherAccountAndPreservesSameTickOrder()
    {
        const string room = "RB-SLOW";
        var journal = new MatchClockTests.Journal();
        var engine = new CoreRuleEngine();
        var registry = new InMemoryMatchSessionRegistry(engine, journal);
        var session = await registry.GetOrCreatePlayerRoomAsync(room, default);
        var slow = new RecordingGameClient();
        GameHub Tab(string id, string player) => CreateHub(new RecordingHubClients(_ =>
            player == "alice" ? slow : new RecordingGameClient()), new RecordingGroupManager(), id, registry,
            authenticatedHandle: player);
        var alice = Tab("first", "alice");
        var second = Tab("second", "alice");
        var bob = Tab("other", "bob");
        await alice.JoinRoom(room, "alice");
        await second.JoinRoom(room, "alice");
        await bob.JoinRoom(room, "bob");
        slow.Prompts.Clear();
        var pause = new PausedStoreOperation();
        slow.BeforeFlush = () => pause.WaitAsync(default).AsTask();
        var on = alice.SetStopAtEveryWindow(room, "alice", "on", JsonSerializer.SerializeToElement(new { enabled = true }));
        Task<StopAtEveryWindowReceiptDto>? off = null;
        try
        {
            await pause.Started.Task.WaitAsync(HangLimit);
            off = second.SetStopAtEveryWindow(room, "alice", "off", JsonSerializer.SerializeToElement(new { enabled = false }));
            Assert.True((await bob.SetStopAtEveryWindow(room, "bob", "other",
                JsonSerializer.SerializeToElement(new { enabled = true })).WaitAsync(TimeSpan.FromSeconds(5))).Accepted);
            Assert.False(session.PromptFor("alice").StopAtEveryWindow);
            Assert.Single(slow.Prompts);
        }
        finally { pause.Continue.TrySetResult(); }
        Assert.True((await on).Accepted);
        Assert.True((await off!).Accepted);
        Assert.Equal([true, false], slow.Prompts.Select(p => Assert.IsType<ActionPromptDto>(p.Payload).StopAtEveryWindow));
        var frame = MatchClockTests.Frame(journal, journal.Entries[^1].AuthoritativeState);
        Assert.Empty(await MatchActionLogReplayer.ValidateRecoveryFrameAsync(frame, engine, default));
        var cold = await new InMemoryMatchSessionRegistry(engine, journal, new MatchClockTests.RecoveryStore(frame),
            NoopMatchPlayerStore.Instance, MatchSessionOptions.Default).GetOrCreateAsync(room, default);
        Assert.False(cold.PromptFor("alice").StopAtEveryWindow);
        Assert.True(cold.PromptFor("bob").StopAtEveryWindow);
    }

    [Fact]
    public async Task SlowPushOfPresenceAllowsOthersToReadAndChat()
    {
        var fixture = new SocialLobbyFixture(recoveryEnabled: true);
        var (bob, _) = await fixture.Register("bob");
        var pause = new PausedStoreOperation();
        var slow = new RecordingGameClient { BeforeFlush = () => pause.WaitAsync(default).AsTask() };
        var alice = fixture.Connect("alice", routeGroup: _ => slow).Hub;
        var registering = alice.Register("alice", SocialLobbyFixture.Key);
        try
        {
            await pause.Started.Task.WaitAsync(HangLimit);
            Assert.Equal(2, (await bob.ListOnlinePlayers().WaitAsync(TimeSpan.FromSeconds(5))).Players.Count);
            Assert.True((await bob.SendLobbyChat("hi", "hello").WaitAsync(TimeSpan.FromSeconds(5))).Accepted);
        }
        finally { pause.Continue.TrySetResult(); }
        Assert.True((await registering).Authenticated);
    }

    [Fact]
    public async Task SlowPushOfClosureDoesNotHoldTheRoom()
    {
        var fixture = new SocialLobbyFixture(recoveryEnabled: true);
        var (alice, _) = await fixture.Register("alice");
        var pause = new PausedStoreOperation();
        var slow = new RecordingGameClient(forwardRoomClosed: _ => pause.WaitAsync(default).AsTask());
        var id = Assert.IsType<CreatePublicMatchResultDto>(await alice.CreatePublicMatch("alice")).Match.RoomId;
        await fixture.RestartFromRecovery(id);
        await fixture.Sessions.GetOrCreateAsync(id, default);
        var admin = fixture.Connect("admin", routeGroup: _ => slow).Hub;
        Assert.True((await admin.Register("admin", SocialLobbyFixture.Key)).Authenticated);
        var closing = admin.AdminEndMatch(id);
        try
        {
            await pause.Started.Task.WaitAsync(HangLimit);
            using var lease = fixture.Sessions.RoomOperations.TryBegin(id);
            Assert.NotNull(lease);
        }
        finally { pause.Continue.TrySetResult(); }
        Assert.True((await closing).Accepted);
    }
}
