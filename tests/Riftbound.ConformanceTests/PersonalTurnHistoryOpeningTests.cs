using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Game = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class PersonalTurnHistoryOpeningTests
{
    [Theory]
    [InlineData(2, 0, 2)]
    [InlineData(3, 1, 1)]
    public async Task OtterAndElderPoroUseThePlayersOwnTurnNumber(int conquerOn, int points, int draws)
    {
        const string otter = "VEN·053", poro = "VEN·029";
        var game = await Game.Start("personal-turns", "OGN·276/298", "OGN·294/298",
            p1Roles: ("UNL-189/219", "UNL-082/219"), catalog: await OfficialCardCatalog.LoadRuntimeAsync(),
            p1MainCards: [otter, poro], seed: Game.EarlyDrawSeed);
        string Find(string no) => game.State.PlayerZones["P1"].Hand.First(id => game.State.CardObjects[id].CardNo == no);
        string[] Pay() => game.State.PlayerZones["P1"].Base.Where(id => !game.State.CardObjects[id].IsExhausted
            && game.State.CardObjects[id].Tags.Contains(CardObjectTags.RuneCard)).Take(2).Select(id => "TAP_RUNE:" + id).ToArray();
        var unit = Find(otter);
        var play = new PlayCardCommand(Find(poro), poro, [], Destination: "BASE");
        for (var turn = 1; turn <= 3; turn++)
        {
            Assert.Equal(turn, game.State.PlayerTurnsStarted!["P1"]);
            Assert.Equal(turn - 1, game.State.PlayerTurnsStarted["P2"]);
            var quote = await game.Quote("P1", play);
            Assert.False(quote.IsValid);
            Assert.Contains("前 3 个回合", quote.Message);
            if (turn == 1)
                await game.Act("P1", new PlayCardCommand(unit, otter, [], Destination: "BASE", OptionalCosts: Pay()));
            if (turn == conquerOn)
            {
                await game.MoveToUncontrolledBattlefield(unit, game.Battlefield("P1", "OGN·276/298"));
                await game.PassResponses();
                Assert.Equal(points, game.State.PlayerScores.GetValueOrDefault("P1"));
                Assert.Equal(draws, game.State.DrawLedger.Counts["P1"]);
                await game.RestoreFromJournal();
            }
            await game.Round();
        }
        Assert.Equal(4, game.State.PlayerTurnsStarted!["P1"]);
        Assert.True((await game.Quote("P1", play)).IsValid);
        await game.Act("P1", play with { OptionalCosts = Pay() });
        Assert.Contains(play.SourceObjectId, game.State.PlayerZones["P1"].Base);
        await game.Replay();
    }
}
