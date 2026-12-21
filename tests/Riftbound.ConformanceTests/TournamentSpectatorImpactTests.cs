using System.Diagnostics;
using Microsoft.AspNetCore.SignalR.Protocol;
using Riftbound.Api.Hubs;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Xunit.Abstractions;

namespace Riftbound.ConformanceTests;

public sealed class TournamentSpectatorImpactTests(ITestOutputHelper output)
{
    [Fact]
    public async Task EachCommittedActionReachesZeroOneOrThreeViewers()
    {
        var samples = new[] { 0, 1, 3 }.ToDictionary(n => n, _ => new Sample());
        // Rotate the order so each audience size sees the same turns and hand sizes.
        for (var game = 0; game < 3; game++)
            await GameHubJoinTests.MeasureTournamentAudience(game, samples);
        foreach (var (viewers, sample) in samples)
        {
            Assert.Equal(72, sample.Receipts.Count);
            Assert.Equal(72 * viewers, sample.Frames);
            output.WriteLine($"spectators={viewers} commands={sample.Receipts.Count} " +
                $"receiptP50Ms={Percentile(sample.Receipts, .50):F3} receiptP95Ms={Percentile(sample.Receipts, .95):F3} " +
                $"joins={sample.Joins.Count} joinP95Ms={Percentile(sample.Joins, .95):F3} " +
                $"frames={sample.Frames} frameBytesPerCommand={sample.Bytes / sample.Receipts.Count} " +
                $"allocatedPerCommand={sample.Allocated / sample.Receipts.Count} sampledMaxRss={sample.MaxRss}");
        }

        static double Percentile(List<double> times, double p) =>
            times.Count == 0 ? 0 : times.Order().ElementAt((int)Math.Ceiling(times.Count * p) - 1);
    }

    internal sealed class Sample
    {
        public List<double> Receipts { get; } = [];
        public List<double> Joins { get; } = [];
        public int Frames;
        public long Bytes;
        public long Allocated;
        public long MaxRss;
    }
}

public sealed partial class GameHubJoinTests
{
    internal static async Task MeasureTournamentAudience(int game, Dictionary<int, TournamentSpectatorImpactTests.Sample> samples)
    {
        var journal = new TournamentRoomJournal();
        var run = await CreateTournamentRoom(false, journal);
        var tournament = new TournamentHubRun(run, run.Registry, new());
        await tournament.Service.SweepAsync(default);
        var hubs = await JoinTournamentPlayers(run, tournament);
        var id = run.Session.RoomId;
        var viewers = new List<GameHub>();
        foreach (var name in new[] { "viewerone", "viewertwo", "viewerthree" })
            viewers.Add(await TournamentViewer(run, tournament, name));
        foreach (var (name, hub) in hubs)
            Assert.True((await hub.Ready(id, name, "ready")).Accepted);
        var protocol = GameHubMessagePackTests.Protocols().MessagePack;
        var sizes = new[] { 0, 1, 3 };
        var current = new TournamentSpectatorImpactTests.Sample();
        var watches = new Dictionary<string, string>();
        // Warm up joins, projection, encoding and the two command types before sampling.
        await Attach(3);
        await Act(new MulliganCommand([]));
        await Act(new MulliganCommand([]));
        await Turn();
        await Turn();
        for (var block = 0; block < 6; block++)
        {
            var count = sizes[(game + block) % sizes.Length];
            current = samples[count];
            await Attach(count);
            var before = GC.GetTotalAllocatedBytes(true);
            for (var turn = 0; turn < 4; turn++) await Turn();
            current.Allocated += GC.GetTotalAllocatedBytes(true) - before;
            current.MaxRss = Math.Max(current.MaxRss, Environment.WorkingSet);
        }
        await Attach(0);

        async Task Attach(int count)
        {
            foreach (var hub in viewers)
                if (watches.Remove(hub.Context.ConnectionId, out var watch))
                    Assert.True(hub.LeaveSpectator(watch).Data!.Left);
            foreach (var hub in viewers.Take(count))
            {
                var start = Stopwatch.GetTimestamp();
                var joined = await hub.JoinSpectator(id, new());
                current.Joins.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                watches.Add(hub.Context.ConnectionId, FrameData(joined).WatchId);
            }
            Assert.Equal(count, tournament.Spectators.Count(run.Session).Count);
        }

        async Task Turn()
        {
            for (var tap = 0; tap < 2; tap++)
            {
                var actor = journal.Entries[^1].AuthoritativeState.TurnPlayerId;
                var source = run.Session.PromptFor(actor).Candidates!.First(c => c.Action == CommandTypes.TapRune && c.Enabled);
                await Act(new TapRuneCommand(source.Sources!.First().Id));
            }
            await Act(new EndTurnCommand());
        }

        async Task Act(GameCommand command)
        {
            var board = journal.Entries[^1].AuthoritativeState;
            var actor = command is MulliganCommand ? ResolutionResult.OpeningMulliganPlayerId(board)! : board.TurnPlayerId;
            var intent = "measure-" + journal.Entries.Count;
            var raw = CityRaw(command);
            var start = Stopwatch.GetTimestamp();
            var receipt = await hubs[actor].SubmitIntent(id, actor, intent, raw);
            current.Receipts.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            Assert.True(receipt.Accepted, receipt.Message);

            // Wait and count actual encoded pushes outside the player receipt interval.
            var pending = new HashSet<string>(watches.Keys);
            while (pending.Count > 0)
            {
                var (connection, message) = await tournament.Audience.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
                Assert.True(pending.Remove(connection));
                var frame = Assert.IsType<SpectatorFrameDto>(message);
                Assert.Equal(watches[connection], frame.WatchId);
                Assert.Equal(journal.Entries[^1].CompletedTick, frame.Frame.Snapshot!.Tick);
                current.Frames++;
                current.Bytes += protocol.GetMessageBytes(new InvocationMessage("SpectatorFrame", [frame])).Length;
            }
        }
    }
}
