using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;
using static Riftbound.ConformanceTests.RadGearTestPosition;

namespace Riftbound.ConformanceTests;

public sealed class OriannaBoundLegendIntegrationTests
{
    private const string Orianna = "RAD·145/167";
    private const string Neeko = "RAD·167/167";

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task AnAddedLegendCanDepartBeforeOrAfterItsEquipmentTransformationResolves(bool beforeResolution)
    {
        var game = await Position();
        var legend = await AddLegend(game);
        await OwnMain(game); await Confirm(game, "GEAR");
        if (!beforeResolution) await game.Top();
        await game.Act("P1", new PlayCardCommand("RETURN", "OGN·104/298", ["NEEKO"]));
        await game.Top();
        Assert.False(game.State.CardObjects.ContainsKey(legend));
        Assert.NotNull(Assert.Single(game.State.BoundLegends!).DepartedAtTick);
        if (beforeResolution) {
            Assert.Equal(legend, Assert.Single(game.State.StackItems).SourceObjectId);
            await game.ColdCheckpoint(); await game.Top();
        }
        Assert.Equal(legend, game.State.CardObjects["GEAR"].LegendEquipmentUnit!.SourceLegend.ObjectId);
        Assert.Contains(CardObjectTags.UnitCard, game.State.CardObjects["GEAR"].Tags);
        await game.ColdCheckpoint(); await game.Replay();
    }

    [Fact]
    public async Task ANewLegendCannotEndAnOlderLegendsConversionOfTheSameEquipment()
    {
        var game = await Position();
        var first = await AddLegend(game);
        await OwnMain(game); await Confirm(game, "GEAR"); await game.Top();
        await game.Act("P1", new PlayCardCommand("RETURN", "OGN·104/298", ["NEEKO"]));
        await game.Top();
        var second = await AddLegend(game);
        Assert.NotEqual(first, second);
        await OwnMain(game); await Confirm(game, "GEAR"); await game.Top();
        await OwnMain(game); await Confirm(game, "SECOND");
        Assert.Contains(CardObjectTags.UnitCard, game.State.CardObjects["GEAR"].Tags);
        await game.Top();
        Assert.Contains(CardObjectTags.UnitCard, game.State.CardObjects["GEAR"].Tags);
        Assert.Contains(CardObjectTags.UnitCard, game.State.CardObjects["SECOND"].Tags);
        await game.ColdCheckpoint(); await game.Replay();
    }

    [Fact]
    public async Task BoundLeonaLeavesAfterChoosingAnAllyForHerBoon()
    {
        const string leona = "OGN·261/298";
        var game = new Driver(Put(await Initial(leona), "STUN", "OGN·051/298", "P1", "HAND"));
        var legend = await AddLegend(game, leona);
        await game.Act("P1", new PlayCardCommand("STUN", "OGN·051/298", ["ENEMY"], Destination: "BASE"));
        await game.Top();
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["ALLY"]));
        Assert.Equal(legend, Assert.Single(game.State.StackItems).SourceObjectId);
        await game.Act("P1", new PlayCardCommand("RETURN", "OGN·104/298", ["NEEKO"]));
        await game.Top();
        Assert.False(game.State.CardObjects.ContainsKey(legend));
        await game.ColdCheckpoint();
        await game.Top();
        Assert.Contains(CardObjectTags.Boon, game.State.CardObjects["ALLY"].Tags);
        await game.ColdCheckpoint();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GrantedPowerSurvivesTheBoundLegendLeaving(bool beforeResolution)
    {
        var game = new Driver(Put(await Initial(Orianna), "GRANT", "RAD·040/167", "P1", "BASE"));
        var legend = await AddLegend(game);
        var power = game.State.CardObjects["ALLY"].Power;
        await game.Act("P1", new ActivateAbilityCommand(legend, P4ActivatedAbilityCatalog.SoulOfInspirationAbilityId, ["ALLY"]));
        if (!beforeResolution) await game.Top();
        await game.Act("P1", new PlayCardCommand("RETURN", "OGN·104/298", ["NEEKO"]));
        await game.Top();
        Assert.False(game.State.CardObjects.ContainsKey(legend));
        await game.ColdCheckpoint();
        if (beforeResolution) await game.Top();
        Assert.Equal(power + 3, game.State.CardObjects["ALLY"].Power);
        await game.ColdCheckpoint();
    }

    private static async Task<(Driver Game, string Gold)> CopyWithAnimatedGold(string face)
    {
        var state = Put(await Initial(Orianna), "GYRO", "RAD·022/167", "P1", "BASE");
        state = Put(state, "MODEL", face, "P1", "BASE");
        if (face == "OGN·164/298") state = Put(state, "BOON", "OGN·136/298", "P1", "HAND");
        state = Put(state, "GLASSES", "VEN·137", "P1", "HAND");
        state = Put(state, "YELLOW", "UNL-R06", "P1", "BASE");
        var game = new Driver(Put(state, "KILL", "SFD·163/221", "P1", "HAND"));
        await AddLegend(game);
        await game.Act("P1", new PlayCardCommand("GLASSES", "VEN·137", []));
        await game.Act("P1", new ActivateAbilityCommand("GYRO", "RAD_022_EXHAUST_CREATE_GOLD", []));
        await game.Top();
        var gold = Assert.Single(game.State.CardObjects.Values, c => c.TokenFactoryCardNo is { } no
            && P6TokenFactoryCatalog.TryGetByCardNo(no, out var factory) && factory.TokenFamilyName == "金币").ObjectId;
        await OwnMain(game);
        await Confirm(game, gold);
        await game.Top();
        await game.Act("P1", new RecycleRuneCommand("YELLOW"));
        await TokenDepartureTests.CopyWithGlasses(game, gold, "MODEL");
        return (game, gold);
    }

    [Theory]
    [InlineData("SFD·038/221", 1)]
    [InlineData("UNL-001/219", 3)]
    [InlineData("RAD·027/167", 1)]
    public async Task AnimatedGoldKeepsItsCapturedUnitSkillAfterDestruction(string face, int bonus)
    {
        var (game, gold) = await CopyWithAnimatedGold(face);
        if (face == "SFD·038/221")
        {
            await game.Act("P1", new MoveUnitCommand(gold, "BASE", "BATTLEFIELD:OTHER", []));
            var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
            await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["ALLY"]));
        }
        else
        {
            var ability = Assert.Single(P4ActivatedAbilityCatalog.GetAll(), a => a.SourceCardNo == face);
            await game.Act("P1", new ActivateAbilityCommand(gold, ability.AbilityId, ["ALLY"]));
        }
        await game.Act("P1", new PlayCardCommand("KILL", "SFD·163/221", [gold, "MODEL"]));
        await game.Top();
        Assert.False(game.State.CardObjects.ContainsKey(gold));
        var power = game.State.CardObjects["ALLY"].Power;
        await game.ColdCheckpoint();
        await game.Top();
        Assert.Equal(power + bonus, game.State.CardObjects["ALLY"].Power);
        await game.ColdCheckpoint();
    }

    [Theory]
    [InlineData("VEN·092", "SELF-MIGHT:0")]
    [InlineData("OGN·164/298", "SOURCE-BOON-MIGHT:0")]
    public async Task AnimatedGoldLosesItsOwnBonusWhenDestroyedInResponse(string face, string ability)
    {
        var (game, gold) = await CopyWithAnimatedGold(face);
        if (face == "OGN·164/298")
        {
            await game.Act("P1", new PlayCardCommand("BOON", "OGN·136/298", [gold], Destination: "BASE"));
            await game.Top();
        }
        var prompt = Assert.Single(game.PromptFor("P1").Candidates!, c => c.Action == "ACTIVATE_ABILITY");
        var skills = Assert.IsAssignableFrom<IEnumerable<IReadOnlyDictionary<string, object?>>>(prompt.Metadata!["sourceRequirements"]);
        var skill = Assert.Single(skills, s => s["sourceObjectId"] as string == gold && s["abilityId"] as string == ability);
        await game.Act("P1", new ActivateAbilityCommand(gold, ability, []) {
            AbilityInstanceId = (string)skill["abilityInstanceId"]! });
        await game.Act("P1", new PlayCardCommand("KILL", "SFD·163/221", [gold, "MODEL"]));
        await game.Top();
        Assert.False(game.State.CardObjects.ContainsKey(gold));
        await game.ColdCheckpoint();
        await game.Top();
        Assert.Empty(game.State.StackItems);
        await game.ColdCheckpoint();
    }

    [Fact]
    public async Task AnimatedGoldCanLeaveALastBreathDraw()
    {
        var (game, gold) = await CopyWithAnimatedGold("UNL-172/219");
        await game.Act("P1", new PlayCardCommand("KILL", "SFD·163/221", [gold, "MODEL"]));
        await game.Top();
        Assert.False(game.State.CardObjects.ContainsKey(gold));
        var hand = game.State.PlayerZones["P1"].Hand.Count;
        await game.ColdCheckpoint();
        await game.Top();
        Assert.Equal(hand + 1, game.State.PlayerZones["P1"].Hand.Count);
        await game.ColdCheckpoint();
    }

    private static async Task<string> AddLegend(Driver game, string expected = Orianna)
    {
        var resources = game.State.RunePools["P1"].TotalPower == 0
            ? new[] { "RECYCLE_RUNE:POWER-RUNE" } : [];
        await game.Act("P1", new PlayCardCommand("NEEKO", Neeko, [], OptionalCosts: resources, Destination: "BASE"));
        await game.Top();
        Assert.Null(game.State.PendingRuleChoice);
        var legend = Assert.Single(game.State.PlayerZones["P1"].LegendZone);
        Assert.Equal(expected, game.State.CardObjects[legend].CardNo);
        return legend;
    }

    private static async Task OwnMain(Driver game)
    {
        await game.Act("P1", new EndTurnCommand());
        await game.Act("P2", new EndTurnCommand());
        Assert.NotNull(game.State.PendingCardChoice);
    }

    internal static async Task Confirm(Driver game, string target, int tapCount = 12)
    {
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, [target]));
        await game.TapRunes("P1", Enumerable.Range(0, tapCount).Select(i => "RUNE-" + i));
        var payment = Assert.IsType<PendingPaymentState>(game.State.PendingPayment);
        await game.Act("P1", new PayCostCommand(payment.PaymentId, payment.PaymentWindow, ["PAY"]));
    }

    private static async Task<Driver> Position() => new(await Initial(Orianna));

    internal static async Task<MatchState> Initial(string legend)
    {
        var catalog = await OfficialCardCatalog.LoadRuntimeAsync();
        var deck = PreconstructedDeckCatalog.Build(catalog).Single(item => item.Id == "jhin-lowcurve").Decklist;
        var main = deck.MainDeck.ToArray();
        main[Array.FindLastIndex(main, no => no != deck.ChampionCardNo)] = Neeko;
        deck = deck with { MainDeck = main, AdditionalLegendCardNos = [legend] };
        var state = Put(Create(), "NEEKO", Neeko, "P1", "HAND");
        state = Put(state, "GEAR", "SFD·022/221", "P1", "BASE");
        state = Put(state, "SECOND", "SFD·033/221", "P1", "BASE");
        state = Put(state, "RETURN", "OGN·104/298", "P1", "HAND");
        for (var i = 0; i < 12; i++) state = Put(state, "RUNE-" + i, "UNL-R03", "P1", "BASE");
        state = Put(state, "POWER-RUNE", "UNL-R03", "P1", "BASE");
        return state with {
            PlayerDecklists = new Dictionary<string, OfficialDecklist> { ["P1"] = deck },
            RunePools = new Dictionary<string, RunePool> { ["P1"] = new(50, 50), ["P2"] = new(50, 50) }
        };
    }
}
