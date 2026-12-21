using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Riftbound.Contracts;
using Riftbound.Engine;
using Riftbound.Persistence;
using Xunit;
using Xunit.Abstractions;

namespace Riftbound.ConformanceTests;

public sealed class MatchReplayReaderTests(ITestOutputHelper output)
{
    private static readonly JsonSerializerOptions Stored = new(JsonSerializerDefaults.Web)
        { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    [Fact]
    public async Task QuotaFollowsOneAccountAcrossRoomsAndPagesAndResetsAtMinuteBoundary()
    {
        var clock = new LadderTests.TestClock(DateTimeOffset.UnixEpoch.AddSeconds(45));
        var reader = new MatchReplayReader(NullLogger<MatchReplayReader>.Instance, clock: clock);
        Assert.Equal(ErrorCodes.AuthenticationRequired, (await reader.DirectoryAsync("one", "", default)).ErrorCode);
        for (var i = 0; i < ReplayRateLimit.RequestsPerMinute; ++i)
            Assert.Equal("REPLAY_UNAVAILABLE", (await reader.DirectoryAsync("one", "alice", default)).ErrorCode);
        var limited = await reader.PageAsync("two", " ALICE ", "version", 1, 0);
        Assert.Equal(ErrorCodes.RateLimited, limited.ErrorCode);
        Assert.Equal(15, limited.RetryAfterSeconds);
        Assert.Equal("REPLAY_UNAVAILABLE", (await reader.DirectoryAsync("one", "bob", default)).ErrorCode);
        clock.Advance(TimeSpan.FromSeconds(15));
        Assert.Equal("REPLAY_UNAVAILABLE", (await reader.PageAsync("two", "alice", "version", 1, 0)).ErrorCode);
        Assert.Equal(ErrorCodes.InvalidPayload, (await reader.PageAsync("two", "alice", "version", 1, 0, 9)).ErrorCode);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reader.DirectoryAsync("one", "alice", new(true)));
    }

    private static ReplayOwner Owner(MatchJournalEntry entry, string player, string version = "version") =>
        new(version, player, player, entry.AuthoritativeState.Seats[player]);

    [Fact]
    public async Task BothSeatsCanReadOnlyTheirOwnHandFromTheSameCachedStep()
    {
        var (game, opening, final) = await MatchReplayIndexTests.FinishedOpening();
        var cache = new ReplayCache(TimeProvider.System);
        var alice = Owner(opening, "alice");
        var bob = Owner(opening, "bob");
        ReplayPageReader Page(ReplayOwner owner, int from = 0, int limit = 1) =>
            new(opening.RoomId, owner, game, from, limit, cache, NullLogger.Instance);

        byte[] Project(MatchJournalEntry entry, int index, ReplayOwner owner)
        {
            var state = JsonSerializer.SerializeToUtf8Bytes(entry.AuthoritativeState, Stored);
            var events = JsonSerializer.SerializeToUtf8Bytes(entry.Events, Stored);
            var result = Page(owner).Project(index, entry.CompletedTick, entry.CompletedEventSequence, state, events,
                JsonSerializer.Serialize(entry.Clock, Stored));
            return Assert.IsType<byte[]>(result.Value);
        }

        cache.StoreIndex(alice, new(MatchFormats.Constructed, 1, [game]));
        var firstFrame = Project(opening, 0, alice);
        Assert.Null(cache.Index(bob));
        Assert.Null(cache.Frame(bob, 1, 0));
        Assert.Null(cache.Frame(alice, 2, 0));
        Assert.Null(cache.Frame(alice with { ReplayId = "other" }, 1, 0));
        var renamed = alice with { Account = "new-name" };
        Assert.Null(cache.Frame(renamed, 1, 0));
        Assert.Null(cache.Index(renamed));
        Project(opening, 0, bob);
        Project(opening, 0, renamed);
        Assert.Same(firstFrame, cache.Frame(alice, 1, 0));

        // A fully warm page must never execute a command on this closed connection.
        await using var closed = new NpgsqlConnection();
        foreach (var owner in new[] { alice, bob, renamed, alice })
        {
            var first = (await Page(owner).ReadAsync(closed, default)).Value!;
            Assert.Equal("self", first.View);
            Assert.Equal(1, first.NextFrom);
            var entry = Assert.Single(first.Frames);
            Assert.Equal(0, entry.Index);
            var frame = entry.Frame.Deserialize<ViewingFrameDto>(Stored)!;
            Assert.Equal(owner.PlayerId, frame.Snapshot!.Table.ViewerPlayerId);
            foreach (var player in frame.Snapshot.Table.Players)
            {
                var hand = opening.AuthoritativeState.PlayerZones[player.PlayerId].Hand;
                Assert.NotEmpty(hand);
                if (owner.PlayerId == player.PlayerId) Assert.Equal(hand, player.Zones.Hand);
                else
                {
                    Assert.Empty(player.Zones.Hand);
                    Assert.Equal(hand.Count, player.Zones.HandHidden);
                    Assert.All(hand, id => Assert.DoesNotContain(id, JsonSerializer.Serialize(frame, Stored)));
                }
            }
        }
        Project(final, 1, alice);
        var last = (await Page(alice, from: 1, limit: 8).ReadAsync(closed, default)).Value!;
        Assert.Null(last.NextFrom);
        var end = Assert.Single(last.Frames).Frame.Deserialize<ViewingFrameDto>(Stored)!;
        Assert.Equal("matchEnded", end.Phase);
        Assert.Equal("bob 认输", Assert.Single(end.Events, e => e.Kind == "PLAYER_SURRENDERED").Description);
        Assert.Equal("alice 赢得对局", Assert.Single(end.Events, e => e.Kind == "MATCH_WON").Description);
        Assert.Equal(2, (await Page(alice, limit: 8).ReadAsync(closed, default)).Value!.Frames.Count);
    }

    [Fact]
    public async Task IncompatibleOrMissingRecordsNeverSubstituteAnotherFrameOrEnterCache()
    {
        var (game, opening, final) = await MatchReplayIndexTests.FinishedOpening();
        var cache = new ReplayCache(TimeProvider.System);
        var alice = Owner(opening, "alice");
        var page = new ReplayPageReader(opening.RoomId, alice, game, 0, 1, cache, NullLogger.Instance);
        var state = JsonSerializer.SerializeToUtf8Bytes(opening.AuthoritativeState, Stored);
        var events = JsonSerializer.SerializeToUtf8Bytes(opening.Events, Stored);
        var incomplete = JsonSerializer.SerializeToNode(opening.AuthoritativeState, Stored)!.AsObject();
        Assert.True(incomplete.Remove("playerZones"));
        var missingField = page.Project(0, opening.CompletedTick, opening.CompletedEventSequence,
            JsonSerializer.SerializeToUtf8Bytes(incomplete), events, null);
        Assert.Equal("REPLAY_INCOMPATIBLE", missingField.ErrorCode);
        Assert.Equal(1, missingField.GameNumber);
        Assert.Equal(0, missingField.FrameIndex);
        Assert.Equal("REPLAY_INCOMPATIBLE", page.Project(0, opening.CompletedTick,
            opening.CompletedEventSequence, state, events[..^1], null).ErrorCode);
        Assert.Equal("REPLAY_INCONSISTENT", page.Project(0, final.CompletedTick, final.CompletedEventSequence,
            JsonSerializer.SerializeToUtf8Bytes(final.AuthoritativeState, Stored), events, null).ErrorCode);
        var wrongSeat = new ReplayPageReader(opening.RoomId, alice with { Seat = opening.AuthoritativeState.Seats["bob"] },
            game, 0, 1, cache, NullLogger.Instance);
        Assert.Equal("REPLAY_INCONSISTENT", wrongSeat.Project(0, opening.CompletedTick,
            opening.CompletedEventSequence, state, events, null).ErrorCode);
        Assert.Equal(0, cache.Count);
    }

    [Fact]
    public async Task IndexAndPrivateFramesShareOneByteBudgetWithIdleExpiry()
    {
        var (game, opening, _) = await MatchReplayIndexTests.FinishedOpening();
        var clock = new LadderTests.TestClock(DateTimeOffset.UnixEpoch);
        var cache = new ReplayCache(clock);
        var state = JsonSerializer.SerializeToUtf8Bytes(opening.AuthoritativeState, Stored);
        var events = JsonSerializer.SerializeToUtf8Bytes(opening.Events, Stored);
        var warm = Owner(opening, "alice", "warm");
        var page = new ReplayPageReader(opening.RoomId, warm, game, 0, 1, cache, NullLogger.Instance);
        byte[] ReadStep() => page.Project(0, opening.CompletedTick, opening.CompletedEventSequence, state, events, null).Value!;
        var frame = ReadStep();
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 10; i++) ReadStep();
        var perStep = (GC.GetAllocatedBytesForCurrentThread() - before) / 10;
        var baseline = GC.GetTotalMemory(true);
        var count = 2 * ReplayCache.DefaultCapacity / frame.Length + 1;
        for (var i = 0; i < count; ++i)
        {
            var id = Owner(opening, "alice", i.ToString("D64"));
            cache.StoreIndex(id, new(MatchFormats.Constructed, 1, [game with { Frames = game.Frames.ToArray() }]));
            cache.StoreFrame(id, 1, 0, frame.ToArray());
            Assert.InRange(cache.UsedBytes, 1, ReplayCache.DefaultCapacity);
        }
        var retained = GC.GetTotalMemory(true) - baseline;
        output.WriteLine($"REPLAY_MEMORY input={state.Length + events.Length} self={frame.Length} allocPerStep={perStep} " +
            $"inserted={count * frame.Length} entries={cache.Count} charged={cache.UsedBytes} heapDelta={retained}");
        Assert.Null(cache.Index(Owner(opening, "alice", 0.ToString("D64"))));
        Assert.Null(cache.Frame(warm, 1, 0));
        var latest = Owner(opening, "alice", (count - 1).ToString("D64"));
        Assert.NotNull(cache.Index(latest));
        clock.Advance(TimeSpan.FromMinutes(6));
        Assert.NotNull(cache.Frame(latest, 1, 0));
        clock.Advance(TimeSpan.FromMinutes(5));
        Assert.Null(cache.Index(latest));
        Assert.NotNull(cache.Frame(latest, 1, 0));
        var tiny = new ReplayCache(clock, capacity: frame.Length - 1);
        tiny.StoreFrame(warm, 1, 0, frame);
        Assert.Equal(0, tiny.UsedBytes);
    }
}
