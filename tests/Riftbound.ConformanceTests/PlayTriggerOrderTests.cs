using System.Text.Json;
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
        Barrage = "SFD·077/221", Duel = "OGS·008/024", Retreat = "UNL-175/219", Pain = "SFD·070/221";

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

    [Fact]
    public async Task TeemoRecyclesBeforeTheLethalDamageCleanupEarnsTheSentinelsLastBreath()
    {
        var state = Turn(Create("OGN·278/298"), "P2");
        state = Put(state, "TEEMO", "OGN·121/298", "P1", "BATTLEFIELD", "BF");
        state = Put(state, "SENTINEL", Sentinel, "P2", "BASE");
        state = Change(state, "P1-D0", _ => OfficialGarenConquestBattlefieldCountTests.Printed("P1-D0", "OGN·121/298", "P1"));
        var game = new Driver(RecycledCardBoonTests.AddKarma(state, "OGN·235/298"));
        await game.Act("P2", new MoveUnitCommand("SENTINEL", "BASE", "BATTLEFIELD:BF", []));
        await Confirm(game, "TEEMO", "SENTINEL");
        await game.Top();
        Assert.Contains("SENTINEL", game.State.PlayerZones["P2"].Graveyard);
        Assert.Equal(["KARMA", "SENTINEL"], Chain(game));
        await Confirm(game, "KARMA", "ALLY");
        await game.Top();
        Assert.Contains("P2-D0", game.State.PlayerZones["P2"].Hand);
        Assert.Equal(0, game.State.CardObjects["ALLY"].BoonCount);
        await game.Top();
        Assert.Equal(1, game.State.CardObjects["ALLY"].BoonCount);
        await game.Replay();
    }

    [Fact]
    public async Task InsightRecyclePrecedesTheDrawEvenWithAPlayTrigger()
    {
        var state = Put(Create(), "SPELL", "VEN·056", "P1", "HAND");
        state = Put(state, "GEM", "UNL-074/219", "P1", "BASE");
        state = RecycledCardBoonTests.AddKarma(state, "OGN·235/298");
        state = Put(state, "STUDENT", Student, "P1", "BASE");
        var game = new Driver(Turn(state, "P1"));
        await game.Act("P1", new PlayCardCommand("SPELL", "VEN·056", []));
        await game.Top();
        var look = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Equal("INSIGHT", look.ChoiceWindow);
        await game.Act("P1", new ChooseCardsCommand(look.ChoiceId, look.ChoiceWindow, look.LegalObjectIds));
        Assert.Empty(game.State.TriggerQueue);
        Assert.Equal(["KARMA", "GEM", "STUDENT"], Chain(game));
        await Confirm(game, "KARMA", "ALLY");
        await Confirm(game, "GEM", "ALLY");
        await game.Top();
        await game.Top();
        await game.Top();
        Assert.Equal(1, game.State.CardObjects["ALLY"].BoonCount);
        await game.Replay();
    }

    [Fact]
    public async Task LaterMightyTriggerDoesNotUndoTheBlossomsRecycleBeforeDraw()
    {
        var state = Put(Create(), "DRAW", "UNL-061/219", "P1", "HAND");
        state = Put(state, "BLOSSOM", "UNL-136/219", "P1", "BASE");
        state = Put(state, "GEM", "UNL-074/219", "P1", "BASE");
        state = Put(state, "SALAMANDER", "UNL-108/219", "P1", "BASE");
        state = Change(state, "SALAMANDER", unit => unit with { IsExhausted = true });
        state = Put(state, "FIORA", Fiora, "P1", "BASE");
        var game = new Driver(RecycledCardBoonTests.AddKarma(Turn(state, "P1"), "OGN·235/298"));
        await game.Act("P1", new PlayCardCommand("DRAW", "UNL-061/219", []));
        await game.Top();
        await game.Act("P1", new ActivateAbilityCommand("BLOSSOM", P4ActivatedAbilityCatalog.ScryingBlossomAbilityId, []));
        await game.Top();
        var look = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        await game.Act("P1", new ChooseCardsCommand(look.ChoiceId, look.ChoiceWindow, look.LegalObjectIds));

        var queue = game.State.TriggerQueue;
        var karma = Assert.Single(queue, t => t.SourceObjectId == "KARMA");
        var gem = Assert.Single(queue, t => t.SourceObjectId == "GEM");
        var fiora = Assert.Single(queue, t => t.SourceObjectId == "FIORA");
        Assert.Equal("SALAMANDER", fiora.MightySkill!.Unit.ObjectId);
        await Reject(game.State, "P1", new OrderTriggersCommand(OrderedTriggerIds:
            [fiora.TriggerId, karma.TriggerId, gem.TriggerId]));
        await game.Act("P1", new OrderTriggersCommand(OrderedTriggerIds:
            [fiora.TriggerId, gem.TriggerId, karma.TriggerId]));
        Assert.Equal(["KARMA", "GEM", "FIORA"], Chain(game));
        // 蝾螈已经强力，宝石和增益不会再触发一次菲奥娜。
        await Confirm(game, "KARMA", "SALAMANDER");
        await Confirm(game, "GEM", "SALAMANDER");
        var payment = Assert.IsType<PendingPaymentState>(game.State.PendingPayment);
        await game.Act("P1", new PayCostCommand(payment.PaymentId, payment.PaymentWindow, ["DECLINE"]));
        await game.Top();
        Assert.Equal(["KARMA"], Chain(game));
        await game.Top();
        Assert.Empty(game.State.StackItems);
        Assert.Equal(1, game.State.CardObjects["SALAMANDER"].BoonCount);
        await game.Replay();
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task DiscardAndBurnoutLeaveTheWholeBatchToThePlayer(bool reverse)
    {
        var state = Put(Create(), "KARMA", "OGN·235/298", "P2", "BATTLEFIELD", "OTHER");
        state = Put(state, "TAKE", "OGN·203/298", "P1", "HAND");
        state = Put(state, "DRAW", "UNL-061/219", "P1", "HAND");
        state = Put(state, "LURKER", "UNL-123/219", "P1", "HAND");
        state = Put(state, "GEM", "UNL-074/219", "P1", "BASE");
        state = Put(state, "JINX", "OGN·202/298", "P1", "BASE");
        for (var i = 1; i < 6; i++)
            state = RadUnitEffectTestFixture.Place(state, "P1-D" + i, "P1", "GRAVEYARD");
        var game = new Driver(Turn(state, "P1"));
        await game.Act("P1", new PlayCardCommand("TAKE", "OGN·203/298", ["KARMA"]));
        await game.Top();
        await game.Act("P1", new PlayCardCommand("DRAW", "UNL-061/219", []));
        await game.Top();
        Assert.Empty(game.State.PlayerZones["P1"].MainDeck);
        await game.PlayQuoted("P1", new("LURKER", "UNL-123/219", []));
        await game.Top();
        await PlayDiscardEffectTests.ChooseDiscards(game);
        Assert.Single(game.Events(), e => e.Event.Kind == "BURNOUT_APPLIED");
        Assert.All(game.State.TriggerQueue, t => Assert.Null(t.InstructionOrder));
        string[] chain = ["JINX", "KARMA", "GEM"];
        if (reverse) Array.Reverse(chain);
        var ids = chain.Reverse().Select(id => game.State.TriggerQueue.Single(t => t.SourceObjectId == id).TriggerId).ToArray();
        await game.Act("P1", new OrderTriggersCommand(OrderedTriggerIds: ids));
        Assert.Equal(chain, Chain(game));
        foreach (var id in chain.Where(id => id != "JINX")) await Confirm(game, id, "ALLY");
        foreach (var id in chain.Reverse())
        {
            Assert.Equal(id, game.State.StackItems[^1].SourceObjectId);
            await game.Top();
        }
        await game.Replay();
    }

    private static async Task Confirm(Driver game, string source, string target)
    {
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Equal(source, choice.SourceObjectId);
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, [target]));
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
        Assert.Equal(new int?[] { 1, 2, 2 }, game.State.TriggerQueue.Select(t => t.InstructionOrder).Order());
        await game.ColdCheckpoint();
        // The prompt tells which skills may trade places.
        var metadata = JsonSerializer.SerializeToElement(Assert.Single(game.PromptFor("P1").Candidates!,
            choice => choice.Action == CommandTypes.OrderTriggers).Metadata, JsonSerializerOptions.Web);
        var groups = metadata.GetProperty("triggers").EnumerateArray()
            .ToDictionary(row => row.GetProperty("triggerId").GetString()!, row => row.GetProperty("orderGroup").GetInt32());
        Assert.Equal([0, 0, 1], ids.Select(id => groups[id]));
        Assert.Equal(ids[..2].Order(), metadata.GetProperty("reorderableTriggerIds").Deserialize<string[]>()!.Order());
        // PASS is not an offered action, so TryAct sends the legacy command without promptId.
        var before = MatchStateHasher.Hash(game.State);
        var prompt = game.PromptFor("P1");
        Assert.DoesNotContain(CommandTypes.Pass, prompt.EnabledActions());
        var rejected = await game.TryAct("P1", new PassCommand());
        Assert.False(rejected.Accepted);
        Assert.Equal(ErrorCodes.PhaseNotAllowed, rejected.ErrorCode);
        Assert.Empty(rejected.Events);
        Assert.Equal(before, MatchStateHasher.Hash(rejected.State));
        Assert.Equal(prompt.PromptId, game.PromptFor("P1").PromptId);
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

    // The duel gives +3 might and lets both units deal damage; the cleanup then destroys the enemy, or both.
    [Theory]
    [InlineData(0)] [InlineData(3)]
    public async Task AUnitBecomesPowerfulByAnInstructionThoughUnitsDieInTheCleanup(int damage)
    {
        var state = Change(Put(Position(Duel, Student), "FIORA", Fiora, "P1", "BASE"), "ALLY", unit => unit with { Damage = damage });
        var game = await Resolve(state, new("SPELL", Duel, ["ALLY", "ENEMY"]));
        Assert.Contains("ENEMY", game.State.PlayerZones["P2"].Graveyard);
        Assert.Equal(damage > 0, game.State.PlayerZones["P1"].Graveyard.Contains("ALLY"));
        Assert.Equal(["FIORA", "WATCHER"], Chain(game));
    }

    // Ornn has 1 more might for each friendly equipment, and the spell makes the first one, a Gold token.
    [Theory]
    [InlineData(0)] [InlineData(3)]
    public async Task AUnitBecomesPowerfulByTheEquipmentTheSpellMakes(int damage)
    {
        var state = Put(Put(Position(Pain, Student), "ORNN", "SFD·085/221", "P1", "BASE"), "FIORA", Fiora, "P1", "BASE");
        state = Change(Put(state, "GUARD", "SFD·058/221", "P2", "BATTLEFIELD", "OTHER"), "GUARD", unit => unit with { Damage = damage });
        var game = await Resolve(state, new("SPELL", Pain, ["GUARD"]));
        Assert.Equal(damage > 0, game.State.PlayerZones["P2"].Graveyard.Contains("GUARD"));
        Assert.Equal(5, game.State.CardObjects["ORNN"].Power);
        Assert.Equal(["FIORA", "WATCHER"], Chain(game));
        await game.Replay();
    }

    // His skill already carries the time of his death.
    [Fact]
    public async Task DravensDeathInBattleIsEarnedInTheCleanup()
    {
        var state = Put(Put(Position(Seeker, Student), "DRAVEN", "SFD·148/221", "P1", "BASE"), "GUARD", "OGN·219/298", "P2", "BATTLEFIELD", "OTHER");
        var game = new Driver(Change(state, "DRAVEN", unit => unit with { Damage = 2 }));
        await game.Act("P1", new MoveUnitCommand("DRAVEN", "BASE", "BATTLEFIELD:OTHER", []));
        await game.PlayQuoted("P1", new("SPELL", Seeker, ["DRAVEN"]));
        await game.Top();
        Assert.Contains("DRAVEN", game.State.PlayerZones["P1"].Graveyard);
        Assert.Equal(["WATCHER", "DRAVEN"], Chain(game));
        await game.Replay();
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task AUnitCanBecomePowerfulInTheCleanup(bool recalled)
    {
        // Leona gives a stunned enemy here -8 might, until the cleanup destroys or recalls her.
        var state = Put(Put(Position(Seeker, Student), "STUNNED", "OGN·049/298", "P1", "BATTLEFIELD", "BF"), "FIORA", Fiora, "P1", "BASE");
        state = Change(state, "STUNNED", unit => unit with { UntilEndOfTurnEffects = ["STUNNED"] });
        state = Change(Put(state, "ENEMY", "OGN·079/298", "P2", "BASE"), "ENEMY", unit => unit with { Damage = 2 });
        var game = new Driver(Put(state, "RETREAT", Retreat, "P2", "HAND") with { TurnPlayerId = "P2", ActivePlayerId = "P2" });
        if (recalled)
        {
            await game.PlayQuoted("P2", new("RETREAT", Retreat, ["ENEMY"]));
            await game.Top();
        }
        await game.Act("P2", new MoveUnitCommand("ENEMY", "BASE", "BATTLEFIELD:BF", []));
        if (game.State.FocusPlayerId != "P1") await game.Act(game.State.FocusPlayerId!, new PassFocusCommand());
        await game.PlayQuoted("P1", new("SPELL", Seeker, ["ENEMY"]));
        await game.Top();
        Assert.Contains("ENEMY", recalled ? game.State.PlayerZones["P2"].Base : game.State.PlayerZones["P2"].Graveyard);
        Assert.Equal(["WATCHER", "FIORA"], Chain(game));
    }
}
