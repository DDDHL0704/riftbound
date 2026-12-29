using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed partial class FullGameEndToEndTests
{
    [Fact]
    public async Task PrintedDisarmSurvivesAColdRestartBeforeEitherMulligan()
    {
        var catalog = await OfficialCardCatalog.LoadRuntimeAsync();
        var run = new SealedSubmittedOpeningTests.Run(seed: 16017, options: MatchSessionOptions.Default);
        await run.Join("alice");
        await run.Join("bob");
        await Submit("alice", BuildLowCurveOfficialDeck(catalog, "OGS·017/024", "OGS·001/024",
            ["RAD·097/167", "RAD·093/167"]));
        await Submit("bob", BuildLowCurveOfficialDeck(catalog, JhinLegendCardNo, JhinChampionCardNo,
            ["RAD·050/167", "RAD·054/167", "RAD·055/167"]));
        await run.Act("alice", new ReadyCommand());
        await run.Act("bob", new ReadyCommand());
        Assert.Equal(MatchPhases.Mulligan, run.State.Phase);
        await run.Cold();

        foreach (var (no, expected) in new[] { ("RAD·097/167", "缴械"), ("RAD·093/167", "缴械2"),
            ("RAD·050/167", "缴械2"), ("RAD·054/167", "缴械") })
            Assert.Contains(expected, Assert.Single(run.State.CardObjects.Values, c => c.CardNo == no).Tags);
        // The patroller only grants Disarm on the field.
        Assert.DoesNotContain("缴械", Assert.Single(run.State.CardObjects.Values, c => c.CardNo == "RAD·055/167").Tags);
        for (var i = 0; i < 2; i++)
            await run.Act(Assert.IsType<string>(ResolutionResult.OpeningMulliganPlayerId(run.State)), new MulliganCommand([]));
        await run.Cold();
        Assert.Equal(MatchPhases.Main, run.State.Phase);

        async Task Submit(string player, OfficialDecklist deck) =>
            await run.Act(player, new SubmitDeckCommand(deck.LegendCardNo, deck.ChampionCardNo,
                deck.MainDeck, deck.RuneDeck, deck.Battlefields));
    }
}
