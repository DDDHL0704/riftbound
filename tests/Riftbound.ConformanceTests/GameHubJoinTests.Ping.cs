using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed partial class GameHubJoinTests
{
    [Theory]
    [InlineData("unit")]
    [InlineData("equipment")]
    [InlineData("battlefield")]
    [InlineData("legend")]
    [InlineData("champion")]
    [InlineData("rune")]
    [InlineData("public-stack")]
    [InlineData("graveyard")]
    [InlineData("banished")]
    public async Task PingBroadcastsPublicTargetWithoutChangingMatch(string targetId)
    {
        var (fixture, session, journal) = CreatePingFixture();
        var (sender, senderClient) = fixture.Connect("alice");
        var (opponent, opponentClient) = fixture.Connect("bob");
        var (_, outsiderClient) = fixture.Connect("spectator");
        await sender.JoinRoom(session.RoomId, "alice");
        await opponent.JoinRoom(session.RoomId, "bob");
        var before = session.SnapshotFor("alice");
        var journalCount = journal.Entries.Count;
        var snapshotCount = senderClient.Snapshots.Count;

        var receipt = await sender.SendPing(session.RoomId, "alice", "client-id", targetId);

        Assert.True(receipt.Accepted, receipt.ErrorMessage);
        Assert.Null(receipt.ErrorCode);
        Assert.Null(receipt.ErrorMessage);
        Assert.False(string.IsNullOrEmpty(receipt.PingId));
        Assert.NotEqual("client-id", receipt.PingId);
        var message = Assert.Single(senderClient.PingMessages);
        Assert.Equal(message, Assert.Single(opponentClient.PingMessages));
        Assert.Empty(outsiderClient.PingMessages);
        Assert.Equal(MessageType.TABLE_PING, message.Type);
        Assert.Equal(session.RoomId, message.RoomId);
        Assert.Equal("alice", message.PlayerId);
        Assert.Equal(before.Tick, message.ServerTick);
        Assert.Equal(new PingMessageDto(receipt.PingId!, "alice", targetId, fixture.Clock.GetUtcNow()), message.Payload);
        Assert.Equal(JsonSerializer.Serialize(before), JsonSerializer.Serialize(session.SnapshotFor("alice")));
        Assert.Equal(journalCount, journal.Entries.Count);
        Assert.Equal(snapshotCount, senderClient.Snapshots.Count);
        Assert.Empty(senderClient.EventMessages);
        Assert.Empty(opponentClient.EventMessages);
    }

    [Fact]
    public async Task PingRejectsHiddenAndMissingTargetsWithTheSameReceipt()
    {
        var (fixture, session, _) = CreatePingFixture();
        var (sender, senderClient) = fixture.Connect("alice");
        await sender.JoinRoom(session.RoomId, "alice");

        var missing = await sender.SendPing(session.RoomId, "alice", "missing-id", "missing");
        Assert.Equal(new PingReceiptDto(false, null, ErrorCodes.InvalidTarget, "无法标记该目标。"), missing);
        foreach (var hidden in new[] { "hand", "deck", "rune-deck", "standby", "unplaced", "battlefield:standby:1" })
            Assert.Equal(missing, await sender.SendPing(session.RoomId, "alice", hidden, hidden));
        Assert.Equal(missing, await sender.SendPing(session.RoomId, "alice", "missing-id", "battlefield"));
        Assert.Empty(senderClient.PingMessages);

        // 393：已公开的链项可以标记。若它随来源重新盖下而不可标记，回执会泄露盖牌。
        var receipt = await sender.SendPing(session.RoomId, "alice", "hidden-stack", "hidden-stack");
        Assert.True(receipt.Accepted, receipt.ErrorMessage);
        Assert.Equal("hidden-stack", Assert.IsType<PingMessageDto>(Assert.Single(senderClient.PingMessages).Payload).TargetId);
    }

    [Fact]
    public async Task PingRateLimitUsesRollingWindowPerPlayer()
    {
        var (fixture, session, _) = CreatePingFixture();
        var (sender, senderClient) = fixture.Connect("alice");
        var (opponent, opponentClient) = fixture.Connect("bob");
        await sender.JoinRoom(session.RoomId, "alice");
        await opponent.JoinRoom(session.RoomId, "bob");
        for (var index = 0; index < 5; index++)
            Assert.True((await sender.SendPing(session.RoomId, "alice", $"send-{index}", "unit")).Accepted);

        fixture.Clock.Advance(TimeSpan.FromMilliseconds(9999));
        var limited = await sender.SendPing(session.RoomId, "alice", "limited", "unit");
        Assert.Equal(new PingReceiptDto(false, null, ErrorCodes.PingRateLimited, "标记太快了，请稍后再试。"), limited);
        Assert.Equal(5, senderClient.PingMessages.Count);
        Assert.Equal(5, opponentClient.PingMessages.Count);
        Assert.True((await sender.SendChat(session.RoomId, "alice", "chat", "看这里")).Accepted);
        Assert.True((await opponent.SendPing(session.RoomId, "bob", "send-0", "unit")).Accepted);

        fixture.Clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Equal(limited, await sender.SendPing(session.RoomId, "alice", "limited", "unit"));
        Assert.True((await sender.SendPing(session.RoomId, "alice", "after-window", "unit")).Accepted);
        Assert.Equal(7, opponentClient.PingMessages.Count);
    }

    [Fact]
    public async Task PingRetryAcrossReconnectReturnsOriginalReceiptWithoutBroadcast()
    {
        var (fixture, session, _) = CreatePingFixture();
        var (sender, senderClient) = fixture.Connect("alice");
        var (opponent, opponentClient) = fixture.Connect("bob");
        await sender.JoinRoom(session.RoomId, "alice");
        await opponent.JoinRoom(session.RoomId, "bob");
        var receipt = await sender.SendPing(session.RoomId, "alice", "retry", "battlefield");
        Assert.True(receipt.Accepted);
        Assert.Equal(receipt, await sender.SendPing(session.RoomId, "alice", "retry", "hand"));

        var joined = Assert.IsType<PlayerSessionDto>(Assert.Single(senderClient.JoinedMessages).Payload);
        await sender.LeaveRoom();
        var (reconnected, reconnectedClient) = fixture.Connect("alice");
        await reconnected.Reconnect(session.RoomId, "alice", joined.ReconnectToken);
        Assert.Equal(receipt, await reconnected.SendPing(session.RoomId, "alice", "retry", "battlefield"));
        Assert.Single(senderClient.PingMessages);
        Assert.Single(opponentClient.PingMessages);
        Assert.Empty(reconnectedClient.PingMessages);
    }

    [Fact]
    public async Task PingRequiresAnAuthenticatedSeatedConnection()
    {
        var (fixture, session, _) = CreatePingFixture();
        var (sender, senderClient) = fixture.Connect("alice");
        var (unseated, _) = fixture.Connect("spectator");
        var (secondTab, _) = fixture.Connect("alice");
        var (anonymous, _) = fixture.Connect(null);
        await sender.JoinRoom(session.RoomId, "alice");
        await unseated.JoinRoom(session.RoomId, "spectator");

        Assert.Equal(ErrorCodes.PlayerNotInRoom,
            (await unseated.SendPing(session.RoomId, "spectator", "id", "unit")).ErrorCode);
        Assert.Equal(ErrorCodes.PlayerNotInRoom,
            (await secondTab.SendPing(session.RoomId, "alice", "id", "unit")).ErrorCode);
        Assert.Equal(ErrorCodes.IdentityMismatch,
            (await sender.SendPing(session.RoomId, "bob", "id", "unit")).ErrorCode);
        Assert.Equal(ErrorCodes.AuthenticationRequired,
            (await anonymous.SendPing(session.RoomId, "alice", "id", "unit")).ErrorCode);
        Assert.Equal(ErrorCodes.InvalidPayload,
            (await sender.SendPing(session.RoomId, "alice", " ", "unit")).ErrorCode);
        Assert.Empty(senderClient.PingMessages);
    }

    private static (RoomMessageFixture Fixture, MatchSession Session, RecordingMatchJournal Journal) CreatePingFixture()
    {
        var state = new MatchState("PING-ROOM", 42, 3, "alice",
            new Dictionary<string, string> { ["alice"] = "P1", ["bob"] = "P2" },
            status: MatchStatuses.InProgress,
            playerZones: new Dictionary<string, PlayerZones>
            {
                ["alice"] = new(["deck"], ["rune-deck"], ["hand"], ["unit", "equipment", "rune"],
                    ["battlefield", "standby"], ["graveyard"], ["banished"], ["legend"], ["champion"]),
                ["bob"] = PlayerZones.Empty
            },
            cardObjects: new Dictionary<string, CardObjectState>
            {
                ["unit"] = new("unit", tags: [CardObjectTags.UnitCard]),
                ["equipment"] = new("equipment", tags: [CardObjectTags.EquipmentCard], attachedToObjectId: "unit"),
                ["rune"] = new("rune", tags: [CardObjectTags.RuneCard]),
                ["battlefield"] = new("battlefield", tags: [P6TokenFactoryCatalog.BattlefieldCardTag]),
                ["standby"] = new("standby", isFaceDown: true, ownerId: "alice", controllerId: "alice"),
                ["hand"] = new("hand"),
                ["deck"] = new("deck"),
                ["rune-deck"] = new("rune-deck", tags: [CardObjectTags.RuneCard]),
                ["graveyard"] = new("graveyard"),
                ["banished"] = new("banished"),
                ["legend"] = new("legend"),
                ["champion"] = new("champion"),
                ["unplaced"] = new("unplaced", tags: [CardObjectTags.UnitCard])
            },
            objectLocations: new Dictionary<string, ObjectLocationState>
            {
                ["standby"] = new("alice", "BATTLEFIELD", "battlefield")
            },
            stackItems:
            [
                new("public-stack", "alice", "hand", "TEST", sourceConfirmed: true),
                new("hidden-stack", "alice", "standby", "TEST")
            ]);
        var journal = new RecordingMatchJournal();
        var session = MatchSession.CreateDevelopmentResume(state, new CoreRuleEngine(), journal, NoopMatchPlayerStore.Instance);
        return (new RoomMessageFixture(new FixedMatchSessionRegistry(session)), session, journal);
    }
}
