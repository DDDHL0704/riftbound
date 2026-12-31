using System.Text.Json;
using Riftbound.ConformanceTests;
using Riftbound.Contracts;
using Riftbound.Engine;

// Keep the legacy series runner unchanged. A pair starts at the first decision, after a real deal.
internal sealed partial class PairedWalk(int seed)
{
    private static readonly JsonSerializerOptions Json = JsonSerializerOptions.Web;
    private readonly Random random = new(seed ^ 0x473);
    private readonly SeriesWalk driver = new(seed);
    private readonly Dictionary<string, int> counts = [];
    private readonly HashSet<string> issues = [];
    private int step;
    private string action = "opening";
    private void Count(string name) => counts[name] = counts.GetValueOrDefault(name) + 1;
    private void Report(string kind, string path)
    {
        if (issues.Add(kind + ":" + path) && issues.Count <= 12)
            Console.WriteLine($"DIFF {seed} {step} {action} {kind} {path}");
    }

    internal static async Task<int> Run(string[] args)
    {
        IEnumerable<int> seeds;
        var mode = "both";
        if (args is ["pairs", "--seeds", _, ..] && args.Skip(2).All(s => int.TryParse(s, out var n) && n >= 0))
            seeds = args.Skip(2).Select(int.Parse).Distinct();
        else if (args is ["pairs", var first, var count, ..] && args.Length <= 4
            && int.TryParse(first, out var start) && start >= 0 && int.TryParse(count, out var size)
            && size > 0 && (long)start + size <= int.MaxValue
            && (args.Length == 3 || args[3] is "both" or "hidden" or "mirror"))
        {
            seeds = Enumerable.Range(start, size);
            if (args.Length == 4) mode = args[3];
        }
        else
        {
            Console.Error.WriteLine("Usage: SeriesWalk pairs FIRST COUNT [both|hidden|mirror] or pairs --seeds N ...");
            return 2;
        }

        int failed = 0;
        await Parallel.ForEachAsync(seeds, new ParallelOptions { MaxDegreeOfParallelism = 2 },
            async (value, _) =>
            {
                var walk = new PairedWalk(value);
                try { await walk.Play(mode); }
                catch (Exception ex)
                {
                    // Avoid command arguments, private object IDs and absolute file paths.
                    walk.Report("incomplete", ex.GetType().Name + " " + ex.TargetSite?.Name);
                }
                if (walk.issues.Count != 0) Interlocked.Increment(ref failed);
                Console.WriteLine($"PAIR {value} {(value % 2 == 0 ? "standard" : "sealed")} {walk.step} {walk.issues.Count} {JsonSerializer.Serialize(walk.counts)}");
            });
        return failed > 0 ? 1 : 0;
    }

    // Logical thinking time advances identically. All ownership and charging come from MatchSession.
    private sealed class Time : TimeProvider
    {
        public long Step { get; set; }
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => Step * 100;
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch.AddMilliseconds(GetTimestamp());
    }

    private sealed record Decision(int Number, MatchState Before, MatchClockDto? Clock,
        Dictionary<string, SnapshotDto> Snapshots, Dictionary<string, ActionPromptDto> Prompts,
        string Actor, string Intent, GameCommand Command, JsonElement Raw, MatchSession Room, ResolutionResult Result);

    private async Task Play(string mode)
    {
        var state = await driver.Deal(seed % 2 != 0);
        MatchClockDto? clock = null;
        if (mode != "hidden") StartMirrors(state);
        var resolution = new List<Decision>();
        Count("opening");
        while (state.Status == MatchStatuses.InProgress)
        {
            if (++step > 600) throw new InvalidOperationException("600 decisions without a result");
            var time = new Time { Step = step - 1 };
            var room = SeriesWalk.ResumePair(state, time, clock);
            time.Step++;
            var prompts = state.Seats.Keys.ToDictionary(k => k, room.PromptFor);
            var snapshots = state.Seats.Keys.ToDictionary(k => k, room.SnapshotFor);
            var prompt = prompts.Values.First(p => p.Actionable);
            var actor = prompt.PlayerId;
            action = string.Join(",", prompt.Actions);
            var command = await driver.NextForPair(state, prompt);
            action = actor + "/" + command.CmdType;
            Count(command.CmdType);
            if (state.PriorityPlayerId is not null) Count("priority");
            if (state.PriorityPlayerId is not null && command is PlayCardCommand or ActivateAbilityCommand) Count("response");
            if (state.FocusPlayerId is not null) Count("focus");
            var raw = JsonSerializer.SerializeToElement(command, command.GetType(), Json);
            var intent = "pair-" + step;
            var result = await room.SubmitAsync(actor, intent, command, raw, default);
            if (!result.Accepted)
            {
                Report("command", result.ErrorCode ?? "rejected");
                throw new InvalidOperationException(result.ErrorMessage);
            }
            var afterClock = result.Snapshots[actor].Clock;
            if (afterClock is { MatchRunning: true } && clock is { MatchRunning: true }
                && afterClock.MatchElapsedMs <= clock.MatchElapsedMs && result.OnlyFor is null)
                throw new InvalidOperationException("Clock did not advance");
            var decision = new Decision(step, state, clock, snapshots, prompts, actor, intent, command, raw, room, result);
            if (mode != "mirror")
            {
                // A choice can expose a card only when the suspended effect finishes.
                resolution.Add(decision);
                if (result.State.PendingRuleChoice is null)
                {
                    await CompareHidden(resolution);
                    resolution.Clear();
                }
            }
            if (mode != "hidden") await CompareMirrors(decision);
            state = result.State;
            clock = afterClock;
        }
        if (resolution.Count > 0 || state.Status != MatchStatuses.Finished) throw new InvalidOperationException(state.Status);
        Count("finished");
    }
}
