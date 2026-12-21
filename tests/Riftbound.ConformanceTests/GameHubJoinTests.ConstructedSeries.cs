using System.Text.Json;
using Riftbound.Api;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed partial class GameHubJoinTests
{
    [Fact]
    public async Task ConstructedSeriesListsBestOfAndRepairsFinalResultOnRetry()
    {
        var activity = new Activity();
        var registry = activity.Sessions;
        var directory = activity.Rooms;
        var store = new SealedTournamentResultTests.Results { FailNext = true };
        var alice = CreateHub(new RecordingHubClients(), new RecordingGroupManager(), "bo3-alice", registry,
            publicMatches: directory, matchResultStore: store, authenticatedHandle: "alice");
        var bob = CreateHub(new RecordingHubClients(), new RecordingGroupManager(), "bo3-bob", registry,
            publicMatches: directory, matchResultStore: store, authenticatedHandle: "bob");

        var room = Assert.IsType<CreatePublicMatchResultDto>(await alice.CreatePublicMatchWithOptions("alice", new(BestOf: 3)));
        var id = room.Match.RoomId;
        Assert.Equal(MatchFormats.Constructed, room.Match.Format);
        Assert.Equal(3, Assert.Single(await alice.ListPublicMatches()).BestOf);
        var waiting = Assert.Single((await activity.Lobby.ListRoomsAsync(new(), "bob", default)).Matches);
        Assert.Equal("waiting", waiting.Phase);
        Assert.True(waiting.CanJoin);
        Assert.Equal(room.Match.CreatedAt, waiting.CreatedAt);
        Assert.Null(waiting.GameNumber);
        Assert.Equal(0, Assert.Single(waiting.Players).GameWins);
        var session = Assert.IsType<MatchSession>(await registry.FindAsync(id, default));
        Assert.Equal(3, session.SnapshotFor("alice").BestOf);
        Assert.Null(session.SnapshotFor("alice").Series);
        await bob.JoinRoom(id, "bob");
        Assert.Empty(await bob.ListPublicMatches());
        Assert.Equal(3, session.SnapshotFor("bob").Series!.BestOf);

        var (deck, _) = await CityDeck();
        var submit = CityRaw(new SubmitDeckCommand(deck.LegendCardNo, deck.ChampionCardNo,
            deck.MainDeck, deck.RuneDeck, deck.Battlefields));
        var surrender = CityRaw(new SurrenderCommand());
        for (var game = 1; game <= 2; game++)
        {
            await activity.Refresh();
            var ready = Assert.Single((await activity.Lobby.ListRoomsAsync(new(), "guest", default)).Matches);
            Assert.Equal(game == 1 ? "preparing" : "betweenGames", ready.Phase);
            Assert.Equal("PLAYING", ready.Status);
            Assert.Equal(game, ready.GameNumber);
            Assert.Equal(0, ready.OpenSeats);
            Assert.False(ready.CanJoin);
            Assert.Null(ready.Turn);
            Assert.All(ready.Players, p => Assert.Null(p.Score));
            Assert.Equal([game - 1, 0], ready.Players.Select(p => p.GameWins!.Value));
            Assert.Empty((await activity.Lobby.GetMatchesAsync(default)).Matches);
            var chooser = session.SnapshotFor("alice").Series!.PlayOrderChooserPlayerId!;
            var hub = chooser == "alice" ? alice : bob;
            Assert.True((await hub.SubmitIntent(id, chooser, $"order-{game}", CityRaw(new ChoosePlayOrderCommand(true)))).Accepted);
            foreach (var (player, connection) in new[] { ("alice", alice), ("bob", bob) })
            {
                if (game == 1) Assert.True((await connection.SubmitIntent(id, player, "deck", submit)).Accepted);
                var choice = new ChooseSeriesBattlefieldCommand(deck.Battlefields[game - 1]);
                Assert.True((await connection.SubmitIntent(id, player, $"field-{game}", CityRaw(choice))).Accepted);
                Assert.Empty(session.SnapshotFor(player).OpeningSetup!.Sideboard!);
            }
            foreach (var (player, connection) in new[] { ("alice", alice), ("bob", bob) })
            {
                Assert.True((await connection.SubmitIntent(id, player, $"ready-{game}", CityRaw(new ReadyCommand()))).Accepted);
            }
            await activity.Refresh();
            var live = Assert.Single((await activity.Lobby.GetMatchesAsync(default)).Matches);
            var row = Assert.Single((await activity.Lobby.ListRoomsAsync(new(Status: "PLAYING"), "bob", default)).Matches);
            Assert.Equal("playing", row.Phase);
            Assert.Equal(waiting.CreatedAt, row.CreatedAt);
            Assert.Equal(live.Turn, row.Turn);
            Assert.Equal(game, row.GameNumber);
            Assert.Equal(ready.Players.Select(p => p.GameWins), row.Players.Select(p => p.GameWins));
            Assert.All(row.Players, p => Assert.Equal(0, p.Score));
            Assert.Equal(game - 1, live.Players.Single(p => p.Handle == "alice").GameWins);
            Assert.Equal(0, live.Players.Single(p => p.Handle == "bob").GameWins);
            Assert.All(live.Players, p => Assert.Equal(0, p.Score));
            if (game == 1)
            {
                Assert.True((await bob.SubmitIntent(id, "bob", "first-surrender", surrender)).Accepted);
                Assert.Null(await store.GetMatchResultAsync(id, default));
            }
        }
        await Assert.ThrowsAsync<IOException>(() => bob.SubmitIntent(id, "bob", "last-surrender", surrender));
        Assert.Equal(MatchSeriesPhases.Finished, session.SnapshotFor("alice").Series!.Phase);
        Assert.True((await bob.SubmitIntent(id, "bob", "last-surrender", surrender)).Accepted);
        var result = Assert.IsType<MatchResultRecord>(await store.GetMatchResultAsync(id, default));
        Assert.Equal(new[] { 2, 0 }, result.Players.Select(player => player.Score));
        Assert.Equal(1, store.Writes);
        var recent = Assert.Single(await PlayerProfileEndpoints.GetPlayerMatchesAsync("bob", null, store, default));
        var json = JsonSerializer.SerializeToElement(recent, JsonSerializerOptions.Web);
        Assert.Equal(0, json.GetProperty("myGameWins").GetInt32());
        Assert.Equal(2, json.GetProperty("opponentGameWins").GetInt32());
        await activity.Refresh();
        Assert.Empty((await activity.Lobby.GetMatchesAsync(default)).Matches);
        Assert.Empty((await activity.Lobby.ListRoomsAsync(new(), "alice", default)).Matches);
        Assert.Null(await alice.PreviewRoom(id));
    }

    [Fact]
    public async Task ConstructedSeriesSideboardStaysPrivateAndOpensWithSwappedCardsAfterColdReplay()
    {
        var run = await CityRun.Create(OpeningRules.Standard, practice: false, bestOf: 3);
        var (deck, reserve) = await CityDeck();
        var incoming = reserve[0];
        var outgoing = deck.MainDeck[1];
        var changed = deck with { MainDeck = [deck.MainDeck[0], incoming, .. deck.MainDeck.Skip(2)] };
        var changedReserve = reserve.Skip(1).Append(outgoing).ToArray();
        var swap = CityCommand(changed, changedReserve);

        Assert.Equal("CHOOSE_PLAY_ORDER", run.Live.SnapshotFor("alice").OpeningSetup!.Stage);
        await ChooseCitySeriesOrder(run, "alice");
        Assert.Equal("REGISTER_DECKS", run.Live.SnapshotFor("alice").OpeningSetup!.Stage);
        await RejectCitySeriesDeck(run, "over-ten", CityCommand(deck,
            reserve.SelectMany(card => Enumerable.Repeat(card, 3)).Take(11).ToArray()));
        await RejectCitySeriesDeck(run, "over-copy-limit", CityCommand(deck, [.. reserve, outgoing]));
        var registration = await run.Act("alice", CityCommand(deck, reserve));
        Assert.Equal(reserve, registration.Snapshots["alice"].OpeningSetup!.Sideboard);
        Assert.Equal(reserve.Length, registration.Snapshots[run.Other].SideboardCounts!["alice"]);
        Assert.DoesNotContain(incoming, JsonSerializer.Serialize(registration.Snapshots[run.Other], CityJson));
        Assert.DoesNotContain(incoming, JsonSerializer.Serialize(registration.Prompts[run.Other], CityJson));
        await run.Act(run.Other, CityCommand(deck, []));
        foreach (var player in new[] { "alice", run.Other })
            await run.Act(player, new ChooseSeriesBattlefieldCommand(deck.Battlefields[0]));
        Assert.Equal("READY", run.Live.SnapshotFor("alice").OpeningSetup!.Stage);
        await RejectCitySeriesDeck(run, "first-game-swap", swap);
        await run.Act("alice", new ReadyCommand());
        await run.Act(run.Other, new ReadyCommand());
        var firstGame = await run.Act("alice", new SurrenderCommand());
        var completedSummaries = firstGame.Snapshots["alice"].GameSummaries;
        Assert.Equal(1, Assert.Single(completedSummaries!).GameNumber);
        var summaryHash = MatchStateHasher.HashValue(completedSummaries);
        Assert.Equal("alice", run.Live.SnapshotFor("alice").Series!.PlayOrderChooserPlayerId);

        await ChooseCitySeriesOrder(run, "alice");
        var hiddenChoice = await run.Act("alice", new ChooseSeriesBattlefieldCommand(deck.Battlefields[1]));
        Assert.All(hiddenChoice.Snapshots.Values,
            view => Assert.Equal(summaryHash, MatchStateHasher.HashValue(view.GameSummaries)));
        Assert.Equal("CHOOSE_BATTLEFIELD", hiddenChoice.Snapshots["alice"].OpeningSetup!.Stage);
        Assert.DoesNotContain(CommandTypes.Ready, hiddenChoice.Prompts["alice"].EnabledActions());
        Assert.Null(hiddenChoice.Snapshots[run.Other].OpeningSetup!.OwnBattlefieldCardNo);
        await RejectCitySeriesDeck(run, "before-other-field-swap", swap);
        var earlyReady = await run.Live.ReadyAsync("alice", "before-other-field-ready", CityRaw(new ReadyCommand()), default);
        Assert.Equal(ErrorCodes.PhaseNotAllowed, earlyReady.ErrorCode);
        Assert.Equal(MatchStateHasher.Hash(run.State), MatchStateHasher.Hash(earlyReady.State));
        await run.Act(run.Other, new ChooseSeriesBattlefieldCommand(deck.Battlefields[2]));
        Assert.Equal("SIDEBOARD", run.Live.SnapshotFor("alice").OpeningSetup!.Stage);
        Assert.Equal([CommandTypes.SubmitDeck, CommandTypes.Ready], run.Live.PromptFor("alice").EnabledActions());
        await RejectCitySeriesDeck(run, "changed-registered-pool", CityCommand(changed, reserve));

        var exchanged = await run.Act("alice", swap);
        Assert.All(exchanged.Snapshots.Values,
            view => Assert.Equal(summaryHash, MatchStateHasher.HashValue(view.GameSummaries)));
        var own = exchanged.Snapshots["alice"].OpeningSetup!;
        Assert.Equal(changed.MainDeck, own.OwnDeck!.MainDeck);
        Assert.Equal(changedReserve, own.Sideboard);
        Assert.Equal(deck.Battlefields[1], own.OwnBattlefieldCardNo);
        Assert.Equal(deck.MainDeck, run.State.LastCompletedSeriesGame!.State.PlayerDecklists["alice"].MainDeck);
        Assert.Empty(exchanged.Snapshots[run.Other].OpeningSetup!.Sideboard!);
        Assert.Equal(reserve.Length, exchanged.Snapshots[run.Other].SideboardCounts!["alice"]);
        Assert.DoesNotContain(incoming, JsonSerializer.Serialize(exchanged.Snapshots[run.Other], CityJson));
        Assert.DoesNotContain(incoming, JsonSerializer.Serialize(exchanged.Prompts[run.Other], CityJson));
        Assert.DoesNotContain(incoming, JsonSerializer.Serialize(exchanged.Events, CityJson));
        var spectator = ResolutionResult.BuildSpectatorSnapshot(run.State);
        Assert.Equal(summaryHash, MatchStateHasher.HashValue(spectator.GameSummaries));
        Assert.Null(spectator.OpeningSetup!.OwnDeck);
        Assert.Null(spectator.OpeningSetup.Sideboard);
        Assert.Null(spectator.OpeningSetup.OwnBattlefieldCardNo);
        Assert.Equal(reserve.Length, spectator.SideboardCounts!["alice"]);
        await run.Act("alice", new ReadyCommand());
        Assert.Equal([CommandTypes.Unready], run.Live.PromptFor("alice").EnabledActions());
        Assert.Empty(run.State.CardObjects);
        await run.Cold();
        var opened = await run.Act(run.Other, new ReadyCommand());
        Assert.Equal("PLAYING", opened.Snapshots["alice"].OpeningSetup!.Stage);
        Assert.Null(opened.Snapshots["alice"].OpeningSetup!.OwnDeck);
        Assert.Equal("alice", opened.State.TurnPlayerId);
        var zones = opened.State.PlayerZones["alice"];
        var cardsInPlay = zones.MainDeck.Concat(zones.Hand).Concat(zones.ChampionZone)
            .Select(id => opened.State.CardObjects[id].CardNo);
        Assert.Equal(changed.MainDeck.Order(StringComparer.Ordinal), cardsInPlay.Order(StringComparer.Ordinal));
        var events = opened.Events.Select(item => item.Kind).ToArray();
        Assert.Equal(2, events.Count(kind => kind == "OFFICIAL_BATTLEFIELD_SELECTED"));
        Assert.True(Array.LastIndexOf(events, "OFFICIAL_BATTLEFIELD_SELECTED") < Array.IndexOf(events, "OPENING_HAND_DRAWN"));
        await run.Cold();
    }
}
