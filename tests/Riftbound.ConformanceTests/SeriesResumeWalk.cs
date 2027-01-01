using System.Text.Encodings.Web;
using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Riftbound.Persistence;
using Journal = Riftbound.ConformanceTests.SealedSubmittedOpeningTests.Journal;

namespace Riftbound.ConformanceTests;

// Keep the last 15 imports alive. Each sees the original accepted command and payload,
// never a newly selected answer from the resumed prompt.
public sealed class SeriesResumeWalk(int seed)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };
    private static readonly RuleInputIdentity Current = RuleInputIdentity.Current;
    private static readonly RuleInputIdentity Previous = new(Current.SchemaVersion, Current.Region, Current.Language,
        Current.AuthoritySha256, Current.CatalogSha256, new string('0', 64));
    private readonly MatchClockTests.TestClock time = new();
    private readonly Dictionary<long, MatchClockDto> clocks = [];
    private readonly Dictionary<string, int> counts = [], failures = [];
    private readonly List<string> examples = [];
    private readonly List<Branch> branches = [];
    private readonly string mode = (seed % 3) switch { 0 => "single", 1 => "series", _ => "sealed" };
    private int steps, games, resumed, continued, completed, terminal;
    private MatchState? previous;
    private string context = "";

    private sealed record Branch(int Start, IMatchSession Session, Journal Journal, IReadOnlyList<BattleResolutionState> History)
    {
        public MatchClockDto? Clock { get; set; }
        public string HistoryKey => History.FirstOrDefault()?.ResolutionId ?? "";
        public HashSet<string> RemovedHistory { get; } = History.Select(r => r.ResolutionId).ToHashSet();
    }

    public async Task<bool> Play()
    {
        try
        {
            await new SeriesWalk(seed).PlayForResume(mode, time, Step);
            if (branches.Count != 0 || terminal != 1 || completed != resumed) Fail("incomplete", steps);
            Console.WriteLine($"DONE {Report()}");
        }
        catch (Exception error)
        {
            var line = error.StackTrace?.Split('\n').FirstOrDefault(l => l.Contains("SeriesWalk.") || l.Contains("SeriesResumeWalk."));
            Console.WriteLine($"STOP {Report()} {error.GetType().Name} {line?.Trim()}");
            return false;
        }
        return failures.Count == 0;
    }

    private string Report() => JsonSerializer.Serialize(new
        { seed, mode, steps, games, resumed, continued, completed, terminal, counts, failures, examples });

    // Only public categories and reproducible coordinates go into CI logs.
    private void Fail(string reason, int start)
    {
        failures[reason] = failures.GetValueOrDefault(reason) + 1;
        var detail = $"{start} -> {context} {reason}";
        if (examples.Count < 4) examples.Add(detail);
        Console.WriteLine($"DIFF {seed} {detail}");
    }

    private async Task Step(int game, MatchJournalEntry entry, GameCommand? command, IMatchSession live)
    {
        var state = entry.AuthoritativeState;
        context = $"{game}/{++steps}/{entry.CommandType} t{state.Tick}";
        games = game;
        if (entry.Clock is { } clock) clocks[state.Tick] = clock;
        var expected = new Dictionary<string, byte[]>();
        byte[] Expected(Branch branch)
        {
            // Resume has its own journal. Drop exactly the battle records recorded
            // before this import, including their counters in both players' prompts.
            if (!expected.TryGetValue(branch.HistoryKey, out var value))
            {
                var source = branch.RemovedHistory.Count == 0 ? state : WithoutHistory(state, branch.RemovedHistory);
                var original = ReferenceEquals(source, state) ? live
                    : new MatchSession(source, new CoreRuleEngine(), NoopMatchJournal.Instance);
                value = expected[branch.HistoryKey] = Position(source, original);
            }
            return value;
        }
        var events = Bytes(entry.Events);
        var finished = state.Status == MatchStatuses.Finished;
        // Complete existing continuations even when this particular save cannot be imported.
        for (int i = branches.Count - 1; i >= 0; i--)
        {
            var branch = branches[i];
            try
            {
                var result = await Replay(branch, entry, command);
                if (!result.Accepted) Fail("rejected." + result.ErrorCode, branch.Start);
                else
                {
                    continued++;
                    Compare(Expected(branch), result.AuthoritativeState, branch);
                    if (!Same(events, Bytes(result.Events))) Fail("events", branch.Start);
                    Clock(branch, entry.Clock, initial: false);
                    if (!finished && steps - branch.Start < 15) continue;
                    completed++;
                }
            }
            catch (Exception error) { Fail("continue." + error.GetType().Name, branch.Start); }
            branches.RemoveAt(i);
        }

        if (finished) { terminal++; return; }
        Coverage(state);
        previous = state;
        try
        {
            var branch = await Import(entry);
            if (branch is null) return;
            resumed++;
            branches.Add(branch);
        }
        catch (Exception error) { Fail("import." + error.GetType().Name, steps); }

        async Task<Branch?> Import(MatchJournalEntry original)
        {
            var payload = JsonSerializer.Serialize(Version(state, state.RoomId, Previous), Json);
            var (saved, error) = PostgresDevelopmentMatchStore.ReadSnapshot(payload, validateForResume: true);
            var candidate = new DevelopmentMatchCandidate(state.RoomId, state.Status, original.RecordedAt, saved,
                state.Seats.Select(p => new DevelopmentMatchPlayer(p.Key, p.Value)).ToArray(), error);
            var room = $"RESUME-{seed}-{steps}";
            var moved = saved is null ? null : ResumedMatchState.In(room, saved);
            var reason = state.Seats.Keys.Select(candidate.ResumeErrorFor).FirstOrDefault(error => error is not null);
            if (reason is not null || moved is null)
            {
                Fail("blocked." + (reason ?? "IMPORT") +
                    (saved is null ? ".json" : moved is not null ? ".validation" :
                        MatchRecoveryValidator.ValidateStackForProjection(saved).Any() ? ".stack" :
                        saved.PendingRuleChoice is { } p && !CoreRuleEngine.HasRuleChoiceCheckpoint(saved, p)
                            ? ".checkpoint" : ".renew"), steps);
                return null;
            }
            var views = ResolutionResult.BuildSnapshots(moved);
            var prompts = ResolutionResult.BuildPrompts(moved);
            var invalid = MatchRecoveryValidator.ValidateComponentStateAndViews(moved,
                moved.Seats.Keys.ToDictionary(p => p, p => new RecoveredPlayerView(p, moved.Tick, 0,
                    views[p], moved.Tick, 0, prompts[p])), MatchReplayRedactor.BuildSpectatorFrame(room, moved.Tick, 0, [], moved));
            if (invalid.Count != 0) { Fail("blocked.views", steps); return null; }

            var restart = state.PendingRuleChoice is not null && moved.PendingRuleChoice is null;
            var journal = new Journal();
            var checkpoint = clocks.TryGetValue(moved.Tick, out var savedClock)
                ? PostgresDevelopmentMatchStore.ReadResumeClock(moved, JsonSerializer.Serialize(savedClock, Json)) : null;
            var session = MatchSession.CreateDevelopmentResume(moved, new CoreRuleEngine(), journal,
                NoopMatchPlayerStore.Instance, time, checkpoint);
            foreach (var player in moved.Seats.Keys) await session.EnsurePlayerAsync(player, default);
            var branch = new Branch(steps, session, journal, state.BattleResolutions);
            if (restart)
            {
                Fail("restart." + state.PendingRuleChoice!.Request.Kind, steps);
                var origin = WithoutHistory(state.PendingRuleChoice.Origin, branch.RemovedHistory);
                Compare(Position(origin, new MatchSession(origin, new CoreRuleEngine(), NoopMatchJournal.Instance)), moved, branch);
                Clock(branch, clocks.GetValueOrDefault(origin.Tick), initial: true);
                return null;
            }
            Compare(Expected(branch), moved, branch);
            Clock(branch, original.Clock, initial: true);
            return branch;
        }
    }

    private static async Task<MatchJournalEntry> Replay(Branch branch, MatchJournalEntry input, GameCommand? command)
    {
        var session = branch.Session;
        var player = input.PlayerId;
        var id = input.ClientIntentId;
        var raw = input.RawCommand;
        branch.Journal.Entries.Clear();
        switch (command)
        {
            case null: await session.EnsurePlayerAsync(player, default); break;
            case SubmitDeckCommand deck: await session.SubmitDeckAsync(player, id, deck, raw, default); break;
            case ReadyCommand: await session.ReadyAsync(player, id, raw, default); break;
            default: await session.SubmitAsync(player, id, command, raw, default); break;
        }
        return branch.Journal.Entries.Single();
    }

    private static MatchState Version(MatchState state, string room, RuleInputIdentity identity) =>
        MapFrames(state, s => s with { RoomId = room, RuleInputs = identity });

    private static MatchState WithoutHistory(MatchState state, HashSet<string> ids) =>
        MapFrames(state, s => s with
        {
            BattleResolutions = s.BattleResolutions.Where(r => !ids.Contains(r.ResolutionId)).ToArray()
        });

    // A choice embeds the previous game's archive too, via both its origin and its preview.
    private static MatchState MapFrames(MatchState state, Func<MatchState, MatchState> map)
    {
        RuleChoiceContinuation Choice(RuleChoiceContinuation p) => p with
        {
            Origin = MapFrames(p.Origin, map),
            Request = p.Request with
            {
                Preview = p.Request.Preview is { } preview ? MapFrames(preview, map) : null
            },
            IfKept = p.IfKept is { } kept ? Choice(kept) : null
        };
        var copy = map(state);
        if (state.LastCompletedSeriesGame is { } end)
            copy = copy with { LastCompletedSeriesGame = end with { State = MapFrames(end.State, map) } };
        return state.PendingRuleChoice is { } pending ? copy with { PendingRuleChoice = Choice(pending) } : copy;
    }

    private static byte[] Position(MatchState state, IMatchSession session)
    {
        ActionPromptDto Prompt(string player)
        {
            var prompt = session.PromptFor(player);
            // PromptIdFor prefixes the room. Keep the tick, player and action window.
            return prompt.PromptId is { } id && id.StartsWith(session.RoomId + ":", StringComparison.Ordinal)
                ? prompt with { PromptId = id[session.RoomId.Length..] } : prompt;
        }
        return Bytes(new
        {
            state = Version(state, "ROOM", Current),
            views = state.Seats.Keys.ToDictionary(p => p, p => session.SnapshotFor(p) with { Clock = null }),
            prompts = state.Seats.Keys.ToDictionary(p => p, Prompt)
        });
    }

    private static byte[] Bytes<T>(T value) => JsonSerializer.SerializeToUtf8Bytes(value, Json);

    private static bool Same(byte[] expected, byte[] actual)
    {
        if (expected.AsSpan().SequenceEqual(actual)) return true;
        using var left = JsonDocument.Parse(expected);
        using var right = JsonDocument.Parse(actual);
        return JsonElement.DeepEquals(left.RootElement, right.RootElement);
    }

    private void Compare(byte[] expected, MatchState state, Branch branch)
    {
        if (!RuleInputIdentity.IsCurrentState(state) || state.RoomId != branch.Session.RoomId)
            Fail("identity", branch.Start);
        var actual = Position(state, branch.Session);
        if (Same(expected, actual)) return;
        using var left = JsonDocument.Parse(expected);
        using var right = JsonDocument.Parse(actual);
        foreach (var section in left.RootElement.EnumerateObject())
        {
            var other = right.RootElement.GetProperty(section.Name);
            if (JsonElement.DeepEquals(section.Value, other)) continue;
            if (section.Name != "state") { Fail(section.Name, branch.Start); continue; }
            foreach (var field in section.Value.EnumerateObject())
                if (!other.TryGetProperty(field.Name, out var value) || !JsonElement.DeepEquals(field.Value, value))
                    Fail("state." + field.Name, branch.Start);
            foreach (var field in other.EnumerateObject())
                if (!section.Value.TryGetProperty(field.Name, out _)) Fail("state." + field.Name, branch.Start);
        }
    }

    private void Clock(Branch branch, MatchClockDto? source, bool initial)
    {
        var actual = branch.Session.SnapshotFor("alice").Clock;
        var prior = branch.Clock;
        branch.Clock = actual;
        if (actual is null || source is null)
        {
            if (source != actual) Fail("clock.presence", branch.Start);
            return;
        }
        if (!Same(Bytes(actual), Bytes(branch.Session.SnapshotFor("bob").Clock)))
            Fail("clock.viewers", branch.Start);
        // The first public command starts the imported clock. Time before that
        // command is deliberately free, subsequent 100 ms intervals are charged.
        var reset = prior is null || !prior.MatchRunning && source.MatchElapsedMs == 0;
        var running = !initial && source.MatchRunning;
        var total = initial ? source.MatchElapsedMs : reset ? 0 : prior!.MatchElapsedMs + (prior.MatchRunning ? 100 : 0);
        if (actual.MatchElapsedMs != total || actual.MatchRunning != running ||
            actual.PlayerElapsedMs.Count != source.PlayerElapsedMs.Count ||
            !actual.RunningPlayerIds.SequenceEqual(running ? source.RunningPlayerIds : []))
            Fail("clock.match", branch.Start);
        foreach (var (player, ms) in source.PlayerElapsedMs)
        {
            var expected = initial ? ms : reset ? 0 : prior!.PlayerElapsedMs[player]
                + (prior.RunningPlayerIds.Contains(player) ? 100 : 0);
            if (actual.PlayerElapsedMs.GetValueOrDefault(player, -1) != expected) Fail("clock.player", branch.Start);
        }
    }

    private void Coverage(MatchState state)
    {
        void Count(string key, bool hit)
        {
            if (!hit) return;
            if (!counts.ContainsKey(key)) Console.WriteLine($"HIT {seed} {context} {key}");
            counts[key] = counts.GetValueOrDefault(key) + 1;
        }
        var cards = state.CardObjects.Values;
        Count("payment", state.PendingPayment is not null || state.PendingRuleChoice is
            { Request.PowerCost: > 0 } or { Request.ManaCost: > 0 });
        Count("partial", state.PendingRuleChoice is { Answers.Count: > 0 } payment
            && !Same(Bytes(state.RunePools), Bytes(payment.Origin.RunePools)));
        Count("choice", state.PendingCardChoice is not null || state.PendingRuleChoice is not null);
        Count("target", state.StackItems.Any(s => s.PermanentPlayTargetsPending)
            || state.PendingCardChoice?.ChoiceWindow is "TRIGGER_CONFIRMATION" or "SPELL_TRIGGER_CONFIRMATION"
            || state.PendingRuleChoice?.Request.Kind == "TARGET_GROUP"
            || state.PendingCardChoice?.ChoiceWindow.Contains("TARGET", StringComparison.Ordinal) == true);
        Count("triggers", ResolutionResult.HasOpenOrderTriggersWindow(state));
        Count("assignment", ResolutionResult.HasOpenBattleDamageAssignmentWindow(state));
        Count("duel", state.SpellDuelState.IsActive);
        Count("start", state.TurnStartStep is not null);
        Count("end", state.EndStep is not null);
        Count("extra", state.ExtraTurnPlayerId is not null || state.ResumeTurnPlayerId is not null);
        Count("control", cards.Any(c => c.UnitControl is not null || c.EquipmentControl is not null));
        Count("standby", cards.Any(c => c.IsFaceDown));
        Count("departed", previous?.CardObjects.Values.Any(c => c.TokenFactoryCardNo is not null
            && !state.CardObjects.ContainsKey(c.ObjectId)) == true && state.Status == MatchStatuses.InProgress);
        Count("copy", cards.Any(c => c.AttachmentUnitCopies is not null || c.CopyFaceTransitions?.Count > 0)
            || state.StackItems.Any(s => s.SelfCopySource is not null || s.ReflexiveCopy is not null));
        Count("replacement", state.PendingRuleChoice?.Request.Kind.Contains("REPLACEMENT", StringComparison.Ordinal) == true);
        Count("once", state.RuleTextModeUses is { Uses.Count: > 0 } || state.UntilEndOfTurnEffects.Any(
            m => m.StartsWith("UNIT_EVENT_ONCE:", StringComparison.Ordinal)
                || m.StartsWith("DEATH_OBSERVER_ONCE:", StringComparison.Ordinal))
            || cards.Any(c => c.UntilEndOfTurnEffects.Any(m => m.StartsWith("REPLACEMENT_ONCE:", StringComparison.Ordinal))));
        Count("temporary", state.UntilEndOfTurnEffects.Count > 0 || cards.Any(c => c.UntilEndOfTurnEffects.Count > 0));
        Count("sideboard", games > 1 && state.Status == MatchStatuses.Seating);
        Count("second", games == 2 && state.Phase == MatchPhases.Mulligan);
        Count("third", games == 3 && state.Phase == MatchPhases.Mulligan);
    }
}
