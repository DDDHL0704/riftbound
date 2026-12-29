using Riftbound.Api.Hubs;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed partial class GameHubJoinTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TournamentSpectatorEntryAndAdmissionDoNotClaimASeatOrRecordArrival(bool allowed)
    {
        var journal = new TournamentRoomJournal();
        var run = await CreateTournamentRoom(false, journal, allowSpectators: allowed);
        var tournament = new TournamentHubRun(run, run.Registry, new());
        await tournament.Service.SweepAsync(default);
        var viewer = await TournamentViewer(run, tournament);
        var id = run.Session.RoomId;
        var players = run.Session.Players;
        var hubs = await JoinTournamentPlayers(run, tournament);
        Assert.True((await hubs[players[0]].Ready(id, players[0], "ready")).Accepted);
        Assert.False((await Table(viewer)).CanSpectate);
        await ExpectSpectatorError(ErrorCodes.MatchNotStarted, () => viewer.JoinSpectator(id, new()));
        Assert.True((await hubs[players[1]].Ready(id, players[1], "ready")).Accepted);
        var before = await run.Store.FindAsync(run.TournamentId, default);
        var count = journal.Entries.Count;
        var targets = await hubs[players[0]].RequestRewindTargets(id);
        Assert.Null(targets.Error);
        Assert.Empty(targets.Targets);
        Assert.False(run.Session.RewindAllowed);
        var otherTab = tournament.Hub(players[0], "-other");
        Assert.False((await Table(otherTab)).CanSpectate);
        await ExpectSpectatorError(ErrorCodes.PlayerInMatch, () => otherTab.JoinSpectator(id, new()));
        Assert.Equal(allowed, (await Table(viewer)).CanSpectate);
        if (allowed)
        {
            var first = FrameData(await viewer.JoinSpectator(id, new()));
            var denied = await viewer.RequestRewindTargets(id);
            Assert.Equal(ErrorCodes.SpectatorReadOnly, denied.Error?.Code);
            Assert.Empty(denied.Targets);
            Assert.All(first.Frame.Snapshot!.Table.Players, seat =>
            {
                Assert.Equal("spectator", seat.Perspective);
                Assert.Empty(seat.Zones.Hand);
                Assert.True(seat.Zones.HandHidden > 0);
            });
            Assert.Equal(first.WatchId, FrameData(await viewer.SyncSpectator(first.WatchId)).WatchId);
            Assert.False(tournament.Connections.IsInRoom("viewer", id));
            Assert.Null((await viewer.GetTournament(run.TournamentId))!.MyMatch);
            Assert.Equal(1, tournament.Spectators.Count(run.Session).Count);
            Assert.True(viewer.LeaveSpectator(first.WatchId).Data!.Left);
        }
        else
            await ExpectSpectatorError(ErrorCodes.SpectatingDisabled, () => viewer.JoinSpectator(id, new()));
        Assert.Equal(0, tournament.Spectators.Count(run.Session).Count);
        Assert.Equal(before, await run.Store.FindAsync(run.TournamentId, default));
        Assert.Equal(count, journal.Entries.Count);

        async Task<TournamentPairingDto> Table(GameHub hub) =>
            Assert.Single((await hub.GetTournament(run.TournamentId))!.Pairings, p => p.RoomId == id);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TournamentSpectatorReceivesFinalFrameBeforeWithdrawalOrDisconnectEndsTheWatch(bool withdraw)
    {
        var clock = new TournamentTestClock();
        var run = await CreateTournamentRoom(false, new(), clock);
        var tournament = new TournamentHubRun(run, run.Registry, new(), clock);
        await tournament.Service.SweepAsync(default);
        var hubs = await JoinTournamentPlayers(run, tournament);
        var id = run.Session.RoomId;
        foreach (var (player, hub) in hubs)
            Assert.True((await hub.Ready(id, player, "ready")).Accepted);
        var viewer = await TournamentViewer(run, tournament);
        var watch = FrameData(await viewer.JoinSpectator(id, new()));
        var loser = run.Session.Players[0];
        if (withdraw)
            Assert.NotNull(await hubs[loser].WithdrawTournament(run.TournamentId));
        else
        {
            await hubs[loser].OnDisconnectedAsync(null);
            await tournament.Service.SweepAsync(default);
            clock.Advance(TournamentHubService.DisconnectGrace + TimeSpan.FromSeconds(1));
            await tournament.Service.SweepAsync(default);
        }

        var final = await tournament.Receive<SpectatorFrameDto>("viewer");
        Assert.Equal((watch.WatchId, "matchEnded"), (final.WatchId, final.Frame.Phase));
        Assert.Equal(new SpectatorEndedDto(id, watch.WatchId, "finished"), await tournament.Receive<SpectatorEndedDto>("viewer"));
        Assert.Equal(0, tournament.Spectators.Count(run.Session).Count);
        var pair = Assert.Single((await viewer.GetTournament(run.TournamentId))!.Pairings, p => p.RoomId == id);
        Assert.Equal(withdraw ? "Withdrawal" : "Disconnect", pair.Reason);
        Assert.False(pair.CanSpectate);
    }

    [Fact]
    public async Task TournamentSpectatorBetweenGamesWaitsForPlayerRecoveryAndRejoinsWithANewWatch()
    {
        var journal = new TournamentRoomJournal();
        var clock = new TournamentTestClock();
        var run = await CreateTournamentRoom(true, journal, clock);
        var results = new InMemoryMatchResultStore();
        var tournament = new TournamentHubRun(run, run.Registry, results, clock);
        await tournament.Service.SweepAsync(default);
        var hubs = await JoinTournamentPlayers(run, tournament);
        var players = run.Session.Players;
        var id = run.Session.RoomId;
        var chooser = run.Session.SnapshotFor(players[0]).Series!.PlayOrderChooserPlayerId!;
        Assert.True((await hubs[chooser].SubmitIntent(id, chooser, "order", CityRaw(new ChoosePlayOrderCommand(true)))).Accepted);
        foreach (var player in players)
            Assert.True((await hubs[player].SubmitIntent(id, player, "field",
                CityRaw(new ChooseSeriesBattlefieldCommand(run.Deck.Battlefields[0])))).Accepted);
        foreach (var player in players)
            Assert.True((await hubs[player].Ready(id, player, "ready")).Accepted);

        var viewer = await TournamentViewer(run, tournament);
        var watch = FrameData(await viewer.JoinSpectator(id, new()));
        Assert.True((await hubs[chooser].SubmitIntent(id, chooser, "end", CityRaw(new SurrenderCommand()))).Accepted);
        Assert.Equal("gameEnded", (await tournament.Receive<SpectatorFrameDto>("viewer")).Frame.Phase);
        var waiting = (await tournament.Receive<SpectatorFrameDto>("viewer")).Frame;
        Assert.Equal((2, "betweenGames"), (waiting.GameNumber, waiting.Phase));
        Assert.Null(waiting.Snapshot);
        Assert.Equal("betweenGames", FrameData(await viewer.SyncSpectator(watch.WatchId)).Frame.Phase);
        await viewer.OnDisconnectedAsync(null);
        Assert.Equal(0, tournament.Spectators.Count(run.Session).Count);

        var entries = journal.Entries.Where(e => e.RoomId == id).ToArray();
        var registry = await RecoverTournamentRegistry(entries, journal, clock);
        var cold = new TournamentHubRun(run, registry, results, clock);
        var back = cold.Hub("viewer");
        Assert.DoesNotContain((await back.GetTournament(run.TournamentId))!.Pairings, p => p.CanSpectate);
        await ExpectSpectatorError(ErrorCodes.MatchNotFound, () => back.JoinSpectator(id, new()));
        Assert.Null(await registry.FindAsync(id, default));
        await JoinTournamentPlayers(run, cold);
        Assert.Equal(id, Assert.Single((await back.GetTournament(run.TournamentId))!.Pairings, p => p.CanSpectate).RoomId);
        var resumed = FrameData(await back.JoinSpectator(id, new()));
        Assert.NotEqual(watch.WatchId, resumed.WatchId);
        Assert.Equal((2, "betweenGames"), (resumed.Frame.GameNumber, resumed.Frame.Phase));
        Assert.Null(resumed.Frame.Snapshot);
        Assert.Equal(waiting.Wins, resumed.Frame.Wins);
        back.LeaveSpectator(resumed.WatchId);
    }

    [Fact]
    public async Task TournamentSpectatorRechecksLatestAttemptEvenIfOldSessionIsStillLive()
    {
        var run = await CreateTournamentRoom(false, new(), format: TournamentFormat.SingleElimination);
        var tournament = new TournamentHubRun(run, run.Registry, new());
        await tournament.Service.SweepAsync(default);
        var players = await JoinTournamentPlayers(run, tournament);
        var old = run.Session.RoomId;
        foreach (var (player, hub) in players)
            Assert.True((await hub.Ready(old, player, "ready")).Accepted);
        var viewer = await TournamentViewer(run, tournament);
        var watch = FrameData(await viewer.JoinSpectator(old, new()));

        // Exercise the reservation boundary independently of how a game reaches a draw.
        var service = new TournamentService(run.Store, run.Accounts, run.Decks, tournament.Clock);
        var next = new TournamentRoom(run.PairingId, 2, "RB-TOUR-REMATCH");
        await service.SaveRoomAsync(run.TournamentId, next, default);
        await ExpectSpectatorError(ErrorCodes.SpectatingDisabled, () => viewer.SyncSpectator(watch.WatchId));
        Assert.Equal(new SpectatorEndedDto(old, watch.WatchId, "revoked"), await tournament.Receive<SpectatorEndedDto>("viewer"));
        await ExpectSpectatorError(ErrorCodes.SpectatingDisabled, () => viewer.JoinSpectator(old, new()));
        await tournament.Service.SweepAsync(default);
        Assert.DoesNotContain((await viewer.GetTournament(run.TournamentId))!.Pairings, p => p.CanSpectate);
        foreach (var (player, hub) in players)
        {
            var target = await Target(hub, run.TournamentId);
            Assert.Equal((2, next.RoomId), (target.Attempt, target.RoomId));
            Assert.NotNull(await hub.JoinTournamentMatch(target));
        }
        foreach (var (player, hub) in players)
            Assert.True((await hub.Ready(next.RoomId, player, "ready")).Accepted);
        var live = Assert.Single((await viewer.GetTournament(run.TournamentId))!.Pairings, p => p.CanSpectate);
        Assert.Equal(next.RoomId, live.RoomId);
        var replacement = FrameData(await viewer.JoinSpectator(live.RoomId!, new()));
        Assert.Equal(next.RoomId, replacement.RoomId);
        viewer.LeaveSpectator(replacement.WatchId);
    }

    private static async Task<GameHub> TournamentViewer(TournamentRoomRun run, TournamentHubRun tournament, string name = "viewer")
    {
        Assert.Equal(PlayerIdentityStatus.Registered, await run.Accounts.RegisterAsync(name, "test-hash", default));
        return tournament.Hub(name);
    }
}
