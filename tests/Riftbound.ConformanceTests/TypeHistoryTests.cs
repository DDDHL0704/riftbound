using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;
using static Riftbound.ConformanceTests.RadGearTestPosition;

namespace Riftbound.ConformanceTests;

public sealed class TypeHistoryTests
{
    private static async Task Attach(Driver game, string spell, string host, string model, string glasses = "GLASSES")
    {
        await game.Act("P1", new PlayCardCommand(spell, "SFD·011/221", [host, glasses]));
        await game.Top();
        var choice = Assert.IsType<RuleChoiceContinuation>(game.State.PendingRuleChoice);
        await game.Act("P1", new PayCostCommand(choice.Request.Id, "RULE_REPLACEMENT", ["COPY:" + model]));
    }

    [Fact]
    public async Task ATokenPayingForItsOwnEmpowerDepartsWhenSettIsDeclined()
    {
        var state = Put(Create(), "SETT", "OGN·269/298", "P1", "LEGEND");
        state = Put(state, "ROBOT", "VEN·051", "P1", "HAND");
        state = Put(state, "BOON", "OGN·053/298", "P1", "HAND");
        state = Put(state, "GLASSES", "VEN·137", "P1", "BASE");
        state = Put(state, "MODEL", "VEN·124", "P1", "BASE");
        var game = new Driver(state);
        await game.Act("P1", new PlayCardCommand("ROBOT", "VEN·051", []));
        await game.Top();
        await game.PlaceTokensInBase();
        var id = Robot(game);
        await TokenDepartureTests.CopyWithGlasses(game, id, "MODEL");
        await game.Act("P1", new PlayCardCommand("BOON", "OGN·053/298", [id]));
        await game.Top();
        await game.Act("P1", new ActivateAbilityCommand(id, "EMPOWER:0:0", [], ["DESTROY_FRIENDLY_UNIT:" + id])
            { AbilityInstanceId = AnimatedTokenTypeTests.AbilityInstance(game, id, "EMPOWER:0:0") });
        var ask = Assert.IsType<RuleChoiceContinuation>(game.State.PendingRuleChoice);
        await game.Act("P1", new PayCostCommand(ask.Request.Id, CoreRuleEngine.RuleChoiceWindow, ["DECLINE"]));
        var item = Assert.Single(game.State.StackItems);
        Assert.Equal(game.State.Tick, item.EmpowerActivation!.AcquiredTick);
        Assert.Equal(game.State.Tick, item.EmpowerActivation.DestructionCost!.TokenCeasedAtTick);
        Assert.Equal(game.State.Tick, game.State.DepartedTokensThisTurn![id].DepartedTick);
        await game.ColdCheckpoint();
        await game.Top();
        Assert.Empty(game.State.StackItems);
        await game.ColdCheckpoint();
    }

    [Fact]
    public async Task EquationKeepsItsOriginalTargetTypeAcrossAResumeAndANewCopy()
    {
        var game = await AnimatedEquipmentResponseTests.Position("GOLD");
        var id = Robot(game);
        var gold = Gold(game);
        await TokenDepartureTests.CopyWithGlasses(game, id, gold);
        await game.Act("P1", new ActivateAbilityCommand("EQUATION", "HEXTECH_EQUATION_EMPOWER_EQUIPMENT", [id]));
        await Attach(game, "ATTACH", "ALLY", gold);
        Assert.DoesNotContain(CardObjectTags.EquipmentCard, game.State.CardObjects[id].Tags);
        await game.ColdCheckpoint();
        var old = game.State with { TypeChangesThisTurn = null };
        var resumed = new Driver(Assert.IsType<MatchState>(ResumedMatchState.In("NEW-ROOM", old)));
        await Attach(resumed, "REATTACH", id, gold);
        await resumed.ColdCheckpoint();
        await resumed.Top();
        Assert.True(resumed.State.CardObjects[id].IsEmpowered);
        await resumed.ColdCheckpoint();
    }

    [Fact]
    public async Task ForgeDiscountUsesTheEquipmentFaceAtActivation()
    {
        var initial = await OriannaBoundLegendIntegrationTests.Initial("UNL-183/219");
        initial = Put(initial, "EGG", "VEN·075", "P1", "BASE");
        initial = Put(initial, "HOLDER", "OGN·219/298", "P1", "BATTLEFIELD", "BF");
        var game = await AnimatedEquipmentResponseTests.Position("EGG", "VEN·161", initial: initial);
        const string id = "ALLY";
        await Attach(game, "ATTACH", id, "EGG");
        await game.Act("P1", new ActivateAbilityCommand(id, "EMPOWER:0:0", [])
            { AbilityInstanceId = AnimatedTokenTypeTests.AbilityInstance(game, id, "EMPOWER:0:0") });
        Assert.Equal(1, Assert.Single(game.State.StackItems).EmpowerActivation!.EquipmentManaReduction!.Amount);
        await Attach(game, "REATTACH", Robot(game), "EGG");
        Assert.DoesNotContain(CardObjectTags.EquipmentCard, game.State.CardObjects[id].Tags);
        await game.ColdCheckpoint();
        await game.Top();
        Assert.True(game.State.CardObjects[id].IsEmpowered);
        await game.ColdCheckpoint();
    }

    [Fact]
    public async Task ZiggsCanSacrificeAUnitThatCopiedEquipment()
    {
        var initial = await OriannaBoundLegendIntegrationTests.Initial("UNL-183/219");
        initial = Put(initial, "ZIGGS", "RAD·112/167", "P1", "BATTLEFIELD", "BF");
        var game = await AnimatedEquipmentResponseTests.Position("GOLD", initial: initial);
        await TokenDepartureTests.CopyWithGlasses(game, "ALLY", Gold(game));
        Assert.Contains(CardObjectTags.EquipmentCard, game.State.CardObjects["ALLY"].Tags);
        await game.Act("P1", new EndTurnCommand());
        await game.Act("P2", new MoveUnitCommand("ENEMY", "BASE", "BATTLEFIELD:BF", []));
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        var power = game.State.CardObjects["ZIGGS"].Power;
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["ALLY"]));
        Assert.Contains("ALLY", game.State.PlayerZones["P1"].Graveyard);
        await game.ColdCheckpoint();
        await game.Top();
        Assert.Equal(power + 2, game.State.CardObjects["ZIGGS"].Power);
        await game.ColdCheckpoint();
    }

    [Fact]
    public async Task APreLedgerSaveRebuildsTheHistoryBeforeTheNextCommand()
    {
        var game = await AnimatedEquipmentResponseTests.Position("EQUATION");
        var frame = game.Frame();
        var engine = new CoreRuleEngine();
        var original = frame.AuthoritativeState!;
        var change = Assert.Single(original.TypeChangesThisTurn!);
        Assert.Equal("EQUATION", change.ObjectId);
        Assert.False(original.HadType(change.ObjectId, change.Generation, atTick: change.Tick - 1));
        Assert.True(original.HadType(change.ObjectId, change.Generation, atTick: change.Tick));
        var old = original with { TypeChangesThisTurn = null };
        Assert.NotEqual(MatchStateHasher.Hash(original), MatchStateHasher.Hash(old));
        MatchSession? replayed = null;
        var audit = await MatchActionLogReplayer.VerifyFinalStateAsync(frame.ReplayInitialState!, frame.Commands, old,
            engine, default, frame.Events, session => replayed = session);
        Assert.True(audit.IsMatch, string.Join(", ", audit.Errors));
        var restored = MatchSession.Restore(frame with { AuthoritativeState = old }, engine, NoopMatchJournal.Instance,
            NoopMatchPlayerStore.Instance, MatchSessionOptions.Default, replayed, null);
        Assert.Equal(MatchStateHasher.Hash(original), MatchStateHasher.Hash(restored.CommittedState()));

        await game.Act("P1", new ActivateAbilityCommand("EQUATION", "HEXTECH_EQUATION_EMPOWER_EQUIPMENT", ["SECOND"]));
        var next = game.Commands()[^1];
        var result = await restored.SubmitAsync(next.PlayerId, next.ClientIntentId,
            GameCommandJsonMapper.Map(next.RawCommand!.Value), next.RawCommand.Value, default);
        Assert.True(result.Accepted, result.ErrorMessage);
        Assert.Equal(MatchStateHasher.Hash(game.State), MatchStateHasher.Hash(result.State));
        await game.ColdCheckpoint();
    }

    [Theory]
    [InlineData("EQUATION", false)]
    [InlineData("EQUATION", true)]
    [InlineData("BOOK", false)]
    [InlineData("BOOK", true)]
    public async Task EquipmentActivationSurvivesTheRobotReverting(string model, bool recall)
    {
        var game = await AnimatedEquipmentResponseTests.Position(model);
        var id = Assert.Single(game.State.CardObjects.Values, c => c.TokenFactoryCardNo is not null).ObjectId;
        await TokenDepartureTests.CopyWithGlasses(game, id, model);
        Assert.Equal("PROGRESS", Assert.Single(game.State.StackItems).SourceObjectId);
        await game.Top();
        var power = game.State.CardObjects["PROGRESS"].Power;
        await game.Act("P1", model == "BOOK"
            ? new ActivateAbilityCommand(id, "EMPOWER:0:0", []) {
                AbilityInstanceId = AnimatedTokenTypeTests.AbilityInstance(game, id, "EMPOWER:0:0") }
            : new ActivateAbilityCommand(id, "HEXTECH_EQUATION_EMPOWER_EQUIPMENT", ["SECOND"]));
        await Attach(game, "ATTACH", "ALLY", model);
        Assert.Contains(CardObjectTags.UnitCard, game.State.CardObjects[id].Tags);
        if (recall)
        {
            await game.Act("P1", new PlayCardCommand("RETURN", "OGN·104/298", [id]));
            await game.Top();
            Assert.False(game.State.CardObjects.ContainsKey(id));
            var token = game.State.DepartedTokensThisTurn![id];
            var skill = Assert.Single(game.State.StackItems);
            var tick = skill.SimpleActivation?.AcquiredTick ?? skill.EmpowerActivation!.AcquiredTick;
            Assert.True(game.State.HadType(id, token.Generation, token.TokenFactoryCardNo, CardObjectTags.EquipmentCard, tick));
            Assert.False(game.State.HadType(id, token.Generation, token.TokenFactoryCardNo, CardObjectTags.EquipmentCard, token.DepartedTick));
        }
        await game.ColdCheckpoint();
        await game.Top();
        if (model == "EQUATION") Assert.True(game.State.CardObjects["SECOND"].IsEmpowered);
        else if (!recall) Assert.True(game.State.CardObjects[id].IsEmpowered);
        Assert.Equal("PROGRESS", Assert.Single(game.State.StackItems).SourceObjectId);
        await game.Top();
        Assert.Equal(power + 1, game.State.CardObjects["PROGRESS"].Power);
        await game.ColdCheckpoint();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LosingTheGlassesAndDyingInOneCommandUsesTheRestoredFace(bool image)
    {
        var state = Put(Create(), "SENTRY", "OGN·096/298", "P1", "BASE");
        state = Put(state, "GLASSES", "VEN·137", "P1", "BASE");
        state = Put(state, "STORM", "OGN·133/298", "P1", "HAND");
        state = Put(state, "DESTROY", "SFD·005/221", "P1", "HAND");
        if (image) state = Put(state, "MIRROR", "UNL-200/219", "P1", "HAND");
        var game = new Driver(state) { RecoverAfterEveryCommand = false };
        var host = "SENTRY";
        if (image)
        {
            await game.Act("P1", new PlayCardCommand("MIRROR", "UNL-200/219", [host]));
            await game.Top();
            await game.Top();
            host = Assert.Single(game.State.CardObjects.Values,
                c => c.TokenFactoryCardNo == P6TokenFactoryCatalog.ImageTokenCardNo).ObjectId;
        }
        await TokenDepartureTests.CopyWithGlasses(game, host, "ALLY");
        await game.Act("P1", new MoveUnitCommand(host, "BASE", "BATTLEFIELD:BF", []));
        await HostileTakeoverDelayedControlTests.ToMain(game);
        await game.Act("P1", new PlayCardCommand("STORM", "OGN·133/298", []));
        await game.Top();
        Assert.True(game.State.CardObjects[host].Damage > 0);
        await game.Act("P1", new PlayCardCommand("DESTROY", "SFD·005/221", ["GLASSES"]));
        await game.Top();
        var face = image ? game.State.DepartedTokensThisTurn![host].CardNo
            : Assert.Single(game.State.TypeChangesThisTurn!, c => c.ObjectId == host).DepartedFace;
        Assert.Equal("OGN·096/298", face);
        Assert.Equal(host, Assert.Single(game.State.StackItems).SourceObjectId);
        await game.ColdCheckpoint();
        var hand = game.State.PlayerZones["P1"].Hand.Count;
        await game.Top();
        Assert.Equal(hand + 1, game.State.PlayerZones["P1"].Hand.Count);
        await game.ColdCheckpoint();
    }

    [Fact]
    public async Task FrostHoldDamageSurvivesChoosingAnotherEquipment()
    {
        var state = await OriannaBoundLegendIntegrationTests.Initial("UNL-183/219");
        state = Put(state, "LEGEND", "RAD·145/167", "P1", "LEGEND");
        state = Put(state, "BF", "UNL-212/219", "P1", "BATTLEFIELD", "BF");
        state = Put(state, "GUARD", "OGN·219/298", "P1", "BATTLEFIELD", "BF");
        var game = new Driver(OriannaLegendEquipmentUnitTests.DeployedOrb(state)) { RecoverAfterEveryCommand = false };
        foreach (var target in new[] { "GEAR", "SECOND" })
        {
            await game.Act("P1", new EndTurnCommand());
            await game.Top();
            await game.Act("P2", new EndTurnCommand());
            await game.Top();
            if (target == "SECOND") Assert.Equal(1, game.State.CardObjects["GEAR"].Damage);
            await OriannaBoundLegendIntegrationTests.Confirm(game, target);
            await game.Top();
            await game.ColdCheckpoint();
        }
        Assert.Null(game.State.CardObjects["GEAR"].LegendEquipmentUnit);
        Assert.Equal(1, game.State.CardObjects["GEAR"].Damage);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task GrantedReadyUsesTheSameSourceButCountsEquipmentAtActivation(bool animatedEquipment, bool copyBeforeActivation)
    {
        var initial = await OriannaBoundLegendIntegrationTests.Initial("UNL-183/219");
        initial = Put(initial, "PROGRESS", "SFD·075/221", "P1", "HAND");
        initial = Put(initial, "DOMINUS", "VEN·142", "P1", "HAND");
        initial = Put(initial, "MEDITATE", "OGN·048/298", "P1", "HAND");
        initial = Put(initial, "EXTRA", "UNL-R03", "P1", "BASE");
        var game = await AnimatedEquipmentResponseTests.Position("GOLD", initial: initial);
        var gold = Gold(game);
        var id = animatedEquipment ? gold : Robot(game);
        await game.Act("P1", new TapRuneCommand("EXTRA"));
        await game.Act("P1", new RecycleRuneCommand("EXTRA"));
        await game.Act("P1", new PlayCardCommand("PROGRESS", "SFD·075/221", [], Destination: "BASE"));
        var power = game.State.CardObjects["PROGRESS"].Power;
        await game.Act("P1", new PlayCardCommand("MEDITATE", "OGN·048/298", [], OptionalCosts: ["EXHAUST_FRIENDLY_UNIT:" + id]));
        await game.Top();
        await game.Act("P1", new PlayCardCommand("DOMINUS", "VEN·142", [id]));
        await game.Top();
        var grantedAt = game.State.Tick;
        var ability = Assert.Single(game.Events(), e => e.Event.Kind == "TEMPORARY_ACTIVATED_ABILITY_GRANTED").Event.Payload["abilityId"];
        async Task CopyGold()
        {
            await Attach(game, "ATTACH", id, gold);
            Assert.DoesNotContain(CardObjectTags.UnitCard, game.State.CardObjects[id].Tags);
            Assert.Contains(CardObjectTags.EquipmentCard, game.State.CardObjects[id].Tags);
            await game.ColdCheckpoint();
        }
        if (copyBeforeActivation) await CopyGold();
        var skill = AnimatedTokenTypeTests.AbilityRequirement(game, id, (string)ability!);
        await game.Act("P1", new ActivateAbilityCommand(id, (string)skill["abilityId"]!, [], OptionalCosts: ["RECYCLE_RUNE:POWER-RUNE"]));
        Assert.Equal(grantedAt, Assert.Single(game.State.StackItems).TemporaryActivation!.Grant.GrantedTick);
        if (!animatedEquipment && !copyBeforeActivation) await CopyGold();
        Assert.True(game.State.CardObjects[id].IsExhausted);
        await game.ColdCheckpoint();
        await game.Top();
        Assert.False(game.State.CardObjects[id].IsExhausted);
        var countsAsEquipment = animatedEquipment || copyBeforeActivation;
        if (countsAsEquipment)
        {
            Assert.Equal("PROGRESS", Assert.Single(game.State.StackItems).SourceObjectId);
            await game.Top();
        }
        Assert.Empty(game.State.StackItems);
        Assert.Equal(power + (countsAsEquipment ? 1 : 0), game.State.CardObjects["PROGRESS"].Power);
        await game.ColdCheckpoint();
    }

    [Theory]
    [InlineData("SFD·088/221", P4ActivatedAbilityCatalog.RenataGlascDrawAbilityId)]
    [InlineData("SFD·088/221", P4ActivatedAbilityCatalog.RenataGlascScoreAbilityId)]
    [InlineData("UNL-160/219", P4ActivatedAbilityCatalog.FluftPoroWarhawkAbilityId)]
    public async Task ProgressIgnoresUnitSkillsWhenTheCopyRevertsToEquipmentInTheGraveyard(string face, string ability)
    {
        var state = Put(Create(), "PORO", "VEN·058", "P1", "BATTLEFIELD", "BF");
        state = Put(state, "MODEL", face, "P1", "BASE");
        state = Put(state, "PROGRESS", "SFD·075/221", "P1", "BASE");
        state = Put(state, "GLASSES", "VEN·137", "P1", "BASE");
        state = Put(state, "ATTACH", "SFD·011/221", "P1", "HAND");
        var game = new Driver(Put(state, "KILL", "SFD·163/221", "P1", "HAND"));
        await Attach(game, "ATTACH", "PORO", "MODEL");
        var source = game.State.CardObjects["PORO"];
        Assert.Equal(face, source.CardNo);
        Assert.DoesNotContain(CardObjectTags.EquipmentCard, source.Tags);
        var power = game.State.CardObjects["PROGRESS"].Power;
        await game.Act("P1", new ActivateAbilityCommand("PORO", ability, []));
        await game.Act("P1", new PlayCardCommand("KILL", "SFD·163/221", ["PORO", "ALLY"]));
        await game.Top();
        Assert.Contains("PORO", game.State.PlayerZones["P1"].Graveyard);
        var restored = game.State.CardObjects["PORO"];
        Assert.True(restored.ObjectGeneration > source.ObjectGeneration);
        Assert.Contains(CardObjectTags.EquipmentCard, restored.Tags);
        await game.ColdCheckpoint();

        var hand = game.State.PlayerZones["P1"].Hand.Count;
        await game.Top();
        if (ability == P4ActivatedAbilityCatalog.RenataGlascDrawAbilityId)
            Assert.Equal(hand + 1, game.State.PlayerZones["P1"].Hand.Count);
        else if (ability == P4ActivatedAbilityCatalog.RenataGlascScoreAbilityId)
            Assert.Equal(1, game.State.PlayerScores["P1"]);
        else
        {
            await game.PlaceTokensInBase();
            Assert.Equal(2, game.State.PlayerZones["P1"].Base.Count(id =>
                game.State.CardObjects[id].CardNo == P6TokenFactoryCatalog.WarhawkTokenCardNo));
        }
        Assert.Empty(game.State.StackItems);
        Assert.Equal(power, game.State.CardObjects["PROGRESS"].Power);
        await game.ColdCheckpoint();
    }

    [Fact]
    public async Task GrantedActivationResolvesEvenIfTheRobotSpendsItselfAsGoldInResponse()
    {
        var initial = await OriannaBoundLegendIntegrationTests.Initial("UNL-183/219");
        var game = await AnimatedEquipmentResponseTests.Position("GOLD", initial: Put(initial, "DOMINUS", "VEN·142", "P1", "HAND"));
        var robot = Robot(game);
        await game.Act("P1", new PlayCardCommand("DOMINUS", "VEN·142", [robot]));
        await game.Top();
        var grant = Assert.Single(game.Events(), e => e.Event.Kind == "TEMPORARY_ACTIVATED_ABILITY_GRANTED").Event.Payload["abilityId"];
        await Attach(game, "ATTACH", robot, Gold(game));
        await game.Act("P1", new ActivateAbilityCommand(robot, (string)grant!, [], OptionalCosts: ["RECYCLE_RUNE:POWER-RUNE"]));
        var gold = Assert.Single(P4ActivatedAbilityCatalog.GetAll(), a => P4ActivatedAbilityCatalog.IsGoldTokenResourceAbility(a.AbilityId)
            && P4ActivatedAbilityCatalog.IsSourceCardNoForAbility(a, game.State.CardObjects[robot].CardNo));
        await game.Act("P1", new ActivateAbilityCommand(robot, gold.AbilityId, []) {
            AbilityInstanceId = AnimatedTokenTypeTests.AbilityInstance(game, robot, gold.AbilityId) });
        Assert.False(game.State.CardObjects.ContainsKey(robot));
        Assert.NotNull(Assert.Single(game.State.StackItems).TemporaryActivation!.CeasedSource);
        await game.ColdCheckpoint();
        await game.Top();
        Assert.Empty(game.State.StackItems);
        await game.ColdCheckpoint();
    }

    private static string Gold(Driver game) => Assert.Single(game.State.CardObjects.Values, c => c.LegendEquipmentUnit is not null).ObjectId;
    private static string Robot(Driver game) => Assert.Single(game.State.CardObjects.Values,
        c => c.TokenFactoryCardNo is not null && c.LegendEquipmentUnit is null).ObjectId;

    [Fact]
    public async Task TheLastDefenderLosesItsRoleButItsBattleGrantStillHasAValidTargetHistory()
    {
        var game = await AnimatedEquipmentResponseTests.Position("GOLD", "OGN·279/298");
        var id = Robot(game);
        await game.Act("P1", new MoveUnitCommand(id, "BASE", "BATTLEFIELD:BF", []));
        await HostileTakeoverDelayedControlTests.ToMain(game);
        await game.Act("P1", new EndTurnCommand());
        Assert.Null(game.State.TypeChangesThisTurn);
        var score = game.State.PlayerScores.GetValueOrDefault("P2");
        await game.Act("P2", new MoveUnitCommand("ENEMY", "BASE", "BATTLEFIELD:BF", []));
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, [id]));
        await game.Top();
        Assert.True(game.State.CardObjects[id].IsDefending);
        if (game.State.FocusPlayerId == "P2") await game.Act("P2", new PassFocusCommand());
        await game.TapRunes("P1", ["EXTRA1", "EXTRA2"]);
        await Attach(game, "ATTACH", id, Gold(game));
        Assert.False(game.State.CardObjects[id].IsDefending);
        Assert.Empty(game.State.BattleState.DefenderObjectIds);
        await game.ColdCheckpoint();
        await HostileTakeoverDelayedControlTests.ToMain(game);
        Assert.False(game.State.BattleState.IsActive);
        Assert.False(game.State.BattlefieldStates["BF"].Contested);
        Assert.Equal("P2", game.State.BattlefieldStates["BF"].ControllerId);
        Assert.Equal("P2", game.State.CardObjects["BF"].ControllerId);
        Assert.Equal(score + 1, game.State.PlayerScores["P2"]);
        await game.ColdCheckpoint();
    }

    [Fact]
    public async Task AUnitThatRevertsKeepsItsDamageAndMovementInTheSameGeneration()
    {
        var game = await AnimatedEquipmentResponseTests.Position("GOLD");
        var id = Robot(game);
        await game.Act("P1", new MoveUnitCommand(id, "BASE", "BATTLEFIELD:OTHER", []));
        await game.Act("P1", new PlayCardCommand("STORM", "OGN·133/298", []));
        await game.Top();
        if (game.State.FocusPlayerId == "P2") await game.Act("P2", new PassFocusCommand());
        var original = game.State.CardObjects[id];
        Assert.True(original.Damage > 0 && original.MovementCountThisTurn > 0);
        await Attach(game, "ATTACH", id, Gold(game));
        Assert.DoesNotContain(CardObjectTags.UnitCard, game.State.CardObjects[id].Tags);
        await game.ColdCheckpoint();
        if (game.State.FocusPlayerId == "P2") await game.Act("P2", new PassFocusCommand());
        await Attach(game, "REATTACH", "ALLY", Gold(game));
        var restored = game.State.CardObjects[id];
        Assert.Contains(CardObjectTags.UnitCard, restored.Tags);
        Assert.Equal(original.ObjectGeneration, restored.ObjectGeneration);
        Assert.Equal(original.Damage, restored.Damage);
        Assert.Equal(original.MovementCountThisTurn, restored.MovementCountThisTurn);
        await game.ColdCheckpoint();
    }

    [Fact]
    public async Task TheLastBreathAndDepartureUseTheLastHousecleaningAnswer()
    {
        var state = Put(Create(), "SENTRY", "OGN·096/298", "P2", "BASE");
        state = Put(state, "MIRROR", "UNL-200/219", "P1", "HAND");
        state = Put(state, "SWEEP", "OGN·209/298", "P1", "HAND");
        var game = new Driver(state);
        await game.Act("P1", new PlayCardCommand("MIRROR", "UNL-200/219", ["SENTRY"]));
        await game.Top();
        await game.Top();
        var image = Assert.Single(game.State.CardObjects.Values,
            c => c.TokenFactoryCardNo == P6TokenFactoryCatalog.ImageTokenCardNo).ObjectId;
        await game.Act("P1", new PlayCardCommand("SWEEP", "OGN·209/298", []));
        await game.Top();
        await HousecleaningChoiceTests.Choose(game, "P1", image);
        await game.ColdCheckpoint();
        await HousecleaningChoiceTests.Choose(game, "P2", "ENEMY");
        Assert.Equal(game.State.Tick, game.State.DepartedTokensThisTurn![image].DepartedTick);
        var skill = Assert.Single(game.State.StackItems);
        Assert.Equal(image, skill.SourceObjectId);
        Assert.Equal(game.State.Tick, skill.LastBreathDraw!.CreatedAtTick);
        Assert.StartsWith($"ordered-TRIGGER-death-{game.State.Tick - 1}-", skill.StackItemId);
        await game.ColdCheckpoint();
        var hand = game.State.PlayerZones["P1"].Hand.Count;
        await game.Top();
        Assert.Equal(hand + 1, game.State.PlayerZones["P1"].Hand.Count);
        await game.ColdCheckpoint();
    }

    [Fact]
    public async Task AResumedRobotsOldMoveSurvivesAnotherObjectsFirstLedgerEntry()
    {
        var game = await AnimatedEquipmentResponseTests.Position("GOLD", extraGlasses: true);
        var id = Robot(game);
        await game.Act("P1", new MoveUnitCommand(id, "BASE", "BATTLEFIELD:OTHER", []));
        await Attach(game, "ATTACH", id, Gold(game));
        await HostileTakeoverDelayedControlTests.ToMain(game);
        await game.ColdCheckpoint();
        var old = game.State with { TypeChangesThisTurn = null };
        var resumed = new Driver(Assert.IsType<MatchState>(ResumedMatchState.In("NEW-ROOM", old)));
        await Attach(resumed, "REATTACH", "ALLY", Gold(game), "OTHER-GLASSES");
        Assert.Equal("ALLY", Assert.Single(resumed.State.TypeChangesThisTurn!).ObjectId);
        Assert.True(resumed.State.CardObjects[id].MovementCountThisTurn > 0);
        await resumed.ColdCheckpoint();
    }
}
