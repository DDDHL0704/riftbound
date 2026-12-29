using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

public sealed class EquipmentUnitPrintedActivationTests
{
    private static string HookAbility => Assert.Single(P4ActivatedAbilityCatalog.GetAll(), definition => definition.SourceCardNo == HookDeckPlayTests.Hook
        && definition.Kind == ActivatedAbilityKinds.DestroyFriendlyUnitLookTopPlayPowerPlusOneRecycleRest).AbilityId;

    private static MatchState Position(string no)
    {
        var state = RadGearTestPosition.Put(RadGearTestPosition.Create(), "GEAR", no, "P1", "BASE");
        state = RadUnitEffectTestFixture.Place(state, "ALLY", "P1", "BATTLEFIELD", "BF");
        state = RadGearTestPosition.Put(state, "READY", "OGN·146/298", "P1", "HAND");
        state = RadGearTestPosition.Put(state, "COST", "OGN·219/298", "P1", "HAND");
        state = RadGearTestPosition.Put(state, "NEXT", "OGN·001/298", "P1", "HAND");
        return OriannaEquipmentConsumerFixture.WithResources(state with {
            CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
                ["LEGEND"] = OfficialGarenConquestBattlefieldCountTests.Printed("LEGEND", "RAD·145/167", "P1") },
            PlayerZones = new Dictionary<string, PlayerZones>(state.PlayerZones) {
                ["P1"] = state.PlayerZones["P1"] with { LegendZone = ["LEGEND"] } },
            ObjectLocations = new Dictionary<string, ObjectLocationState>(state.ObjectLocations) {
                ["LEGEND"] = new("P1", "LEGEND") } });
    }

    private static IEnumerable<IReadOnlyDictionary<string, object?>> Rows(MatchState state, string action, string source)
        => (ResolutionResult.BuildPrompts(state)["P1"].Candidates ?? [])
            .Where(candidate => candidate.Enabled && candidate.Action == action
                && candidate.Metadata?.GetValueOrDefault("sourceRequirements") is IEnumerable<IReadOnlyDictionary<string, object?>>)
            .SelectMany(candidate => (IEnumerable<IReadOnlyDictionary<string, object?>>)candidate.Metadata!["sourceRequirements"]!)
            .Where(row => Equals(row.GetValueOrDefault("sourceObjectId"), source));

    private static bool Offered(MatchState state, string ability)
        => Rows(state, CommandTypes.ActivateAbility, "GEAR").Any(row => Equals(row.GetValueOrDefault("abilityId"), ability));

    private static string[] Targets(MatchState state, string source, string ability)
        => Assert.IsAssignableFrom<IReadOnlyDictionary<string, IReadOnlyList<ActionPromptChoiceDto>>>(
            Assert.Single(Rows(state, CommandTypes.ActivateAbility, source), row => Equals(row.GetValueOrDefault("abilityId"), ability))
                ["targetChoicesByIndex"])["0"].Select(choice => choice.Id).ToArray();

    // The gear became a unit, moved to the battlefield and was readied there.
    private static async Task<Driver> OnTheBattlefield(MatchState state)
    {
        var game = new Driver(state);
        await OriannaEquipmentConsumerFixture.AnimateAtNextOwnMain(game, "GEAR");
        await game.Act("P1", new MoveUnitCommand("GEAR", "BASE", "BATTLEFIELD:BF", []));
        await game.Act("P1", new PlayCardCommand("READY", "OGN·146/298", ["GEAR"]));
        await game.Top();
        Assert.False(game.State.CardObjects["GEAR"].IsExhausted);
        Assert.Equal(new ObjectLocationState("P1", "BATTLEFIELD", "BF"), game.State.ObjectLocations["GEAR"]);
        return game;
    }

    private static MatchState WithExperience(MatchState state)
        => state with { PlayerExperience = new Dictionary<string, int> { ["P1"] = 3, ["P2"] = 0 } };

    // CN 178.1–178.2: becoming a unit retains its equipment text and permissions.
    [Theory]
    [InlineData("OGN·021/298", "SUN_DISC_NEXT_UNIT_READY")]
    [InlineData("OGN·023/298", P4ActivatedAbilityCatalog.MysteriousWeaponRecallAbilityId)]
    public async Task AnAnimatedEquipmentOnABattlefieldRetainsItsPrintedActivation(string no, string ability)
    {
        var game = new Driver(Position(no));
        await OriannaEquipmentConsumerFixture.AnimateAtNextOwnMain(game, "GEAR");
        var generation = game.State.CardObjects["GEAR"].ObjectGeneration;
        await game.Act("P1", new MoveUnitCommand("GEAR", "BASE", "BATTLEFIELD:BF", []));
        Assert.Equal(TimingStates.NeutralOpen, game.State.TimingState);
        Assert.True(game.State.CardObjects["GEAR"].IsExhausted);
        await game.Act("P1", new PlayCardCommand("READY", "OGN·146/298", ["GEAR"]));
        await game.Top();
        Assert.False(game.State.CardObjects["GEAR"].IsExhausted);
        Assert.Equal(new ObjectLocationState("P1", "BATTLEFIELD", "BF"), game.State.ObjectLocations["GEAR"]);
        Assert.Contains(CardObjectTags.EquipmentCard, game.State.CardObjects["GEAR"].Tags);
        Assert.Contains(CardObjectTags.UnitCard, game.State.CardObjects["GEAR"].Tags);
        Assert.True(Offered(game.State, ability));
        var targets = no == "OGN·023/298" ? new[] { "ALLY" } : [];
        var costs = no == "OGN·023/298" ? new[] { "DISCARD_HAND_CARD:COST" } : [];
        await RadGearTestPosition.Reject(game.State, "P2", new ActivateAbilityCommand("GEAR", ability, targets, costs));
        if (costs.Length > 0)
            await RadGearTestPosition.Reject(game.State, "P1", new ActivateAbilityCommand("GEAR", ability, targets));
        await game.Act("P1", new ActivateAbilityCommand("GEAR", ability, targets, costs));
        Assert.True(game.State.CardObjects["GEAR"].IsExhausted);
        Assert.Equal(new ObjectBinding("GEAR", generation), Assert.Single(game.State.StackItems).SimpleActivation!.Source);
        if (costs.Length > 0) Assert.Contains("COST", game.State.PlayerZones["P1"].Graveyard);
        await game.Top();
        if (no == "OGN·023/298")
            Assert.Single(game.State.UntilEndOfTurnEffects,
                effect => effect.StartsWith(CoreRuleEngine.ActivatedPaidRecallGrantPrefix, StringComparison.Ordinal));
        else {
            await game.Act("P1", new PlayCardCommand("NEXT", "OGN·001/298", [], Destination: "BASE"));
            Assert.False(game.State.CardObjects["NEXT"].IsExhausted);
        }
        await game.Replay();
    }

    // CN 178.2 / 355.9.c: the hook is a friendly unit as well, so it may destroy itself.
    [Theory]
    [InlineData("ALLY")]
    [InlineData("GEAR")]
    public async Task TheHookOnABattlefieldMayDestroyAnotherUnitOrItself(string target)
    {
        var game = await OnTheBattlefield(Position(HookDeckPlayTests.Hook));
        Assert.Equal(["ALLY", "GEAR"], Targets(game.State, "GEAR", HookAbility).Order());
        await game.Act("P1", new ActivateAbilityCommand("GEAR", HookAbility, [target]));
        await game.Top();
        Assert.Contains(target, game.State.PlayerZones["P1"].Graveyard);
        // The hook has 3 might as a unit and the cards on top have 4, which is still within one.
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Equal(5, choice.LegalObjectIds.Count);
        var chosen = choice.LegalObjectIds[0];
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, [chosen]));
        await game.PlayQuoted("P1", new(chosen, "OGN·219/298", []));
        Assert.Contains(chosen, game.State.PlayerZones["P1"].Base);
        await game.Replay();
    }

    // 散装机械魄罗 is printed as a unit and as an equipment.
    [Fact]
    public async Task TheHookMayDestroyAUnitThatIsPrintedAsEquipmentToo()
    {
        var game = new Driver(RadGearTestPosition.Put(Position(HookDeckPlayTests.Hook), "PORO", "VEN·058", "P1", "BASE"));
        Assert.Equal(["ALLY", "PORO"], Targets(game.State, "GEAR", HookAbility).Order());
        await game.Act("P1", new ActivateAbilityCommand("GEAR", HookAbility, ["PORO"]));
        await game.Top();
        Assert.Contains("PORO", game.State.PlayerZones["P1"].Graveyard);
        await game.Replay();
    }

    // CN 107.3.e / 811.1.c: a face-down card in the Standby area is not a unit on the field.
    [Fact]
    public async Task AHiddenStandbyUnitCannotPayForAnAssembly()
    {
        const string cub = "OGN·135/298";
        var state = RadGearTestPosition.Put(Position("SFD·178/221"), "CUB", cub, "P1", "HAND");
        var game = new Driver(RadGearTestPosition.Put(state, "SPARE", "OGN·219/298", "P1", "BASE"));
        await game.Act("P1", new HideCardCommand("CUB", cub, "BATTLEFIELD:BF", ["STANDBY_A"]));
        AssembleEquipmentCommand Assemble(string sacrifice) => new("GEAR", "ALLY", ["ASSEMBLE_YELLOW", "DESTROY_FRIENDLY_UNIT:" + sacrifice]);
        Assert.DoesNotContain("DESTROY_FRIENDLY_UNIT:CUB", System.Text.Json.JsonSerializer.Serialize(game.PromptFor("P1")));
        await RadGearTestPosition.Reject(game.State, "P1", Assemble("CUB"));
        await game.Act("P1", Assemble("SPARE"));
        await game.Top();
        Assert.Contains("SPARE", game.State.PlayerZones["P1"].Graveyard);
        Assert.Equal("ALLY", game.State.CardObjects["GEAR"].AttachedToObjectId);
        Assert.True(game.State.CardObjects["CUB"].IsFaceDown);
        await game.Replay();
    }

    [Theory]
    [InlineData("ALLY")]
    [InlineData("GEAR")]
    public async Task TheRoseOnABattlefieldMayReadyAnotherUnitOrItself(string target)
    {
        const string ability = P4ActivatedAbilityCatalog.CrimsonRoseReadyAbilityId;
        var game = await OnTheBattlefield(WithExperience(Position("UNL-109/219")));
        await game.Act("P1", new MoveUnitCommand("ALLY", "BATTLEFIELD", "BASE", []));
        Assert.True(game.State.CardObjects["ALLY"].IsExhausted);
        Assert.Subset(Targets(game.State, "GEAR", ability).ToHashSet(), new HashSet<string> { "ALLY", "GEAR", "ENEMY" });
        await game.Act("P1", new ActivateAbilityCommand("GEAR", ability, [target]));
        Assert.True(game.State.CardObjects["GEAR"].IsExhausted);
        Assert.Equal(0, game.State.PlayerExperience["P1"]);
        await game.Top();
        Assert.False(game.State.CardObjects[target].IsExhausted);
        await game.Replay();
    }

    // CN 358.3.a: it may be chosen all the same, and simply stays exhausted.
    [Fact]
    public async Task TheRoseMayChooseAUnitThatCannotBecomeActive()
    {
        const string ability = P4ActivatedAbilityCatalog.CrimsonRoseReadyAbilityId;
        var state = RadGearTestPosition.Put(Position("UNL-109/219"), "MADULI", "UNL-144/219", "P1", "BASE");
        var game = new Driver(WithExperience(state) with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            ["MADULI"] = state.CardObjects["MADULI"] with { IsExhausted = true } } });
        Assert.Contains("MADULI", Targets(game.State, "GEAR", ability));
        await game.Act("P1", new ActivateAbilityCommand("GEAR", ability, ["MADULI"]));
        Assert.Equal(0, game.State.PlayerExperience["P1"]);
        await game.Top();
        Assert.True(game.State.CardObjects["MADULI"].IsExhausted);
        Assert.DoesNotContain(game.Events(), e => e.Event.Kind == "UNIT_READIED");
        await game.Replay();
    }

    [Fact]
    public async Task OnlyTheAnimatedArmamentCanSpendRenektonManaToEquip()
    {
        // The two legends belong to different players. Possession brings the animated axe to Renekton.
        const string axe = "RAD·071/167";
        var state = RadGearTestPosition.Put(Position(axe), "REN", "VEN·141", "P2", "LEGEND");
        state = RadGearTestPosition.Put(state, "ORDINARY", axe, "P2", "BASE");
        state = RadGearTestPosition.Put(state, "TAKE", "OGN·203/298", "P2", "HAND");
        var runes = Enumerable.Range(0, 8).Select(i => "RUNE-" + i).ToArray();
        foreach (var rune in runes)
            state = RadGearTestPosition.Put(state, rune, "UNL-R05", "P2", "BASE");
        var game = await OnTheBattlefield(state);
        await game.Act("P1", new EndTurnCommand());
        await game.TapRunes("P2", runes);
        await game.Act("P2", new RecycleRuneCommand(runes[0], runes[..5]));
        await game.PlayQuoted("P2", new PlayCardCommand("TAKE", "OGN·203/298", ["GEAR"]));
        await game.Top();
        Assert.Equal("P2", game.State.CardObjects["GEAR"].ControllerId);
        Assert.Contains(CardObjectTags.UnitCard, game.State.CardObjects["GEAR"].Tags);
        await game.Act("P2", new LegendActCommand("REN", LegendActionAbilityCatalog.RenektonLegendAbilityId, []));
        Assert.Equal(0, game.State.RunePools["P2"].Mana);
        Assert.Equal(2, game.State.RunePools["P2"].UnitPlayOrUnitAbilityOnlyMana);

        var equip = new AssembleEquipmentCommand("ORDINARY", "ENEMY", ["ASSEMBLE_1_MANA"]);
        await RadGearTestPosition.Reject(game.State, "P2", equip);
        var prompt = Assert.Single(game.PromptFor("P2").Candidates!, c => c.Action == CommandTypes.AssembleEquipment && c.Enabled);
        Assert.Equal("GEAR", Assert.Single(prompt.Sources!).Id);
        var quote = Assert.Single(Assert.IsAssignableFrom<IEnumerable<IReadOnlyDictionary<string, object?>>>(prompt.Metadata!["sourceRequirements"]));
        Assert.Equal(1, quote["manaCost"]);
        Assert.Equal(2, quote["availableMana"]);
        Assert.Equal(2, quote["availableManaWithPaymentResources"]);
        await game.Act("P2", equip with { SourceObjectId = "GEAR" });
        Assert.NotNull(Assert.Single(game.State.StackItems).Equip);
        Assert.Equal(1, game.State.RunePools["P2"].UnitPlayOrUnitAbilityOnlyMana);
        await game.Top();
        Assert.Null(game.State.CardObjects["GEAR"].AttachedToObjectId);
        await game.Replay();
    }

    // CN 435.1.h: a unit can't be attached. Its cost is paid all the same, since the assembly was legal to use.
    [Fact]
    public async Task AnArmamentThatIsAUnitPaysForAnAssemblyThatDoesNothing()
    {
        var game = await OnTheBattlefield(Position("SFD·022/221"));
        Assert.Single(Rows(game.State, CommandTypes.AssembleEquipment, "GEAR"));
        var red = game.State.RunePools["P1"].PowerByTrait[RuneTrait.Red];
        await game.Act("P1", new AssembleEquipmentCommand("GEAR", "ALLY", ["ASSEMBLE_RED"]));
        Assert.Equal(red - 1, game.State.RunePools["P1"].PowerByTrait.GetValueOrDefault(RuneTrait.Red));
        await game.Top();
        Assert.Empty(game.State.StackItems);
        Assert.Null(game.State.CardObjects["GEAR"].AttachedToObjectId);
        Assert.Equal(new ObjectLocationState("P1", "BATTLEFIELD", "BF"), game.State.ObjectLocations["GEAR"]);
        await game.Replay();
    }
}
