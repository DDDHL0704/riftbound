using System.Diagnostics;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.SignalR.Protocol;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Riftbound.Api;
using Riftbound.Api.Hubs;
using Riftbound.Contracts;
using Riftbound.Engine;
using Riftbound.Persistence;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed partial class GameHubJoinTests
{
    [Theory]
    [InlineData(true, false, 3)]
    [InlineData(true, true, 2)]
    [InlineData(false, true, 2)]
    public async Task TwoPlayerDraftSpectatorsFollowOnlyStartedGamesThroughRematch(bool allow, bool resume, int games)
    {
        var journal = new TournamentRoomJournal();
        var fixture = new SocialLobbyFixture(journal);
        var subscriptions = fixture.EnableSpectators();
        var (alice, _) = await fixture.Register("alice");
        var (bob, _) = await fixture.Register("bob");
        var (viewer, clients) = await fixture.Register("carol");
        await Befriend(viewer, "carol", alice, "alice");
        var settings = DraftSettings(false) with { AllowSpectators = allow };
        var created = (await alice.CreatePublicMatchWithOptions("alice", settings))!;
        var id = created.Match.RoomId;
        await bob.JoinRoom(id, "bob");
        var room = Assert.IsType<MatchSession>(await fixture.Sessions.FindAsync(id, default));
        var original = journal.Entries[^1].AuthoritativeState.Draft!;
        var seed = journal.Entries[^1].AuthoritativeState.Seed;
        await CheckPreparing();

        for (var pick = 1; pick <= 103; pick++)
        {
            await PickFromHub(room, alice, bob, pick);
            if (pick != 35) continue;
            var before = room.SnapshotFor("alice");
            var prompt = room.PromptFor("alice");
            await alice.OnDisconnectedAsync(null);
            var back = fixture.Connect("alice-back");
            alice = back.Hub;
            Assert.True((await alice.SignIn("alice", SocialLobbyFixture.Key)).Authenticated);
            await alice.Reconnect(id, "alice", created.PlayerSession.ReconnectToken);
            var snapshot = Assert.IsType<SnapshotDto>(Assert.Single(back.Clients.CallerClient.Snapshots).Payload);
            var restored = Assert.IsType<ActionPromptDto>(Assert.Single(back.Clients.CallerClient.Prompts).Payload);
            Assert.Equal(MatchStateHasher.HashValue(before.Draft), MatchStateHasher.HashValue(snapshot.Draft));
            Assert.Equal(MatchStateHasher.HashValue(prompt), MatchStateHasher.HashValue(restored));
            await CheckPreparing();
        }

        ReplayBaseline? baseline = null;
        if (resume)
        {
            // Copy the real 103rd checkpoint through the resume endpoint, not the old command stream.
            var source = journal.Entries[^1].AuthoritativeState;
            var before = source.Seats.Keys.ToDictionary(player => player, player => room.SnapshotFor(player).Draft);
            await alice.OnDisconnectedAsync(null);
            await bob.OnDisconnectedAsync(null);
            var resumed = await ResumeDraft(fixture, source);
            Assert.NotEqual(id, resumed.RoomId);
            Assert.Equal((id, true, allow), (resumed.SourceRoomId, resumed.TwoPlayerDraft, resumed.AllowSpectators));
            id = resumed.RoomId;
            room = Assert.IsType<MatchSession>(await fixture.Sessions.FindAsync(id, default));
            baseline = new(source.Tick, false, source.SeriesState!.Games);
            alice = fixture.Connect("alice-resumed").Hub;
            bob = fixture.Connect("bob-resumed").Hub;
            Assert.True((await alice.SignIn("alice", SocialLobbyFixture.Key)).Authenticated);
            Assert.True((await bob.SignIn("bob", SocialLobbyFixture.Key)).Authenticated);
            await alice.Reconnect(id, "alice", resumed.PlayerSession.ReconnectToken);
            await bob.JoinRoom(id, "bob");
            foreach (var player in new[] { "alice", "bob" })
                Assert.Equal(MatchStateHasher.HashValue(before[player]), MatchStateHasher.HashValue(room.SnapshotFor(player).Draft));
        }

        await CheckPreparing();
        await PickFromHub(room, alice, bob, 104);
        var split = journal.Entries[^1].AuthoritativeState;
        Assert.Equal(seed, split.Seed);
        Assert.Equal(104, split.CompletedDraft!.Picks.SelectMany(p => p).Distinct().Count());
        Assert.Equal(resume ? 1 : 104, journal.Entries.Count(e => e.RoomId == id && e.CommandType == CommandTypes.DraftPick));
        foreach (var player in new[] { "alice", "bob" })
        {
            var view = room.SnapshotFor(player);
            Assert.Null(view.Draft);
            Assert.Equal(52, view.SealedPool!.Pool.Sum(row => row.Count));
        }
        await CheckPreparing();

        string? watchId = null;
        long seq = 0;
        var connection = "carol";
        for (var game = 1; game <= games; game++)
        {
            await Act(room.SnapshotFor("alice").Series!.PlayOrderChooserPlayerId!, new ChoosePlayOrderCommand(true));
            foreach (var player in new[] { "alice", "bob" })
            {
                var deck = await SealedSubmittedOpeningTests.Deck(split.PlayerSealedPools![player], false, false, 1);
                await Act(player, new SubmitDeckCommand(deck.LegendCardNo, deck.ChampionCardNo,
                    deck.MainDeck, deck.RuneDeck, deck.Battlefields));
            }
            await Act("alice", new ReadyCommand());
            if (game == 1) await CheckPreparing();
            else if (allow)
            {
                var waiting = FrameData(await viewer.SyncSpectator(watchId!));
                Assert.Equal((seq, "betweenGames"), (waiting.Seq, waiting.Frame.Phase));
                Assert.Null(waiting.Frame.Snapshot);
                Assert.Empty(waiting.Frame.Events);
            }
            await Act("bob", new ReadyCommand());
            var opening = journal.Entries[^1].AuthoritativeState;
            Assert.Equal(MatchStateHasher.HashValue(split.PlayerSealedPools), MatchStateHasher.HashValue(opening.PlayerSealedPools));
            await CheckEntry(allow);
            if (!allow)
                await ExpectSpectatorError(ErrorCodes.SpectatingDisabled, () => viewer.JoinSpectator(id, new()));
            else if (game == 1)
            {
                var joined = await viewer.JoinSpectator(id, new());
                var first = FrameData(joined);
                Assert.Equal((1, "playing", 0L), (first.Frame.GameNumber, first.Frame.Phase, first.Seq));
                CheckDraftBoard(first.Frame, opening);
                CheckDraftWire(joined, opening);
                Assert.True(viewer.LeaveSpectator(first.WatchId).Data!.Left);
                Assert.Equal(0, subscriptions.Count(room).Count);
                var again = FrameData(await viewer.JoinSpectator(id, new()));
                Assert.NotEqual(first.WatchId, again.WatchId);
                await viewer.OnDisconnectedAsync(null);
                Assert.Equal(0, subscriptions.Count(room).Count);
                connection = "carol-back";
                var back = fixture.Connect(connection);
                viewer = back.Hub;
                Assert.True((await viewer.SignIn("carol", SocialLobbyFixture.Key)).Authenticated);
                await ExpectSpectatorError(ErrorCodes.SpectatorNotJoined, () => viewer.SyncSpectator(again.WatchId));
                watchId = FrameData(await viewer.JoinSpectator(id, new())).WatchId;
                Assert.NotEqual(again.WatchId, watchId);
                Assert.Empty(back.Clients.CallerClient.Prompts);
                Assert.Empty(back.Clients.CallerClient.Snapshots);
            }
            else await Read(game, "playing");

            var actor = opening.ActivePlayerId;
            await Act(actor, new MulliganCommand(opening.PlayerZones[actor].Hand.Take(1).ToArray()));
            if (allow) await Read(game, "playing");
            await Act(game == 2 && games == 3 ? "alice" : "bob", new SurrenderCommand());
            if (!allow) continue;
            var end = await Read(game, game == games ? "matchEnded" : "gameEnded");
            Assert.Contains(end.Events, e => e.Kind == "SERIES_GAME_COMPLETED");
            if (game < games)
            {
                var waiting = await Read(game + 1, "betweenGames");
                Assert.Null(waiting.Snapshot);
                Assert.Empty(waiting.Events);
                Assert.Equal(end.Wins, waiting.Wins);
            }
            else
            {
                Assert.Equal((2, games - 2), (end.Wins!["alice"], end.Wins["bob"]));
                Assert.Equal(new SpectatorEndedDto(id, watchId!, "finished"),
                    await fixture.ReadSpectatorAsync<SpectatorEndedDto>(connection));
            }
        }

        Assert.Equal(MatchStatuses.Finished, room.Status);
        Assert.Equal(0, subscriptions.Count(room).Count);
        Assert.False(fixture.SpectatorMessages.Reader.TryRead(out _));
        Assert.Empty(clients.CallerClient.Snapshots);
        Assert.Empty(clients.CallerClient.Prompts);
        Assert.Empty(fixture.Connections.RoomIdsFor("carol"));
        var result = Assert.Single(await PlayerProfileEndpoints.GetPlayerMatchesAsync("alice", 1, fixture.Ladder, default));
        Assert.Equal((2, games - 2), (result.MyGameWins!.Value, result.OpponentGameWins!.Value));
        await CheckDraftReplay(journal.Entries.Where(e => e.RoomId == id).ToArray(), games, baseline);

        var invite = await alice.InviteRematch(id);
        Assert.True(invite.Accepted, invite.ErrorMessage);
        Assert.Null(invite.RoomId);
        Assert.Equal(id, journal.Entries[^1].RoomId);
        var accepted = await bob.RespondInvite(invite.InviteId!, true);
        Assert.Equal("ACCEPTED", accepted.Outcome);
        var next = journal.Entries[^1].AuthoritativeState;
        Assert.Equal(accepted.RoomId, next.RoomId);
        Assert.NotEqual(id, next.RoomId);
        Assert.Equal(allow, next.SessionOptions!.EffectiveAllowSpectators);
        Assert.NotEqual(seed, next.Seed);
        Assert.All(next.Draft!.Picks, picks => Assert.Empty(picks));
        Assert.False(original.Cards.SequenceEqual(next.Draft.Cards));
        Assert.Null(next.PlayerSealedPools);
        await ExpectSpectatorError(ErrorCodes.MatchNotStarted, () => viewer.JoinSpectator(next.RoomId, new()));

        async Task CheckEntry(bool expected)
        {
            fixture.Clock.Advance(TimeSpan.FromSeconds(1));
            var row = Assert.Single((await viewer.ListPublicMatchesWithOptions(new(TwoPlayerDraft: true)))!.Matches,
                item => item.RoomId == id);
            Assert.Equal(expected, row.CanSpectate);
            Assert.Equal(expected, (await viewer.PreviewRoom(id))!.CanSpectate);
            // Friend-list shortcuts are reserved for matchmade games.
            Assert.False(Assert.Single((await viewer.ListFriends()).Friends).CanSpectate);
        }

        async Task CheckPreparing()
        {
            await CheckEntry(false);
            await ExpectSpectatorError(ErrorCodes.MatchNotStarted, () => viewer.JoinSpectator(id, new()));
            Assert.Equal(0, subscriptions.Count(room).Count);
            Assert.False(fixture.SpectatorMessages.Reader.TryRead(out _));
        }

        async Task Act(string player, GameCommand command)
        {
            var result = await (player == "alice" ? alice : bob).SubmitIntent(
                id, player, "play-" + journal.Entries.Count, CityRaw(command));
            Assert.True(result.Accepted, result.Message);
        }

        async Task<ViewingFrameDto> Read(int number, string phase)
        {
            var update = await fixture.ReadSpectatorAsync<SpectatorFrameDto>(connection);
            Assert.Equal((id, watchId, ++seq, number, phase),
                (update.RoomId, update.WatchId, update.Seq, update.Frame.GameNumber, update.Frame.Phase));
            var board = RoomMatchSeries.EventState(journal.Entries[^1].AuthoritativeState);
            if (phase != "betweenGames") CheckDraftBoard(update.Frame, board);
            CheckDraftWire(update, board);
            return update.Frame;
        }
    }

    private static async Task<ResumeDevelopmentMatchResponse> ResumeDraft(SocialLobbyFixture fixture, MatchState source)
    {
        var store = new CleanupStore();
        var saved = JsonSerializer.Deserialize<MatchState>(JsonSerializer.Serialize(source, CityJson), CityJson)!;
        store.Matches.Add(source.RoomId, new(source.RoomId, source.Status, DateTimeOffset.UtcNow, saved,
            source.Seats.Select(s => new DevelopmentMatchPlayer(s.Key, s.Value)).ToArray(), null));
        var cleanup = new DevelopmentMatchCleanup(store, fixture.Sessions, fixture.Connections,
            NullLogger<DevelopmentMatchCleanup>.Instance, fixture.Spectators);
        using var services = new ServiceCollection().AddSingleton<IDevelopmentMatchStore>(store).AddSingleton(cleanup)
            .BuildServiceProvider();
        var response = await DevelopmentMatchEndpoints.ResumeAsync(source.RoomId, new("alice"), Request(SocialLobbyFixture.Key),
            new CleanupEnvironment(Environments.Production), ResumeConfiguration(), new(fixture.Identities),
            services, fixture.Sessions, new CoreRuleEngine(), default);
        return Assert.IsType<ResumeDevelopmentMatchResponse>(Assert.IsAssignableFrom<IValueHttpResult>(response).Value);
    }

    private static void CheckDraftWire(object message, MatchState board)
    {
        var (json, binary) = GameHubMessagePackTests.Protocols();
        foreach (var protocol in new[] { json, binary })
        {
            var data = message is SpectatorFrameDto push
                ? Assert.IsType<JsonElement>(Assert.Single(GameHubMessagePackTests.ReadInvocation(protocol,
                    new InvocationMessage("SpectatorFrame", [push]), typeof(JsonElement)).Arguments))
                : GameHubMessagePackTests.ReadCompletion(protocol, message).GetProperty("data");
            CheckDraftPrivacy(data.GetRawText(), board, null);
        }
    }

    private static void CheckDraftBoard(ViewingFrameDto frame, MatchState board, string? self = null)
    {
        var snapshot = Assert.IsType<ViewingSnapshotDto>(frame.Snapshot);
        Assert.Equal(MatchFormats.Sealed, snapshot.Format);
        Assert.Equal(2, snapshot.Table.Players.Count);
        foreach (var seat in snapshot.Table.Players)
        {
            var hand = board.PlayerZones[seat.PlayerId].Hand;
            Assert.NotEmpty(hand);
            Assert.Equal(seat.PlayerId == self ? hand : [], seat.Zones.Hand);
            Assert.Equal(seat.PlayerId == self ? 0 : hand.Count, seat.Zones.HandHidden);
        }
        CheckDraftPrivacy(JsonSerializer.Serialize(frame, CityJson), board, self);
    }

    private static void CheckDraftPrivacy(string json, MatchState board, string? self)
    {
        foreach (var key in new[] { "draft", "completedDraft", "picked", "copyId", "pickNumber", "sealedPool", "playerSealedPools",
            "openingSetup", "mainDeck", "sideboard", "playerDecklists", "prompt", "promptId", "rawCommand", "seed", "reconnectToken" })
            Assert.DoesNotContain($"\"{key}\":", json);
        Assert.DoesNotContain("DRAFT_", json);
        // Card numbers were public during the draft. Their private zone object IDs must never be public.
        foreach (var (player, zones) in board.PlayerZones)
            foreach (var hidden in zones.MainDeck.Concat(zones.RuneDeck).Concat(player == self ? [] : zones.Hand))
                Assert.DoesNotContain(JsonSerializer.Serialize(hidden), json);
        foreach (var (id, card) in board.CardObjects)
            if (card.IsFaceDown && card.ControllerId != self)
                Assert.DoesNotContain(JsonSerializer.Serialize(id), json);
    }

    private static async Task CheckDraftReplay(MatchJournalEntry[] entries, int games, ReplayBaseline? baseline)
    {
        var last = entries[^1];
        var commands = entries.Select(e => new ReplayCommandSpan(e.CommandType, e.Accepted, e.CompletedTick,
            e.StartedEventSequence, e.CompletedEventSequence));
        var events = entries.SelectMany(e => e.Events.Select((item, i) => new ReplayEventHeader(
            e.StartedEventSequence + i + 1, item.Kind, item.Payload.GetValueOrDefault("gameNumber") as int?,
            item.Payload.GetValueOrDefault("targetStep") as long?, item.Payload.GetValueOrDefault("skipped") as bool?,
            item.Payload.GetValueOrDefault("winnerPlayerId") as string)));
        var index = MatchReplayIndex.Read(last.RoomId, NullLogger.Instance, commands, events, last.CompletedEventSequence, baseline);
        Assert.Null(index.ErrorCode);
        Assert.NotNull(index.Value);
        Assert.Equal(Enumerable.Range(1, games), index.Value.Select(game => game.GameNumber));
        var cache = new ReplayCache(TimeProvider.System);
        await using var closed = new NpgsqlConnection();
        foreach (var game in index.Value)
        {
            Assert.Equal(ReplayStartKind.Opening, game.StartKind);
            Assert.Equal(3, game.Frames.Count); // Opening, mulligan, surrender. No picks or between-game edits.
            var batches = game.Frames.Select(step => entries.Single(e =>
                e.CompletedTick == step.CompletedTick && e.CompletedEventSequence == step.CompletedEventSequence)).ToArray();
            Assert.Contains(batches[0].Events, e => e.Kind == "MATCH_STARTED");
            for (var i = 0; i < batches.Length; i++)
            {
                var e = batches[i];
                var frame = ReplayRead.Frame(last.RoomId, NullLogger.Instance, game, i,
                    new(e.CompletedTick, e.CompletedEventSequence, e.AuthoritativeState), e.Events);
                var board = RoomMatchSeries.EventState(e.AuthoritativeState);
                CheckDraftBoard(Assert.IsType<ViewingFrameDto>(frame.Value), board);
                Assert.Equal(i < 2 ? "playing" : game.GameNumber == games ? "matchEnded" : "gameEnded", frame.Value!.Phase);
            }

            // Exercise the same serialized checkpoints and seat-specific cache as the participant pages.
            foreach (var (player, seat) in last.AuthoritativeState.Seats)
            {
                var owner = new ReplayOwner(last.RoomId, player, player, seat);
                var page = new ReplayPageReader(last.RoomId, owner, game, 0, 8, cache, NullLogger.Instance);
                for (var i = 0; i < batches.Length; i++)
                {
                    var e = batches[i];
                    var projected = page.Project(i, e.CompletedTick, e.CompletedEventSequence,
                        JsonSerializer.SerializeToUtf8Bytes(e.AuthoritativeState, CityJson),
                        JsonSerializer.SerializeToUtf8Bytes(e.Events, CityJson), null);
                    Assert.Null(projected.ErrorCode);
                }
                var read = Assert.IsType<ReplayPage>((await page.ReadAsync(closed, default)).Value);
                Assert.Equal("self", read.View);
                Assert.Equal([0, 1, 2], read.Frames.Select(f => f.Index));
                Assert.Null(read.NextFrom);
                foreach (var step in read.Frames)
                    CheckDraftBoard(step.Frame.Deserialize<ViewingFrameDto>(CityJson)!,
                        RoomMatchSeries.EventState(batches[step.Index].AuthoritativeState), player);
            }
        }
    }
}

public sealed partial class TwoPlayerDraftSessionTests
{
    [Fact]
    public async Task TwoPlayerDraftMeasuresPromptsAndCommittedPickLatency()
    {
        var run = Room();
        await run.Join("alice");
        await run.Join("bob");
        var times = new List<double>();
        var bytes = new List<int>();
        for (var i = 1; i <= 104; i++)
        {
            var (player, raw) = NextPick(run.Live);
            bytes.Add(JsonSerializer.SerializeToUtf8Bytes(run.Live.PromptFor(player), JsonSerializerOptions.Web).Length);
            var start = Stopwatch.GetTimestamp();
            var result = await Send(run, player, $"pick-{i}", raw);
            times.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            Assert.True(result.Accepted, result.ErrorMessage);
        }
        MeasureCheckpoints(run);
        times.Sort();
        output.WriteLine($"104 picks: active prompt JSON bytes mean={bytes.Average():F0} max={bytes.Max()} " +
            $"in-memory submit ms p50={times[51]:F3} p95={times[98]:F3} max={times[^1]:F3}");
    }
}
