using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using static Riftbound.ConformanceTests.CommonTriggerTimingTests;
using static Riftbound.ConformanceTests.RadGearTestPosition;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

// A spell follows its instructions, has then been played (CN 420.4.a), and only then does a cleanup destroy what it made
// lethal (CN 321). Skills of an earlier moment go on the chain first and resolve last; only skills of the same moment are
// ordered by their controllers (CN 383.3.d).
public sealed class PlayTriggerOrderTests
{
    private const string Explorer = "SFD·100/221", Seer = "UNL-062/219", Student = "OGN·103/298", Sentinel = "OGN·096/298",
        Seraphine = "T1S·005/005", Hourglass = "OGN·077/298", Gravity = "RAD·062/167", Fiora = "SFD·180/221";
    private const string Overload = "OGN·123/298", Vengeance = "OGN·229/298", Seeker = "OGN·024/298", Fire = "OGN·005/298",
        Barrage = "SFD·077/221";

    // The watcher sees the spell played.
    private static MatchState Position(string spell, string watcher, string? field = null)
    {
        var state = Create("OGN·278/298") with { CardPlays = new(5, [], []) };
        return Put(Put(state, "WATCHER", watcher, "P1", field is null ? "BASE" : "BATTLEFIELD", field), "SPELL", spell, "P1", "HAND");
    }

    // From the first skill put on the chain to the one that resolves next.
    private static string[] Chain(Driver game) => game.State.StackItems.Select(item => item.SourceObjectId).ToArray();

    private static async Task<Driver> Resolve(MatchState state, PlayCardCommand spell)
    {
        var game = new Driver(state);
        await game.PlayQuoted("P1", spell);
        await game.Top();
        return game;
    }

    [Theory]
    [InlineData("BF")] // The explorer dies as well.
    [InlineData(null)]
    public async Task ALastBreathResolvesBeforeTheSkillOfPlayingTheSpellThatKilledTheUnit(string? explorer)
    {
        var game = await Resolve(Put(Position(Overload, Explorer, explorer), "SEER", Seer, "P1", "BATTLEFIELD", "BF"), new("SPELL", Overload, []));
        Assert.Equal(explorer is not null, game.State.PlayerZones["P1"].Graveyard.Contains("WATCHER"));
        Assert.Equal(["WATCHER", "SEER"], Chain(game));
        var deck = game.State.PlayerZones["P1"].MainDeck;
        await game.Top();
        var insight = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        await game.Act("P1", new ChooseCardsCommand(insight.ChoiceId, insight.ChoiceWindow, [deck[0]])); // Recycled.
        await game.Top();
        Assert.Equal([deck[1]], game.State.PlayerZones["P1"].Hand); Assert.Empty(game.State.StackItems);
    }

    [Theory]
    [InlineData("P1")] [InlineData("P2")]
    public async Task ALastBreathResolvesAfterThatSkillWhenTheSpellItselfDestroysTheUnit(string owner)
    {
        var game = await Resolve(Put(Position(Vengeance, Explorer), "SEER", Seer, owner, "BASE"), new("SPELL", Vengeance, ["SEER"]));
        Assert.Equal(["SEER", "WATCHER"], Chain(game));
        var top = game.State.PlayerZones["P1"].MainDeck[0];
        await game.Top();
        Assert.Equal([top], game.State.PlayerZones["P1"].Hand);
        await game.Top();
        Assert.Equal(owner, Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice).PlayerId);
    }

    [Fact]
    public async Task OnlyLastBreathsOfTheSameCleanupAreOrdered()
    {
        var state = Put(Position(Overload, Explorer), "SEER", Seer, "P1", "BATTLEFIELD", "BF");
        var game = await Resolve(Put(state, "SEER2", Seer, "P1", "BATTLEFIELD", "BF"), new("SPELL", Overload, []));
        Assert.Empty(game.State.StackItems);
        string Skill(string source) => Assert.Single(game.State.TriggerQueue, trigger => trigger.SourceObjectId == source).TriggerId;
        string[] ids = [Skill("SEER"), Skill("SEER2"), Skill("WATCHER")];
        foreach (var order in new[] { new[] { ids[2], ids[0], ids[1] }, [ids[0], ids[2], ids[1]] })
            await Reject(game.State, "P1", new OrderTriggersCommand(OrderedTriggerIds: order));
        var forged = game.State with { TriggerQueue = game.State.TriggerQueue.Select(trigger => trigger with { InstructionOrder = 3 }).ToArray() };
        Assert.NotEmpty(MatchRecoveryValidator.ValidateComponentStateAndViews(forged));
        await game.Act("P1", new OrderTriggersCommand(OrderedTriggerIds: ids));
        Assert.Equal(["WATCHER", "SEER2", "SEER"], Chain(game));
    }

    [Fact]
    public async Task InstructionsPlayAndCleanupAreThreeMoments()
    {
        var state = Put(Position(Barrage, Student), "GRAVITY", Gravity, "P1", "BATTLEFIELD", "BF");
        state = Change(state, "GRAVITY", gear => gear with { Tags = [.. gear.Tags, CardEquipmentKeywordNames.Deploy] });
        var game = await Resolve(Put(state, "SENTINEL", Sentinel, "P1", "BASE"), new("SPELL", Barrage, ["SENTINEL"], "BASE_UNIT_DAMAGE_4", ["ECHO"],
            RepeatChoices: [new("DESTROY_EQUIPMENT", ["GRAVITY"])]));
        Assert.Equal(["GRAVITY", "WATCHER", "SENTINEL"], Chain(game));
    }

    [Fact]
    public async Task ASpellsOwnSkillForDestroyingAUnitWaitsForTheCleanup()
    {
        var state = Put(Position(Fire, Student), "ENEMY", "OGN·219/298", "P2", "BATTLEFIELD", "OTHER");
        var game = await Resolve(Change(state, "ENEMY", unit => unit with { Damage = 1 }), new("SPELL", Fire, ["ENEMY"]));
        Assert.Contains("ENEMY", game.State.PlayerZones["P2"].Graveyard);
        Assert.Equal(["WATCHER", "SPELL"], Chain(game));
    }

    [Theory]
    [InlineData(Overload, "SERAPHINE", "WATCHER")] // Exhausted by an instruction.
    [InlineData(Seeker, "WATCHER", "SERAPHINE")] // Exhausted when the hourglass saves her from the cleanup.
    public async Task AUnitCanBecomeExhaustedInEitherMoment(string spell, params string[] chain)
    {
        var state = Put(Put(Position(spell, Student), "SERAPHINE", Seraphine, "P1", "BATTLEFIELD", "BF"), "HOURGLASS", Hourglass, "P1", "BASE");
        var game = await Resolve(state, new("SPELL", spell, spell == Seeker ? ["SERAPHINE"] : []));
        Assert.Contains("SERAPHINE", game.State.PlayerZones["P1"].Base); Assert.True(game.State.CardObjects["SERAPHINE"].IsExhausted);
        Assert.Contains("HOURGLASS", game.State.PlayerZones["P1"].Graveyard);
        Assert.Equal(chain, Chain(game));
    }

    [Fact]
    public async Task AUnitCanBecomePowerfulInTheCleanup()
    {
        // Leona gives a stunned enemy here -8 might, until the cleanup destroys her.
        var state = Put(Put(Position(Seeker, Student), "STUNNED", "OGN·049/298", "P1", "BATTLEFIELD", "BF"), "FIORA", Fiora, "P1", "BASE");
        state = Change(state, "STUNNED", unit => unit with { UntilEndOfTurnEffects = ["STUNNED"] });
        state = Change(Put(state, "ENEMY", "OGN·079/298", "P2", "BASE"), "ENEMY", unit => unit with { Damage = 2 });
        var game = new Driver(state with { TurnPlayerId = "P2", ActivePlayerId = "P2" });
        await game.Act("P2", new MoveUnitCommand("ENEMY", "BASE", "BATTLEFIELD:BF", []));
        if (game.State.FocusPlayerId != "P1") await game.Act(game.State.FocusPlayerId!, new PassFocusCommand());
        await game.PlayQuoted("P1", new("SPELL", Seeker, ["ENEMY"]));
        await game.Top();
        Assert.Contains("ENEMY", game.State.PlayerZones["P2"].Graveyard);
        Assert.Equal(["WATCHER", "FIORA"], Chain(game));
    }
}
