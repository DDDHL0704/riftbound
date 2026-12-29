using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;
using Orianna = Riftbound.ConformanceTests.OriannaLegendEquipmentUnitTests;
using static Riftbound.ConformanceTests.RadGearTestPosition;

namespace Riftbound.ConformanceTests;

// CN 718.5.e-f: taking a unit does not take its armament. The armament follows its host
// into the other player's area and is still controlled by the player who had it.
public sealed class AttachedEquipmentControlTests
{
    private const string Sword = "SFD·022/221", Shatter = "VEN·003";

    // P2 is about to take HOST, which stands on BF with P1's sword GEAR attached.
    internal static MatchState Position()
    {
        var state = Put(Put(Create(), "HOST", "OGN·219/298", "P1", "BATTLEFIELD", "BF"), "GEAR", Sword, "P1", "BATTLEFIELD", "BF");
        state = Put(state, "TAKE", "OGN·203/298", "P2", "HAND");
        for (var i = 0; i < 10; i++) state = Put(state, "BLUE-" + i, "UNL-R03", "P1", "BASE");
        foreach (var (id, no) in new[] { ("RED-0", "UNL-R01"), ("RED-1", "UNL-R01"), ("YELLOW-0", "UNL-R06"), ("YELLOW-1", "UNL-R06") })
            state = Put(state, id, no, "P1", "BASE");
        return state with { TurnPlayerId = "P2", ActivePlayerId = "P2",
            CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
                ["GEAR"] = state.CardObjects["GEAR"] with { AttachedToObjectId = "HOST" } } };
    }

    internal static MatchState Legend(MatchState state, string player, string no) => state with {
        CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            [player + "-LEGEND"] = OfficialGarenConquestBattlefieldCountTests.Printed(player + "-LEGEND", no, player) },
        PlayerZones = new Dictionary<string, PlayerZones>(state.PlayerZones) {
            [player] = state.PlayerZones[player] with { LegendZone = [player + "-LEGEND"] } },
        ObjectLocations = new Dictionary<string, ObjectLocationState>(state.ObjectLocations) {
            [player + "-LEGEND"] = new(player, "LEGEND") } };

    // The real theft; by default P2 then passes the turn to P1.
    internal static async Task<Driver> Taken(MatchState initial, bool endTurn = true)
    {
        var game = new Driver(initial) { RecoverAfterEveryCommand = false };
        await game.Act("P2", new PlayCardCommand("TAKE", "OGN·203/298", ["HOST"])); await game.Top();
        Assert.Equal("P2", game.State.CardObjects["HOST"].ControllerId);
        AssertAt(game, "HOST", "P2"); AssertAt(game, "GEAR", "P2"); AssertGearOnHost(game);
        if (endTurn) await game.Act("P2", new EndTurnCommand());
        return game;
    }

    private static async Task Fund(Driver game, int mana, params string[] recycled)
    {
        if (mana > 0) await game.TapRunes("P1", Enumerable.Range(0, mana).Select(i => "BLUE-" + i));
        if (recycled.Length > 0) await game.Act("P1", new RecycleRuneCommand(recycled[0], recycled));
    }

    private static async Task Settle(Driver game)
    { while (game.State.StackItems.Count > 0 && game.State.PriorityPlayerId is not null) await game.Top(); }

    private static void AssertGearOnHost(Driver game)
    {
        Assert.Equal("P1", game.State.CardObjects["GEAR"].ControllerId);
        Assert.Equal("HOST", game.State.CardObjects["GEAR"].AttachedToObjectId);
    }

    private static void AssertAt(Driver game, string id, string player, string? field = null)
    {
        Assert.Equal(new ObjectLocationState(player, field is null ? "BASE" : "BATTLEFIELD", field), game.State.ObjectLocations[id]);
        Assert.Equal([player], game.State.PlayerZones.Where(zone =>
            (field is null ? zone.Value.Base : zone.Value.Battlefields).Contains(id)).Select(zone => zone.Key));
    }

    private static IEnumerable<IReadOnlyDictionary<string, object?>> Rows(Driver game, string player, string action, string source)
        => Assert.IsAssignableFrom<IEnumerable<IReadOnlyDictionary<string, object?>>>(ResolutionResult.BuildPrompts(game.State)[player]
                .Candidates!.Single(candidate => candidate.Action == action).Metadata!["sourceRequirements"])
            .Where(requirement => Equals(requirement["sourceObjectId"], source));

    private static string[] Targets(Driver game, string player, string action, string source)
        => Rows(game, player, action, source)
            .SelectMany(requirement => Assert.IsAssignableFrom<IReadOnlyDictionary<string, IReadOnlyList<ActionPromptChoiceDto>>>(
                requirement["targetChoicesByIndex"]).Values)
            .SelectMany(choices => choices).Select(choice => choice.Id).Distinct().ToArray();

    private static int Might(Driver game, string player, string id)
        => CurrentPowerTargetTests.Snapshot(game.State).GetProperty("players").GetProperty(player)
            .GetProperty("objects").GetProperty(id).GetProperty("effectivePower").GetInt32();

    [Fact]
    public async Task ItPaysItsControllersDestructionCost()
    {
        var game = await Taken(Put(Position(), "MALZ", "OGN·113/298", "P1", "BASE"));
        var targets = Targets(game, "P1", CommandTypes.ActivateAbility, "MALZ");
        Assert.Contains("GEAR", targets); Assert.DoesNotContain("HOST", targets);
        var pay = new ActivateAbilityCommand("MALZ", P4ActivatedAbilityCatalog.MalzaharResourceAbilityId, ["GEAR"]);
        await Reject(game.State, "P1", pay with { TargetObjectIds = ["HOST"] });
        await game.Act("P1", pay);
        Assert.Contains("GEAR", game.State.PlayerZones["P1"].Graveyard);
        Assert.Equal(2, game.State.RunePools["P1"].TotalPower);
        AssertAt(game, "HOST", "P2");
        await game.ColdCheckpoint();
    }

    [Theory]
    [InlineData("SFD·044/221", 3, "", 4)]
    [InlineData("RAD·066/167", 6, "BLUE-9", 6)]
    [InlineData("RAD·075/167", 3, "", 4)]
    public async Task ReturningItPaysAnAdditionalCost(string no, int mana, string power, int might)
    {
        var game = await Taken(Put(Position(), "UNIT", no, "P1", "HAND"));
        await Fund(game, mana, power.Length == 0 ? [] : [power]);
        var offered = Rows(game, "P1", CommandTypes.PlayCard, "UNIT")
            .SelectMany(row => Assert.IsAssignableFrom<IEnumerable<ActionPromptChoiceDto>>(row["optionalCostChoices"]))
            .Select(choice => choice.Id).Where(id => id.StartsWith("RETURN_FRIENDLY_EQUIPMENT:", StringComparison.Ordinal)).Distinct().ToArray();
        Assert.Equal(["RETURN_FRIENDLY_EQUIPMENT:GEAR"], offered);
        await game.PlayQuoted("P1", new PlayCardCommand("UNIT", no, [], OptionalCosts: offered));
        Assert.Contains("GEAR", game.State.PlayerZones["P1"].Hand);
        Assert.Equal((0, 0), (game.State.RunePools["P1"].Mana, game.State.RunePools["P1"].TotalPower));
        await Settle(game);
        AssertAt(game, "UNIT", "P1"); AssertAt(game, "HOST", "P2");
        Assert.Equal(might, Might(game, "P1", "UNIT"));
        await game.ColdCheckpoint();
    }

    [Fact]
    public async Task ASpellCanReturnItToItsOwnersHand()
    {
        const string no = "SFD·135/221";
        var game = await Taken(Put(Position(), "RECALL", no, "P1", "HAND"));
        await Fund(game, 1);
        await game.PlayQuoted("P1", new PlayCardCommand("RECALL", no, ["GEAR"])); await game.Top();
        Assert.Contains("GEAR", game.State.PlayerZones["P1"].Hand);
        AssertAt(game, "HOST", "P2"); Assert.Equal(4, Might(game, "P2", "HOST"));
        await game.ColdCheckpoint();
    }

    // Ephemeral destroys it at the start of its controller's turn, not of the turn of the player who holds its host.
    [Fact]
    public async Task GrantedEphemeralDestroysItOnItsControllersTurn()
    {
        const string no = "UNL-070/219";
        var game = await Taken(Put(Position(), "ASHES", no, "P1", "HAND"));
        await Fund(game, 2);
        await game.PlayQuoted("P1", new PlayCardCommand("ASHES", no, ["GEAR"])); await game.Top();
        await game.Act("P1", new EndTurnCommand());
        Assert.Empty(game.State.StackItems); AssertGearOnHost(game);
        await game.Act("P2", new EndTurnCommand());
        Assert.NotNull(Assert.Single(game.State.StackItems, item => item.SourceObjectId == "GEAR").EphemeralStart);
        await game.Top();
        Assert.Contains("GEAR", game.State.PlayerZones["P1"].Graveyard);
        AssertAt(game, "HOST", "P2"); Assert.Equal(4, Might(game, "P2", "HOST"));
        await game.ColdCheckpoint();
    }

    [Fact]
    public async Task ItsControllerCanReattachItToTheirOwnUnit()
    {
        var game = await Taken(Legend(Position(), "P1", "SFD·193/221"));
        Assert.Contains("GEAR", Targets(game, "P1", CommandTypes.LegendAct, "P1-LEGEND"));
        await game.Act("P1", new LegendActCommand("P1-LEGEND", LegendActionAbilityCatalog.JaxLegendReattachAbilityId, ["ALLY", "GEAR"], []));
        await game.Top();
        Assert.Equal("ALLY", game.State.CardObjects["GEAR"].AttachedToObjectId);
        AssertAt(game, "GEAR", "P1"); AssertAt(game, "HOST", "P2");
        Assert.Equal((6, 4), (Might(game, "P1", "ALLY"), Might(game, "P2", "HOST")));
        await game.ColdCheckpoint();
    }

    // The spell pairs a unit with an armament of that unit's own controller.
    [Fact]
    public async Task AttachOrDetachPairsItWithItsControllersUnitOnly()
    {
        const string no = "SFD·011/221";
        var game = await Taken(Put(Position(), "SWAP", no, "P1", "HAND"));
        await Fund(game, 2);
        await Reject(game.State, "P1", new PlayCardCommand("SWAP", no, ["HOST", "GEAR"]));
        await game.PlayQuoted("P1", new PlayCardCommand("SWAP", no, ["ALLY", "GEAR"])); await game.Top();
        Assert.Equal("ALLY", game.State.CardObjects["GEAR"].AttachedToObjectId);
        AssertAt(game, "GEAR", "P1");
        await game.ColdCheckpoint();
    }

    [Fact]
    public async Task ItIsAnEnemyChoiceForThePlayerWhoTookItsHost()
    {
        var game = await Taken(Legend(Put(Position(), "BREAK", Shatter, "P2", "HAND"), "P2", "SFD·199/221"), endTurn: false);
        var draw = new LegendActCommand("P2-LEGEND", LegendActionAbilityCatalog.EzrealLegendAbilityId, [], []);
        await Reject(game.State, "P2", draw); // HOST was the first enemy choice of this turn.
        await game.Act("P2", new PlayCardCommand("BREAK", Shatter, ["GEAR"]));
        var hand = game.State.PlayerZones["P2"].Hand.Count;
        await game.Act("P2", draw); await Settle(game);
        Assert.Equal(hand + 1, game.State.PlayerZones["P2"].Hand.Count);
        Assert.Contains("GEAR", game.State.PlayerZones["P1"].Graveyard);
        await game.ColdCheckpoint();
    }

    [Fact]
    public async Task ItsControllersWardStillTaxesTheOpponent()
    {
        var game = await Taken(Put(Put(Position(), "COLLECTOR", "RAD·037/167", "P1", "BASE"), "BREAK", Shatter, "P2", "HAND"), endTurn: false);
        var before = game.State.RunePools["P2"];
        await game.PlayQuoted("P2", new PlayCardCommand("BREAK", Shatter, ["GEAR"]));
        Assert.Equal((before.Mana - 2, before.TotalPower - 2), (game.State.RunePools["P2"].Mana, game.State.RunePools["P2"].TotalPower));
        await game.Top();
        Assert.Contains("GEAR", game.State.PlayerZones["P1"].Graveyard);
        await game.ColdCheckpoint();
    }

    [Fact]
    public async Task ItCountsForItsControllersRangerWhereItsHostAttacks()
    {
        var initial = Put(Put(Position(), "RANGER", "RAD·128/167", "P1", "BATTLEFIELD", "BF"), "FRIEND", "OGN·219/298", "P1", "BATTLEFIELD", "BF");
        var game = await Taken(initial, endTurn: false);
        Assert.Equal(3, Might(game, "P1", "RANGER"));
        await game.Act("P2", new MoveUnitCommand("HOST", "BASE", "BATTLEFIELD:BF", []));
        AssertGearOnHost(game);
        Assert.Equal(5, Might(game, "P1", "RANGER"));
        await game.ColdCheckpoint();
    }

    [Fact]
    public async Task DestroyingAllEquipmentIncludesIt()
    {
        const string no = "OGN·022/298";
        var game = await Taken(Put(Position(), "BEAM", no, "P1", "HAND"));
        await Fund(game, 5, "RED-0", "RED-1");
        await game.Act("P1", new PlayCardCommand("BEAM", no, [])); await game.Top();
        Assert.Contains("GEAR", game.State.PlayerZones["P1"].Graveyard);
        AssertAt(game, "HOST", "P2"); Assert.Equal(4, Might(game, "P2", "HOST"));
        await game.ColdCheckpoint();
    }

    // The altar offers a friendly equipment; a detached armament then goes home (CN 323.6).
    [Fact]
    public async Task ConquestCanChooseItAndDetachItToItsControllersBase()
    {
        var game = await Taken(Put(Position(), "BF", "SFD·221/221", "P1", "BATTLEFIELD", "BF"));
        await game.Act("P1", new MoveUnitCommand("ALLY", "BASE", "BATTLEFIELD:BF", []));
        await game.Act("P1", new PassFocusCommand()); await game.Act("P2", new PassFocusCommand());
        for (var step = 0; step < 2; step++)
        {
            var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
            Assert.Equal(["GEAR"], choice.LegalObjectIds);
            await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["GEAR"]));
            if (game.State.PendingCardChoice is null) await Settle(game);
        }
        Assert.Null(game.State.CardObjects["GEAR"].AttachedToObjectId);
        AssertAt(game, "GEAR", "P1"); AssertAt(game, "HOST", "P2");
        await game.ColdCheckpoint();
    }

    // P1 takes HOST back on a battlefield: the armament is with its own controller's unit again.
    [Fact]
    public async Task TakingItsHostBackKeepsItUsable()
    {
        const string no = "SFD·202/221";
        var game = await Taken(Legend(Put(Position(), "BACK", no, "P1", "HAND"), "P1", "SFD·193/221"), endTurn: false);
        await game.Act("P2", new MoveUnitCommand("HOST", "BASE", "BATTLEFIELD:OTHER", []));
        await HostileTakeoverDelayedControlTests.ToMain(game);
        await game.Act("P2", new EndTurnCommand());
        await Fund(game, 5, "BLUE-8", "BLUE-9");
        await game.Act("P1", new PlayCardCommand("BACK", no, ["HOST"])); await game.Top();
        await HostileTakeoverDelayedControlTests.ToMain(game);
        Assert.Equal("P1", game.State.CardObjects["HOST"].ControllerId); AssertGearOnHost(game);
        await game.Act("P1", new LegendActCommand("P1-LEGEND", LegendActionAbilityCatalog.JaxLegendReattachAbilityId, ["ALLY", "GEAR"], []));
        await Settle(game);
        Assert.Equal("ALLY", game.State.CardObjects["GEAR"].AttachedToObjectId); AssertAt(game, "GEAR", "P1");
        await game.ColdCheckpoint();
    }

    // Only a destroyed unit lets the elephant enter ready.
    [Theory]
    [InlineData("GEAR", true)] [InlineData("ALLY", false)]
    public async Task AnEquipmentPaidAsADestructionCostIsNotADestroyedUnit(string cost, bool exhausted)
    {
        var state = Put(Put(Put(Create(), "GEAR", Sword, "P1", "BASE"), "SWIMMER", "RAD·014/167", "P1", "HAND"),
            "ELEPHANT", "UNL-008/219", "P1", "HAND");
        var game = new Driver(state) { RecoverAfterEveryCommand = false };
        await game.Act("P1", new PlayCardCommand("SWIMMER", "RAD·014/167", [], OptionalCosts: ["DESTROY_FRIENDLY_PERMANENT:" + cost]));
        var choice = game.State.PendingCardChoice!;
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["ENEMY"])); await Settle(game);
        await game.Act("P1", new PlayCardCommand("ELEPHANT", "UNL-008/219", []));
        Assert.Equal(exhausted, game.State.CardObjects["ELEPHANT"].IsExhausted);
        await game.ColdCheckpoint();
    }

    // An equipment that is a unit as well (CN 178.2) is one of "your units".
    [Fact]
    public async Task AzirCanSwapWithAnEquipmentThatIsAUnit()
    {
        var game = await Animated(Put(Orianna.Position(), "AZIR", "SFD·050/221", "P1", "BATTLEFIELD", "BF"));
        await game.Act("P1", new RecycleRuneCommand("GREEN"));
        Assert.Contains("GEAR", Targets(game, "P1", CommandTypes.ActivateAbility, "AZIR"));
        await game.Act("P1", new ActivateAbilityCommand("AZIR", P4ActivatedAbilityCatalog.AzirSwiftSwapAbilityId, ["GEAR"])); await game.Top();
        AssertAt(game, "AZIR", "P1"); AssertAt(game, "GEAR", "P1", "BF");
        await game.ColdCheckpoint();
    }

    [Fact]
    public async Task TheHookCanDestroyAnEquipmentThatIsAUnit()
    {
        var game = await Animated(Put(Put(Orianna.Position(), "HOOK", HookDeckPlayTests.Hook, "P1", "BASE"), "YELLOW", "UNL-R06", "P1", "BASE"));
        await game.TapRunes("P1", ["RUNE-1"]); await game.Act("P1", new RecycleRuneCommand("YELLOW"));
        Assert.Contains("GEAR", Targets(game, "P1", CommandTypes.ActivateAbility, "HOOK"));
        var ability = Assert.Single(P4ActivatedAbilityCatalog.GetAll(), candidate => candidate.SourceCardNo == HookDeckPlayTests.Hook
            && candidate.Kind == ActivatedAbilityKinds.DestroyFriendlyUnitLookTopPlayPowerPlusOneRecycleRest);
        await game.Act("P1", new ActivateAbilityCommand("HOOK", ability.AbilityId, ["GEAR"])); await game.Top();
        Assert.Contains("GEAR", game.State.PlayerZones["P1"].Graveyard);
        await game.ColdCheckpoint();
    }

    // The thief leaves: control of the equipment returns to P1 and it may not stay in P2's area.
    // It is a unit, so it can wear an armament, which goes wherever it goes.
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task AUnitEquipmentGoesBackToItsControllersAreaWhenItsThiefLeaves(bool onBattlefield)
    {
        var initial = Put(WithAkshan(Orianna.Position()), "KILL", "OGN·229/298", "P1", "HAND");
        for (var i = 0; i < 2; i++) initial = Put(initial, "YELLOW-" + i, "UNL-R06", "P1", "BASE");
        // The log masks the id of a rune that went to the deck, and CONQUERED contains the letters RED.
        initial = Put(Put(initial, "BLADE", Sword, "P1", "BASE"), "SCARLET", "UNL-R01", "P1", "BASE");
        var game = await Animated(initial);
        await game.Act("P1", new RecycleRuneCommand("SCARLET"));
        await game.Act("P1", new AssembleEquipmentCommand("BLADE", "GEAR", ["ASSEMBLE_RED"])); await game.Top();
        await game.Act("P1", new EndTurnCommand());
        await Steal(game, "GEAR"); AssertAt(game, "BLADE", "P2");
        if (onBattlefield)
        {
            await game.Act("P2", new MoveUnitCommand("GEAR", "BASE", "BATTLEFIELD:OTHER", []));
            await HostileTakeoverDelayedControlTests.ToMain(game);
        }
        await Orianna.BeginMain(game); await Decline(game);
        await game.TapRunes("P1", Enumerable.Range(0, 4).Select(i => "RUNE-" + i));
        await game.Act("P1", new RecycleRuneCommand("YELLOW-0", ["YELLOW-0", "YELLOW-1"]));
        await game.Act("P1", new PlayCardCommand("KILL", "OGN·229/298", ["AKSHAN"])); await game.Top();
        Assert.Contains("AKSHAN", game.State.PlayerZones["P2"].Graveyard);
        Assert.Equal("P1", game.State.CardObjects["GEAR"].ControllerId);
        Assert.Contains(CardObjectTags.UnitCard, game.State.CardObjects["GEAR"].Tags);
        foreach (var id in new[] { "GEAR", "BLADE" }) AssertAt(game, id, "P1", onBattlefield ? "OTHER" : null);
        Assert.Equal(("GEAR", "P1"), (game.State.CardObjects["BLADE"].AttachedToObjectId, game.State.CardObjects["BLADE"].ControllerId));
        await game.ColdCheckpoint();
        if (!onBattlefield) return;

        // They still move together as usual on P1's next turn.
        await HostileTakeoverDelayedControlTests.ToMain(game);
        await game.Act("P1", new EndTurnCommand());
        await Orianna.BeginMain(game); await Decline(game);
        await game.Act("P1", new MoveUnitCommand("GEAR", "BATTLEFIELD", "BASE", []));
        foreach (var id in new[] { "GEAR", "BLADE" }) AssertAt(game, id, "P1");
        await game.ColdCheckpoint();
    }

    private static async Task Decline(Driver game)
    {
        var choice = game.State.PendingCardChoice!;
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, [])); await Settle(game);
    }

    // DOC-17, second question: a former unit keeps its attached armament. The armament's boon is
    // still its controller's to spend, wherever that former unit went.
    [Fact]
    public async Task ItsBoonStillPaysAfterItsHostWasTakenAndStoppedBeingAUnit()
    {
        var initial = Put(WithAkshan(Put(Orianna.Position(), "BF", "OGN·282/298", "P1", "BATTLEFIELD", "BF")), "THIRD", "SFD·033/221", "P1", "BASE");
        initial = Put(Put(initial, "COMBO", "RAD·121/167", "P1", "HAND"), "READY", "OGN·146/298", "P1", "HAND");
        initial = Put(Put(initial, "GLORY", "OGN·207/298", "P1", "HAND"), "KRAKEN", "OGN·150/298", "P1", "HAND");
        for (var i = 0; i < 2; i++) initial = Put(initial, "ORANGE-" + i, "UNL-R04", "P1", "BASE");
        var game = await Animated(initial);
        await game.TapRunes("P1", ["RUNE-1", "RUNE-2", "RUNE-3"]);
        await game.Act("P1", new PlayCardCommand("COMBO", "RAD·121/167", ["GEAR", "ENEMY"])); await game.Top();
        await Orianna.NextOwnMain(game); await Orianna.Select(game, "SECOND"); await Orianna.Pay(game); await game.Top();
        await game.Act("P1", new RecycleRuneCommand("RED"));
        await game.Act("P1", new AssembleEquipmentCommand("GEAR", "SECOND", ["ASSEMBLE_RED"])); await game.Top();
        await game.Act("P1", new EndTurnCommand());
        await Steal(game, "SECOND"); AssertAt(game, "GEAR", "P2");
        await Orianna.BeginMain(game); await Orianna.Select(game, "THIRD"); await Orianna.Pay(game); await game.Top();
        Assert.DoesNotContain(CardObjectTags.UnitCard, game.State.CardObjects["SECOND"].Tags);
        Assert.Equal(("SECOND", "P1", "P2"), (game.State.CardObjects["GEAR"].AttachedToObjectId,
            game.State.CardObjects["GEAR"].ControllerId, game.State.CardObjects["SECOND"].ControllerId));
        await game.ColdCheckpoint();

        foreach (var (id, no, target) in new[] { ("READY", "OGN·146/298", "ALLY"), ("GLORY", "OGN·207/298", "ALLY"), ("KRAKEN", "OGN·150/298", "") })
        {
            Assert.True(CardBehaviorRegistry.TryGetByCardNo(no, out var behavior));
            var boon = Assert.Single(CoreRuleEngine.BoonPlayCostChoices(game.State, "P1", behavior)).Id;
            // There is one boon to spend, so each card is tried by itself from this position.
            var state = game.State;
            async Task Act(GameCommand command) => state = (await OfficialSpellCompletionTests.Act(state, "P1", command)).State;
            if (id == "KRAKEN")
            {
                await Act(new TapRuneCommand("RUNE-1", ["RUNE-1", "RUNE-2", "RUNE-3"]));
                await Act(new RecycleRuneCommand("ORANGE-0"));
            }
            await Act(new PlayCardCommand(id, no, target.Length == 0 ? [] : [target], OptionalCosts: [boon]));
            Assert.DoesNotContain(CardObjectTags.Boon, state.CardObjects["GEAR"].Tags);
        }

        await game.Act("P1", new MoveUnitCommand("ALLY", "BASE", "BATTLEFIELD:BF", []));
        await game.Act("P1", new PassFocusCommand()); await game.Act("P2", new PassFocusCommand());
        var conquest = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Equal(TriggerKinds.BattlefieldConquerConsumeBoonDraw, conquest.EffectKind);
        Assert.Equal(["GEAR"], conquest.LegalObjectIds);
        await game.Act("P1", new ChooseCardsCommand(conquest.ChoiceId, conquest.ChoiceWindow, ["GEAR"]));
        Assert.DoesNotContain(CardObjectTags.Boon, game.State.CardObjects["GEAR"].Tags);
        await Settle(game); await game.ColdCheckpoint();
    }

    private static async Task<Driver> Animated(MatchState initial)
    {
        var game = new Driver(initial) { RecoverAfterEveryCommand = false };
        await Orianna.BeginMain(game); await Orianna.Select(game, "GEAR"); await Orianna.Pay(game); await game.Top();
        Assert.Contains(CardObjectTags.UnitCard, game.State.CardObjects["GEAR"].Tags);
        return game;
    }

    internal static MatchState WithAkshan(MatchState state)
    {
        for (var i = 0; i < 6; i++) state = Put(state, "P2-ORANGE-" + i, "UNL-R04", "P2", "BASE");
        return Put(state, "AKSHAN", "SFD·109/221", "P2", "HAND");
    }

    internal static async Task Steal(Driver game, string equipment)
    {
        await game.TapRunes("P2", Enumerable.Range(0, 4).Select(i => "P2-ORANGE-" + i));
        await game.Act("P2", new RecycleRuneCommand("P2-ORANGE-4", ["P2-ORANGE-4", "P2-ORANGE-5"]));
        await game.Act("P2", new PlayCardCommand("AKSHAN", "SFD·109/221", [], OptionalCosts: ["SPEND_POWER:2:ORANGE"]));
        await game.Act("P2", new OrderTriggersCommand(OrderedTriggerIds: game.State.TriggerQueue
            .OrderBy(item => item.Tempered is null).Select(item => item.TriggerId).ToArray()));
        while (game.State.PendingCardChoice is { } choice)
            await game.Act("P2", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow,
                choice.ChoiceWindow == "TEMPERED_CONFIRMATION" ? [] : [equipment]));
        await Settle(game);
        Assert.Equal("P2", game.State.CardObjects[equipment].ControllerId); AssertAt(game, equipment, "P2");
    }
}
