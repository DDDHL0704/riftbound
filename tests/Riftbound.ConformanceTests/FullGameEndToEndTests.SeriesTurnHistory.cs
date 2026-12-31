using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed partial class FullGameEndToEndTests
{
    [Theory]
    [InlineData("alice")]
    [InlineData("bob")]
    public async Task GameTwoOpensWithFreshHistoryWhileTheFirstGameKeepsItsLastPlay(string secondStarter)
    {
        var run = new SealedSubmittedOpeningTests.Run(options: MatchSessionOptions.ForConstructedSeries());
        await run.Join("alice");
        await run.Join("bob");
        var deck = ConstructedSeriesDeck(await OfficialCardCatalog.LoadRuntimeAsync(), "UNL-189/219", "UNL-082/219");
        await Open(1, "alice");
        await run.Act("alice", new EndTurnCommand());
        await run.Act("bob", new EndTurnCommand());
        var champion = Assert.Single(run.State.PlayerZones["alice"].ChampionZone);
        var taps = run.State.PlayerZones["alice"].Base.Select(id => run.State.CardObjects[id])
            .Where(c => !c.IsExhausted && c.Tags.Contains(CardObjectTags.RuneCard))
            .Take(3).Select(c => $"TAP_RUNE:{c.ObjectId}").ToArray();
        await run.Act("alice", new PlayCardCommand(champion, deck.ChampionCardNo, [], Destination: "BASE", OptionalCosts: taps));
        Assert.Equal(champion, Assert.Single(run.State.CardPlays.Resolved).Source.ObjectId);
        await run.Act("bob", new SurrenderCommand());
        await run.Cold();
        var terminal = run.State.LastCompletedSeriesGame!.State;
        Assert.Equal(champion, Assert.Single(terminal.CardPlays.Finalized).Source.ObjectId);
        Assert.Equal(champion, Assert.Single(terminal.CardPlays.Resolved).Source.ObjectId);
        Assert.Equal(1, terminal.DrawLedger.Counts["alice"]);
        Assert.Empty(run.State.CardPlays.Finalized);
        Assert.Empty(run.State.CardPlays.Resolved);
        Assert.Empty(run.State.DrawLedger.Counts);

        await Open(2, secondStarter);
        await run.Cold();
        Assert.Equal(secondStarter, run.State.TurnPlayerId);
        Assert.Empty(run.State.CardPlays.Finalized);
        Assert.Empty(run.State.CardPlays.Resolved);
        Assert.Equal(1, run.State.DrawLedger.Counts[secondStarter]);
        Assert.Equal(0, run.State.DrawLedger.Counts.GetValueOrDefault(secondStarter == "alice" ? "bob" : "alice"));
        Assert.Single(run.State.PlayerZones["alice"].ChampionZone);

        async Task Open(int game, string first)
        {
            var chooser = run.Live.SnapshotFor("alice").Series!.PlayOrderChooserPlayerId;
            await run.Choose(chooser == first);
            foreach (var player in new[] { "alice", "bob" })
            {
                if (game == 1)
                    await run.Act(player, new SubmitDeckCommand(deck.LegendCardNo, deck.ChampionCardNo, deck.MainDeck, deck.RuneDeck, deck.Battlefields));
                await run.Act(player, new ChooseSeriesBattlefieldCommand(deck.Battlefields[(player == "alice" ? 0 : 1) + game - 1]));
            }
            await run.Act("alice", new ReadyCommand());
            await run.Act("bob", new ReadyCommand());
            await run.Act(first, new MulliganCommand([]));
            await run.Act(first == "alice" ? "bob" : "alice", new MulliganCommand([]));
        }
    }
}
