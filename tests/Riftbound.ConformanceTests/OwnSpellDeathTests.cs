using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

// CN 321, 420.4.a: a spell is played once it has finished resolving, and only then does a cleanup destroy the units it
// made lethal. Such a unit is still on the field when its controller finishes playing the card that kills it.
public sealed class OwnSpellDeathTests
{
    private const string Explorer = "SFD·100/221", Viktor = "OGN·117/298", Heron = "VEN·044", Broker = "SFD·121/221",
        Katarina = "UNL-023/219", Student = "OGN·103/298", Robot = "RAD·057/167", Repairer = "RAD·120/167";
    private const string Overload = "OGN·123/298", March = "SFD·114/221", Agony = "SFD·070/221", Copy = "UNL-200/219";
    private const string Token = "COPY-TOKEN-001";

    private static MatchState Position(string watcher, string spell, string? field = "BF", int damage = 0, string caster = "P1")
    {
        var state = RadGearTestPosition.Create("OGN·278/298") with { CardPlays = new(5, [], []) };
        state = RadGearTestPosition.Put(state, "WATCHER", watcher, "P1", field is null ? "BASE" : "BATTLEFIELD", field);
        state = state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            ["WATCHER"] = state.CardObjects["WATCHER"] with { Damage = damage } } };
        return RadGearTestPosition.Put(state, "SPELL", spell, caster, "HAND");
    }

    private static MatchState Runes(MatchState state, string player)
        => Enumerable.Range(0, 3).Aggregate(state, (s, i) => RadGearTestPosition.Put(s, player + "-R" + i, "UNL-R03", player, "BASE"));

    private static int Deck(Driver game) => game.State.PlayerZones["P1"].MainDeck.Count;
    private static string[] Tokens(Driver game, string family) => game.State.PlayerZones["P1"].Base
        .Where(id => game.State.CardObjects[id].TokenFactoryCardNo is { } no
            && P6TokenFactoryCatalog.TryGetByCardNo(no, out var factory) && factory.TokenFamilyName == family).ToArray();

    private static async Task EnemyMovesIn(Driver game)
    {
        await game.Act("P2", new MoveUnitCommand("ENEMY", "BASE", "BATTLEFIELD:BF", []));
        Assert.Equal(TimingStates.SpellDuelOpen, game.State.TimingState);
        if (game.State.FocusPlayerId != "P1") await game.Act(game.State.FocusPlayerId!, new PassFocusCommand());
    }

    private static async Task<Driver> WithCopyOnTheBattlefield(MatchState state, string original)
    {
        // The opponent's unit is copied, so the copy is the only one of its kind on this side.
        state = RadGearTestPosition.Put(state, "ORIGINAL", original, "P2", "BASE");
        var game = new Driver(RadGearTestPosition.Put(state, "COPY", Copy, "P1", "HAND"));
        await game.PlayQuoted("P1", new("COPY", Copy, ["ORIGINAL"]));
        await game.Top();
        if (game.State.StackItems.Count > 0) await game.Top(); // A copied explorer already sees this spell played.
        await game.Act("P1", new MoveUnitCommand(Token, "BASE", "BATTLEFIELD:BF", []));
        while (game.State.FocusPlayerId is { } player) await game.Act(player, new PassFocusCommand());
        return game;
    }

    private static void AssertWaitsForADepartedToken(Driver game, string card)
    {
        Assert.False(game.State.CardObjects.ContainsKey(Token));
        var skill = Assert.Single(game.State.StackItems);
        Assert.Equal((Token, card), (skill.SourceObjectId, skill.CardNo));
        // A match that is continued later has no journal to look the departure up in.
        Assert.Empty(MatchRecoveryValidator.ValidateComponentStateAndViews(game.State));
    }

    [Theory]
    [InlineData(Overload, "BF", 0)]
    [InlineData("UNL-110/219", "BF", 0, "WATCHER", "ENEMY")] // The two units damage each other.
    [InlineData("RAD·079/167", null, 1)] // Every unit in a base.
    [InlineData("OGN·248/298", "BF", 0, "WATCHER", "WATCHER", "ENEMY", "ENEMY", "ENEMY", "ENEMY")] // Six separate executions.
    public async Task AnExplorerKilledByYourExpensiveSpellStillDraws(string spell, string? field, int damage, params string[] targets)
    {
        var game = new Driver(Position(Explorer, spell, field, damage)); var deck = Deck(game);
        await game.PlayQuoted("P1", new("SPELL", spell, targets));
        await game.Top();
        Assert.Contains("WATCHER", game.State.PlayerZones["P1"].Graveyard);
        Assert.Equal(Explorer, Assert.Single(game.State.StackItems).CardNo);
        Assert.Equal(deck, Deck(game));
        await game.Top();
        Assert.Equal(deck - 1, Deck(game)); Assert.Empty(game.State.StackItems);
    }

    [Theory]
    [InlineData("OGN·128/298", 0, false, "WATCHER", "ENEMY")]
    [InlineData("OGN·133/298", 2, false)]
    [InlineData(March, 0, true, "WATCHER", "ENEMY")]
    public async Task AViktorKilledByYourSpellOnTheOpponentsTurnStillPlaysAMinion(string spell, int damage, bool echo, params string[] targets)
    {
        var game = new Driver(Position(Viktor, spell, damage: damage) with { TurnPlayerId = "P2", ActivePlayerId = "P2" });
        await EnemyMovesIn(game);
        await game.PlayQuoted("P1", new("SPELL", spell, targets, OptionalCosts: echo ? ["ECHO"] : null));
        await game.Top();
        Assert.Contains("WATCHER", game.State.PlayerZones["P1"].Graveyard);
        Assert.Equal(Viktor, Assert.Single(game.State.StackItems).CardNo);
        Assert.Empty(Tokens(game, "随从"));
        await game.Top();
        Assert.Single(Tokens(game, "随从")); Assert.Empty(game.State.StackItems);
    }

    [Theory]
    [InlineData(Overload, 0)]
    [InlineData("OGN·024/298", 3)] // Damage, then a draw.
    [InlineData("RAD·152/167", 5)] // Two chosen effects.
    public async Task AHeronKilledByTheFirstCardStillDiscountsTheNextOne(string spell, int damage)
    {
        var game = new Driver(RadGearTestPosition.Put(Position(Heron, spell, damage: damage), "NEXT", "OGN·105/298", "P1", "HAND"));
        await game.PlayQuoted("P1", spell == "RAD·152/167"
            ? new("SPELL", spell, [], ModeChoices: [new("DAMAGE", ["WATCHER"]), new("MIGHT", ["ALLY"])])
            : new("SPELL", spell, spell == Overload ? [] : ["WATCHER"]));
        await game.Top();
        Assert.Contains("WATCHER", game.State.PlayerZones["P1"].Graveyard);
        Assert.Equal(Heron, Assert.Single(game.State.StackItems).CardNo);
        await game.Top();
        var pool = game.State.RunePools["P1"];
        await game.PlayQuoted("P1", new("NEXT", "OGN·105/298", ["ENEMY"])); // Printed cost: 6 mana and 2 power.
        Assert.Equal((pool.Mana - 4, pool.TotalPower), (game.State.RunePools["P1"].Mana, game.State.RunePools["P1"].TotalPower));
    }

    [Theory]
    [InlineData(Broker)] [InlineData(Katarina)]
    public async Task AUnitKilledByYourFaceDownSpellStillSeesItPlayed(string watcher)
    {
        var state = RadGearTestPosition.Put(Runes(Position(watcher, Agony), "P2"), "OPENER", "OGN·048/298", "P2", "HAND");
        var game = new Driver(state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            ["WATCHER"] = state.CardObjects["WATCHER"] with { Power = 3 } } }); // The spell deals 3 damage.
        await game.Act("P1", new HideCardCommand("SPELL", Agony, "BATTLEFIELD:BF", ["STANDBY_A"]));
        if (watcher == Katarina) await game.Top(); // She readies when a card is hidden.
        await game.Act("P1", new EndTurnCommand());
        await game.TapRunes("P2", ["P2-R0", "P2-R1"]);
        await game.Act("P2", new PlayCardCommand("OPENER", "OGN·048/298", []));
        await game.Act("P2", new PassPriorityCommand());
        await game.Act("P1", new PlayCardCommand("SPELL", Agony, ["WATCHER"]));
        await game.Top();
        Assert.Contains("WATCHER", game.State.PlayerZones["P1"].Graveyard);
        Assert.Single(Tokens(game, "金币")); // The spell's own token.
        Assert.Equal(2, game.State.StackItems.Count); Assert.Equal(watcher, game.State.StackItems[^1].CardNo);
        if (game.State.PendingCardChoice is { } choice)
            await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["ENEMY"]));
        await game.Top();
        Assert.Equal(watcher == Broker ? 2 : 1, Tokens(game, "金币").Length);
        Assert.Equal(watcher == Katarina ? 2 : 0, game.State.CardObjects["ENEMY"].Damage);
    }

    [Fact]
    public async Task ACopyKilledByYourSpellCeasesToExistAndStillDraws()
    {
        var game = await WithCopyOnTheBattlefield(RadGearTestPosition.Put(RadGearTestPosition.Create("OGN·278/298"),
            "SPELL", Overload, "P1", "HAND"), Explorer);
        var deck = Deck(game);
        await game.PlayQuoted("P1", new("SPELL", Overload, []));
        await game.Top();
        AssertWaitsForADepartedToken(game, Explorer);
        await game.Top();
        Assert.Equal(deck - 1, Deck(game)); Assert.Empty(game.State.StackItems);
    }

    [Fact]
    public async Task ACopyKilledByYourSpellOnTheOpponentsTurnStillPlaysAMinion()
    {
        var game = await WithCopyOnTheBattlefield(Runes(RadGearTestPosition.Put(RadGearTestPosition.Create("OGN·278/298"),
            "SPELL", March, "P1", "HAND"), "P1"), Viktor);
        await game.Act("P1", new EndTurnCommand());
        await EnemyMovesIn(game);
        await game.TapRunes("P1", ["P1-R0", "P1-R1", "P1-R2"]);
        await game.PlayQuoted("P1", new("SPELL", March, [Token, "ENEMY"]));
        await game.Top();
        AssertWaitsForADepartedToken(game, Viktor);
        await game.Top();
        Assert.Single(Tokens(game, "随从"));
    }

    [Theory]
    [InlineData(Student, true)] [InlineData(Robot, false)] // Without its source the second one has nothing to choose.
    public async Task ASkillThatOnlyChangesItsDeadSourceDoesNothing(string watcher, bool usesTheChain)
    {
        var game = new Driver(Position(watcher, Overload)); var power = game.State.CardObjects["WATCHER"].Power;
        await game.PlayQuoted("P1", new("SPELL", Overload, []));
        await game.Top();
        Assert.Null(game.State.PendingPayment); Assert.Equal(usesTheChain ? 1 : 0, game.State.StackItems.Count);
        if (usesTheChain) await game.Top();
        Assert.Contains("WATCHER", game.State.PlayerZones["P1"].Graveyard);
        Assert.Equal(power, game.State.CardObjects["WATCHER"].Power); Assert.Empty(game.State.StackItems);
    }

    [Theory]
    [InlineData("OGN·229/298")] // Destroyed by the instruction itself.
    [InlineData("OGN·172/298")] // Returned to its owner's hand.
    public async Task AnExplorerThatLeavesDuringTheSpellDoesNotSeeItPlayed(string spell)
    {
        var game = new Driver(Position(Explorer, spell)); var deck = Deck(game);
        await game.PlayQuoted("P1", new("SPELL", spell, ["WATCHER"]));
        await game.Top();
        Assert.DoesNotContain("WATCHER", game.State.PlayerZones["P1"].Battlefields);
        Assert.Empty(game.State.StackItems); Assert.Equal(deck, Deck(game));
    }

    [Fact]
    public async Task AnExplorerKilledByTheOpponentsSpellDoesNotDraw()
    {
        var game = new Driver(Position(Explorer, Overload, caster: "P2") with { TurnPlayerId = "P2", ActivePlayerId = "P2" });
        var deck = Deck(game);
        await game.PlayQuoted("P2", new("SPELL", Overload, []));
        await game.Top();
        Assert.Contains("WATCHER", game.State.PlayerZones["P1"].Graveyard);
        Assert.Empty(game.State.StackItems); Assert.Equal(deck, Deck(game));
    }

    [Fact]
    public async Task ARepairerIsNotYetInTheGraveyardWhenTheSpellThatKillsItHasBeenPlayed()
    {
        var game = new Driver(Position(Repairer, Overload));
        await game.PlayQuoted("P1", new("SPELL", Overload, []));
        await game.Top();
        Assert.Contains("WATCHER", game.State.PlayerZones["P1"].Graveyard);
        Assert.Null(game.State.PendingPayment); Assert.Empty(game.State.StackItems);
    }

    [Fact]
    public async Task TheSpellFollowsAllItsInstructionsAndLeavesTheChainBeforeTheUnitDies()
    {
        var game = new Driver(Position(Explorer, "OGN·024/298"));
        await game.PlayQuoted("P1", new("SPELL", "OGN·024/298", ["WATCHER"]));
        await game.Top();
        var events = game.Events().Select(e => e.Event.Kind).ToList();
        Assert.True(events.IndexOf("CARD_DRAWN") < events.IndexOf("UNIT_DESTROYED"));
        Assert.Equal(new[] { "SPELL", "WATCHER" }, game.State.PlayerZones["P1"].Graveyard);
    }
}
