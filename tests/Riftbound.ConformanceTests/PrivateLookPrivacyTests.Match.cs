using System.Reflection;
using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

// What a match adds to the position: its clock, rewinds, and commands that are sent again.
public sealed partial class PrivateLookPrivacyTests
{
    [Fact]
    public async Task KeepingCardsLeavesTheRankedClockRunning()
    {
        var found = await Timed(Nocturne);
        var ordinary = await Timed(OtherUnit);
        for (var kept = 0; kept < 3; kept++)
        {
            found.Time.Advance(10_000); ordinary.Time.Advance(10_000);
            Assert.Equal(Clock(ordinary), Clock(found));
            await found.Match.Answer("KEEP");
            // The server takes a moment to record it, which counts like any other.
            ordinary.Time.Advance(RecordingMs);
            Assert.Equal(Clock(ordinary), Clock(found));
            // Nor does the opponent learn anything by sending their own last command again.
            Assert.Equal(await Again(ordinary), await Again(found));
        }
        Assert.Equal(TimeSpan.FromMilliseconds(3 * (10_000 + RecordingMs)).Ticks, found.Match.Session.ReadRankedClock()!.IdleElapsedTicks["P1"]);

        static async Task<string> Again((Match Match, MatchClockTests.TestClock Time) game)
        {
            var again = await game.Match.Session.SubmitAsync("P2", "pass-2", new PassPriorityCommand(), null, default);
            Assert.True(again.Accepted, again.ErrorMessage);
            return JsonSerializer.Serialize(new { Snapshot = again.Snapshots["P2"], Prompt = again.Prompts["P2"], again.EventMessages });
        }

        static string Clock((Match Match, MatchClockTests.TestClock Time) game) => JsonSerializer.Serialize(new
        {
            game.Match.Session.SnapshotFor("P2").Clock, Ranked = game.Match.Session.ReadRankedClock()
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARewindThatTheOpponentAsksForWaitsWhileCardsAreKept(bool agreed)
    {
        var match = await Match.Open(Nocturne, Rewinds);
        await match.Send("P2", "ask", new RequestRewindCommand(match.Session.SnapshotFor("P2").LastRewindTargetStep!.Value));
        var request = Assert.IsType<RewindRequestDto>(match.Session.SnapshotFor("P2").RewindRequest);
        var seen = match.Seen("P2");
        for (var kept = 0; kept < 2; kept++)
        {
            await match.Answer("KEEP");
            Assert.Equal(seen, match.Seen("P2"));
            Assert.Equal(request, match.Session.SnapshotFor("P1").RewindRequest);
        }
        var restored = match.Restore();
        Assert.Equal(match.Seen("P1"), Match.Seen(restored, "P1"));
        Assert.Equal(seen, Match.Seen(restored, "P2"));

        // The opponent sees the card banished, so that withdraws the request as any other action does.
        var last = agreed ? await match.Send("P1", "agree", new AcceptRewindCommand(request.RequestStep)) : await match.Answer("BANISH");
        Assert.Equal(agreed ? "MATCH_REWOUND" : "CARD_BANISHED", last.Events[0].Kind);
        Assert.Null(match.Session.SnapshotFor("P2").RewindRequest);
    }

    [Theory]
    [InlineData("KEEP", false)]
    [InlineData("BANISH", false)]
    [InlineData("KEEP", true)]
    [InlineData("BANISH", true)]
    public async Task ACommandSentAgainDoesNotBringAnAnsweredQuestionBack(string first, bool rewinds)
    {
        var match = await Match.Open(Nocturne, rewinds ? Rewinds : MatchSessionOptions.Default);
        await match.Answer(first);
        await match.Answer("KEEP");
        // The command that led to the first question, and the answer to it.
        foreach (var (player, id, command) in match.Sent.SkipLast(1).TakeLast(2))
        {
            var again = await match.Session.SubmitAsync(player, id, command, null, default);
            Assert.True(again.Accepted, again.ErrorMessage);
            foreach (var viewer in new[] { "P1", "P2" })
                Assert.Equal(match.Seen(viewer), JsonSerializer.Serialize(new { Snapshot = again.Snapshots[viewer], Prompt = again.Prompts[viewer] }));
        }
        // The third question is still the one to answer.
        Assert.Empty((await match.Answer("KEEP")).Events);
    }

    [Fact]
    public async Task PrivateAnswersKeepTheEarlierReceiptDeferredInMemoryAndAfterRecovery()
    {
        var match = await Match.Open(Nocturne, Rewinds);
        var opponent = match.Seen("P2");
        var setting = new SetStopAtEveryWindowCommand(true);
        await match.Send("P1", "stop", setting);
        await match.Answer("KEEP");
        await match.Answer("KEEP");
        foreach (var room in new[] { match.Session, match.Restore() })
        {
            var retry = await room.SubmitAsync("P2", "pass-2", new PassPriorityCommand(), null, default);
            Assert.True(retry.IsDuplicate);
            Assert.Equal(2, retry.Snapshots.Count);
            Assert.Equal(2, retry.Prompts.Count);
            var readers = await Task.WhenAll(Task.Run(() => DeferredResolutionViews.Materialize(retry)),
                Task.Run(() => DeferredResolutionViews.Materialize(retry)));
            var views = readers[0];
            Assert.Same(views.Snapshots, readers[1].Snapshots);
            Assert.Same(views.Prompts, readers[1].Prompts);
            foreach (var update in new object[] { retry.Snapshots, retry.Prompts })
                Assert.Null(update.GetType().GetProperty("Original", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(update));
            Assert.NotSame(retry.Snapshots, views.Snapshots);
            Assert.NotSame(retry.Prompts, views.Prompts);
            Assert.Equal(opponent, Seen("P2"));
            Assert.Equal(match.Seen("P1"), Seen("P1"));
            var preference = await room.SubmitAsync("P1", "stop", setting, null, default);
            Assert.True(preference.IsDuplicate);
            Assert.Equal("P1", Assert.Single(preference.Prompts).Key);
            Assert.Equal("P1", Assert.Single(preference.Snapshots).Key);

            string Seen(string player) => JsonSerializer.Serialize(new
                { Snapshot = views.Snapshots[player], Prompt = views.Prompts[player] });
        }
    }

    private const int RecordingMs = 40;
    private static readonly MatchSessionOptions Rewinds = MatchSessionOptions.Default with { RewindAllowed = true };

    private static async Task<(Match Match, MatchClockTests.TestClock Time)> Timed(string card)
    {
        var time = new MatchClockTests.TestClock();
        var match = await Match.Open(card, MatchSessionOptions.ForRanked("P1", "P2"), time,
            new((_, _) => { time.Advance(RecordingMs); return Task.CompletedTask; }));
        return (match, time);
    }

    // A match in which P1 has just looked at three cards of their deck.
    private sealed class Match(MatchState initial, MatchSession session, MatchClockTests.Journal journal)
    {
        public MatchSession Session => session;
        public List<(string Player, string Id, GameCommand Command)> Sent { get; } = [];
        private readonly MatchState initial = initial;
        private MatchState state = initial;

        public static async Task<Match> Open(string card, MatchSessionOptions options, MatchClockTests.TestClock? time = null,
            MatchClockTests.Journal? journal = null)
        {
            var initial = Start("THREE", card).Initial with { SessionOptions = options == MatchSessionOptions.Default ? null : options };
            journal ??= new();
            var session = new MatchSession(initial, new CoreRuleEngine(), journal, NoopMatchPlayerStore.Instance, options, time);
            // A clock starts with the mulligan, and this match starts later. A restored match goes on with the clock it had.
            if (time is not null)
                typeof(MatchSession).GetMethod("RestoreClock", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(session, [new MatchClockDto(
                    new Dictionary<string, long> { ["P1"] = 0, ["P2"] = 0 }, ["P1"], 0, true, time.GetUtcNow()), null]);
            var match = new Match(initial, session, journal);
            await match.Send("P1", "trick", new PlayCardCommand("TRICK", CardTrick, []));
            await match.Send("P1", "pass-1", new PassPriorityCommand());
            await match.Send("P2", "pass-2", new PassPriorityCommand());
            return match;
        }

        public async Task<ResolutionResult> Send(string player, string id, GameCommand command)
        {
            var result = await session.SubmitAsync(player, id, command, null, default);
            Assert.True(result.Accepted, result.ErrorMessage);
            Sent.Add((player, id, command));
            state = result.State;
            return result;
        }

        public Task<ResolutionResult> Answer(string option)
            => Send("P1", "answer-" + Sent.Count, new PayCostCommand(state.PendingRuleChoice!.Request.Id, "RULE_REPLACEMENT", [option]));

        public string Seen(string player) => Seen(session, player);

        public static string Seen(MatchSession session, string player)
            => JsonSerializer.Serialize(new { Snapshot = session.SnapshotFor(player), Prompt = session.PromptFor(player) });

        public MatchSession Restore()
        {
            var last = journal.Entries[^1];
            var commands = journal.Entries.Select(entry => new RecoveredCommand(entry.PlayerId, entry.ClientIntentId, entry.CommandType,
                entry.RawCommand, entry.StartedTick, entry.CompletedTick, entry.StartedEventSequence, entry.CompletedEventSequence,
                entry.Accepted, entry.ErrorMessage) { TypedCommand = entry.TypedCommand, ErrorCode = entry.ErrorCode, RuleInputs = entry.RuleInputs }).ToArray();
            var events = journal.Entries.SelectMany(entry => entry.Events.Select((item, index) =>
                new RecoveredEvent(entry.StartedEventSequence + index + 1, entry.CompletedTick, index, item))).ToArray();
            var views = last.Snapshots.ToDictionary(view => view.Key, view => new RecoveredPlayerView(view.Key, last.CompletedTick,
                last.CompletedEventSequence, view.Value, last.CompletedTick, last.CompletedEventSequence, last.Prompts[view.Key]));
            return MatchSession.Restore(new(initial.RoomId, last.CompletedTick, last.CompletedEventSequence, commands, events, views, [],
                state, initial, MatchReplayRedactor.BuildSpectatorFrame(last)) { OpeningSeed = initial.Seed }, new CoreRuleEngine(), journal);
        }
    }
}
