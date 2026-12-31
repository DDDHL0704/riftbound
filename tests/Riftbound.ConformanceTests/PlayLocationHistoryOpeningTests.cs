using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Game = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class PlayLocationHistoryOpeningTests
{
    private const string Ally = "OGN·175/298", Cub = "OGN·135/298", Grant = "RAD·154/167", Follow = "RAD·070/167";

    [Theory]
    [InlineData(false, 3)]
    [InlineData(true, 1)]
    public async Task OnlyPlayingToTheFieldReducesTheCostButEitherLocationUsesTheBoon(bool field, int expected)
    {
        // Two Cubs and two follow-up spells in the first nine draws.
        var game = await Game.Start("follow-at-field", "OGN·276/298", "OGN·297/298",
            p1Roles: ("RAD·153/167", "RAD·109/167"), catalog: await OfficialCardCatalog.LoadRuntimeAsync(),
            p1MainCards: [Ally, Ally, Ally, Cub, Cub, Cub, Grant, Grant, Grant, Follow, Follow, Follow],
            seed: 7349);
        IEnumerable<string> Hand(string no) => game.State.PlayerZones["P1"].Hand
            .Where(id => game.State.CardObjects[id].CardNo == no);
        IEnumerable<string> Ready() => game.State.PlayerZones["P1"].Base.Where(id =>
            !game.State.CardObjects[id].IsExhausted && game.State.CardObjects[id].Tags.Contains(CardObjectTags.RuneCard));
        for (var turn = 0; turn < 34 && (Ready().Count() < 12 || !Hand(Ally).Any() || Hand(Cub).Count() < 2
            || !Hand(Grant).Any() || Hand(Follow).Count() < 2); turn++)
            await game.Round();

        var ally = Hand(Ally).First();
        await Play(Ally, 3, "BASE");
        await game.Round();
        await game.MoveToUncontrolledBattlefield(ally, game.Battlefield("P1", "OGN·276/298"));
        await CheckCost(3);
        await Play(Grant, 2);
        await CheckCost(3);
        await game.RestoreFromJournal();
        var first = Hand(Cub).First();
        await Play(Cub, 3, field ? "BATTLEFIELD:" + game.Battlefield("P2", "OGN·297/298") : "BASE");
        Assert.Equal(1, game.State.CardObjects[first].BoonCount);
        Assert.Equal(field ? "BATTLEFIELD" : "BASE", game.State.ObjectLocations[first].Zone);
        await game.RestoreFromJournal();
        await CheckCost(expected);
        var second = Hand(Cub).First();
        await Play(Cub, 3, "BASE");
        Assert.Equal(0, game.State.CardObjects[second].BoonCount);
        await Play(Follow, expected);
        Assert.Equal(6, game.State.CardObjects[ally].Power);
        await game.Round();
        await CheckCost(3);
        Assert.Equal(3, game.State.CardObjects[ally].Power);
        Assert.Equal(1, game.State.CardObjects[first].BoonCount);
        await game.Replay();

        async Task CheckCost(int mana)
        {
            var quote = await game.Quote("P1", new PlayCardCommand(Hand(Follow).First(), Follow, [ally]));
            Assert.True(quote.IsValid, quote.Message);
            Assert.Equal(mana, Assert.IsType<PlayCostBreakdownDto>(quote.Cost).Mana);
        }

        async Task Play(string no, int mana, string destination = "")
        {
            var costs = Ready().Take(mana).Select(id => "TAP_RUNE:" + id).ToArray();
            await game.Act("P1", new PlayCardCommand(Hand(no).First(), no, no == Follow ? [ally] : [],
                Destination: destination, OptionalCosts: costs));
            await game.PassResponses();
            while (game.State.FocusPlayerId is { } player) await game.Act(player, new PassFocusCommand());
        }
    }
}
