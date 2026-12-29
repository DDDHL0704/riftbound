using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Riftbound.Api;
using Riftbound.Contracts;
using Riftbound.Engine;
using Riftbound.Persistence;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed partial class GameHubJoinTests
{
    [Fact]
    public async Task ConstructedBestOfThreeResumePreservesCompletedGameAndContinuesPlayOrderSelection()
    {
        var run = await CityRun.Create(OpeningRules.Standard, practice: false, bestOf: 3);
        var (deck, reserve) = await CityDeck();
        var (otherDeck, otherReserve) = await CityDeck(nightmare: true);
        await ChooseCitySeriesOrder(run, "alice");
        await run.Act("alice", CityCommand(deck, reserve));
        await run.Act(run.Other, CityCommand(otherDeck, otherReserve));
        await run.Act("alice", new ChooseSeriesBattlefieldCommand(deck.Battlefields[0]));
        await run.Act(run.Other, new ChooseSeriesBattlefieldCommand(otherDeck.Battlefields[0]));
        await run.Act("alice", new ReadyCommand());
        await run.Act(run.Other, new ReadyCommand());
        await run.Act("alice", new MulliganCommand([]));
        await run.Act(run.Other, new MulliganCommand([]));
        await run.Act("alice", new EndTurnCommand());
        await run.Act(run.Other, new SurrenderCommand());

        var sourceState = run.State;
        var setup = new CleanupFixture();
        await setup.RegisterPlayersAsync();
        setup.Store.Matches.Add("SOURCE-BO3", new DevelopmentMatchCandidate(
            "SOURCE-BO3", sourceState.Status, DateTimeOffset.UtcNow, sourceState,
            [new("alice", "P1"), new("bob", "P2")], null) { UsesCurrentRuleInputs = true });
        using var services = setup.Services();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Riftbound:MatchResume:Enabled"] = "true"
        }).Build();

        var response = await DevelopmentMatchEndpoints.ResumeAsync("SOURCE-BO3", new("alice"),
            Request(CleanupFixture.AliceKey), new TestHostEnvironment(Environments.Development), configuration,
            setup.Identity, services, setup.Registry, setup.Engine, default);
        var resumed = Assert.IsType<ResumeDevelopmentMatchResponse>(Assert.IsAssignableFrom<IValueHttpResult>(response).Value);
        var session = Assert.IsAssignableFrom<IMatchSession>(await setup.Registry.FindAsync(resumed.RoomId, default));
        await session.EnsurePlayerAsync("bob", default);
        Assert.Equal(MatchSeriesPhases.ChoosingPlayOrder, session.SnapshotFor("alice").Series!.Phase);

        var chooser = session.SnapshotFor("alice").Series!.PlayOrderChooserPlayerId!;
        var chosen = await session.SubmitAsync(chooser, "resume-choose-order",
            new ChoosePlayOrderCommand(GoFirst: chooser == "alice"),
            JsonSerializer.SerializeToElement(new ChoosePlayOrderCommand(chooser == "alice"), new JsonSerializerOptions(JsonSerializerDefaults.Web)), default);
        Assert.True(chosen.Accepted, chosen.ErrorMessage);
        Assert.Equal(MatchSeriesPhases.SubmittingDecks, chosen.Snapshots["alice"].Series!.Phase);
    }

    [Fact]
    public async Task ConstructedBestOfThreeResumePreservesAnInProgressGame()
    {
        var run = await CityRun.Create(OpeningRules.Standard, practice: false, bestOf: 3);
        var (deck, reserve) = await CityDeck();
        var (otherDeck, otherReserve) = await CityDeck(nightmare: true);
        await ChooseCitySeriesOrder(run, "alice");
        await run.Act("alice", CityCommand(deck, reserve));
        await run.Act(run.Other, CityCommand(otherDeck, otherReserve));
        await run.Act("alice", new ChooseSeriesBattlefieldCommand(deck.Battlefields[0]));
        await run.Act(run.Other, new ChooseSeriesBattlefieldCommand(otherDeck.Battlefields[0]));
        await run.Act("alice", new ReadyCommand());
        await run.Act(run.Other, new ReadyCommand());
        await run.Act("alice", new MulliganCommand([]));
        await run.Act(run.Other, new MulliganCommand([]));
        await run.Act("alice", new EndTurnCommand());

        var setup = new CleanupFixture();
        await setup.RegisterPlayersAsync();
        setup.Store.Matches.Add("SOURCE-BO3-LIVE", new DevelopmentMatchCandidate(
            "SOURCE-BO3-LIVE", run.State.Status, DateTimeOffset.UtcNow, run.State,
            [new("alice", "P1"), new("bob", "P2")], null) { UsesCurrentRuleInputs = true });
        using var services = setup.Services();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Riftbound:MatchResume:Enabled"] = "true"
        }).Build();
        var response = await DevelopmentMatchEndpoints.ResumeAsync("SOURCE-BO3-LIVE", new("alice"),
            Request(CleanupFixture.AliceKey), new TestHostEnvironment(Environments.Development), configuration,
            setup.Identity, services, setup.Registry, setup.Engine, default);
        var resumed = Assert.IsType<ResumeDevelopmentMatchResponse>(Assert.IsAssignableFrom<IValueHttpResult>(response).Value);
        var session = Assert.IsAssignableFrom<IMatchSession>(await setup.Registry.FindAsync(resumed.RoomId, default));
        await session.EnsurePlayerAsync("bob", default);
        Assert.Equal(MatchSeriesPhases.Playing, session.SnapshotFor("alice").Series!.Phase);
        Assert.Equal(MatchStatuses.InProgress, session.Status);
    }

    [Fact]
    public async Task CitySeriesSecondGameReadyRejectionsSurviveBothFieldChoicesAndRestart()
    {
        var run = await CityRun.Create(OpeningRules.S5CityMode2, practice: false, bestOf: 3);
        var (deck, reserve) = await CityDeck();
        await ChooseCitySeriesOrder(run, "alice");
        foreach (var player in new[] { "alice", run.Other })
        {
            await run.Act(player, CityCommand(deck, reserve));
            await run.Act(player, new ChooseSeriesBattlefieldCommand(deck.Battlefields[0]));
        }
        await run.Act("alice", new ReadyCommand());
        await run.Act(run.Other, new ReadyCommand());
        await run.Act(run.Other, new SurrenderCommand());
        Assert.Equal(2, run.Live.SnapshotFor("alice").Series!.GameNumber);

        var raw = CityRaw(new ReadyCommand());
        var beforeOrder = await run.Live.ReadyAsync("alice", "order", raw, default);
        await ChooseCitySeriesOrder(run, run.Other);
        var beforeOwnField = await run.Live.ReadyAsync("alice", "own", raw, default);
        await run.Act("alice", new ChooseSeriesBattlefieldCommand(deck.Battlefields[1]));
        var beforeOtherField = await run.Live.ReadyAsync("alice", "other", raw, default);
        await run.Act(run.Other, new ChooseSeriesBattlefieldCommand(deck.Battlefields[1]));
        await run.Act(run.Other, new ReadyCommand());
        await run.Cold();

        var count = run.Journal.Entries.Count;
        foreach (var (id, first) in new[] { ("order", beforeOrder), ("own", beforeOwnField), ("other", beforeOtherField) })
        {
            Assert.Equal(ErrorCodes.PhaseNotAllowed, first.ErrorCode);
            var retry = await run.Live.ReadyAsync("alice", id, raw, default);
            Assert.True(retry.IsDuplicate);
            Assert.False(retry.Accepted);
            Assert.Equal((first.ServerTick, first.ErrorCode, first.ErrorMessage), (retry.ServerTick, retry.ErrorCode, retry.ErrorMessage));
        }
        Assert.Equal(count, run.Journal.Entries.Count);
        Assert.Equal(MatchStatuses.Seating, run.Live.Status);
        await run.Act("alice", new ReadyCommand());
        Assert.Equal(MatchPhases.Mulligan, run.State.Phase);
        await run.Cold();
    }

    [Fact]
    public async Task CitySeriesSwapsFromTheRegisteredDeckAndResumesAnUnrevealedOpening()
    {
        var run = await CityRun.Create(OpeningRules.S5CityMode2, practice: false, bestOf: 3);
        var (deck, reserve) = await CityDeck();
        var (otherDeck, otherReserve) = await CityDeck(nightmare: true);
        var outgoing = deck.MainDeck[1];
        var incoming = reserve[0];
        var changed = deck with { MainDeck = [deck.MainDeck[0], incoming, .. deck.MainDeck.Skip(2)] };
        var changedReserve = reserve.Skip(1).Append(outgoing).ToArray();
        var registered = CityCommand(deck, reserve);
        var swap = CityCommand(changed, changedReserve);

        Assert.Equal("CHOOSE_PLAY_ORDER", run.Live.SnapshotFor("alice").OpeningSetup!.Stage);
        await ChooseCitySeriesOrder(run, "alice");
        await run.Act("alice", registered);
        await run.Act(run.Other, CityCommand(otherDeck, otherReserve));
        await run.Act("alice", new ChooseSeriesBattlefieldCommand(deck.Battlefields[0]));
        await run.Act(run.Other, new ChooseSeriesBattlefieldCommand(otherDeck.Battlefields[1]));
        Assert.Equal("READY", run.Live.SnapshotFor("alice").OpeningSetup!.Stage);
        await RejectCitySeriesDeck(run, "first-game-swap", swap);
        await run.Act("alice", new ReadyCommand());
        var opened = await run.Act(run.Other, new ReadyCommand());
        Assert.Equal("alice", opened.State.TurnPlayerId);
        Assert.Equal("PLAYING", opened.Snapshots["alice"].OpeningSetup!.Stage);
        await run.Act("alice", new MulliganCommand([]));
        await run.Act(run.Other, new MulliganCommand([]));
        var top = run.State.PlayerZones[run.Other].MainDeck[0];
        var insight = await run.Act("alice", new EndTurnCommand());
        // Nocturne's optional banish resolves during the look, before Insight can offer a recycle.
        if (insight.State.CardObjects[top].CardNo == "OGN·194/298")
        {
            var observation = Assert.IsType<RuleChoiceContinuation>(insight.State.PendingRuleChoice).Request;
            Assert.Equal("DECK_OBSERVATION_BANISH", observation.Kind);
            Assert.Equal(run.Other, observation.PlayerId);
            insight = await run.Act(run.Other, new PayCostCommand(observation.Id, "RULE_REPLACEMENT", ["KEEP"]));
        }
        if (insight.State.PendingCardChoice is not { } pending)
            throw new Xunit.Sdk.XunitException(
                $"Expected opening insight after optional observation, got status={insight.State.Status}, "
                + $"phase={insight.State.Phase}, step={insight.State.TurnStartStep}, "
                + $"pendingRule={insight.State.PendingRuleChoice?.Request.Kind ?? "none"}, seed={insight.State.Seed}");
        Assert.Equal("S5_OPENING_INSIGHT", pending.ChoiceWindow);
        Assert.Equal(run.Other, pending.PlayerId);
        Assert.Equal([top], pending.LegalObjectIds);
        await run.Act(run.Other, new SurrenderCommand());
        Assert.Equal("S5_OPENING_INSIGHT",
            run.State.LastCompletedSeriesGame!.State.PendingCardChoice!.ChoiceWindow);
        Assert.Equal(run.Other, run.Live.SnapshotFor("alice").Series!.PlayOrderChooserPlayerId);
        await run.Cold();

        await ChooseCitySeriesOrder(run, run.Other);
        await RejectCitySeriesDeck(run, "before-field-swap", swap);
        var aliceField = deck.Battlefields[2];
        var hiddenChoice = await run.Act("alice", new ChooseSeriesBattlefieldCommand(aliceField));
        Assert.Equal("CHOOSE_BATTLEFIELD", hiddenChoice.Snapshots["alice"].OpeningSetup!.Stage);
        Assert.DoesNotContain(CommandTypes.SubmitDeck, run.Live.PromptFor("alice").EnabledActions());
        Assert.Null(hiddenChoice.Snapshots[run.Other].OpeningSetup!.OwnBattlefieldCardNo);
        Assert.DoesNotContain(aliceField, JsonSerializer.Serialize(hiddenChoice.Events, CityJson));
        var opponentChoice = Assert.Single(hiddenChoice.Prompts[run.Other].Candidates!, candidate =>
            candidate.Action == CommandTypes.ChooseSeriesBattlefield);
        Assert.Null(opponentChoice.Metadata!["selectedCardNo"]);
        await RejectCitySeriesDeck(run, "before-other-field-swap", swap);
        await run.Act(run.Other, new ChooseSeriesBattlefieldCommand(otherDeck.Battlefields[0]));
        Assert.Equal("SIDEBOARD", run.Live.SnapshotFor("alice").OpeningSetup!.Stage);
        var reselect = new ChooseSeriesBattlefieldCommand(deck.Battlefields[1]);
        var refused = await run.Live.SubmitAsync("alice", "change-field-after-lock", reselect, CityRaw(reselect), default);
        Assert.False(refused.Accepted);
        Assert.Equal(MatchStateHasher.Hash(run.State), MatchStateHasher.Hash(refused.State));
        var changedResult = await run.Act("alice", swap);
        Assert.Equal(deck.MainDeck, run.State.CityOpening!.Registrations["alice"].Deck.MainDeck);
        Assert.Equal(reserve, run.State.CityOpening.Registrations["alice"].Sideboard);
        var own = changedResult.Snapshots["alice"].OpeningSetup!;
        Assert.Equal(aliceField, own.OwnBattlefieldCardNo);
        Assert.Equal(changed.MainDeck, own.OwnDeck!.MainDeck);
        Assert.Equal(changedReserve, own.Sideboard);
        var opponent = changedResult.Snapshots[run.Other].OpeningSetup!;
        Assert.Equal(otherDeck.MainDeck, opponent.OwnDeck!.MainDeck);
        Assert.Equal(otherReserve, opponent.Sideboard);
        Assert.Equal(otherDeck.Battlefields[0], opponent.OwnBattlefieldCardNo);
        var spectator = ResolutionResult.BuildSpectatorSnapshot(run.State).OpeningSetup!;
        Assert.Null(spectator.OwnDeck);
        Assert.Null(spectator.Sideboard);
        Assert.Null(spectator.OwnBattlefieldCardNo);
        var publicChange = JsonSerializer.Serialize(changedResult.Events, CityJson);
        Assert.DoesNotContain(incoming, publicChange);
        Assert.DoesNotContain(outgoing, publicChange);
        Assert.Equal(changedReserve.Length, changedResult.Snapshots[run.Other].SideboardCounts!["alice"]);

        await run.Act("alice", new ReadyCommand());
        await run.Cold();
        var secondOpening = await run.Act(run.Other, new ReadyCommand());
        Assert.Equal(run.Other, secondOpening.State.TurnPlayerId);
        Assert.Equal(changed.MainDeck, secondOpening.State.PlayerDecklists["alice"].MainDeck);
        Assert.Equal(aliceField, secondOpening.State.CardObjects[Assert.Single(secondOpening.State.PlayerZones["alice"].Battlefields)].CardNo);
        var kinds = secondOpening.Events.Select(item => item.Kind).ToArray();
        Assert.True(Array.LastIndexOf(kinds, "OFFICIAL_BATTLEFIELD_SELECTED") < Array.IndexOf(kinds, "OPENING_HAND_DRAWN"));
        await run.Cold();
        await run.Act(run.Other, new SurrenderCommand());
        Assert.Equal(2, run.Live.SnapshotFor("alice").Series!.Wins["alice"]);
        await run.Cold();
    }

    [Theory]
    [InlineData(OpeningRules.S5CityMode3)]
    [InlineData(OpeningRules.Standard)]
    public async Task CitySeriesAndStandardKeepRegisteredCardsAfterTheFirstGameIsSkipped(string rule)
    {
        var run = await CityRun.Create(rule, practice: false, bestOf: 3);
        var (deck, reserve) = await CityDeck();
        await ChooseCitySeriesOrder(run, "alice");
        await run.Act("alice", CityCommand(deck, reserve));
        await run.Act("alice", new ChooseSeriesBattlefieldCommand(deck.Battlefields[0]));
        var adjudicator = Assert.IsAssignableFrom<IMatchTournamentAdjudicator>(run.Live);
        var skipped = await adjudicator.ApplyGameLossAsync("skip-first-game", new(1, run.Other), default);
        Assert.True(skipped.Accepted, skipped.ErrorMessage);
        Assert.All(skipped.Snapshots["alice"].Series!.UsedBattlefields.Values, Assert.Empty);
        await run.Cold();

        await ChooseCitySeriesOrder(run, run.Other);
        await run.Act(run.Other, CityCommand(deck, reserve));
        await run.Act("alice", new ChooseSeriesBattlefieldCommand(deck.Battlefields[0]));
        await run.Act(run.Other, new ChooseSeriesBattlefieldCommand(deck.Battlefields[0]));
        Assert.Equal("READY", run.Live.SnapshotFor("alice").OpeningSetup!.Stage);
        Assert.DoesNotContain(CommandTypes.SubmitDeck, run.Live.PromptFor("alice").EnabledActions());
        var swapped = deck with { MainDeck = [deck.MainDeck[0], reserve[0], .. deck.MainDeck.Skip(2)] };
        await RejectCitySeriesDeck(run, "skipped-first-swap", CityCommand(swapped, reserve.Skip(1).Append(deck.MainDeck[1]).ToArray()));
        await run.Act("alice", new ReadyCommand());
        await run.Act(run.Other, new ReadyCommand());
        Assert.Equal(rule == OpeningRules.S5CityMode3 ? 1 : 0, run.State.PlayerScores["alice"]);
        Assert.Equal(deck.MainDeck, run.State.PlayerDecklists["alice"].MainDeck);
        await run.Cold();
    }

    private static async Task ChooseCitySeriesOrder(CityRun run, string first)
    {
        var chooser = run.Live.SnapshotFor("alice").Series!.PlayOrderChooserPlayerId!;
        await run.Act(chooser, new ChoosePlayOrderCommand(chooser == first));
    }

    private static async Task RejectCitySeriesDeck(CityRun run, string id, SubmitDeckCommand deck)
    {
        var before = MatchStateHasher.Hash(run.State);
        var rejected = await run.Live.SubmitDeckAsync("alice", id, deck, CityRaw(deck), default);
        Assert.Equal(ErrorCodes.InvalidDeck, rejected.ErrorCode);
        Assert.Equal(before, MatchStateHasher.Hash(rejected.State));
    }
}
