using System.Text.Json;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

public sealed class LegacyMightCounterTests
{
    private const string Unit = "OGN·219/298";
    private const string Guardian = "OGN·223/298";

    // All accepted events, with payloads and order, on main d7874e990.
    [Theory]
    [InlineData(Guardian, "1d02a08d5eaa7eb8cdedfb29805555d25cc1de7011d1d7d8b92602c48d3b19e2")]
    [InlineData("VEN·026", "7c99603216ec3a236817c3bbfc4206f80dc08bc056f42be5b5417bc4b21a5a31")]
    public async Task UnmarkedBoonAndTemporaryMightKeepTheirCompleteEventStreams(string card, string expected)
    {
        using var entry = InitialCounters(2);
        using var survival = Survival();
        var game = new Driver(VenUnitEntryBasicTests.Position(card));
        await game.Act("P1", new PlayCardCommand("UNIT", card, []));
        if (card == "VEN·026")
        {
            var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
            await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["UNIT"]));
        }
        await game.Top();
        var unit = game.State.CardObjects["UNIT"];
        Assert.Equal(6, unit.Power);
        Assert.Equal(card == Guardian ? 1 : 0, unit.BoonCount);
        Assert.Equal(0, unit.MightCounterCount);
        Assert.Equal(expected, MatchStateHasher.HashValue(game.Events()));
        await game.Replay();
    }

    private const string Counter = MightCounterRules.PutOnSelf;
    private const string Field = "BATTLEFIELD:BF";
    private const string Ray = "OGN·009/298", Return = "OGN·104/298", Recall = "OGS·011/024";

    private static EntryTimingScope InitialCounters(int amount, string card = Unit)
        => new(new EntryDefinition(card, AsIEnter: new(MightCounters: amount)));

    private static BattlefieldSurvivalScope Survival()
        => new((Unit, new UnitEventAbilitySpec(BattlefieldSurvivalScope.Timing, Counter, 1)));

    private static JsonElement View(SnapshotDto snapshot)
        => JsonSerializer.SerializeToElement(snapshot, new JsonSerializerOptions(JsonSerializerDefaults.Web))
            .GetProperty("players").GetProperty("P1").GetProperty("objects").GetProperty("UNIT");

    private static void Check(Driver game, int count, int power)
    {
        var card = game.State.CardObjects["UNIT"];
        Assert.Equal(count, card.MightCounterCount);
        Assert.Equal(power, CoreRuleEngine.ResolveCurrentFieldUnitPower(game.State, card));
        foreach (var snapshot in new[] { game.SnapshotFor("P1"), game.SnapshotFor("P2"),
            ResolutionResult.BuildSpectatorSnapshot(game.State) })
        {
            var view = View(snapshot);
            Assert.Equal(count > 0, view.TryGetProperty("mightCounterCount", out var counters));
            if (count > 0) Assert.Equal(count, counters.GetInt32());
            Assert.Equal(power, view.GetProperty("effectivePower").GetInt32());
            Assert.Equal(card.BoonCount, view.GetProperty("boonCount").GetInt32());
        }
    }

    // LGC 095, a single pair only. The equipment death count is a separate rule.
    [Theory]
    [InlineData("BASE")]
    [InlineData(Field)]
    public async Task AsIEnterPlacesAPairWithoutASkillAndSurvivesTurnEndAndRecovery(string destination)
    {
        using var entry = InitialCounters(2);
        var game = new Driver(VenUnitEntryBasicTests.Position(Unit));
        await game.Act("P1", new PlayCardCommand("UNIT", Unit, [], Destination: destination));
        Assert.Empty(game.State.StackItems);
        Assert.DoesNotContain(game.Events(), e => e.Event.Kind == "TRIGGER_QUEUED");
        var placement = Assert.Single(game.Events(), e => e.Event.Kind.StartsWith("UNIT_PLAYED_TO_"));
        Assert.Equal(2, placement.Event.Payload["mightCounterCount"]);
        var card = game.State.CardObjects["UNIT"];
        Assert.Equal(4, card.Power);
        Assert.Equal(0, card.UntilEndOfTurnPowerModifier);
        Assert.Equal(0, BoonRules.Count(card));
        Check(game, 2, 6);
        // Same JSON property names as PostgresMatchJournal and recovery.
        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var restored = JsonSerializer.Deserialize<MatchState>(JsonSerializer.Serialize(game.State, json), json)!;
        Assert.Equal(MatchStateHasher.Hash(game.State), MatchStateHasher.Hash(restored));
        Assert.Equal(2, restored.CardObjects["UNIT"].MightCounterCount);
        ArmamentMightTests.PublicRecovery(restored);
        Check(new Driver(restored), 2, 6);
        await game.ColdCheckpoint();
        Check(game, 2, 6);
        await game.Act("P1", new EndTurnCommand());
        Check(game, 2, 6);
        await game.Replay();
    }

    [Theory]
    [InlineData("COUNTER", "BASE")]
    [InlineData("SOLDIER", "BASE")]
    [InlineData("SOLDIER", Field)]
    public async Task RecruitChoosesOneCounterOrCreatesOneIonianSoldierHere(string mode, string destination)
    {
        const string recruit = "LGC·171/239", soldier = P6TokenFactoryCatalog.IonianSoldier;
        var catalog = await OfficialCardCatalogLoader.LoadFromFileAsync(
            Path.Combine(AppContext.BaseDirectory, "Fixtures", "lgc.json"));
        var print = Assert.Single(catalog.Cards, card => card.CardNo == recruit);
        Assert.Equal("迷茫的征召兵", print.CardName);
        Assert.Equal("当我进场时→挑选一个效果 —\n• 在我身上放置一个+1{{S}}计数标。\n"
            + "• 创建一个1{{S}}的“艾欧尼亚士兵”单位指示物到此处。", print.CardEffect);
        Assert.False(P6TokenFactoryCatalog.IsTokenFactory(soldier));
        using var preview = new PreviewCardScope(print, new(recruit, print.CardName, print.Energy!.Value,
            "PLAY_CONFUSED_RECRUIT", 0, 0, PlaysSourceToBaseAsUnit: true, SourceUnitPower: print.Power!.Value));
        using var entry = new EntryTimingScope(new EntryDefinition(recruit, Trigger: new(EntryTimingScope.WhenEnter,
            "CHOOSE", Modes: [new("COUNTER", "在我身上放置一个+1战力计数标", Counter, 1),
                new("SOLDIER", "创建一个1战力的“艾欧尼亚士兵”单位指示物到此处", "CREATE_UNIT_TOKEN", 1,
                    CreatedTokenFactoryCardNo: soldier)]) { CreatesUnitTokenHere = true }));
        using var creation = new TokenCreationScope(new CreateTokenInstruction(recruit, CoreRuleEngine.UnitEventEffect,
            soldier, EntryTimingScope.WhenEnter, Mode: "SOLDIER"));
        var initial = VenUnitEntryBasicTests.Position(Unit);
        var game = new Driver(initial with { CardObjects = new Dictionary<string, CardObjectState>(initial.CardObjects) {
            ["UNIT"] = PrintedCardFactory.Create("UNIT", "P1", print) } });
        await game.PlayQuoted("P1", new PlayCardCommand("UNIT", recruit, [], Destination: destination));
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Equal(CoreRuleEngine.UnitEventModeWindow, choice.ChoiceWindow);
        Check(game, 0, 2);
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, [mode]));
        await game.ColdCheckpoint();
        Check(game, 0, 2);
        Assert.DoesNotContain(game.State.CardObjects.Values, o => o.TokenFactoryCardNo == soldier);
        await game.Top();
        var count = mode == "COUNTER" ? 1 : 0;
        Check(game, count, 2 + count);
        Assert.Equal(count, game.Events().Count(e => e.Event.Kind == "MIGHT_COUNTERS_PLACED"));
        Assert.DoesNotContain(game.Events(), e => e.Event.Kind == "CARD_DRAWN");
        Assert.Equal(recruit, Assert.Single(game.State.CardPlays.Finalized).CardNo);
        Assert.Equal(recruit, Assert.Single(game.State.CardPlays.Resolved).CardNo);
        var created = game.Events().Where(e => e.Event.Kind == "UNIT_TOKEN_CREATED").ToArray();
        Assert.Equal(1 - count, created.Length);
        if (mode == "SOLDIER")
        {
            var payload = Assert.Single(created).Event.Payload;
            Assert.Equal("CREATE", payload["tokenInstruction"]);
            Assert.Equal("艾欧尼亚士兵", payload["tokenName"]);
            var token = Assert.Single(game.State.CardObjects.Values, o => o.TokenFactoryCardNo == soldier);
            Assert.Equal(game.State.ObjectLocations["UNIT"], game.State.ObjectLocations[token.ObjectId]);
            Assert.Equal(1, token.Power);
            Assert.True(token.IsExhausted);
            Assert.Contains(CardObjectTags.UnitCard, token.Tags);
        }
        await game.ColdCheckpoint();
        await game.Replay();
    }

    [Theory]
    [InlineData(Recall)]
    [InlineData(Return)]
    public async Task OnlyTheSameFieldObjectKeepsCountersAndReceivesThePendingSkill(string response)
    {
        using var entry = new EntryTimingScope(new EntryDefinition(Unit, AsIEnter: new(MightCounters: 2),
            Trigger: new(EntryTimingScope.WhenEnter, Counter, 1)));
        var initial = RadGearTestPosition.Put(VenUnitEntryBasicTests.Position(Unit), "RESPONSE", response, "P1", "HAND");
        var game = new Driver(initial);
        await game.Act("P1", new PlayCardCommand("UNIT", Unit, [], Destination: Field));
        var generation = game.State.CardObjects["UNIT"].ObjectGeneration;
        Check(game, 2, 6);
        await game.Act("P1", new PlayCardCommand("RESPONSE", response, ["UNIT"]));
        await game.Top();
        await game.ColdCheckpoint();
        await game.Top();
        if (response == Recall)
        {
            Assert.Contains("UNIT", game.State.PlayerZones["P1"].Base);
            Assert.Equal(generation, game.State.CardObjects["UNIT"].ObjectGeneration);
            Check(game, 3, 7);
        }
        else
        {
            Assert.Contains("UNIT", game.State.PlayerZones["P1"].Hand);
            Assert.True(game.State.CardObjects["UNIT"].ObjectGeneration > generation);
            Assert.Equal(0, game.State.CardObjects["UNIT"].MightCounterCount);
            Assert.DoesNotContain(game.Events(), e => e.Event.Kind == "MIGHT_COUNTERS_PLACED");
            Assert.DoesNotContain("mightCounterCount", JsonSerializer.Serialize(game.SnapshotFor("P2")));
            Assert.DoesNotContain("mightCounterCount", JsonSerializer.Serialize(ResolutionResult.BuildSpectatorSnapshot(game.State)));
        }
        await game.Replay();
    }

    [Fact]
    public async Task SurvivingDamageAtABattlefieldAddsOnePerResolvedSkill()
    {
        using var entry = InitialCounters(2);
        using var survival = Survival();
        var initial = AttackDamageDistributionTests.Spell(VenUnitEntryBasicTests.Position(Unit), "FIRST", Ray, "P1");
        var game = new Driver(AttackDamageDistributionTests.Spell(initial, "SECOND", Ray, "P1"));
        await game.Act("P1", new PlayCardCommand("UNIT", Unit, [], Destination: Field));
        var count = 2;
        foreach (var hit in new[] { "FIRST", "SECOND" })
        {
            await game.Act("P1", new PlayCardCommand(hit, Ray, ["UNIT"]));
            await game.Top();
            Assert.Equal(BattlefieldSurvivalScope.Timing, Assert.Single(game.State.StackItems).UnitEvent?.Timing);
            Check(game, count, 4 + count);
            await game.ColdCheckpoint();
            await game.Top();
            count++;
            Check(game, count, 4 + count);
        }
        Assert.Equal(6, game.State.CardObjects["UNIT"].Damage);
        Assert.Equal(2, game.Events().Count(e => e.Event.Kind == "MIGHT_COUNTERS_PLACED"));
        await game.Replay();
    }

    [Theory]
    [InlineData("lethal")]
    [InlineData("prevented")]
    [InlineData("unmarked")]
    [InlineData("base")]
    public async Task DamageRequiresTheMarkedSurvivingUnitOnABattlefield(string branch)
    {
        using var survival = new BattlefieldSurvivalScope((Unit, new UnitEventAbilitySpec(
            branch == "unmarked" ? "PLAY" : BattlefieldSurvivalScope.Timing, Counter, 1)));
        var initial = VenUnitEntryBasicTests.Position(Unit);
        var shield = branch is "prevented" or "base";
        if (shield) initial = AttackDamageDistributionTests.Spell(initial, "SHIELD", "VEN·126", "P1");
        var spell = branch is "lethal" or "base" ? "OGS·022/024" : Ray;
        var game = new Driver(AttackDamageDistributionTests.Spell(initial, "HIT", spell, "P1"));
        await game.Act("P1", new PlayCardCommand("UNIT", Unit, [], Destination: branch == "base" ? "BASE" : Field));
        if (shield)
        {
            await game.Act("P1", new PlayCardCommand("SHIELD", "VEN·126", ["UNIT"]));
            await game.Top();
        }
        await game.Act("P1", new PlayCardCommand("HIT", spell, ["UNIT"]));
        await game.Top();
        Assert.Empty(game.State.StackItems);
        Assert.Empty(game.State.TriggerQueue);
        Assert.Equal(branch == "lethal", game.State.PlayerZones["P1"].Graveyard.Contains("UNIT"));
        var damage = branch switch { "base" => 1, "unmarked" => 3, _ => 0 };
        Assert.Equal(damage, game.State.CardObjects["UNIT"].Damage);
        Assert.Equal(0, game.State.CardObjects["UNIT"].MightCounterCount);
        Assert.DoesNotContain(game.Events(), e => e.Event.Kind is "MIGHT_COUNTERS_PLACED" or "TRIGGER_QUEUED");
        await game.Replay();
    }

    [Fact]
    public async Task SpendingTheOnlyBoonLeavesBothCountersAndCannotPayAnotherBoonCost()
    {
        const string glory = "OGN·207/298";
        using var entry = InitialCounters(2, Guardian);
        var game = new Driver(AttackDamageDistributionTests.Spell(VenUnitEntryBasicTests.Position(Guardian), "SPELL", glory, "P1"));
        Assert.True(CardBehaviorRegistry.TryGetByCardNo(glory, out var behavior));
        await game.Act("P1", new PlayCardCommand("UNIT", Guardian, []));
        Check(game, 2, 7);
        Assert.Empty(CoreRuleEngine.BoonPlayCostChoices(game.State, "P1", behavior));
        await game.Top();
        Check(game, 2, 8);
        Assert.False(BoonRules.CanGrant(game.State.CardObjects["UNIT"], game.State.PlayerZones, game.State.CardObjects));
        var payment = Assert.Single(CoreRuleEngine.BoonPlayCostChoices(game.State, "P1", behavior));
        await game.Act("P1", new PlayCardCommand("SPELL", glory, ["ALLY"], OptionalCosts: [payment.Id]));
        Assert.Single(game.Events(), e => e.Event.Kind == "BOON_CONSUMED");
        Check(game, 2, 7);
        await game.Top();
        Assert.Empty(CoreRuleEngine.BoonPlayCostChoices(game.State, "P1", behavior));
        await game.Replay();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CrossingFiveUsesTheExistingMightyWindowExactlyOnce(bool asEntering)
    {
        using var entry = new EntryTimingScope(new EntryDefinition(Unit,
            AsIEnter: asEntering ? new(MightCounters: 2) : null,
            Trigger: asEntering ? null : new(EntryTimingScope.WhenEnter, Counter, 1)));
        var initial = RadGearTestPosition.Put(VenUnitEntryBasicTests.Position(Unit), "FIORA", "SFD·180/221", "P1", "BASE");
        var game = new Driver(initial);
        await game.Act("P1", new PlayCardCommand("UNIT", Unit, []));
        if (!asEntering) await game.Top();
        var context = Assert.IsType<MightySkillContext>(Assert.Single(game.State.StackItems).MightySkill);
        Assert.Equal(4, context.BeforeMight);
        Assert.Equal(asEntering ? 6 : 5, context.AfterMight);
        Assert.Equal("UNIT", context.Unit.ObjectId);
        var cost = Assert.IsType<PendingPaymentState>(game.State.PendingPayment);
        Assert.Equal(CoreRuleEngine.MightyCostWindow, cost.PaymentWindow);
        await game.ColdCheckpoint();
        await game.Act("P1", new PayCostCommand(cost.PaymentId, cost.PaymentWindow, ["DECLINE"]));
        Assert.Empty(game.State.StackItems);
        Assert.Empty(game.State.TriggerQueue);
        Check(game, asEntering ? 2 : 1, asEntering ? 6 : 5);
        await game.Replay();
    }

    [Fact]
    public async Task FieldMovementAndCombatUseEachCounterOnceForDamageAndSurvival()
    {
        using var entry = new EntryTimingScope(new EntryDefinition(Unit, AsIEnter: new(IsExhausted: false, MightCounters: 2)));
        var initial = LocalDestructionRecallTests.At(VenUnitEntryBasicTests.Position(Unit), "ENEMY", "P2", "BATTLEFIELD", "OTHER");
        var game = new Driver(initial);
        await game.Act("P1", new PlayCardCommand("UNIT", Unit, []));
        await game.Act("P1", new MoveUnitCommand("UNIT", "BASE", "BATTLEFIELD:OTHER", []));
        for (var step = 0; step < 4 && game.State.FocusPlayerId is { } player; step++)
            await game.Act(player, new PassFocusCommand());
        Check(game, 2, 6);
        var battle = game.State.BattleState;
        Assert.True(battle.IsActive);
        await game.Act("P1", new DeclareBattleCommand("OTHER", battle.AttackerObjectIds,
            battle.DefenderObjectIds, ["COMBAT_ASSIGNMENT"]));
        for (var step = 0; step < 4 && game.State.PriorityPlayerId is { } priority; step++)
            await game.Act(priority, new PassPriorityCommand());
        var damage = Assert.Single(game.Events(), e => e.Event.Kind == "DAMAGE_APPLIED"
            && Equals(e.Event.Payload["sourceObjectId"], "UNIT"));
        Assert.Equal(6, damage.Event.Payload["damage"]);
        Assert.Contains("ENEMY", game.State.PlayerZones["P2"].Graveyard);
        Assert.Contains("UNIT", game.State.PlayerZones["P1"].Battlefields);
        Check(game, 2, 6);
        await game.Replay();
    }

    [Fact]
    public async Task RecoveryRejectsMissingCountsOrCountersOnHiddenObjects()
    {
        using var entry = InitialCounters(2);
        var game = new Driver(VenUnitEntryBasicTests.Position(Unit));
        await game.Act("P1", new PlayCardCommand("UNIT", Unit, []));
        var state = game.State;
        MatchState WithCount(string id, int count) => state with {
            CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
                [id] = state.CardObjects[id] with { MightCounterCount = count } } };
        var stale = WithCount("UNIT", 0);
        var snapshots = ResolutionResult.BuildSnapshots(stale);
        var prompts = ResolutionResult.BuildPrompts(stale);
        var views = stale.Seats.Keys.ToDictionary(id => id,
            id => new RecoveredPlayerView(id, stale.Tick, 0, snapshots[id], stale.Tick, 0, prompts[id]));
        var spectator = MatchReplayRedactor.BuildSpectatorFrame(stale.RoomId, stale.Tick, 0, [], stale);
        var errors = MatchRecoveryValidator.ValidateComponentStateAndViews(state, views, spectator);
        Assert.Contains(errors, e => e.Contains("snapshot for P2 Might counter"));
        Assert.Contains(errors, e => e.Contains("spectator replay frame Might counter"));
        Assert.Contains("invalid Might counter count", OfficialInsightAndSpellLockTests.Errors(WithCount("UNIT", -1)));
        var hidden = WithCount(state.PlayerZones["P1"].MainDeck[0], 3);
        Assert.Contains("invalid Might counter count", OfficialInsightAndSpellLockTests.Errors(hidden));
        Assert.Equal(MatchStateHasher.HashValue(game.SnapshotFor("P2")),
            MatchStateHasher.HashValue(ResolutionResult.BuildSnapshots(hidden)["P2"]));
        Assert.Equal(MatchStateHasher.HashValue(ResolutionResult.BuildSpectatorSnapshot(state)),
            MatchStateHasher.HashValue(ResolutionResult.BuildSpectatorSnapshot(hidden)));
    }
}
