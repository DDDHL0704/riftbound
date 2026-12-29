using System.Text.Json;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed partial class FullGameEndToEndTests
{
    [Fact]
    public Task ConstructedSeriesScoresToTwoZeroAndReplaysEachGame() =>
        DriveConstructedSeriesAsync(["alice", "alice"]);

    [Fact]
    public Task ConstructedSeriesScoresToTwoOneWithDrawAndGameLossAndReplaysEachGame() =>
        DriveConstructedSeriesAsync(["alice", null, "bob", "alice"]);

    private static async Task DriveConstructedSeriesAsync(string?[] winners)
    {
        var engine = new ConstructedSeriesTestEngine(drawSecondGame: winners.Length > 2);
        var run = new SealedSubmittedOpeningTests.Run(engine: engine, options: MatchSessionOptions.ForConstructedSeries());
        var catalog = await OfficialCardCatalog.LoadRuntimeAsync();
        var decks = new Dictionary<string, OfficialDecklist>(StringComparer.Ordinal)
        {
            ["alice"] = ConstructedSeriesDeck(catalog, JhinLegendCardNo, JhinChampionCardNo),
            ["bob"] = ConstructedSeriesDeck(catalog, RumbleLegendCardNo, RumbleChampionCardNo)
        };
        await run.Join("alice");
        Assert.Null(run.Live.SnapshotFor("alice").Series);
        await run.Join("bob");
        var results = new InMemoryMatchResultStore();
        string? previousFirst = null;
        Dictionary<string, string>? previousFields = null;
        for (var index = 0; index < winners.Length; index++)
        {
            var gameNumber = index + 1;
            var before = run.State;
            var journalStart = run.Journal.Entries.Count;
            var followsDraw = index > 0 && winners[index - 1] is null;
            var series = run.Live.SnapshotFor("alice").Series!;
            Assert.Equal(gameNumber, series.GameNumber);
            string first;
            if (followsDraw)
            {
                Assert.Equal(MatchSeriesPhases.SubmittingDecks, series.Phase);
                Assert.Null(series.PlayOrderChooserPlayerId);
                first = previousFirst!;
            }
            else
            {
                var chooser = Assert.IsType<string>(series.PlayOrderChooserPlayerId);
                if (index > 0) Assert.NotEqual(winners[index - 1], chooser);
                first = index % 2 == 0 ? "alice" : "bob";
                await run.Choose(first == chooser);
            }
            if (index == 0)
            {
                foreach (var (player, deck) in decks)
                {
                    var register = await run.Act(player, new SubmitDeckCommand(deck.LegendCardNo, deck.ChampionCardNo,
                        deck.MainDeck, deck.RuneDeck, deck.Battlefields));
                    var submittedEvent = Assert.Single(register.Events);
                    Assert.DoesNotContain("legendCardNo", submittedEvent.Payload.Keys);
                    Assert.DoesNotContain("championCardNo", submittedEvent.Payload.Keys);
                }
            }
            var selected = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (player, deck) in decks)
            {
                if (followsDraw)
                {
                    var setup = run.Live.SnapshotFor(player).OpeningSetup!;
                    Assert.Equal("READY", setup.Stage);
                    Assert.Equal([CommandTypes.Ready], run.Live.PromptFor(player).EnabledActions());
                    selected[player] = previousFields![player];
                    Assert.Equal(selected[player], setup.OwnBattlefieldCardNo);
                }
                else
                {
                    var candidate = Assert.Single(run.Live.PromptFor(player).Candidates!, candidate =>
                        candidate.Action == CommandTypes.ChooseSeriesBattlefield);
                    selected[player] = candidate.Sources![0].Id;
                    if (index > 0)
                    {
                        var forbidden = new ChooseSeriesBattlefieldCommand(deck.Battlefields[0]);
                        var rejected = await run.Live.SubmitAsync(player, $"reused-field-{gameNumber}-{player}",
                            forbidden, JsonSerializer.SerializeToElement(forbidden, new JsonSerializerOptions(JsonSerializerDefaults.Web)), default);
                        Assert.False(rejected.Accepted);
                        Assert.Equal(MatchStateHasher.Hash(run.State), MatchStateHasher.Hash(rejected.State));
                    }
                    var chosen = await run.Act(player, new ChooseSeriesBattlefieldCommand(selected[player]));
                    Assert.DoesNotContain("cardNo", Assert.Single(chosen.Events).Payload.Keys);
                    Assert.DoesNotContain(selected[player], chosen.Snapshots[OpponentOf(run.State, player)]
                        .Series!.UsedBattlefields[player]);
                }
            }
            await run.Act("alice", new ReadyCommand());
            await run.Cold(verifyReplay: false);
            var opened = await run.Act("bob", new ReadyCommand());
            Assert.Equal(first, opened.State.TurnPlayerId);
            var openingEvents = opened.Events.Select(item => item.Kind).ToArray();
            Assert.True(Array.LastIndexOf(openingEvents, "OFFICIAL_BATTLEFIELD_SELECTED")
                < Array.IndexOf(openingEvents, "OPENING_HAND_DRAWN"));
            foreach (var (player, field) in selected)
            {
                Assert.Equal(field, opened.State.CardObjects[Assert.Single(opened.State.PlayerZones[player].Battlefields)].CardNo);
                Assert.Equal(MatchStateHasher.HashValue(decks[player]), MatchStateHasher.HashValue(opened.State.PlayerDecklists[player]));
            }

            ResolutionResult ended;
            if (gameNumber == 1)
            {
                await run.Act(first, new MulliganCommand([]));
                var current = await run.Act(OpponentOf(run.State, first), new MulliganCommand([]));
                ended = await DriveSeriesGameToScoreAsync(run, current, "alice", gameNumber);
                Assert.True(ended.State.LastCompletedSeriesGame!.State.PlayerScores["alice"] >= 8);
            }
            else if (winners[index] == "bob")
            {
                ended = await new MatchTournamentAdjudicationService(results).ApplyGameLossAsync(Assert.IsAssignableFrom<IMatchTournamentAdjudicator>(run.Live), "game-loss",
                    new(gameNumber, "alice"), default);
                Assert.Contains(ended.Events, item => item.Kind == "GAME_LOSS_AWARDED");
            }
            else
            {
                ended = await run.Act("bob", new SurrenderCommand());
            }

            var terminal = Assert.IsType<CompletedSeriesGame>(ended.State.LastCompletedSeriesGame);
            Assert.Equal(gameNumber, terminal.GameNumber);
            Assert.Equal(winners[index], terminal.State.WinnerPlayerId);
            Assert.Equal(MatchStatuses.Finished, terminal.State.Status);
            var entries = run.Journal.Entries.Skip(journalStart).ToArray();
            var replay = await MatchActionLogReplayer.VerifyFinalStateAsync(before, entries.Select(ToRecoveredCommand).ToArray(),
                ended.State, engine, default, ToRecoveredEvents(entries));
            Assert.True(replay.IsMatch, string.Join("; ", replay.Errors));
            Assert.Equal(MatchStateHasher.Hash(ended.State), replay.ReplayedStateHash);
            await run.Cold(verifyReplay: false);

            await MatchResultRecords.RecordFinishedSeriesAsync(results, ended, default);
            if (gameNumber < winners.Length)
            {
                Assert.Null(await results.GetMatchResultAsync(run.State.RoomId, default));
                Assert.DoesNotContain(ended.Events, item => item.Kind == "MATCH_WON");
            }
            previousFirst = first;
            previousFields = selected;
        }
        Assert.Equal(MatchSeriesPhases.Finished, run.Live.SnapshotFor("alice").Series!.Phase);
        var record = Assert.IsType<MatchResultRecord>(await results.GetMatchResultAsync(run.State.RoomId, default));
        Assert.Equal(new[] { 2, winners.Count(winner => winner == "bob") }, record.Players.Select(player => player.Score));
        Assert.Single(run.Journal.Entries.SelectMany(entry => entry.Events), item => item.Kind == "MATCH_WON");
    }

    internal static OfficialDecklist ConstructedSeriesDeck(OfficialCardCatalog catalog, string legend, string champion)
    {
        var deck = BuildLowCurveOfficialDeck(catalog, legend, champion) with
        {
            Battlefields = [ForgottenMonumentBattlefieldCardNo, BandleTreeBattlefieldCardNo, PreventUnitPlayBattlefieldCardNo]
        };
        var validation = OfficialDeckValidator.Validate(deck, catalog, OfficialDeckFormat.ChinaStandard20260724);
        Assert.True(validation.IsValid, string.Join("；", validation.Errors));
        return deck;
    }

    private sealed class ConstructedSeriesTestEngine(bool drawSecondGame) : IRuleEngine
    {
        private readonly IRuleEngine core = new CoreRuleEngine();

        public async ValueTask<ResolutionResult> ResolveAsync(MatchState state, PlayerIntent intent, GameCommand command,
            CancellationToken cancellationToken)
        {
            var result = await core.ResolveAsync(state, intent, command, cancellationToken);
            // Use the production core for all actions. Only the fixture's draw supplies a null winner.
            return drawSecondGame && state.SeriesState!.Games.Count == 2 && command is SurrenderCommand && result.Accepted
                ? result with { State = result.State with { WinnerPlayerId = null },
                    Events = [new GameEvent("GAME_DRAWN", "本局平局", new Dictionary<string, object?>())] }
                : result;
        }
    }
}
