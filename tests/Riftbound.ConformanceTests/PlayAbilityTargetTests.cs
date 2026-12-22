using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;
using static Riftbound.ConformanceTests.RadGearTestPosition;
using static Riftbound.ConformanceTests.RadUnitEffectTestFixture;

namespace Riftbound.ConformanceTests;

public sealed class PlayAbilityTargetTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task MonkMayBoonUpToTwoOtherUnits(int count)
    {
        const string no = "OGN·141/298";
        var state = Put(Create(), "MONK", no, "P1", "HAND");
        if (count != 1) state = Put(state, "OTHER-ALLY", "OGN·219/298", "P1", "BASE");
        var game = new Driver(state);
        await game.Act("P1", new PlayCardCommand("MONK", no, []));
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Equal(0, choice.RequiredCount);
        Assert.DoesNotContain("MONK", choice.LegalObjectIds);
        var selected = choice.LegalObjectIds.Take(count).ToArray();
        Assert.Equal(count, selected.Length);
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, selected));
        Assert.Single(game.State.StackItems);
        await game.Top();
        Assert.Equal(selected, game.State.CardObjects.Values.Where(c => c.Tags.Contains(CardObjectTags.Boon))
            .Select(c => c.ObjectId).Order());
        await game.Replay();
    }

    [Fact]
    public async Task RoyalAttendantMustDeclareAModeAndConfirmALegend()
    {
        const string no = "SFD·039/221";
        var state = OfficialHoldSequenceTests.AddLegend(Put(Create(), "UNIT", no, "P1", "HAND"), "UNL-193/219");
        await Reject(state, "P1", new PlayCardCommand("UNIT", no, []));
        var game = new Driver(state);
        await game.Act("P1", new PlayCardCommand("UNIT", no, [], Mode: "EXHAUST_LEGEND"));
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Equal(1, choice.RequiredCount);
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["LEGEND"]));
        await game.Top();
        Assert.True(game.State.CardObjects["LEGEND"].IsExhausted);
        await game.Replay();
    }

    [Theory]
    [InlineData("SFD·105/221")]
    [InlineData("UNL-147/219")]
    [InlineData("VEN·038")]
    [InlineData("UNL-059/219")]
    public async Task ProtectedEnemiesCannotBePreselectedOrChosenAfterEntry(string protectedCard)
    {
        const string no = "OGN·234/298";
        var state = Put(Create(), "UNIT", no, "P1", "HAND");
        state = Put(state, "PROTECTED", protectedCard, "P2", "BASE") with {
            PlayerExperience = new Dictionary<string, int> { ["P1"] = 0, ["P2"] = 16 } };
        await Reject(state, "P1", new PlayCardCommand("UNIT", no, ["PROTECTED"]));
        var game = new Driver(state);
        await game.Act("P1", new PlayCardCommand("UNIT", no, []));
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Equal(["ENEMY"], choice.LegalObjectIds);
        await Reject(game.State, "P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["PROTECTED"]));
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["ENEMY"]));
        await game.Top();
        Assert.Contains("ENEMY", game.State.PlayerZones["P2"].Graveyard);
        Assert.Contains("PROTECTED", game.State.PlayerZones["P2"].Base);
        await game.Replay();
    }

    [Theory]
    [InlineData("OGN·016/298")]
    [InlineData("OGN·051/298")]
    [InlineData("OGN·082/298")]
    [InlineData("OGN·092/298")]
    [InlineData("OGN·097/298")]
    [InlineData("OGN·132/298")]
    [InlineData("OGN·149/298")]
    [InlineData("OGN·188/298")]
    [InlineData("OGN·191/298")]
    [InlineData("OGN·225/298")]
    [InlineData("OGN·234/298")]
    [InlineData("SFD·007/221")]
    [InlineData("SFD·013/221")]
    [InlineData("SFD·032/221")]
    [InlineData("SFD·067/221")]
    [InlineData("SFD·132/221")]
    [InlineData("SFD·138/221")]
    [InlineData("SFD·158/221")]
    [InlineData("SFD·160/221")]
    [InlineData("UNL-003/219")]
    public async Task IndependentPlaySkillsRespectProtectionEvenOnAnEquipmentUnit(string no)
    {
        var state = Put(Create(), "UNIT", no, "P1", "HAND");
        var field = no == "UNL-003/219" ? "BF" : "OTHER";
        state = Put(state, "BEAST", "UNL-057/219", "P2", "BATTLEFIELD", field);
        state = Put(state, "SMALL", "VEN·058", "P2", "BATTLEFIELD", field);
        state = Put(state, "FRIEND", "OGN·219/298", "P1", "BATTLEFIELD", "BF");
        if (no == "OGN·016/298") state = Put(state, "FIRST", "SFD·222/221", "P1", "HAND");
        if (no == "SFD·160/221") state = Put(state, "COST", "SFD·022/221", "P1", "BASE");
        string[] costs = no switch {
            "SFD·013/221" => ["SPEND_MANA:1", "SPEND_POWER:red:1"],
            "SFD·067/221" => ["SPEND_POWER:blue:1"],
            "SFD·160/221" => ["DESTROY_FRIENDLY_PERMANENT:COST"],
            _ => [] };
        var game = new Driver(state);
        if (no == "OGN·016/298") await game.Act("P1", new PlayCardCommand("FIRST", "SFD·222/221", []));
        var play = new PlayCardCommand("UNIT", no, [], OptionalCosts: costs,
            Destination: no == "UNL-003/219" ? "BATTLEFIELD:BF" : "BASE");
        var before = game.State;
        await game.Act("P1", play);
        Assert.DoesNotContain("SMALL", game.State.PendingCardChoice?.LegalObjectIds ?? []);
        await Reject(before, "P1", play with { TargetObjectIds = no == "SFD·132/221" ? ["ALLY", "SMALL"] : ["SMALL"] });
        Assert.Equal(field, game.State.ObjectLocations["SMALL"].BattlefieldObjectId);
        await game.Replay();
    }

    [Fact]
    public async Task EachStepOfAPairedChoiceOffersOnlyItsOwnSide()
    {
        const string no = "SFD·132/221";
        var state = Put(Create(), "UNIT", no, "P1", "HAND");
        var game = new Driver(Put(state, "FOE", "OGN·088/298", "P2", "BATTLEFIELD", "OTHER"));
        await game.Act("P1", new PlayCardCommand("UNIT", no, []));
        var steps = Assert.Single(game.PromptFor("P1").Candidates!, c => c.Action == CommandTypes.ChooseCards).SelectionSteps!;
        Assert.Equal(["选择一名友方单位", "选择一名敌方单位"], steps.Select(step => step.Label));
        Assert.All(steps, step => Assert.True(step.Required));
        Assert.Equal(["ALLY"], steps[0].Choices.Select(c => c.Id));
        Assert.Equal(["ENEMY", "FOE"], steps[1].Choices.Select(c => c.Id).Order());
        var choice = game.State.PendingCardChoice!;
        await Reject(game.State, "P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["FOE", "ALLY"]));
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["ALLY", "FOE"]));
        await game.Top();
        Assert.Contains("ALLY", game.State.PlayerZones["P1"].Hand);
        Assert.Contains("FOE", game.State.PlayerZones["P2"].Hand);
        await game.Replay();
    }

    [Fact]
    public async Task AStrongerBeastmasterInResponseProtectsOnlyTheEnemyOfThePair()
    {
        const string no = "SFD·132/221";
        var state = Put(Create(), "UNIT", no, "P1", "HAND");
        state = Put(state, "BEAST", "UNL-057/219", "P2", "BASE");
        state = Put(state, "LARGE", "OGN·088/298", "P2", "BASE");
        state = Put(state, "GROW", "OGN·058/298", "P2", "HAND");
        var game = new Driver(state);
        await game.Act("P1", new PlayCardCommand("UNIT", no, []));
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.DoesNotContain("ENEMY", choice.LegalObjectIds);
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["ALLY", "LARGE"]));
        await game.Act("P1", new PassPriorityCommand());
        await game.Act("P2", new PlayCardCommand("GROW", "OGN·058/298", ["BEAST"]));
        await game.Top();
        await game.Top();
        Assert.Contains("ALLY", game.State.PlayerZones["P1"].Hand);
        Assert.Contains("LARGE", game.State.PlayerZones["P2"].Base);
        await game.Replay();
    }

    [Theory]
    [InlineData("OGN·067/298")]
    [InlineData("RAD·044/167")]
    [InlineData("UNL-133/219")]
    public async Task MovementProhibitionStopsExecutionButNotTheEnemyChoice(string no)
    {
        var state = Put(Create(), "CARD", no, "P1", "HAND");
        state = Place(state, "ALLY", "P1", "BATTLEFIELD", "BF");
        state = Put(state, "OPEN", "OGN·048/298", "P1", "HAND");
        state = Put(state, "LOCK", "RAD·034/167", "P2", "HAND");
        var game = new Driver(state);
        await game.Act("P1", new PlayCardCommand("OPEN", "OGN·048/298", []));
        await game.Act("P1", new PassPriorityCommand());
        await game.Act("P2", new PlayCardCommand("LOCK", "RAD·034/167", ["ENEMY"]));
        await game.Top();
        await game.Top();
        Assert.False(MovementRestrictionRules.CanMove(game.State.CardObjects["ENEMY"], "P1"));
        await game.Act("P1", new PlayCardCommand("CARD", no, [], Destination: no == "UNL-133/219" ? "BASE" : "BATTLEFIELD:BF"));
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Contains("ENEMY", choice.LegalObjectIds);
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["ENEMY"]));
        if (game.State.PendingRuleChoice is { } destination)
            await game.Act("P1", new PayCostCommand(destination.Request.Id, "RULE_REPLACEMENT", ["BATTLEFIELD:BF"]));
        await game.Top();
        Assert.Contains("ENEMY", game.State.PlayerZones["P2"].Base);
        Assert.Null(game.State.PendingCardChoice);
        await game.Replay();
    }
}
