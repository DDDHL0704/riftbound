using System.Text.Json;
using Riftbound.Api;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed partial class GameHubJoinTests
{
    private sealed class Activity
    {
        public LadderTests.TestClock Clock { get; } = new(DateTimeOffset.Parse("2026-12-18T00:00:00Z"));
        public MatchClockTests.Journal Journal { get; } = new();
        public InMemoryMatchSessionRegistry Sessions { get; }
        public InMemoryPublicMatchDirectory Rooms { get; } = new();
        public InMemoryTournamentStore Tournaments { get; } = new();
        public InMemoryMatchmakingQueue Quick { get; }
        public RankedMatchmakingQueue Ranked { get; }
        public LobbyActivity Lobby { get; }

        public Activity()
        {
            Sessions = new(new CoreRuleEngine(), Journal, NoopMatchRecoveryStore.Instance, NoopMatchPlayerStore.Instance,
                MatchSessionOptions.ForOpeningRule(OpeningRules.Standard), timeProvider: Clock);
            Quick = new(Sessions);
            Ranked = new(Sessions, new InMemoryMatchResultStore(), Clock);
            Lobby = new(Sessions, Rooms, Quick, Ranked, Tournaments, Clock);
        }

        public async Task<LobbyModesDto> Refresh()
        {
            Clock.Advance(TimeSpan.FromSeconds(1));
            return (await Lobby.GetStatsAsync(default)).Modes;
        }
    }

    [Theory]
    [InlineData(MatchModes.Quick)]
    [InlineData(MatchModes.Ranked)]
    public async Task LobbyActivityCountsAccountsThenOnlyStartedGames(string mode)
    {
        var a = new Activity();
        IMatchmakingQueue queue = mode == MatchModes.Quick ? a.Quick : a.Ranked;
        LobbyQueueDto Count(LobbyModesDto modes) => mode == MatchModes.Quick ? modes.Quick : modes.Ranked;
        var deck = await QueueDeckAsync();
        foreach (var tab in new[] { "one", "two" })
            Assert.Equal(MatchmakingStates.Queued, (await queue.EnqueueAsync("alice", tab, default, deck: deck)).State);
        Assert.Equal(new LobbyQueueDto(1, 0), Count(await a.Refresh()));
        var pair = await queue.EnqueueAsync("bob", "three", default, deck: deck);
        Assert.Equal(MatchmakingStates.Matched, pair.State);
        var session = Assert.IsType<MatchSession>(await a.Sessions.FindAsync(pair.RoomId!, default));
        Assert.Equal(new LobbyQueueDto(0, 0), Count(await a.Refresh()));
        Assert.Empty((await a.Lobby.ListRoomsAsync(new(), "alice", default)).Matches);
        Assert.Empty((await a.Lobby.GetMatchesAsync(default)).Matches);
        foreach (var handle in session.Players)
            Assert.True((await session.ReadyAsync(handle, "ready", null, default)).Accepted);
        Assert.Equal(new LobbyQueueDto(0, 1), Count(await a.Refresh()));
        var stats = await a.Lobby.GetStatsAsync(default);
        var list = await a.Lobby.GetMatchesAsync(default);
        Assert.Equal(stats.UpdatedAt, list.UpdatedAt);
        Assert.Empty((await a.Lobby.ListRoomsAsync(new(), "visitor", default)).Matches);
        Assert.Empty(list.Matches);
        Assert.Empty(await a.Rooms.ListOpenAsync(default));

        Assert.True((await session.SubmitAsync("bob", "end", new SurrenderCommand(), null, default)).Accepted);
        Assert.Same(list, await a.Lobby.GetMatchesAsync(default));
        Assert.Equal(new LobbyQueueDto(0, 0), Count(await a.Refresh()));
        Assert.Empty((await a.Lobby.GetMatchesAsync(default)).Matches);
    }

    [Theory]
    [InlineData(MatchModes.Friend)]
    [InlineData(MatchModes.Sealed)]
    [InlineData(MatchModes.Practice)]
    public async Task LobbyActivityCountsVisibleRoomsAndOmitsPracticePlayers(string mode)
    {
        var a = new Activity();
        var practice = mode == MatchModes.Practice;
        var isSealed = mode == MatchModes.Sealed;
        var options = isSealed ? MatchSessionOptions.ForSealed("OGN", 1)
            : MatchSessionOptions.ForOpeningRule(OpeningRules.Standard) with { Mode = practice ? mode : null };
        var (session, _) = await a.Sessions.CreatePlayerRoomAsync("PUBLIC", "alice", options, default);
        await a.Rooms.CreateAsync("PUBLIC", "alice", isSealed
            ? new(MatchFormats.Sealed, "OGN") : new(Practice: practice), default);
        var waiting = await a.Refresh();
        Assert.Equal(mode == MatchModes.Friend ? 1 : 0, waiting.Friend.Waiting);
        Assert.Equal(isSealed ? 1 : 0, waiting.Sealed.Waiting);
        await a.Sessions.JoinPlayerRoomAsync("PUBLIC", "bob", default);
        await a.Rooms.NotifyPlayerJoinedAsync("PUBLIC", "bob", default);
        var seated = await a.Refresh();
        Assert.Equal(0, seated.Friend.Waiting + seated.Sealed.Waiting);
        Assert.Empty((await a.Lobby.GetMatchesAsync(default)).Matches);
        if (isSealed)
        {
            var chooser = session.SnapshotFor("alice").Series!.PlayOrderChooserPlayerId!;
            Assert.True((await session.SubmitAsync(chooser, "order", new ChoosePlayOrderCommand(true), null, default)).Accepted);
        }
        foreach (var handle in session.Players)
        {
            MatchmakingDeckDto deck;
            if (isSealed)
            {
                var pool = a.Journal.Entries[^1].AuthoritativeState.PlayerSealedPools![handle];
                var built = await SealedSubmittedOpeningTests.Deck(pool, false, false);
                deck = new(built.LegendCardNo, built.ChampionCardNo, built.MainDeck, built.RuneDeck, built.Battlefields);
            }
            else deck = await QueueDeckAsync();
            var submitted = await session.SubmitDeckAsync(handle, "deck", new(deck.LegendCardNo, deck.ChampionCardNo,
                deck.MainDeck, deck.RuneDeck, deck.Battlefields), null, default);
            Assert.True(submitted.Accepted, submitted.ErrorMessage);
        }
        foreach (var handle in session.Players)
            Assert.True((await session.ReadyAsync(handle, "ready", null, default)).Accepted);
        var started = a.Clock.GetUtcNow().UtcDateTime;
        var playing = await a.Refresh();
        Assert.Equal(mode == MatchModes.Friend ? 1 : 0, playing.Friend.Playing);
        Assert.Equal(isSealed ? 1 : 0, playing.Sealed.Playing);
        Assert.Equal(practice ? 1 : 0, playing.Practice.Playing);
        var list = await a.Lobby.GetMatchesAsync(default);
        if (practice)
        {
            Assert.Empty(list.Matches);
            Assert.Empty((await a.Lobby.ListRoomsAsync(new(), "alice", default)).Matches);
        }
        else
        {
            var match = Assert.Single(list.Matches);
            Assert.Equal(session.RoomId, match.RoomId);
            Assert.Equal(mode, match.Mode);
            Assert.Equal(started, match.StartedAt);
            Assert.Equal(new[] { "alice", "bob" }, match.Players.Select(p => p.Handle).Order());
            var json = JsonSerializer.SerializeToElement(list, JsonSerializerOptions.Web);
            Assert.Equal(["matches", "updatedAt"], Keys(json));
            var row = json.GetProperty("matches")[0];
            Assert.Equal(["allowSpectators", "mode", "players", "roomId", "startedAt", "turn"], Keys(row));
            Assert.True(row.GetProperty("allowSpectators").GetBoolean());
            Assert.All(row.GetProperty("players").EnumerateArray(), p => Assert.Equal(["handle", "score"], Keys(p)));
            Assert.EndsWith("Z", row.GetProperty("startedAt").GetString());
        }
        Assert.True((await session.SubmitAsync("alice", "end", new SurrenderCommand(), null, default)).Accepted);
        Assert.Equal(seated, await a.Refresh());
        Assert.Empty((await a.Lobby.GetMatchesAsync(default)).Matches);

        static string[] Keys(JsonElement value) => value.EnumerateObject().Select(p => p.Name).Order().ToArray();
    }

    [Fact]
    public async Task LobbyActivityKeepsTournamentsSeparateAndStatsAnonymous()
    {
        var a = new Activity();
        var run = await CreateTournamentRoom(false, new TournamentRoomJournal(), a.Clock);
        var service = new TournamentService(run.Store, run.Accounts, run.Decks, a.Clock);
        var lobby = new LobbyActivity(run.Registry, a.Rooms, a.Quick, a.Ranked, run.Store, a.Clock);
        var registration = await service.CreateAsync("alice", new("secret title", TournamentFormat.Swiss,
            TournamentGameFormat.Sealed, 4, "OGN"), default);
        var room = new TournamentRoomService(run.Store, run.Registry);
        foreach (var handle in run.Session.Players)
        {
            await room.ClaimAsync(run.TournamentId, run.PairingId, 1, handle, default);
            Assert.True((await run.Session.ReadyAsync(handle, "ready", null, default)).Accepted);
        }
        var stats = await lobby.GetStatsAsync(default);
        Assert.Equal("""{"modes":{"ranked":{"queued":0,"playing":0},"quick":{"queued":0,"playing":0},"friend":{"waiting":0,"playing":0},"sealed":{"waiting":0,"playing":0},"practice":{"playing":0}},"tournament":{"registering":1},"updatedAt":"2026-12-18T00:00:00Z"}""",
            JsonSerializer.Serialize(stats, JsonSerializerOptions.Web));
        Assert.Empty((await lobby.GetMatchesAsync(default)).Matches);
        Assert.Empty((await lobby.ListRoomsAsync(new(), "alice", default)).Matches);
        Assert.True((await run.Session.SubmitAsync(run.Session.Players[0], "end", new SurrenderCommand(), null, default)).Accepted);
        foreach (var handle in new[] { "anna", "ben", "carol", "dylan" })
        {
            Assert.Equal(PlayerIdentityStatus.Registered, await run.Accounts.RegisterAsync(handle, "test-hash", default));
            await service.RegisterAsync(registration.Id, handle, null, default);
        }
        await service.StartAsync(registration.Id, "alice", default);
        a.Clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(0, (await lobby.GetStatsAsync(default)).Tournament.Registering);
        Assert.Empty((await lobby.GetMatchesAsync(default)).Matches);
    }

    [Fact]
    public async Task LobbyActivityUsesActualTurnAndNonzeroScores()
    {
        var game = await FullGameEndToEndTests.BattlefieldOpening.Start("SCORES", "OGN·284/298", "OGN·290/298");
        await game.PassResponses();
        await game.Act("P1", new EndTurnCommand());
        Assert.Equal(1, game.State.PlayerScores["P1"]);
        var a = new Activity();
        await a.Sessions.CreateDevelopmentResumeAsync("SCORES", game.State, default);
        var match = Assert.Single((await a.Lobby.GetMatchesAsync(default)).Matches);
        var row = Assert.Single((await a.Lobby.ListRoomsAsync(new(), "viewer", default)).Matches);
        Assert.Equal(game.State.TurnNumber, row.Turn);
        Assert.All(row.Players, player => Assert.Equal(game.State.PlayerScores[player.Handle], player.Score));
        Assert.Equal(game.State.TurnNumber, match.Turn);
        Assert.All(match.Players, player => Assert.Equal(game.State.PlayerScores[player.Handle], player.Score));
    }
}
