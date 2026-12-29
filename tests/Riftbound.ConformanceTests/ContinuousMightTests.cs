using System.Text.Json;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;
using static Riftbound.ConformanceTests.RadGearTestPosition;

namespace Riftbound.ConformanceTests;

public sealed class ContinuousMightTests
{
    private static MatchState Position(string no, int experience = 0)
        => PrintedAttackClauseTests.Position(no) with {
            PlayerExperience = new Dictionary<string, int> { ["P1"] = experience, ["P2"] = 0 } };

    private static int Might(MatchState state, string id = "UNIT")
        => CoreRuleEngine.ResolveCurrentFieldUnitPower(state, state.CardObjects[id]);

    private static async Task GrantBoon(Driver game)
    {
        var ability = Assert.Single(P4ActivatedAbilityCatalog.GetAll(), a => a.SourceCardNo == "RAD·027/167"
            && a.Kind == ActivatedAbilityKinds.GrantUnitBoonOrTemporaryPower);
        await game.Act("P1", new ActivateAbilityCommand("FLOCK", ability.AbilityId, ["UNIT"]));
        await game.Top();
        Assert.Equal(1, game.State.CardObjects["UNIT"].BoonCount);
    }

    [Fact]
    public async Task EquipmentRecomputePreservesOrnnsBoon()
    {
        const string no = "SFD·085/221";
        var game = new Driver(Put(Position(no), "FLOCK", "RAD·027/167", "P1", "BASE"));
        await game.Act("P1", new PlayCardCommand("UNIT", no, []));
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, []));
        Assert.Equal(5, Might(game.State));
        await GrantBoon(game);
        Assert.Equal(6, Might(game.State));
        await game.ColdCheckpoint();
        await game.Replay();
    }

    [Theory]
    [InlineData("UNL-047/219", 3, 3, 1, 1, false)]
    [InlineData("UNL-075/219", 3, 3, 1, 0, true)]
    [InlineData("UNL-113/219", 6, 4, 0, 1, true)]
    [InlineData("UNL-113a/219", 6, 4, 0, 1, true)]
    [InlineData("UNL-016/219", 3, 3, 1, 0, false)]
    [InlineData("UNL-094/219", 6, 2, 1, 0, false)]
    [InlineData("UNL-098/219", 11, 6, 4, 0, false)]
    public async Task SpendingExperienceRemovesOnlyLiveLevelBonuses(string no, int level, int printed,
        int bonus, int tax, bool roam)
    {
        var game = new Driver(Put(Position(no, level), "SPENDER", "UNL-102/219", "P1", "BASE"));
        await game.PlayQuoted("P1", new PlayCardCommand("UNIT", no, []));
        Assert.Equal(printed + bonus, Might(game.State));
        Assert.Equal(tax, CoreRuleEngine.SpellshieldPowerCostForTarget(game.State, "P2", "UNIT"));
        Assert.Equal(roam, CoreRuleEngine.HasRoamPermission(game.State, "P1", "UNIT", game.State.CardObjects["UNIT"]));
        await game.ColdCheckpoint();
        var ability = Assert.Single(P4ActivatedAbilityCatalog.GetAll(), a => a.SourceCardNo == "UNL-102/219"
            && a.Kind == ActivatedAbilityKinds.GrantSelfBoon);
        await game.Act("P1", new ActivateAbilityCommand("SPENDER", ability.AbilityId, []));
        await game.Top();
        Assert.Equal(level - 2, game.State.PlayerExperience["P1"]);
        Assert.Equal(printed, Might(game.State));
        Assert.Equal(0, CoreRuleEngine.SpellshieldPowerCostForTarget(game.State, "P2", "UNIT"));
        Assert.False(CoreRuleEngine.HasRoamPermission(game.State, "P1", "UNIT", game.State.CardObjects["UNIT"]));
        Assert.Equal(no != "UNL-016/219", game.State.CardObjects["UNIT"].IsExhausted);
        await game.Replay();
    }

    [Theory]
    [InlineData("UNL-047/219")]
    [InlineData("UNL-075/219")]
    public async Task APreviousBoonDoesNotConsumeTheLaterLevelBonus(string no)
    {
        var initial = Put(Position(no, 2), "FLOCK", "RAD·027/167", "P1", "BASE");
        var game = new Driver(Put(initial, "HEIRLOOM", "UNL-158/219", "P1", "HAND"));
        await game.Act("P1", new PlayCardCommand("UNIT", no, []));
        await GrantBoon(game);
        Assert.Equal(4, Might(game.State));
        await game.Act("P1", new PlayCardCommand("HEIRLOOM", "UNL-158/219", []));
        await game.Top();
        Assert.Equal(3, game.State.PlayerExperience["P1"]);
        Assert.Equal(5, Might(game.State));
        await game.ColdCheckpoint();
        await game.Replay();
    }

    [Theory]
    [InlineData(3, 5, 1)]
    [InlineData(2, 4, 0)]
    public void OldSaveWithBakedMightSpellshieldAndABoonCountsEachOnce(int xp, int expected, int tax)
    {
        var old = RadUnitEffectTestFixture.Place(Position("UNL-047/219", xp), "UNIT", "P1", "BASE");
        var unit = old.CardObjects["UNIT"];
        old = old with { CardObjects = new Dictionary<string, CardObjectState>(old.CardObjects) {
            ["UNIT"] = unit with { Power = 5, BoonCount = 1,
                Tags = [..unit.Tags, CardObjectTags.Boon, CardObjectTags.Spellshield] } } };
        var restored = JsonSerializer.Deserialize<MatchState>(JsonSerializer.Serialize(old))!;
        Assert.Equal(expected, Might(restored));
        Assert.Equal(tax, CoreRuleEngine.SpellshieldPowerCostForTarget(restored, "P2", "UNIT"));
        OfficialInsightAndSpellLockTests.Restore(restored);
    }

    [Theory]
    [InlineData("UNL-191/219", 10, true)]
    [InlineData("UNL-191/219", 11, false)]
    [InlineData("UNL-231/219", 11, false)]
    [InlineData("UNL-231*/219", 11, false)]
    public async Task MasterYiMakesFutureForgeTokensEnterReadyAtEleven(string legend, int xp, bool exhausted)
    {
        var initial = OfficialHoldSequenceTests.AddLegend(Position("OGN·219/298", xp), legend);
        var game = new Driver(Put(initial, "FORGE", "OGN·212/298", "P1", "HAND"));
        await game.Act("P1", new PlayCardCommand("FORGE", "OGN·212/298", [], Destination: "BASE"));
        await game.Top();
        var token = Assert.Single(game.State.CardObjects.Values, c => c.TokenFactoryCardNo is not null);
        Assert.Contains(token.ObjectId, game.State.PlayerZones["P1"].Base);
        Assert.Equal(exhausted, token.IsExhausted);
        Assert.Equal(2, Might(game.State, token.ObjectId));
        await game.Replay();
    }

    [Theory]
    [InlineData("OGN·038/298", 7)]
    [InlineData("OGN·082/298", 6)]
    [InlineData("OGN·192/298", 5)]
    [InlineData("OGN·234/298", 6)]
    [InlineData("OGN·142/298", 7)]
    [InlineData("SFD·101/221", 5)]
    public async Task DragonCallerUsesThePrintedTraitForQuoteAndPayment(string no, int mana)
    {
        var game = new Driver(Put(Position(no), "CALLER", "OGN·140/298", "P1", "BASE"));
        await game.PlayQuoted("P1", new PlayCardCommand("UNIT", no, [], Destination: "BASE"));
        Assert.Equal(40 - mana, game.State.RunePools["P1"].Mana);
        Assert.Contains("UNIT", game.State.PlayerZones["P1"].Base);
        await game.Replay();
    }

    [Fact]
    public async Task AllUnitTraitsAreIndividuallyRecognized()
    {
        string[] known = ["仙灵", "哨兵", "崔法利", "巨神峰", "恶魔", "机器人", "机械", "海盗", "灵体",
            "犬形", "猫科", "精锐", "约德尔人", "蜘蛛", "随从", "魄罗", "鸟类", "龙"];
        var catalog = await OfficialCardCatalog.LoadRuntimeAsync();
        foreach (var card in catalog.Cards.Where(c => c.CardCategoryNameList.Any(n => n.Contains("单位"))))
            foreach (var trait in card.Tag.Split('|', StringSplitOptions.RemoveEmptyEntries))
                Assert.True(known.Contains(trait), $"{card.CardNo} {trait}");
    }

    [Theory]
    [InlineData("RAD·009/167", "约德尔人", "机械")]
    [InlineData("RAD·075/167", "精锐", "鸟类")]
    public async Task PrintedUnitRetainsBothTraitsOnTheField(string no, string first, string second)
    {
        var game = new Driver(Position(no));
        await game.PlayQuoted("P1", new PlayCardCommand("UNIT", no, [], Destination: "BASE"));
        if (no == "RAD·009/167") await game.Top();
        var tags = game.State.CardObjects["UNIT"].Tags;
        Assert.Contains(first, tags);
        Assert.Contains(second, tags);
        Assert.DoesNotContain(first + second, tags);
        await game.Replay();
    }

    [Fact]
    public async Task DuneDrakeChecksReadyEnemiesAtAttackAndKeepsTheResolvedBonusAfterTheyLeave()
    {
        const string no = "OGN·131/298";
        var game = new Driver(AttackDamageDistributionTests.Spell(Position(no), "RETURN", "OGN·104/298", "P2"));
        await PrintedAttackClauseTests.Attack(game, no);
        Assert.Equal("UNIT", Assert.Single(game.State.StackItems).SourceObjectId);
        Assert.Equal(5, Might(game.State));
        await game.ColdCheckpoint();
        await game.Act("P1", new PassPriorityCommand());
        await game.Act("P2", new PlayCardCommand("RETURN", "OGN·104/298", ["ENEMY"]));
        await game.Top();
        Assert.Contains("ENEMY", game.State.PlayerZones["P2"].Hand);
        await game.Top();
        Assert.Equal(7, Might(game.State));
        Assert.Equal(2, game.State.CardObjects["UNIT"].UntilEndOfTurnPowerModifier);
        await game.ColdCheckpoint();
        await game.Replay();
    }

    [Fact]
    public async Task DuneDrakeIgnoresAnExhaustedDefenderAndReadyEnemiesElsewhere()
    {
        const string no = "OGN·131/298";
        var state = Put(Position(no), "DISTANT", "OGN·088/298", "P2", "BASE");
        var game = new Driver(state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            ["ENEMY"] = state.CardObjects["ENEMY"] with { IsExhausted = true } } });
        await PrintedAttackClauseTests.Attack(game, no);
        Assert.Empty(game.State.StackItems);
        Assert.Equal(5, Might(game.State));
        await game.Replay();
    }

    [Theory]
    [InlineData(false, 5)]
    [InlineData(true, 6)]
    public async Task EachRumbleContributesOneAssault(bool second, int expected)
    {
        const string no = "SFD·026/221";
        var initial = Position(no);
        if (second) initial = Put(initial, "SECOND", no, "P1", "BASE");
        var game = new Driver(initial);
        await PrintedAttackClauseTests.Attack(game, no);
        Assert.Equal(expected, Might(game.State));
        await game.Replay();
    }

    [Theory]
    [InlineData(null, 10)]
    [InlineData("SFD·181/221", 11)]
    [InlineData("SFD·240/221", 11)]
    [InlineData("OGS·019/024", 12)]
    public async Task ClothArmorStacksWithTheDefendingUnitsLegend(string? legend, int expected)
    {
        var initial = Put(VenUnitEntryBasicTests.Position("OGN·219/298"), "MECH", "OGN·088/298", "P1", "BATTLEFIELD", "BF");
        if (legend is not null) initial = OfficialHoldSequenceTests.AddLegend(initial, legend);
        var game = new Driver(Put(initial, "ARMOR", "SFD·064/221", "P1", "HAND") with {
            TurnPlayerId = "P2", ActivePlayerId = "P2" });
        await game.Act("P2", new MoveUnitCommand("ENEMY", "BASE", "BATTLEFIELD:BF"));
        await game.Act("P2", new PassFocusCommand());
        await game.Act("P1", new PlayCardCommand("ARMOR", "SFD·064/221", []));
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["MECH"]));
        await game.Top();
        Assert.Equal("MECH", game.State.CardObjects["ARMOR"].AttachedToObjectId);
        Assert.Equal(expected, Might(game.State, "MECH"));
        await game.ColdCheckpoint();
        await game.Replay();
    }
}
