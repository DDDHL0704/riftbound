using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;
using static Riftbound.ConformanceTests.OfficialGarenConquestBattlefieldCountTests;
using static Riftbound.ConformanceTests.LocalDestructionRecallTests;
using static Riftbound.ConformanceTests.RadGearTestPosition;

namespace Riftbound.ConformanceTests;

public sealed class CommonCostTests
{
    internal static IEnumerable<IReadOnlyDictionary<string, object?>> Requirements(Driver game, string action = CommandTypes.ActivateAbility)
        => (game.PromptFor("P1").Candidates ?? []).Where(c => c.Enabled && c.Action == action)
            .SelectMany(c => c.Metadata?.GetValueOrDefault("sourceRequirements")
                is IEnumerable<IReadOnlyDictionary<string, object?>> rows ? rows : []);

    internal static IReadOnlyList<ActionPromptChoiceDto> Targets(IReadOnlyDictionary<string, object?> row)
        => Assert.IsAssignableFrom<IReadOnlyDictionary<string, IReadOnlyList<ActionPromptChoiceDto>>>(row["targetChoicesByIndex"])["0"];

    [Theory]
    [InlineData("OGN·099/298")]
    [InlineData("OGN·184/298")]
    [InlineData("SFD·019/221")]
    [InlineData("SFD·046/221")]
    public async Task ForgeReducesTheFirstNativeExhaustQuoteAndPayment(string card)
    {
        var game = await PrintedDrawMoveEquipmentTests.Play(card, initial =>
        {
            var state = PrintedDrawMoveEquipmentTests.Graveyard(initial);
            state = At(state, "ALLY", "P1", "BATTLEFIELD", "F");
            return state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
                ["F"] = Printed("F", "VEN·161", "P1") with { ControllerId = "P1" } } };
        });
        var before = game.State;
        var ability = PrintedExhaustAbilityTests.Ability(before);
        var row = Assert.Single(Requirements(game), r => Equals(r["abilityId"], ability));
        var count = card switch { "OGN·099/298" => 3, "SFD·019/221" => 1, _ => 0 };
        var costs = Enumerable.Range(0, count).Select(i => "RECYCLE_GRAVEYARD_CARD:G" + i).ToArray();
        await game.Act("P1", new ActivateAbilityCommand("HOST", ability, card == "OGN·184/298" ? ["ALLY"] : [], costs));
        await game.Top();
        Assert.Equal(0, row["manaCost"]);
        Assert.Equal(before.RunePools["P1"].Mana, game.State.RunePools["P1"].Mana);
        if (card == "OGN·184/298") Assert.Contains("ALLY", game.State.PlayerZones["P1"].Base);
        else if (card == "SFD·019/221") Assert.True(game.State.PlayerZones["P1"].Base.Count > before.PlayerZones["P1"].Base.Count);
        else Assert.Equal(before.PlayerZones["P1"].Hand.Count + 1, game.State.PlayerZones["P1"].Hand.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MysticVortexChargesGrantedReactionsAndAmbush(bool ambush)
    {
        var card = ambush ? "UNL-002/219" : "VEN·049";
        var state = VenUnitEntryBasicTests.Position(card);
        state = Put(state, "OTHER", "VEN·160", "P2", "BATTLEFIELD", "OTHER");
        if (!ambush) state = state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            ["ALLY"] = RadKaisaLocationPermissionTests.PrintedKaisa("ALLY") } };
        var game = new Driver(OfficialCopyIdentityTests.AddSpell(state, "OPEN", "OGN·048/298"));
        await game.Act("P1", new MoveUnitCommand("ALLY", "BASE", "BATTLEFIELD:OTHER", []));
        Assert.True(game.State.SpellDuelState.IsActive);
        await game.Act("P1", new PlayCardCommand("OPEN", "OGN·048/298", []));
        var command = new PlayCardCommand("UNIT", card, [], Destination: ambush ? "BATTLEFIELD:OTHER" : "");
        var quote = new CoreRuleEngine().PreviewPlayCard(game.State, "P1", PlayCostPreviewTests.Request(game.State, command));
        var power = game.State.RunePools["P1"].TotalPower;
        await game.Act("P1", command);
        var paid = power - game.State.RunePools["P1"].TotalPower;
        if (!ambush) await game.Top();
        await game.Top();
        Assert.Equal(1, quote.Cost!.GenericPower);
        Assert.Equal(1 + quote.Cost.PowerByTrait.Values.Sum(), paid);
        if (ambush) Assert.Equal("OTHER", game.State.ObjectLocations["UNIT"].BattlefieldObjectId);
        else Assert.Contains("UNIT", game.State.PlayerZones["P1"].Graveyard);
    }

    [Theory]
    [InlineData("ambush")]
    [InlineData("granted")]
    [InlineData("helm")]
    public async Task AddedPowerNeedsASourceBeforeTheCardIsOffered(string increase)
    {
        var card = increase == "ambush" ? "UNL-002/219" : "VEN·049";
        var state = VenUnitEntryBasicTests.Position(card);
        state = increase == "helm" ? Put(state, "HELM", "VEN·045", "P2", "BASE")
            : Put(state, "OTHER", "VEN·160", "P2", "BATTLEFIELD", "OTHER");
        state = state with {
            RunePools = new Dictionary<string, RunePool>(state.RunePools) { ["P1"] = new(20, 0) },
            CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
                ["ALLY"] = increase == "granted" ? RadKaisaLocationPermissionTests.PrintedKaisa("ALLY") : state.CardObjects["ALLY"] } };
        if (increase == "helm") state = state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            ["HELM"] = state.CardObjects["HELM"] with { IsEmpowered = true } } };
        async Task<Driver> Open(MatchState initial)
        {
            var driver = new Driver(initial);
            if (increase != "helm") await driver.Act("P1", new MoveUnitCommand("ALLY", "BASE", "BATTLEFIELD:OTHER", []));
            return driver;
        }
        bool Offered(Driver driver) => Requirements(driver, CommandTypes.PlayCard).Any(row => Equals(row["sourceObjectId"], "UNIT"));
        Assert.False(Offered(await Open(state)));

        var game = await Open(Put(state, "RUNE", "UNL-R01", "P1", "BASE"));
        Assert.True(Offered(game));
        await game.Act("P1", new PlayCardCommand("UNIT", card, [], OptionalCosts: ["RECYCLE_RUNE:RUNE"],
            Destination: increase == "ambush" ? "BATTLEFIELD:OTHER" : ""));
        if (increase != "ambush") await game.Top();
        Assert.Contains("RUNE", game.State.PlayerZones["P1"].RuneDeck);
        if (increase == "ambush") Assert.Equal("OTHER", game.State.ObjectLocations["UNIT"].BattlefieldObjectId);
        else Assert.Contains("UNIT", game.State.PlayerZones["P1"].Graveyard);
    }

    [Theory]
    [InlineData("SFD·199/221")]
    [InlineData("SFD·248/221")]
    public async Task ExplorerCountsEnemyGearAttachedToAUnitTakenByItsController(string legend)
    {
        var state = RadUnitEffectTestFixture.Place(Create(), "ENEMY", "P2", "BATTLEFIELD", "OTHER");
        state = Put(state, "GEAR", "SFD·022/221", "P2", "BATTLEFIELD", "OTHER");
        state = Put(Put(state, "TAKE", "OGN·203/298", "P1", "HAND"), "BREAK", "VEN·003", "P1", "HAND");
        state = state with {
            CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
                ["GEAR"] = state.CardObjects["GEAR"] with { AttachedToObjectId = "ENEMY" },
                ["LEGEND"] = Printed("LEGEND", legend, "P1") },
            PlayerZones = new Dictionary<string, PlayerZones>(state.PlayerZones) {
                ["P1"] = state.PlayerZones["P1"] with { LegendZone = ["LEGEND"] } },
            ObjectLocations = new Dictionary<string, ObjectLocationState>(state.ObjectLocations) {
                ["LEGEND"] = new("P1", "LEGEND") } };
        var game = new Driver(CoreRuleEngine.RecomputeRuleDerivedKeywords(state));
        await game.Act("P1", new PlayCardCommand("TAKE", "OGN·203/298", ["ENEMY"]));
        await game.Top();
        Assert.Contains("GEAR", game.State.PlayerZones["P1"].Base);
        Assert.Equal("P2", game.State.CardObjects["GEAR"].ControllerId);
        await game.Act("P1", new PlayCardCommand("BREAK", "VEN·003", ["GEAR"]));
        var hand = game.State.PlayerZones["P1"].Hand.Count;
        await game.Act("P1", new LegendActCommand("LEGEND", LegendActionAbilityCatalog.EzrealLegendAbilityId, [], []));
        await game.Top();
        Assert.Equal(hand + 1, game.State.PlayerZones["P1"].Hand.Count);
        await game.Top();
        Assert.Contains("GEAR", game.State.PlayerZones["P2"].Graveyard);
        await game.Replay();
    }

    [Theory]
    [InlineData("RAD·027/167", P4ActivatedAbilityCatalog.PrismwingFlockAbilityId, "增益")]
    [InlineData("RAD·104/167", P4ActivatedAbilityCatalog.RelentlessStalkerAbilityId, "眩晕")]
    [InlineData("RAD·040/167", P4ActivatedAbilityCatalog.SoulOfInspirationAbilityId, "")]
    public async Task ActivatedSkillsShowTheSameTargetAndWardCostTheyResolve(string card, string ability, string reason)
    {
        var legend = card == "RAD·040/167";
        var state = legend ? RadNextBatchUnitTests.SoulOfInspirationPosition() : VenUnitEntryBasicTests.Position(card);
        state = state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            ["ENEMY"] = state.CardObjects["ENEMY"] with { Tags = [CardObjectTags.UnitCard, CardObjectTags.Spellshield] } } };
        if (!legend) state = Put(state, "UNIT", card, "P1", "BASE");
        var game = new Driver(state);
        if (legend)
        {
            await game.Act("P1", new PlayCardCommand("UNIT", card, ["LEGEND"], Destination: "BASE"));
            await game.Top();
        }
        var row = Assert.Single(Requirements(game), r => Equals(r["abilityId"], ability));
        var target = Assert.Single(Targets(row), t => t.Id == "ENEMY");
        var power = game.State.RunePools["P1"].TotalPower;
        await game.Act("P1", new ActivateAbilityCommand(legend ? "LEGEND" : "UNIT", ability, ["ENEMY"]));
        await game.Top();
        var enemy = game.State.CardObjects["ENEMY"];
        if (legend) Assert.Equal(7, enemy.Power);
        else if (reason == "增益") Assert.Contains(CardObjectTags.Boon, enemy.Tags);
        else Assert.Contains("STUNNED", enemy.UntilEndOfTurnEffects);
        Assert.Equal(power - 1, game.State.RunePools["P1"].TotalPower);
        if (!legend) Assert.Contains(reason, target.Reason ?? "");
        Assert.Equal(1, Assert.IsAssignableFrom<IReadOnlyDictionary<string, int>>(row["spellshieldTaxPowerByTargetObjectId"])["ENEMY"]);
    }

    [Theory]
    [InlineData("RAD·027/167", P4ActivatedAbilityCatalog.PrismwingFlockAbilityId)]
    [InlineData("RAD·104/167", P4ActivatedAbilityCatalog.RelentlessStalkerAbilityId)]
    public async Task WardQuoteDistinguishesTargetsOfTheSameSkill(string card, string ability)
    {
        var state = Put(VenUnitEntryBasicTests.Position(card), "UNIT", card, "P1", "BASE");
        state = Put(state, "WARD", "VEN·043", "P2", "BASE");
        var game = new Driver(state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            ["WARD"] = state.CardObjects["WARD"] with { Tags = [CardObjectTags.UnitCard, CardObjectTags.Spellshield] } } });
        var row = Assert.Single(Requirements(game), r => Equals(r["abilityId"], ability));
        var power = game.State.RunePools["P1"].TotalPower;
        await game.Act("P1", new ActivateAbilityCommand("UNIT", ability, ["ENEMY"]));
        await game.Top();
        Assert.Equal(power, game.State.RunePools["P1"].TotalPower);
        var tax = Assert.IsAssignableFrom<IReadOnlyDictionary<string, int>>(row["spellshieldTaxPowerByTargetObjectId"]);
        Assert.Equal(0, tax["ENEMY"]);
        Assert.Equal(1, tax["WARD"]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BorrowedRoseChecksEachTargetsSpellshieldAfterAllowingRuneRecycling(bool hasRune)
    {
        var state = Put(Create(), "HEIMER", "OGN·111/298", "P1", "BASE");
        state = Put(state, "ROSE", P4ActivatedAbilityCatalog.CrimsonRoseCardNo, "P1", "BASE");
        state = PutUnitInBase(state, "SHIELD", "OGN·013/298", "P2");
        if (hasRune) state = Put(state, "RUNE", "UNL-R04", "P1", "BASE");
        var game = new Driver(state with {
            CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
                ["ALLY"] = state.CardObjects["ALLY"] with { IsExhausted = true },
                ["SHIELD"] = state.CardObjects["SHIELD"] with { IsExhausted = true } },
            PlayerExperience = new Dictionary<string, int>(state.PlayerExperience) { ["P1"] = 3 },
            RunePools = new Dictionary<string, RunePool>(state.RunePools) { ["P1"] = RunePool.Empty } });
        var row = Assert.Single(Requirements(game), r => Equals(r["sourceObjectId"], "HEIMER"));
        Assert.Contains(Targets(row), c => c.Id == "ALLY");
        Assert.Equal(hasRune, Targets(row).Any(c => c.Id == "SHIELD"));
        var taxes = Assert.IsAssignableFrom<IReadOnlyDictionary<string, int>>(row["spellshieldTaxPowerByTargetObjectId"]);
        Assert.Equal(0, taxes["ALLY"]);
        if (hasRune) Assert.Equal(1, taxes["SHIELD"]);
        else Assert.DoesNotContain("SHIELD", taxes.Keys);
        var target = hasRune ? "SHIELD" : "ALLY";
        await game.Act("P1", new ActivateAbilityCommand("HEIMER", (string)row["abilityId"]!, [target],
            hasRune ? ["RECYCLE_RUNE:RUNE"] : []));
        Assert.Equal(0, game.State.PlayerExperience["P1"]);
        Assert.Equal(0, game.State.RunePools["P1"].TotalPower);
        if (hasRune) Assert.Contains("RUNE", game.State.PlayerZones["P1"].RuneDeck);
        Assert.True(game.State.CardObjects["HEIMER"].IsExhausted);
        await game.Top();
        Assert.False(game.State.CardObjects[target].IsExhausted);
        await game.Replay();
    }

    [Fact]
    public async Task OrnnPowerPaysTheSameSpellshieldForCrimsonRoseButNotForAUnitSkill()
    {
        var state = Put(Create(), "LEGEND", "SFD·189/221", "P1", "LEGEND");
        state = Put(state, "ROSE", P4ActivatedAbilityCatalog.CrimsonRoseCardNo, "P1", "BASE");
        state = Put(state, "STALKER", "RAD·104/167", "P1", "BASE");
        var enemy = Printed("ENEMY", "OGN·013/298", "P2");
        var game = new Driver(state with {
            CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
                ["ENEMY"] = enemy with { IsExhausted = true, Tags = [..enemy.Tags, CardObjectTags.Spellshield] } },
            PlayerExperience = new Dictionary<string, int>(state.PlayerExperience) { ["P1"] = 3 },
            RunePools = new Dictionary<string, RunePool>(state.RunePools) { ["P1"] = RunePool.Empty } });
        await game.Act("P1", new LegendActCommand("LEGEND", LegendActionAbilityCatalog.OrnnLegendAbilityId, [], []));
        Assert.Equal(0, game.State.RunePools["P1"].TotalPower);
        Assert.Equal(1, game.State.RunePools["P1"].EquipmentOnlyPower);

        const string stun = P4ActivatedAbilityCatalog.RelentlessStalkerAbilityId;
        Assert.DoesNotContain(Requirements(game), r => Equals(r["abilityId"], stun));
        await Reject(game.State, "P1", new ActivateAbilityCommand("STALKER", stun, ["ENEMY"]));

        const string ready = P4ActivatedAbilityCatalog.CrimsonRoseReadyAbilityId;
        var row = Assert.Single(Requirements(game), r => Equals(r["abilityId"], ready));
        var target = Assert.Single(Targets(row), choice => choice.Id == "ENEMY");
        Assert.Equal(1, Assert.IsAssignableFrom<IReadOnlyDictionary<string, int>>(row["spellshieldTaxPowerByTargetObjectId"])[target.Id]);
        await game.Act("P1", new ActivateAbilityCommand("ROSE", ready, [target.Id]));
        Assert.Equal(0, game.State.RunePools["P1"].EquipmentOnlyPower);
        Assert.Equal(0, game.State.PlayerExperience["P1"]);
        Assert.True(game.State.CardObjects["ROSE"].IsExhausted);
        await game.ColdCheckpoint();
        await game.Top();
        Assert.False(game.State.CardObjects[target.Id].IsExhausted);
        await game.ColdCheckpoint();
    }

    [Fact]
    public async Task SignpostNeedsADifferentUnitToMove()
    {
        var game = new Driver(VenUnitEntryBasicTests.Position("UNL-045/219"));
        await game.Act("P1", new PlayCardCommand("UNIT", "UNL-045/219", []));
        const string ability = "FORGOTTEN_SIGNPOST_EXHAUST_MOVE_FRIENDLY_UNIT";
        await Reject(game.State, "P1", new ActivateAbilityCommand("UNIT", ability, ["ALLY"],
            [CoreRuleEngine.ExhaustFriendlyUnitOptionalCostPrefix + "ALLY"]));
        Assert.DoesNotContain(Requirements(game), r => Equals(r["abilityId"], ability));
    }

    [Fact]
    public async Task SergeantCountsItselfAndTheVisibleAllyOnly()
    {
        var state = At(VenUnitEntryBasicTests.Position("UNL-157/219"), "ALLY", "P1", "BATTLEFIELD", "BF");
        var game = new Driver(Put(state, "SECRET", "OGN·135/298", "P1", "HAND"));
        await game.Act("P1", new HideCardCommand("SECRET", "OGN·135/298", "BATTLEFIELD:BF", ["STANDBY_A"]));
        await game.Act("P1", new PlayCardCommand("UNIT", "UNL-157/219", []));
        if (game.State.StackItems.Count > 0) await game.Top();
        Assert.Equal(2, game.State.PlayerExperience["P1"]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MerchantConfirmsRemovalAndWardTogether(bool pay)
    {
        var state = VenUnitEntryBasicTests.Position("VEN·082");
        state = state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            ["ALLY"] = state.CardObjects["ALLY"] with { IsEmpowered = true },
            ["ENEMY"] = Printed("ENEMY", "VEN·043", "P2") with { Tags = [CardObjectTags.UnitCard, CardObjectTags.Spellshield] } } };
        var game = new Driver(state);
        await game.Act("P1", new PlayCardCommand("UNIT", "VEN·082", []));
        var power = game.State.RunePools["P1"].TotalPower;
        foreach (var id in new[] { "ALLY", "ENEMY" })
        {
            var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
            await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, [id]));
        }
        var payment = Assert.IsType<PendingPaymentState>(game.State.PendingPayment);
        Assert.True(game.State.CardObjects["ALLY"].IsEmpowered);
        Assert.Equal(power, game.State.RunePools["P1"].TotalPower);
        await game.Act("P1", new PayCostCommand(payment.PaymentId, payment.PaymentWindow, [pay ? "PAY" : "DECLINE"]));
        if (pay) await game.Top();
        Assert.Null(game.State.PendingPayment);
        Assert.Empty(game.State.StackItems);
        Assert.Equal(!pay, game.State.CardObjects["ALLY"].IsEmpowered);
        Assert.Equal(pay, game.State.CardObjects["ENEMY"].IsEmpowered);
        Assert.Equal(power - (pay ? 1 : 0), game.State.RunePools["P1"].TotalPower);
    }

    [Theory]
    [InlineData("UNL-100/219", "UNL-096/219", 1, 4)]
    [InlineData("OGN·219/298", "UNL-096/219", 2, 2)]
    [InlineData("UNL-100/219", "SFD·059/221", 1, 6)]
    public async Task HuntAddsPrintedAttachedAndCopiedSources(string host, string gear, int copies, int expected)
    {
        var state = Position();
        var unit = Printed("U1", host, "P1");
        if (host == "UNL-100/219") unit = unit with { Tags = [..unit.Tags, "狩猎3"] };
        state = state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) { ["U1"] = unit },
            RunePools = new Dictionary<string, RunePool>(state.RunePools) { ["P1"] = new(20, 20) } };
        for (var i = 0; i < copies; i++) state = Put(state, "GEAR" + i, gear, "P1", "HAND");
        var game = new Driver(state);
        for (var i = 0; i < copies; i++)
        {
            var id = "GEAR" + i;
            await game.Act("P1", new PlayCardCommand(id, gear, []));
            await game.Act("P1", new AssembleEquipmentCommand(id, "U1", [gear == "SFD·059/221" ? "ASSEMBLE_GREEN" : "ASSEMBLE_ORANGE"]));
            await game.Top();
            Assert.Equal("U1", game.State.CardObjects[id].AttachedToObjectId);
        }
        await game.Act("P1", new MoveUnitCommand("U1", "BASE", "BATTLEFIELD:TARGET", []));
        await game.Act("P1", new PassFocusCommand());
        await game.Act("P2", new PassFocusCommand());
        await game.Top();
        Assert.Equal(expected, game.State.PlayerExperience["P1"]);
    }

    [Fact]
    public async Task GarenCountsTheEquipmentThatConqueredAsAUnit()
    {
        var state = OriannaLegendEquipmentUnitTests.Position();
        state = Put(state, "A", "OGN·219/298", "P1", "BASE");
        state = Put(state, "B", "OGN·142/298", "P1", "BASE");
        state = state with {
            CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
                ["GAREN"] = Printed("GAREN", "OGS·023/024", "P1") },
            PlayerZones = new Dictionary<string, PlayerZones>(state.PlayerZones) {
                ["P1"] = state.PlayerZones["P1"] with { LegendZone = ["LEGEND", "GAREN"] } },
            ObjectLocations = new Dictionary<string, ObjectLocationState>(state.ObjectLocations) {
                ["GAREN"] = new("P1", "LEGEND") } };
        var game = new Driver(state);
        await OriannaLegendEquipmentUnitTests.BeginMain(game);
        await OriannaLegendEquipmentUnitTests.Select(game, "GEAR");
        await OriannaLegendEquipmentUnitTests.Pay(game);
        await game.Top();
        Assert.NotNull(game.State.CardObjects["GEAR"].LegendEquipmentUnit);
        var before = game.State.PlayerZones["P1"].Hand.Count;
        await game.Act("P1", new MoveUnitCommand("GEAR", "BASE", "BATTLEFIELD:OTHER", [], ["GEAR", "ALLY", "A", "B"]));
        await game.Act("P1", new PassFocusCommand());
        await game.Act("P2", new PassFocusCommand());
        await game.Top();
        Assert.Equal(before + 2, game.State.PlayerZones["P1"].Hand.Count);
    }
}
