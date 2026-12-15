using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed class FinishedSessionEvictionTests
{
    [Fact]
    public async Task PersistedFinishedSessionIsEvictedOnlyAfterOfflineRetentionAndCanBeRecoveredForRetry()
    {
        var room = "FINISHED-SESSION-RETENTION";
        var clock = new EvictionClock(DateTimeOffset.Parse("2026-12-16T00:00:00Z"));
        var journal = new RecordingJournal();
        var recovery = new RecoveryStore { SupportsEviction = true };
        var results = new InMemoryMatchResultStore();
        var isRoomInUse = true;
        var registry = Registry(recovery, journal, results, clock, _ => isRoomInUse);
        var initial = PlayingState(room);
        var session = await registry.CreateDevelopmentResumeAsync(room, initial, default);
        var terminal = await session.SubmitAsync("alice", "finish", new SurrenderCommand(), null, default);
        Assert.True(terminal.Accepted, terminal.ErrorMessage);
        recovery.Frame = Frame(room, initial, journal.Entries);

        Assert.Equal(0, await registry.EvictExpiredFinishedSessionsAsync(default));
        Assert.Same(session, await registry.FindAsync(room, default));

        var result = MatchResultRecords.FromFinishedState(terminal.State, clock.GetUtcNow(), terminal.Events);
        await results.RecordFinalMatchResultAsync(result, default);
        Assert.Equal(0, await registry.EvictExpiredFinishedSessionsAsync(default));
        Assert.Same(session, await registry.FindAsync(room, default));

        isRoomInUse = false;
        Assert.Equal(0, await registry.EvictExpiredFinishedSessionsAsync(default));
        clock.Advance(TimeSpan.FromMinutes(9));
        Assert.Equal(0, await registry.EvictExpiredFinishedSessionsAsync(default));
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(1, await registry.EvictExpiredFinishedSessionsAsync(default));
        Assert.Null(await registry.FindAsync(room, default));

        await results.RenamePlayerAsync("alice", "alice-renamed", default);
        recovery.Frame = recovery.Frame! with
        {
            CurrentPlayerHandles = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["alice"] = "alice-renamed"
            }
        };
        var savedResult = await results.GetMatchResultAsync(room, default);
        Assert.NotNull(savedResult);

        var restored = Assert.IsType<MatchSession>(await registry.GetOrCreateAsync(room, default));
        var beforeRetry = journal.Entries.Count;
        var retry = await restored.SubmitAsync("alice", "finish", new SurrenderCommand(), null, default);
        Assert.True(retry.Accepted);
        Assert.True(retry.IsDuplicate);
        Assert.True(retry.SuppressDuplicateReplay);
        Assert.Equal(beforeRetry, journal.Entries.Count);
        Assert.NotEmpty((await restored.ReadEventHistoryAsync("alice", 0, 10, default)).Batches);
        Assert.Equal(savedResult, await results.GetMatchResultAsync(room, default));
    }

    [Fact]
    public async Task MemoryModeKeepsFinishedSessionsCached()
    {
        var room = "FINISHED-SESSION-MEMORY";
        var clock = new EvictionClock(DateTimeOffset.Parse("2026-12-16T00:00:00Z"));
        var journal = new RecordingJournal();
        var recovery = new RecoveryStore();
        var registry = Registry(recovery, journal, new InMemoryMatchResultStore(), clock, _ => false);
        var initial = PlayingState(room);
        var session = await registry.CreateDevelopmentResumeAsync(room, initial, default);
        var terminal = await session.SubmitAsync("alice", "finish", new SurrenderCommand(), null, default);
        Assert.True(terminal.Accepted, terminal.ErrorMessage);
        clock.Advance(TimeSpan.FromHours(1));

        Assert.Equal(0, await registry.EvictExpiredFinishedSessionsAsync(default));
        Assert.Same(session, await registry.FindAsync(room, default));
    }

    private static InMemoryMatchSessionRegistry Registry(RecoveryStore recovery, RecordingJournal journal,
        IMatchResultStore results, TimeProvider clock, Func<string, bool> isRoomInUse) =>
        new(new PlaceholderRuleEngine(), journal, recovery, NoopMatchPlayerStore.Instance,
            MatchSessionOptions.Default, timeProvider: clock, matchResultStore: results,
            isRoomInUse: isRoomInUse, finishedSessionRetention: TimeSpan.FromMinutes(10));

    private static MatchState PlayingState(string room) => MatchReplayInitialStateBuilder.FromSeats(room,
        new Dictionary<string, string>(StringComparer.Ordinal) { ["alice"] = "P1", ["bob"] = "P2" }) with
    {
        Seed = 42,
        Status = MatchStatuses.InProgress,
        Phase = MatchPhases.Main,
        TimingState = TimingStates.NeutralOpen
    };

    private static MatchRecoveryFrame Frame(string room, MatchState initial, IReadOnlyList<MatchJournalEntry> entries)
    {
        var last = entries[^1];
        var commands = entries.Select(entry => JsonSerializer.Deserialize<RecoveredCommand>(JsonSerializer.Serialize(entry))!)
            .ToArray();
        var events = entries.SelectMany(entry => entry.Events.Select((gameEvent, index) =>
            new RecoveredEvent(entry.StartedEventSequence + index + 1, entry.CompletedTick, index, gameEvent))).ToArray();
        var views = last.Snapshots.ToDictionary(view => view.Key, view => new RecoveredPlayerView(view.Key,
            last.CompletedTick, last.CompletedEventSequence, view.Value, last.CompletedTick,
            last.CompletedEventSequence, last.Prompts[view.Key]));
        var spectator = MatchReplayRedactor.BuildSpectatorFrame(room, last.CompletedTick,
            last.CompletedEventSequence, events.Select(gameEvent => gameEvent.Event).ToArray(), last.AuthoritativeState);
        return new MatchRecoveryFrame(room, last.CompletedTick, last.CompletedEventSequence, commands, events, views,
            [], last.AuthoritativeState, initial, spectator)
        {
            OpeningSeed = initial.Seed,
            IsDevelopmentResume = true
        };
    }

    private sealed class RecoveryStore : IMatchRecoveryStore
    {
        public bool SupportsEviction { get; set; }
        public bool SupportsFinishedSessionEviction => SupportsEviction;
        public MatchRecoveryFrame? Frame { get; set; }
        public ValueTask<MatchRecoveryFrame?> LoadAsync(string roomId, CancellationToken cancellationToken) =>
            ValueTask.FromResult(Frame);
    }

    private sealed class RecordingJournal : IMatchJournal
    {
        public List<MatchJournalEntry> Entries { get; } = [];
        public ValueTask RecordAsync(MatchJournalEntry entry, CancellationToken cancellationToken)
        {
            Entries.Add(entry);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class EvictionClock(DateTimeOffset initial) : TimeProvider
    {
        private DateTimeOffset now = initial;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override DateTimeOffset GetUtcNow() => now;
        public override long GetTimestamp() => now.UtcTicks;
        public void Advance(TimeSpan duration) => now += duration;
    }
}
