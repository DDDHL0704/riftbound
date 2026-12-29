using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

public sealed class EachPlayerSpellChoiceTests
{
    private const string Edict = "OGN·237/298";
    private const string Sweep = "OGN·187/298";

    private static MatchState Position(string spell) =>
        RadGearTestPosition.Put(AloneEnemyBattlefieldTestPosition.Create(), "SPELL", spell, "P1", "HAND");

    private static async Task Cast(Driver game, string spell, bool echo = false)
    {
        await game.Act("P1", new PlayCardCommand("SPELL", spell, [],
            OptionalCosts: echo ? ["ECHO"] : [], RepeatChoices: echo ? [new("", [])] : []));
        Assert.Empty(Assert.Single(game.State.StackItems).TargetObjectIds);
        await game.Top();
    }

    private static async Task Choose(Driver game, string player, string spell, string id)
    {
        var request = Assert.IsType<RuleChoiceContinuation>(game.State.PendingRuleChoice).Request;
        Assert.Equal(player, request.PlayerId);
        Assert.Equal(spell == Edict ? "KINGS_EDICT_CHOOSE_UNIT" : "HURRICANE_SWEEP_RETURN_UNIT", request.Kind);
        Assert.Contains(CommandTypes.PayCost, game.PromptFor(player).Actions);
        Assert.DoesNotContain(CommandTypes.PayCost, game.PromptFor(player == "P1" ? "P2" : "P1").Actions);
        Assert.Contains(request.Options, option => option.Id == id);
        await game.Act(player, new PayCostCommand(request.Id, "RULE_REPLACEMENT", [id]));
    }

    [Theory, InlineData(Edict), InlineData(Sweep)]
    public async Task TheCasterCannotPreselectAUnit(string spell) =>
        await RadGearTestPosition.Reject(Position(spell), "P1", new PlayCardCommand("SPELL", spell, ["ENEMY"]));

    [Fact]
    public async Task OpponentChoosesAnEnemyAndTheSpellDestroysIt()
    {
        var state = RadGearTestPosition.Put(Position(Edict), "OTHER-UNIT", "UNL-147/219", "P2", "BASE");
        var game = new Driver(state);
        await Cast(game, Edict);
        var request = game.State.PendingRuleChoice!.Request;
        Assert.Equal(["ENEMY", "OTHER-UNIT"], request.Options.Select(o => o.Id).Order());
        await game.ColdCheckpoint();
        await Choose(game, "P2", Edict, "OTHER-UNIT");
        Assert.Equal("OTHER-UNIT", Assert.Single(game.Events(), e => e.Event.Kind == "RULE_CHOICE_SELECTED").Event.Payload["objectId"]);
        Assert.Contains("ENEMY", game.State.PlayerZones["P2"].Base);
        Assert.Contains("OTHER-UNIT", game.State.PlayerZones["P2"].Graveyard);
        var destroyed = Assert.Single(game.Events(), e => e.Event.Kind == "UNIT_DESTROYED").Event;
        Assert.Equal("P1", destroyed.Payload["destroyedByPlayerId"]);
        Assert.Equal("法术效果摧毁单位", destroyed.Description);
        await game.Replay();
    }

    [Fact]
    public async Task EdictPreservesLastBreathAtTheChosenUnitsBattlefield()
    {
        // Replace the fixture's Void Gate so the skill deals its printed four damage.
        var state = RadGearTestPosition.Put(Position(Edict), "OTHER", "OGN·278/298", "P2", "BATTLEFIELD", "OTHER");
        state = RadGearTestPosition.Put(state, "KOG", "OGN·190/298", "P2", "BATTLEFIELD", "OTHER");
        state = RadGearTestPosition.Put(state, "VICTIM", "OGN·082/298", "P2", "BATTLEFIELD", "OTHER");
        var game = new Driver(state);
        await Cast(game, Edict);
        await Choose(game, "P2", Edict, "KOG");
        Assert.Contains("KOG", game.State.PlayerZones["P2"].Graveyard);
        Assert.Equal("OTHER", Assert.Single(game.State.StackItems).LastBreathBattlefieldDamage!.BattlefieldObjectId);
        await game.Top();
        Assert.Equal(4, game.State.CardObjects["VICTIM"].Damage);
        Assert.Empty(game.State.StackItems);
        await game.Replay();
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task EdictAppliesHourglassAndDoesNotChooseTheSavedUnitAgain(bool echo)
    {
        var state = RadUnitEffectTestFixture.Place(Position(Edict), "ENEMY", "P2", "BATTLEFIELD", "OTHER");
        state = RadGearTestPosition.Put(state, "GLASS", "OGN·077/298", "P2", "BASE");
        state = state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            ["ENEMY"] = state.CardObjects["ENEMY"] with { Damage = 2, IsExhausted = false } } };
        if (echo) state = state with { UntilEndOfTurnEffects = [EchoCostRules.GrantPrefix + "P1"] };
        var game = new Driver(state);
        await Cast(game, Edict, echo);
        await Choose(game, "P2", Edict, "ENEMY");
        Assert.Null(game.State.PendingRuleChoice);
        Assert.Empty(game.State.StackItems);
        Assert.Contains("GLASS", game.State.PlayerZones["P2"].Graveyard);
        Assert.Contains("ENEMY", game.State.PlayerZones["P2"].Base);
        Assert.DoesNotContain("ENEMY", game.State.PlayerZones["P2"].Battlefields);
        Assert.Equal(0, game.State.CardObjects["ENEMY"].Damage);
        Assert.True(game.State.CardObjects["ENEMY"].IsExhausted);
        await game.Replay();
    }

    [Fact]
    public async Task EchoEdictRestoresOnlyUnchosenUnitsAfterHourglass()
    {
        var state = RadGearTestPosition.Put(Position(Edict), "GLASS", "OGN·077/298", "P2", "BASE");
        state = RadGearTestPosition.Put(state, "NEXT", "OGN·219/298", "P2", "BASE");
        var game = new Driver(state with { UntilEndOfTurnEffects = [EchoCostRules.GrantPrefix + "P1"] });
        await Cast(game, Edict, true);
        await Choose(game, "P2", Edict, "ENEMY");
        await game.ColdCheckpoint();
        Assert.Equal("NEXT", Assert.Single(game.State.PendingRuleChoice!.Request.Options).Id);
        await Choose(game, "P2", Edict, "NEXT");
        Assert.Contains("ENEMY", game.State.PlayerZones["P2"].Base);
        Assert.Contains("NEXT", game.State.PlayerZones["P2"].Graveyard);
        await game.Replay();
    }

    [Fact]
    public async Task SweepReturnsStolenEquipmentBeforeTheNextPlayersChoice()
    {
        var state = RadGearTestPosition.Put(Position(Sweep), "AKSHAN", "SFD·109/221", "P1", "HAND");
        state = RadGearTestPosition.Put(state, "GEAR", "SFD·022/221", "P2", "BASE");
        var game = new Driver(state);
        await game.Act("P1", new PlayCardCommand("AKSHAN", "SFD·109/221", [], OptionalCosts: ["SPEND_POWER:2:ORANGE"]));
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["GEAR"]));
        await game.Top();
        Assert.Equal("P1", game.State.CardObjects["GEAR"].ControllerId);

        await Cast(game, Sweep);
        await Choose(game, "P2", Sweep, "AKSHAN");
        await game.ColdCheckpoint();
        var preview = game.State.PendingRuleChoice!.Request.Preview!;
        Assert.Equal("P2", preview.CardObjects["GEAR"].ControllerId);
        Assert.Null(preview.CardObjects["GEAR"].EquipmentControl);
        await Choose(game, "P1", Sweep, "SKIP");
        Assert.Equal("P2", game.State.CardObjects["GEAR"].ControllerId);
        Assert.Single(game.Events(), e => e.Event.Kind == "EQUIPMENT_CONTROL_RETURNED");
        await game.Replay();
    }

    [Theory, InlineData(true), InlineData(false)]
    public async Task OpponentMayDeclineOrReturnTheCastersUnitBeforeTheCasterChooses(bool decline)
    {
        var game = new Driver(Position(Sweep));
        await Cast(game, Sweep);
        await game.ColdCheckpoint();
        await Choose(game, "P2", Sweep, decline ? "SKIP" : "ALLY");
        var next = game.State.PendingRuleChoice!.Request;
        Assert.Equal(decline, next.Options.Any(o => o.Id == "ALLY"));
        Assert.Equal(!decline, next.Preview!.PlayerZones["P1"].Hand.Contains("ALLY"));
        await game.ColdCheckpoint();
        await Choose(game, "P1", Sweep, "ENEMY");
        Assert.Equal(!decline, game.State.PlayerZones["P1"].Hand.Contains("ALLY"));
        Assert.Contains("ENEMY", game.State.PlayerZones["P2"].Hand);
        Assert.Contains("SPELL", game.State.PlayerZones["P1"].Graveyard);
        await game.Replay();
    }

    [Fact]
    public async Task ReturnedTokenCannotBePickedAgainOrKeptInHand()
    {
        var game = new Driver(RadGearTestPosition.Put(Position(Sweep), "BURST", "UNL-069/219", "P1", "HAND"));
        await game.Act("P1", new PlayCardCommand("BURST", "UNL-069/219", []));
        await game.Top();
        await game.PlaceTokensInBase();
        var token = (string)game.Events().First(e => e.Event.Kind == "UNIT_TOKEN_CREATED").Event.Payload["tokenObjectId"]!;
        await Cast(game, Sweep);
        await Choose(game, "P2", Sweep, token);
        Assert.DoesNotContain(game.State.PendingRuleChoice!.Request.Options, o => o.Id == token);
        await Choose(game, "P1", Sweep, "SKIP");
        Assert.DoesNotContain(token, game.State.PlayerZones["P1"].Hand);
        Assert.DoesNotContain(token, game.State.PlayerZones["P1"].Base);
    }

    [Theory, InlineData(Edict), InlineData(Sweep)]
    public async Task WithNoLegalUnitTheSpellFinishesWithoutAsking(string spell)
    {
        var state = RadUnitEffectTestFixture.Place(Position(spell), "ENEMY", "P2", "HAND");
        if (spell == Sweep) state = RadUnitEffectTestFixture.Place(state, "ALLY", "P1", "HAND");
        var game = new Driver(state);
        await Cast(game, spell);
        Assert.Null(game.State.PendingRuleChoice);
        Assert.Contains("SPELL", game.State.PlayerZones["P1"].Graveyard);
    }

    [Theory, InlineData(Edict), InlineData(Sweep)]
    public async Task EchoOffersFreshChoicesForTheRemainingUnits(string spell)
    {
        var state = RadGearTestPosition.Put(Position(spell), "NEXT", "OGN·219/298", "P2", "BASE");
        var game = new Driver(state with { UntilEndOfTurnEffects = [EchoCostRules.GrantPrefix + "P1"] });
        await Cast(game, spell, true);
        foreach (var id in new[] { "ENEMY", "NEXT" })
        {
            await Choose(game, "P2", spell, id);
            if (spell == Sweep) await Choose(game, "P1", spell, "SKIP");
        }
        var zones = game.State.PlayerZones["P2"];
        Assert.All(new[] { "ENEMY", "NEXT" }, id => Assert.Contains(id, spell == Sweep ? zones.Hand : zones.Graveyard));
        Assert.Contains("SPELL", game.State.PlayerZones["P1"].Graveyard);
        await game.Replay();
    }
}
