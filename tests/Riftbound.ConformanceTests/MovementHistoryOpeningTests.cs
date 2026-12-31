using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Game = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class MovementHistoryOpeningTests
{
    private const string Home = "OGN·276/298", Away = "OGN·294/298";
    private const string Flash = "OGS·011/024", Ready = "UNL-009/219", Swarm = "RAD·080/167";
    private const string Drake = "SFD·015/221", Yordle = "SFD·055/221", Lucian = "SFD·113/221";

    [Theory]
    [InlineData("RAD·015/167", true)]
    [InlineData("RAD·SP2/005", true)]
    [InlineData("OGN·205/298", false)]
    [InlineData("OGN·205a/298", false)]
    public async Task ForcedReturnCountsAsTheSecondMoveAndTheThirdScoresOnlyForYasuo(string no, bool akali)
    {
        var game = await Open(("SFD·185/221", "SFD·148/221"), no, Flash, Ready);
        var unit = Hand(game, no);
        await Play(game, unit, no, 5, akali ? "red" : "purple");
        Assert.Equal(0, game.State.CardObjects[unit].MovementCountThisTurn);
        await game.Round();
        var generation = game.State.CardObjects[unit].ObjectGeneration;
        var start = game.Events.Count();
        int ManaFromMovement() => game.Events.Skip(start).Count(e => e.Kind == "MANA_GAINED"
            && Equals(e.Payload.GetValueOrDefault("sourceObjectId"), unit));
        await Conquer(game, unit, "P1");
        Assert.Equal(1, game.State.CardObjects[unit].MovementCountThisTurn);
        Assert.Equal(akali ? 1 : 0, ManaFromMovement());
        Assert.Empty(game.State.TimedBanishPlayGrants ?? []);
        var top = game.State.PlayerZones["P1"].MainDeck[0];
        await Play(game, Hand(game, Flash), Flash, 2, target: unit);
        Assert.Equal("BASE", game.State.ObjectLocations[unit].Zone);
        Assert.Equal(2, game.State.CardObjects[unit].MovementCountThisTurn);
        Assert.Equal(generation, game.State.CardObjects[unit].ObjectGeneration);
        await game.RestoreFromJournal();
        if (akali)
        {
            var grant = Assert.Single(game.State.TimedBanishPlayGrants!);
            Assert.Equal(top, grant.Card.ObjectId);
            Assert.Equal(game.State.CardObjects[top].ObjectGeneration, grant.Card.Generation);
            Assert.Equal(game.State.TurnNumber, grant.ExpiringTurnNumber);
        }
        await Play(game, Hand(game, Ready), Ready, 2, target: unit);
        Assert.Equal(2, game.State.CardObjects[unit].MovementCountThisTurn);
        await Conquer(game, unit, "P2");
        Assert.Equal(3, game.State.CardObjects[unit].MovementCountThisTurn);
        Assert.Equal(akali ? 2 : 3, game.State.PlayerScores["P1"]);
        Assert.Equal(akali ? 1 : 0, game.State.TimedBanishPlayGrants?.Count ?? 0);
        Assert.Equal(akali ? 1 : 0, ManaFromMovement());
        await game.Act("P1", new EndTurnCommand());
        Assert.Equal(0, game.State.CardObjects[unit].MovementCountThisTurn);
        Assert.Empty(game.State.TimedBanishPlayGrants ?? []);
        if (akali) Assert.Contains(top, game.State.PlayerZones["P1"].Banished);
        await game.Replay();
    }

    [Theory]
    [InlineData(Lucian)]
    [InlineData("SFD·113a/221")]
    public async Task OnlyFirstConquestReadiesLucianButBothFieldsDiscountTheSwarm(string no)
    {
        var game = await Open(("SFD·183/221", no), Ready, Swarm, Drake);
        var unit = Assert.Single(game.State.PlayerZones["P1"].ChampionZone);
        await Play(game, unit, no, 3);
        await game.Round();
        Assert.Equal(8, (await Quote(game, Swarm)).Mana);
        await Conquer(game, unit, "P1");
        Assert.False(game.State.CardObjects[unit].IsExhausted);
        Assert.Equal(6, (await Quote(game, Swarm)).Mana);
        var field = game.Battlefield("P1", Home);
        await Play(game, Hand(game, Drake), Drake, 4, destination: $"BATTLEFIELD:{field}");
        await game.Act("P1", new MoveUnitCommand(unit, "BATTLEFIELD", "BASE"));
        await game.RestoreFromJournal();
        await Play(game, Hand(game, Ready), Ready, 2, target: unit);
        await Conquer(game, unit, "P2");
        Assert.True(game.State.CardObjects[unit].IsExhausted);
        Assert.Equal(4, (await Quote(game, Swarm)).Mana);
        await game.Round();
        Assert.Equal(4, game.State.PlayerScores["P1"]);
        Assert.Equal(8, (await Quote(game, Swarm)).Mana);
        await game.Replay();
    }

    [Fact]
    public async Task ConquestAndHoldOnTheSameFieldDiscountDifferentCards()
    {
        var game = await Open(("OGN·257/298", "OGN·078/298"), Lucian, Swarm, Yordle);
        var unit = Hand(game, Lucian);
        await Play(game, unit, Lucian, 3);
        await game.Round();
        await Conquer(game, unit, "P1");
        Assert.Equal(6, (await Quote(game, Swarm)).Mana);
        Assert.Equal(10, (await Quote(game, Yordle)).Mana);
        await game.Round();
        await game.RestoreFromJournal();
        Assert.Equal(8, (await Quote(game, Swarm)).Mana);
        var cost = await Quote(game, Yordle);
        Assert.Equal(8, cost.Mana);
        Assert.Equal(2, cost.PowerByTrait.Values.Sum());
        await game.Replay();
    }

    private static async Task<Game> Open((string Legend, string Champion) roles, params string[] cards)
    {
        var game = await Game.Start("movement-history", Home, Away, p1Roles: roles,
            p1MainCards: cards.SelectMany(no => Enumerable.Repeat(no, 3)).ToArray(),
            catalog: await OfficialCardCatalog.LoadRuntimeAsync(),
            seed: Game.EarlyPairsSeed);
        for (var i = 0; i < 34; i++)
        {
            if (Runes(game).Length == 12 && cards.All(no => game.State.PlayerZones["P1"].Hand
                .Any(id => game.State.CardObjects[id].CardNo == no))) return game;
            await game.Round();
        }
        throw new InvalidOperationException("Required cards were not drawn.");
    }

    private static async Task Conquer(Game game, string unit, string owner)
    {
        var field = game.Battlefield(owner, owner == "P1" ? Home : Away);
        await game.Act("P1", new MoveUnitCommand(unit, "BASE", $"BATTLEFIELD:{field}"));
        await game.PassResponses();
        while (game.State.FocusPlayerId is { } focused)
        {
            await game.Act(focused, new PassFocusCommand());
            await game.PassResponses();
        }
        Assert.Equal("P1", game.State.BattlefieldStates[field].ControllerId);
    }

    private static string Hand(Game game, string no) =>
        game.State.PlayerZones["P1"].Hand.First(id => game.State.CardObjects[id].CardNo == no);

    private static CardObjectState[] Runes(Game game) => game.State.PlayerZones["P1"].Base
        .Select(id => game.State.CardObjects[id]).Where(c => !c.IsExhausted && c.Tags.Contains(CardObjectTags.RuneCard)).ToArray();

    private static async Task<PlayCostBreakdownDto> Quote(Game game, string no)
    {
        var quote = await game.Quote("P1", new PlayCardCommand(Hand(game, no), no, [], Destination: "BASE"));
        Assert.True(quote.IsValid, quote.Message);
        return Assert.IsType<PlayCostBreakdownDto>(quote.Cost);
    }

    private static async Task Play(Game game, string id, string no, int mana, string? trait = null,
        string? target = null, string destination = "BASE")
    {
        var play = new PlayCardCommand(id, no, target is null ? [] : [target], Destination: target is null ? destination : "");
        var quote = await game.Quote("P1", play);
        Assert.True(quote.IsValid, quote.Message);
        var cost = Assert.IsType<PlayCostBreakdownDto>(quote.Cost);
        Assert.Equal(mana, cost.Mana);
        var runes = Runes(game);
        var payments = runes.Take(cost.MissingMana).Select(r => $"TAP_RUNE:{r.ObjectId}").ToList();
        if (trait is not null)
            payments.Add("RECYCLE_RUNE:" + runes.First(r => r.Tags.Contains($"COLOR:{trait}", StringComparer.OrdinalIgnoreCase)).ObjectId);
        await game.Act("P1", play with { OptionalCosts = payments });
        await game.PassResponses();
    }
}
