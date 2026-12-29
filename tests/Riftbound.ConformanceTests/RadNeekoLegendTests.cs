using System.Text.Json;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

public sealed class RadNeekoLegendTests
{
    private const string Neeko = "RAD·167/167";
    private const string Viktor = "OGN·265/298";
    private const string Darius = "OGN·253/298";

    [Fact]
    public async Task AQueuedMovementOutlivesItsRealBoundLegendAndMovesTheOriginalTarget()
    {
        var setup = await Position("FND-259/298");
        var initial = setup.State with { CardObjects = new Dictionary<string, CardObjectState>(setup.State.CardObjects) {
            ["TARGET"] = OfficialGarenConquestBattlefieldCountTests.Printed("TARGET", "OGN·219/298", "P1") } };
        initial = LocalDestructionRecallTests.At(initial, "TARGET", "P1", "BASE");
        var game = new Driver(initial) { RecoverAfterEveryCommand = false };
        await Play(game, "NEEKO"); await game.Top();
        var legend = Assert.Single(game.State.PlayerZones["P1"].LegendZone);
        await game.Act("P1", new LegendActCommand(legend, LegendActionAbilityCatalog.YasuoLegendAbilityId,
            ["TARGET"], ["SPEND_MANA:2"]));
        var choice = game.State.PendingRuleChoice!.Request;
        var destination = choice.Options[0].Id;
        await game.Act("P1", new PayCostCommand(choice.Id, "RULE_REPLACEMENT", [destination]));
        Assert.NotNull(Assert.Single(game.State.StackItems).LegendFieldEffect);
        await game.Act("P1", new PlayCardCommand("RETURN", "OGN·104/298", ["NEEKO"]));
        await game.Top(); Assert.False(game.State.CardObjects.ContainsKey(legend));
        Assert.Contains("TARGET", game.State.PlayerZones["P1"].Base);
        await game.ColdCheckpoint(); await game.Top();
        Assert.Equal(destination[12..], game.State.ObjectLocations["TARGET"].BattlefieldObjectId);
        await game.ColdCheckpoint(); await game.Replay();
    }

    [Fact]
    public async Task AQueuedExperienceDrawOutlivesTheRealBoundLegendAfterNeekoReturns()
    {
        var setup = await Position("UNL-203/219");
        var game = new Driver(setup.State with {
            PlayerExperience = new Dictionary<string, int>(setup.State.PlayerExperience) { ["P1"] = 3 } })
            { RecoverAfterEveryCommand = false };
        await Play(game, "NEEKO"); await game.Top();
        var legend = Assert.Single(game.State.PlayerZones["P1"].LegendZone);
        await game.Act("P1", new LegendActCommand(legend, LegendActionAbilityCatalog.PoppyLegendAbilityId,
            [], ["SPEND_EXPERIENCE:3"]));
        Assert.Equal(0, game.State.PlayerExperience["P1"]);
        Assert.NotNull(Assert.Single(game.State.StackItems).LegendDiscardDraw);
        await game.Act("P1", new PlayCardCommand("RETURN", "OGN·104/298", ["NEEKO"]));
        await game.Top(); Assert.Empty(game.State.PlayerZones["P1"].LegendZone);
        Assert.False(game.State.CardObjects.ContainsKey(legend));
        var hand = game.State.PlayerZones["P1"].Hand.Count;
        await game.ColdCheckpoint(); await game.Top();
        Assert.Equal(hand + 1, game.State.PlayerZones["P1"].Hand.Count);
        await game.ColdCheckpoint(); await game.Replay();
    }

    [Fact]
    public async Task RegisteredLegendsRemainPrivateUntilTheResolutionDecisionAndEnterAsRealActiveCards()
    {
        var game = await Position(Viktor, Darius);
        await Play(game, "NEEKO");
        Assert.Empty(game.State.PlayerZones["P1"].LegendZone);
        Assert.Null(game.State.PendingRuleChoice);
        await game.Top();
        var choice = Assert.IsType<RuleChoiceContinuation>(game.State.PendingRuleChoice).Request;
        Assert.Equal("REGISTERED_LEGEND_SELECTION", choice.Kind);
        Assert.Equal(new[] { Viktor, Darius }, choice.Options.Select(option => option.Id));
        Assert.DoesNotContain(game.PromptFor("P2").Candidates!, candidate => candidate.Action == CommandTypes.PayCost && candidate.Enabled);
        var views = ResolutionResult.BuildSnapshots(game.State);
        foreach (var no in new[] { Viktor, Darius })
        {
            Assert.Contains(no, Strings(JsonSerializer.SerializeToElement(game.PromptFor("P1"))));
            Assert.DoesNotContain(no, Strings(JsonSerializer.SerializeToElement(views["P2"])));
            Assert.DoesNotContain(no, Strings(JsonSerializer.SerializeToElement(game.PromptFor("P2"))));
            var spectator = MatchReplayRedactor.BuildSpectatorFrame(game.State.RoomId, game.State.Tick,
                game.Events().Last().Sequence, [], game.State);
            Assert.DoesNotContain(no, Strings(JsonSerializer.SerializeToElement(spectator)));
        }
        var leaked = MatchReplayRedactor.BuildSpectatorFrame(game.State.RoomId, game.State.Tick,
            game.Events().Last().Sequence, [], game.State);
        var leakedPayment = Assert.IsType<Dictionary<string, object?>>(leaked.SpectatorSnapshot.Timing["pendingPayment"]);
        leakedPayment["paymentChoices"] = new[] { Viktor };
        Assert.NotEmpty(HistoryErrors(game, game.State, leaked));
        var sequence = game.Events().Last().Sequence;
        var prompts = ResolutionResult.BuildPrompts(game.State);
        var recoveredViews = game.State.Seats.Keys.ToDictionary(player => player, player => new RecoveredPlayerView(player,
            game.State.Tick, sequence, views[player], game.State.Tick, sequence, prompts[player]));
        var cleanSpectator = MatchReplayRedactor.BuildSpectatorFrame(game.State.RoomId, game.State.Tick, sequence, [], game.State);
        Assert.Empty(MatchRecoveryValidator.Validate(game.State.RoomId, sequence, game.Commands(), game.Events(),
            recoveredViews, game.State, game.State.Tick, cleanSpectator));
        var opponentPayment = Assert.IsType<Dictionary<string, object?>>(views["P2"].Timing["pendingPayment"]);
        foreach (var key in new[] { "paymentChoices", "paymentResourceActions" })
        {
            var original = opponentPayment[key]; opponentPayment[key] = new[] { Viktor };
            Assert.Contains(MatchRecoveryValidator.Validate(game.State.RoomId, sequence, game.Commands(), game.Events(),
                recoveredViews, game.State, game.State.Tick, cleanSpectator),
                error => error.Contains("private resolution choice exposes", StringComparison.Ordinal));
            opponentPayment[key] = original;
        }
        await game.ColdCheckpoint();
        await game.Act("P1", new PayCostCommand(choice.Id, "RULE_REPLACEMENT", [Viktor]));
        var id = Assert.Single(game.State.PlayerZones["P1"].LegendZone);
        var legend = game.State.CardObjects[id];
        Assert.Equal(Viktor, legend.CardNo);
        Assert.False(legend.IsExhausted); Assert.Null(legend.TokenFactoryCardNo);
        Assert.Contains("CARD_TYPE:LEGEND", legend.Tags);
        Assert.Equal("LEGEND", game.State.ObjectLocations[id].Zone);
        Assert.All(ResolutionResult.BuildSnapshots(game.State).Values,
            snapshot => Assert.Contains(Viktor, Strings(JsonSerializer.SerializeToElement(snapshot))));
        Assert.DoesNotContain(game.Events(), ev => ev.Event.Kind == "TARGETS_CONFIRMED");
        await game.ColdCheckpoint(); await game.Replay();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task ZeroOrOneAvailableLegendNeedsNoAdditionalDecision(int count)
    {
        var game = await Position(count == 0 ? [] : [Viktor]);
        await Play(game, "NEEKO"); await game.Top();
        Assert.Null(game.State.PendingRuleChoice);
        Assert.Equal(count, game.State.PlayerZones["P1"].LegendZone.Count);
        await game.Replay();
    }

    [Fact]
    public async Task MultipleNeekosShareThePoolAndCannotCreateTheSameRegisteredLegendTwice()
    {
        var game = await Position(Viktor, Darius);
        await Play(game, "NEEKO"); await game.Top();
        var choice = game.State.PendingRuleChoice!.Request;
        await game.Act("P1", new PayCostCommand(choice.Id, "RULE_REPLACEMENT", [Darius]));
        await Play(game, "SECOND"); await game.Top();
        Assert.Null(game.State.PendingRuleChoice);
        Assert.Equal(2, game.State.PlayerZones["P1"].LegendZone.Count);
        Assert.Equal(new[] { Darius, Viktor }.Order(), game.State.PlayerZones["P1"].LegendZone
            .Select(id => game.State.CardObjects[id].CardNo).Order());
        await Play(game, "THIRD"); await game.Top();
        Assert.Equal(2, game.State.PlayerZones["P1"].LegendZone.Count);
        await game.Replay();
    }

    [Fact]
    public async Task ReturningTheSourceBeforeItsPlaySkillResolvesDoesNotCreateALegend()
    {
        var game = await Position(Viktor);
        await Play(game, "NEEKO");
        await game.Act("P1", new PlayCardCommand("RETURN", "OGN·104/298", ["NEEKO"]));
        await game.Top(); await game.Top();
        Assert.Contains("NEEKO", game.State.PlayerZones["P1"].Hand);
        Assert.Empty(game.State.PlayerZones["P1"].LegendZone);
        Assert.Null(game.State.BoundLegends);
        await game.Replay();
    }

    [Fact]
    public async Task SourceDepartureCompletelyRemovesTheLegendAndReentryCreatesANewObject()
    {
        var game = await Position(Viktor);
        await Play(game, "NEEKO"); await game.Top();
        var original = Assert.Single(game.State.PlayerZones["P1"].LegendZone);
        var generation = game.State.CardObjects["NEEKO"].ObjectGeneration;
        await game.Act("P1", new PlayCardCommand("RETURN", "OGN·104/298", ["NEEKO"])); await game.Top();
        Assert.Empty(game.State.PlayerZones["P1"].LegendZone);
        Assert.False(game.State.CardObjects.ContainsKey(original));
        Assert.False(game.State.ObjectLocations.ContainsKey(original));
        Assert.DoesNotContain(original, JsonSerializer.Serialize(game.State.PlayerZones), StringComparison.Ordinal);
        Assert.NotNull(Assert.Single(game.State.BoundLegends!).DepartedAtTick);
        await game.ColdCheckpoint();
        await Play(game, "NEEKO"); await game.Top();
        var current = Assert.Single(game.State.PlayerZones["P1"].LegendZone);
        Assert.NotEqual(original, current);
        Assert.True(game.State.CardObjects["NEEKO"].ObjectGeneration > generation);
        Assert.Equal(Viktor, game.State.CardObjects[current].CardNo);
        Assert.Equal(2, game.State.BoundLegends!.Count);
        await game.ColdCheckpoint(); await game.Replay();
    }

    [Fact]
    public async Task ASecondNeekoMaySelectTheSameRegisteredLegendAfterTheFirstNeekoIsDestroyed()
    {
        var initial = AttackDamageDistributionTests.Spell((await Position(Viktor, Darius)).State,
            "KILL", "OGN·229/298", "P1");
        var game = new Driver(initial) { RecoverAfterEveryCommand = false };
        await Play(game, "NEEKO"); await game.Top();
        var firstChoice = Assert.IsType<RuleChoiceContinuation>(game.State.PendingRuleChoice).Request;
        await game.Act("P1", new PayCostCommand(firstChoice.Id, "RULE_REPLACEMENT", [Viktor]));
        var original = Assert.Single(game.State.PlayerZones["P1"].LegendZone);
        var originalBinding = Assert.Single(game.State.BoundLegends!);
        Assert.Equal(Viktor, game.State.CardObjects[original].CardNo);
        await game.ColdCheckpoint();
        await game.Act("P1", new PlayCardCommand("KILL", "OGN·229/298", ["NEEKO"]));
        await game.Top();
        Assert.Contains("NEEKO", game.State.PlayerZones["P1"].Graveyard);
        Assert.Empty(game.State.PlayerZones["P1"].LegendZone);
        Assert.False(game.State.CardObjects.ContainsKey(original));
        Assert.False(game.State.ObjectLocations.ContainsKey(original));
        Assert.NotNull(Assert.Single(game.State.BoundLegends!).DepartedAtTick);
        await game.ColdCheckpoint();
        await Play(game, "SECOND"); await game.Top();
        var choice = Assert.IsType<RuleChoiceContinuation>(game.State.PendingRuleChoice).Request;
        Assert.Equal("REGISTERED_LEGEND_SELECTION", choice.Kind);
        Assert.NotEqual(firstChoice.Id, choice.Id);
        Assert.Equal(new[] { Viktor, Darius }, choice.Options.Select(option => option.Id));
        var selection = new PayCostCommand(choice.Id, "RULE_REPLACEMENT", [Viktor]);
        var hash = MatchStateHasher.Hash(game.State);
        var rejected = await new CoreRuleEngine().ResolveAsync(game.State,
            new("neeko-faq-wrong-player", "P2", CommandTypes.PayCost), selection, default);
        Assert.False(rejected.Accepted);
        Assert.Empty(rejected.Events);
        Assert.Equal(hash, MatchStateHasher.Hash(rejected.State));
        await game.ColdCheckpoint();
        await game.Act("P1", selection);
        var current = Assert.Single(game.State.PlayerZones["P1"].LegendZone);
        Assert.NotEqual(original, current);
        Assert.Equal(Viktor, game.State.CardObjects[current].CardNo);
        Assert.False(game.State.CardObjects[current].IsExhausted);
        Assert.Equal(2, game.State.BoundLegends!.Count);
        Assert.Equal(originalBinding.Source, Assert.Single(game.State.BoundLegends!, b => b.LegendObjectId == original).Source);
        var currentBinding = Assert.Single(game.State.BoundLegends!, b => b.LegendObjectId == current);
        Assert.Equal(new ObjectBinding("SECOND", game.State.CardObjects["SECOND"].ObjectGeneration), currentBinding.Source);
        Assert.Null(currentBinding.DepartedAtTick);
        Assert.Null(game.State.PendingRuleChoice);
        Assert.Null(game.State.PendingPayment);
        Assert.Empty(game.State.StackItems);
        await game.ColdCheckpoint(); await game.Replay();
    }

    [Fact]
    public async Task ARealLegendAbilityAlreadyOnTheChainResolvesAfterItsLegendCeasesToExist()
    {
        var game = await Position(Viktor);
        await Play(game, "NEEKO"); await game.Top();
        var legend = Assert.Single(game.State.PlayerZones["P1"].LegendZone);
        await game.Act("P1", new LegendActCommand(legend, LegendActionAbilityCatalog.ViktorLegendAbilityId, [], ["SPEND_MANA:1"]));
        await game.Act("P1", new PlayCardCommand("RETURN", "OGN·104/298", ["NEEKO"])); await game.Top();
        Assert.False(game.State.CardObjects.ContainsKey(legend));
        Assert.Equal(legend, Assert.Single(game.State.StackItems).SourceObjectId);
        var item = game.State.StackItems.Single();
        Assert.Contains(HistoryErrors(game, game.State with { StackItems = [item with { StackItemId = item.StackItemId + "-invented" }] }),
            error => error.Contains("accepted activation receipt", StringComparison.Ordinal));
        await game.ColdCheckpoint(); await game.Top();
        Assert.Single(game.Events(), ev => ev.Event.Kind == "UNIT_TOKEN_CREATED");
        Assert.Empty(game.State.PlayerZones["P1"].LegendZone);
        await game.ColdCheckpoint(); await game.Replay();
    }

    [Theory]
    [InlineData("SFD·203/221")]
    [InlineData("RAD·141/167")]
    public async Task PaidTokenCreationUsesTheDepartedLegendAndItsOriginalController(string no)
    {
        var gold = no == "SFD·203/221";
        var state = (await Position(no)).State;
        // 回收需要印刷特性，征服局面只给了符文类型。休眠符文仍可回收（164.2.b）。
        if (gold) state = state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            ["RUNE"] = OfficialGarenConquestBattlefieldCountTests.Printed("RUNE", "OGN·007/298", "P1") with { IsExhausted = true } } };
        var game = new Driver(state);
        await Play(game, "NEEKO"); await game.Top();
        var legend = Assert.Single(game.State.PlayerZones["P1"].LegendZone);
        if (gold)
        {
            await game.Act("P1", new RecycleRuneCommand("RUNE"));
            var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
            await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, [legend]));
        }
        else
            await game.Act("P1", new LegendActCommand(legend, LegendActionAbilityCatalog.ZiggsLegendAbilityId,
                ["BF"], ["SPEND_MANA:1"]));
        Assert.True(game.State.CardObjects[legend].IsExhausted);
        await ReturnBeforeLegendResolves(game, legend);
        var item = Assert.Single(game.State.StackItems);
        var changed = item.SivirRuneRecycle is { } paid
            ? item with { SivirRuneRecycle = paid with { SourceGeneration = 1 } }
            : item with { LegendUnitEffect = item.LegendUnitEffect! with { SourceGeneration = 1 } };
        Assert.NotEmpty(MatchRecoveryValidator.ValidateComponentStateAndViews(game.State with { StackItems = [changed] }));
        await game.Top();
        var token = Assert.Single(game.State.CardObjects.Values, c => c.TokenFactoryCardNo == (gold ? "SFD·T03" : "RAD·T02"));
        Assert.Equal("P1", token.ControllerId);
        Assert.Equal(gold, token.IsExhausted);
        Assert.Equal(gold ? new ObjectLocationState("P1", "BASE") : new ObjectLocationState("P1", "BATTLEFIELD", "BF"),
            game.State.ObjectLocations[token.ObjectId]);
        await game.Replay();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DepartedLegendCannotEmpowerItselfButItsPaidNextUnitGrantSurvives(bool duringEmpower)
    {
        var state = RadGearTestPosition.Put((await Position("RAD·139/167")).State, "ATTENDANT", "SFD·039/221", "P1", "HAND");
        var game = new Driver(RadGearTestPosition.Put(state, "FOLLOW", "SFD·143/221", "P1", "HAND"));
        await Play(game, "NEEKO"); await game.Top();
        var legend = Assert.Single(game.State.PlayerZones["P1"].LegendZone);
        await game.Act("P1", new ActivateAbilityCommand(legend, "EMPOWER:0:0", []));
        if (!duringEmpower)
        {
            await game.Top();
            await game.Act("P1", new PlayCardCommand("ATTENDANT", "SFD·039/221", [legend], Mode: "READY_LEGEND", Destination: "BASE"));
            while (game.State.StackItems.Count > 0) await game.Top();
            await game.Act("P1", new LegendActCommand(legend, LegendActionAbilityCatalog.TimeAssassinLegendAbilityId, [], []));
        }
        await ReturnBeforeLegendResolves(game, legend);
        await game.Top();
        Assert.Empty(game.State.PlayerZones["P1"].LegendZone);
        if (!duringEmpower)
        {
            Assert.Equal(legend, Assert.Single(CoreRuleEngine.TimeAssassinNextUnitReductions(game.State, "P1")).Source.ObjectId);
            await game.PlayQuoted("P1", new PlayCardCommand("FOLLOW", "SFD·143/221", [], Destination: "BASE"));
            Assert.Contains(game.State.CardObjects["FOLLOW"].UntilEndOfTurnEffects,
                e => e.StartsWith(CoreRuleEngine.TimeAssassinDestructionPrefix, StringComparison.Ordinal));
        }
        Assert.Empty(CoreRuleEngine.TimeAssassinNextUnitReductions(game.State, "P1"));
        await game.Replay();
    }

    [Fact]
    public async Task ADefendersDepartedLegendStillWeakensTheOriginalAttacker()
    {
        var state = RadGearTestPosition.Put((await Position("OGN·255/298")).State, "DEFENDER", "OGN·219/298", "P1", "BATTLEFIELD", "BF");
        state = RadGearTestPosition.Put(state, "ATTACKER", "OGN·219/298", "P2", "BASE");
        state = RadGearTestPosition.Put(state, "FUND", "OGN·007/298", "P1", "BASE");
        state = RadGearTestPosition.Put(state, "OPPONENT-DRAW", "OGN·219/298", "P2", "MAIN_DECK");
        var game = new Driver(state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            ["BF"] = state.CardObjects["BF"] with { ControllerId = "P1" } } });
        await Play(game, "NEEKO"); await game.Top();
        var legend = Assert.Single(game.State.PlayerZones["P1"].LegendZone);
        await game.Act("P1", new EndTurnCommand());
        await game.Act("P2", new MoveUnitCommand("ATTACKER", "BASE", "BATTLEFIELD:BF", []));
        if (game.State.PriorityPlayerId == "P2") await game.Act("P2", new PassPriorityCommand());
        await ReturnBeforeLegendResolves(game, legend, ["TAP_RUNE:FUND"]);
        await game.Top();
        Assert.Equal(3, game.State.CardObjects["ATTACKER"].Power);
        await game.Replay();
    }

    [Theory]
    [InlineData("SFD·205/221")]
    [InlineData("OGN·249/298")]
    public async Task APaidRuneCallSurvivesTheDepartureOfTheLegendInItsMightFrame(string no)
    {
        // 择日再战先为回手单位的所属者召一枚，已确认的传奇技能再召第二枚。
        var state = RadGearTestPosition.Put((await Position(no)).State, "SPELL-RUNE", "UNL-R06", "P1", "RUNE_DECK");
        state = RadGearTestPosition.Put(state, "LEGEND-RUNE", "UNL-R06", "P1", "RUNE_DECK");
        var transition = no == "SFD·205/221";
        var game = new Driver(transition ? AttackDamageDistributionTests.Spell(state, "BOOST", "SFD·034/221", "P1")
            : RadGearTestPosition.Put(state, "BIG", "OGN·049/298", "P1", "HAND"));
        await Play(game, "NEEKO"); await game.Top();
        var legend = Assert.Single(game.State.PlayerZones["P1"].LegendZone);
        if (transition)
        {
            await game.Act("P1", new PlayCardCommand("BOOST", "SFD·034/221", ["UNIT"]));
            await game.Top();
        }
        else await game.Act("P1", new PlayCardCommand("BIG", "OGN·049/298", [], Destination: "BASE"));
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, [legend]));
        Assert.True(game.State.CardObjects[legend].IsExhausted);
        await ReturnBeforeLegendResolves(game, legend);
        CheckCall(Assert.Single(game.Events(), e => e.Event.Kind == "RUNES_CALLED").Event, "RETURN", "SPELL-RUNE");
        Assert.Equal("LEGEND-RUNE", Assert.Single(game.State.PlayerZones["P1"].RuneDeck));
        await game.Top();
        Assert.Empty(game.State.PlayerZones["P1"].RuneDeck);
        Assert.Collection(game.Events().Where(e => e.Event.Kind == "RUNES_CALLED"),
            first => CheckCall(first.Event, "RETURN", "SPELL-RUNE"),
            second => CheckCall(second.Event, legend, "LEGEND-RUNE"));
        await game.Replay();

        void CheckCall(GameEvent call, string source, string rune)
        {
            Assert.Equal(source, call.Payload["sourceObjectId"]);
            Assert.Equal(rune, Assert.Single(Assert.IsAssignableFrom<IReadOnlyList<string>>(call.Payload["runeObjectIds"])));
            Assert.Contains(rune, game.State.PlayerZones["P1"].Base);
            Assert.True(game.State.CardObjects[rune].IsExhausted);
        }
    }

    [Theory]
    [InlineData("BOMB")]
    [InlineData("EMPOWER")]
    [InlineData("DISCOUNT")]
    public async Task AConfirmedBorrowedAbilityKeepsItsDepartedLegendDonor(string action)
    {
        var state = RadGearTestPosition.Put((await Position(action == "BOMB" ? "RAD·141/167" : "RAD·139/167")).State,
            "HOST", "OGN·111/298", "P1", "BASE");
        if (action == "DISCOUNT")
            state = RadGearTestPosition.Put(state, "FOLLOW", "SFD·143/221", "P1", "HAND");
        var game = new Driver(state);
        await Play(game, "NEEKO"); await game.Top();
        var legend = Assert.Single(game.State.PlayerZones["P1"].LegendZone);
        if (action != "BOMB")
        {
            var row = Assert.Single(CommonCostTests.Requirements(game), r => Equals(r["sourceObjectId"], "HOST")
                && r["abilityId"] is string id && id.StartsWith("EMPOWER:", StringComparison.Ordinal));
            await game.Act("P1", new ActivateAbilityCommand("HOST", (string)row["abilityId"]!, []));
            if (action == "DISCOUNT")
            {
                await game.Top();
                await game.Act("P1", new PlayCardCommand("READY", "UNL-009/219", ["HOST"]));
                await game.Top();
            }
        }
        if (action != "EMPOWER")
        {
            var id = VenBorrowedDependentAbilityFaqTests.TemplateId(game.State, action == "BOMB" ? "炸弹装备指示物" : "下一名单位费用减少");
            await game.Act("P1", new ActivateAbilityCommand("HOST", id, action == "BOMB" ? ["BF"] : []));
        }
        Assert.True(game.State.CardObjects["HOST"].IsExhausted);
        await game.Act("P1", new PlayCardCommand("RETURN", "OGN·104/298", ["NEEKO"]));
        await game.Top();
        Assert.False(game.State.CardObjects.ContainsKey(legend));
        var skill = Assert.Single(game.State.StackItems);
        Assert.Equal("HOST", skill.SourceObjectId);
        if (skill.BorrowedExhaust is { } borrowed)
        {
            var wrongDonor = borrowed.Donor with { Object = new(legend, 1) };
            var invalid = skill with { BorrowedExhaust = borrowed with { Donor = wrongDonor } };
            Assert.Contains("invalid captured borrowed skill",
                MatchRecoveryValidator.ValidateComponentStateAndViews(game.State with { StackItems = [invalid] }));
        }
        await game.Top();
        if (action == "BOMB")
        {
            var bomb = Assert.Single(game.State.CardObjects.Values, c => c.TokenFactoryCardNo == P6TokenFactoryCatalog.BombTokenCardNo);
            Assert.Equal(new ObjectLocationState("P1", "BATTLEFIELD", "BF"), game.State.ObjectLocations[bomb.ObjectId]);
        }
        else if (action == "EMPOWER") Assert.True(game.State.CardObjects["HOST"].IsEmpowered);
        else
        {
            Assert.Equal("HOST", Assert.Single(CoreRuleEngine.TimeAssassinNextUnitReductions(game.State, "P1")).Source.ObjectId);
            await game.PlayQuoted("P1", new("FOLLOW", "SFD·143/221", [], Destination: "BASE"));
            Assert.Contains(game.State.CardObjects["FOLLOW"].UntilEndOfTurnEffects,
                e => e.StartsWith(CoreRuleEngine.TimeAssassinDestructionPrefix, StringComparison.Ordinal));
        }
        await game.Replay();
    }

    [Fact]
    public async Task EmpoweringABoundLegendKeepsTheObserversTriggerAfterTheObservedLegendLeaves()
    {
        var game = new Driver((await Position("RAD·139/167", "VEN·151")).State);
        await Play(game, "NEEKO"); await game.Top();
        var request = game.State.PendingRuleChoice!.Request;
        await game.Act("P1", new PayCostCommand(request.Id, "RULE_REPLACEMENT", ["RAD·139/167"]));
        var legend = Assert.Single(game.State.PlayerZones["P1"].LegendZone);
        await Play(game, "SECOND"); await game.Top();
        var mirror = Assert.Single(game.State.PlayerZones["P1"].LegendZone, id => id != legend);
        await game.Act("P1", new ActivateAbilityCommand(legend, "EMPOWER:0:0", []));
        await game.Top();
        Assert.True(game.State.CardObjects[legend].IsEmpowered);
        Assert.Equal(legend, Assert.Single(game.State.StackItems).EmpowerOtherObserver!.Observed.ObjectId);
        await game.Act("P1", new PlayCardCommand("RETURN", "OGN·104/298", ["NEEKO"]));
        await game.Top();
        Assert.False(game.State.CardObjects.ContainsKey(legend));
        Assert.False(game.State.CardObjects[mirror].IsEmpowered);
        var observer = Assert.Single(game.State.StackItems);
        var wrongGeneration = observer with {
            EmpowerOtherObserver = observer.EmpowerOtherObserver! with { Observed = new(legend, 1) } };
        Assert.Contains("invalid empower observer stack",
            MatchRecoveryValidator.ValidateComponentStateAndViews(game.State with { StackItems = [wrongGeneration] }));
        await game.Top();
        Assert.True(game.State.CardObjects[mirror].IsEmpowered);
        await game.Replay();
    }

    [Fact]
    public async Task EndOfTurnRuneTargetsSurviveTheDepartureOfTheirBoundLegend()
    {
        var state = RadGearTestPosition.Put((await Position("OGS·017/024")).State, "OPPONENT-DRAW", "OGN·219/298", "P2", "MAIN_DECK");
        var cards = state.CardObjects.ToDictionary();
        foreach (var id in new[] { "RUNE", "RUNE2" })
            cards[id] = OfficialGarenConquestBattlefieldCountTests.Printed(id, "OGN·007/298", "P1") with { IsExhausted = true };
        var game = new Driver(state with { CardObjects = cards });
        await Play(game, "NEEKO"); await game.Top();
        var legend = Assert.Single(game.State.PlayerZones["P1"].LegendZone);
        await game.Act("P1", new EndTurnCommand());
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["RUNE"]));
        await ReturnBeforeLegendResolves(game, legend);
        await game.Top();
        Assert.False(game.State.CardObjects["RUNE"].IsExhausted);
        Assert.True(game.State.CardObjects["RUNE2"].IsExhausted);
        Assert.Single(game.Events(), e => e.Event.Kind == "RUNE_READIED"
            && Equals(e.Event.Payload.GetValueOrDefault("sourceObjectId"), legend));
        await game.Replay();
    }


    private static async Task ReturnBeforeLegendResolves(Driver game, string legend, string[]? costs = null)
    {
        await game.Act("P1", new PlayCardCommand("RETURN", "OGN·104/298", ["NEEKO"], OptionalCosts: costs));
        await game.Top();
        Assert.False(game.State.CardObjects.ContainsKey(legend));
        var skill = Assert.Single(game.State.StackItems);
        Assert.Equal(legend, skill.SourceObjectId);
        Assert.Equal("P1", skill.ControllerId);
        Assert.Contains(HistoryErrors(game, game.State with { StackItems = [skill with { StackItemId = skill.StackItemId + "-invented" }] }),
            error => error.Contains("accepted activation receipt", StringComparison.Ordinal));
    }

    [Fact]
    public async Task CounterKeepsRengarAsItsSourceAfterNeekoReturns()
    {
        var position = (await Position("UNL-183/219")).State;
        position = RadGearTestPosition.Put(position, "RECRUIT", "OGN·012/298", "P1", "HAND");
        position = RadGearTestPosition.Put(position, "FOE", "OGN·219/298", "P2", "BASE");
        var game = new Driver(RadGearTestPosition.Put(position, "COUNTER", "SFD·045/221", "P2", "HAND"));
        await Play(game, "NEEKO"); await game.Top();
        var legend = Assert.Single(game.State.PlayerZones["P1"].LegendZone);
        await game.Act("P1", new PlayCardCommand("RECRUIT", "OGN·012/298", []));
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["FOE"]));
        var ability = Assert.Single(game.State.StackItems);
        Assert.Equal(legend, ability.SourceObjectId);
        if (game.State.PriorityPlayerId == "P1") await game.Act("P1", new PassPriorityCommand());
        await game.PlayQuoted("P2", new("COUNTER", "SFD·045/221", [ability.StackItemId]));
        await game.Act("P2", new PassPriorityCommand());
        await game.Act("P1", new PlayCardCommand("RETURN", "OGN·104/298", ["NEEKO"]));
        await game.Top();
        Assert.False(game.State.CardObjects.ContainsKey(legend));
        Assert.Equal(legend, game.State.StackItems[^1].TargetStackSources![ability.StackItemId]);
        await game.Top();
        Assert.Empty(game.State.StackItems);
        Assert.Equal(position.CardObjects["FOE"].Power, game.State.CardObjects["FOE"].Power);
        await game.Replay();
    }

    [Fact]
    public async Task APassiveLegendTriggerSurvivesItsDepartureAndCannotBorrowAnInventedReceipt()
    {
        var position = (await Position("UNL-183/219")).State;
        var game = new Driver(position with {
            CardObjects = new Dictionary<string, CardObjectState>(position.CardObjects) {
                ["RECRUIT"] = OfficialGarenConquestBattlefieldCountTests.Printed("RECRUIT", "OGN·012/298", "P1") },
            PlayerZones = position.PlayerZones.ToDictionary(pair => pair.Key, pair => pair.Key == "P1"
                ? pair.Value with { Hand = [..pair.Value.Hand, "RECRUIT"] } : pair.Value),
            ObjectLocations = new Dictionary<string, ObjectLocationState>(position.ObjectLocations) {
                ["RECRUIT"] = new("P1", "HAND") }
        }) { RecoverAfterEveryCommand = false };
        await Play(game, "NEEKO"); await game.Top();
        var legend = Assert.Single(game.State.PlayerZones["P1"].LegendZone);
        await game.Act("P1", new PlayCardCommand("RECRUIT", "OGN·012/298", []));
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Equal(legend, choice.SourceObjectId);
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["UNIT"]));
        var power = game.State.CardObjects["UNIT"].Power;
        await game.Act("P1", new PlayCardCommand("RETURN", "OGN·104/298", ["NEEKO"])); await game.Top();
        Assert.False(game.State.CardObjects.ContainsKey(legend));
        var item = Assert.Single(game.State.StackItems);
        Assert.Equal(legend, item.SourceObjectId);
        foreach (var context in new[] {
            item.UnitPlayMight! with { SourceGeneration = 1 },
            item.UnitPlayMight! with { CapturedTick = game.State.Tick + 1 } })
            Assert.NotEmpty(OfficialInsightAndSpellLockTests.Errors(game.State with {
                StackItems = [item with { UnitPlayMight = context }] }));
        Assert.Contains(HistoryErrors(game, game.State with {
            StackItems = [item with { StackItemId = item.StackItemId + "-invented" }] }),
            error => error.Contains("accepted activation receipt", StringComparison.Ordinal));
        await game.ColdCheckpoint(); await game.Top();
        Assert.Equal(power + 1, game.State.CardObjects["UNIT"].Power);
        var unit = game.State.CardObjects["UNIT"];
        var modifier = Assert.Single(unit.UntilEndOfTurnPowerModifiers);
        foreach (var forged in new[] { modifier with { SourceObjectId = legend + "-invented" },
            modifier with { SourceCardNo = Darius }, modifier with { PowerDelta = 2 } })
            Assert.NotEmpty(HistoryErrors(game, game.State with {
                CardObjects = new Dictionary<string, CardObjectState>(game.State.CardObjects) {
                    ["UNIT"] = unit with { UntilEndOfTurnPowerModifiers = [forged] } } }));
        foreach (var (key, value) in new[] {
            ("sourceObjectId", legend + "-invented"), ("sourceCardNo", Darius),
            ("sourcePath", "invented"), ("targetObjectId", legend) })
        {
            var spectator = MatchReplayRedactor.BuildSpectatorFrame(game.State.RoomId, game.State.Tick,
                game.Events().Last().Sequence, [], game.State);
            var effects = Assert.IsAssignableFrom<IEnumerable<Dictionary<string, object?>>>(
                spectator.SpectatorSnapshot.Timing["continuousEffects"]);
            var effect = Assert.Single(effects, effect => Equals(effect.GetValueOrDefault("sourceObjectId"), legend));
            effect[key] = value;
            Assert.NotEmpty(HistoryErrors(game, game.State, spectator));
        }
        await game.ColdCheckpoint(); await game.Replay();
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task AnAlreadyGrantedTurnEffectRemainsAfterTheAddedLegendDeparts(bool departBeforeResolution)
    {
        var game = await Position("OGN·267/298");
        await Play(game, "NEEKO"); await game.Top();
        var legend = Assert.Single(game.State.PlayerZones["P1"].LegendZone);
        await game.Act("P1", new LegendActCommand(legend,
            LegendActionAbilityCatalog.MissFortuneLegendAbilityId, ["UNIT"], []));
        Assert.DoesNotContain("ROAM", game.State.CardObjects["UNIT"].UntilEndOfTurnEffects);
        if (!departBeforeResolution) await game.Top();
        await game.Act("P1", new PlayCardCommand("RETURN", "OGN·104/298", ["NEEKO"])); await game.Top();
        Assert.False(game.State.CardObjects.ContainsKey(legend));
        if (departBeforeResolution) await game.Top();
        Assert.Contains("ROAM", game.State.CardObjects["UNIT"].UntilEndOfTurnEffects);
        await game.ColdCheckpoint(); await game.Replay();
    }

    [Fact]
    public async Task ForgedChoicesAreAtomicAndForgedDurationBindingsFailRecovery()
    {
        var game = await Position(Viktor, Darius);
        await Play(game, "NEEKO"); await game.Top();
        var choice = game.State.PendingRuleChoice!.Request;
        var original = MatchStateHasher.Hash(game.State);
        foreach (var (player, selected) in new[] { ("P2", Viktor), ("P1", "UNL-181/219"), ("P1", Neeko) })
        {
            var rejected = await new CoreRuleEngine().ResolveAsync(game.State,
                new PlayerIntent("forged-neeko", player, CommandTypes.PayCost),
                new PayCostCommand(choice.Id, "RULE_REPLACEMENT", [selected]), default);
            Assert.False(rejected.Accepted); Assert.Empty(rejected.Events);
            Assert.Equal(original, MatchStateHasher.Hash(rejected.State));
        }
        await game.Act("P1", new PayCostCommand(choice.Id, "RULE_REPLACEMENT", [Viktor]));
        var binding = Assert.Single(game.State.BoundLegends!);
        Assert.Contains(HistoryErrors(game, game.State with { BoundLegends = null }),
            error => error.Contains("provenance differs from accepted history", StringComparison.Ordinal));
        foreach (var forged in new[] { binding with { PlayerId = null! },
            binding with { Source = null! }, binding with { LegendObjectId = null! },
            binding with { PlayerId = "P2" },
            binding with { Source = binding.Source with { Generation = binding.Source.Generation + 1 } },
            binding with { LegendCardNo = Darius }, binding with { DepartedAtTick = game.State.Tick } })
        {
            var invalid = game.State with { BoundLegends = [forged] };
            Assert.NotEmpty(OfficialInsightAndSpellLockTests.Errors(invalid));
            Assert.NotEmpty(HistoryErrors(game, invalid));
        }
        await game.Replay();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnOpponentOwnedNeekoUsesOnlyTheAbilityControllersRegisteredPool(bool hasOwnPool)
    {
        var position = (await Position(Darius)).State;
        var deck = position.PlayerDecklists["P1"];
        var game = new Driver(position with {
            CardObjects = position.CardObjects.ToDictionary(pair => pair.Key,
                pair => pair.Key == "NEEKO" ? pair.Value with { OwnerId = "P2" } : pair.Value),
            PlayerDecklists = new Dictionary<string, OfficialDecklist> {
                ["P1"] = deck with { AdditionalLegendCardNos = hasOwnPool ? [Darius] : null },
                ["P2"] = deck with { AdditionalLegendCardNos = [Viktor] } }
        }) { RecoverAfterEveryCommand = false };
        await Play(game, "NEEKO"); await game.Top();
        Assert.Empty(game.State.PlayerZones["P2"].LegendZone);
        Assert.DoesNotContain(game.State.CardObjects.Values, card => card.CardNo == Viktor);
        Assert.Equal(hasOwnPool ? 1 : 0, game.State.PlayerZones["P1"].LegendZone.Count);
        if (hasOwnPool)
            Assert.Equal(Darius, game.State.CardObjects[Assert.Single(game.State.PlayerZones["P1"].LegendZone)].CardNo);
        await game.ColdCheckpoint(); await game.Replay();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ActualControlChangePreservesTheOriginalSkillControllerAndItsRegisteredLegend(bool beforeResolution)
    {
        // Explicit midgame position; standby preparation, replaying Neeko onto
        // the battlefield, and the control change all use ordinary commands.
        var deck = (await Position(Viktor)).State.PlayerDecklists["P1"];
        var initial = BanishEffectPlayTests.Position(unit: Neeko);
        initial = OfficialHoldSequenceTests.AddUnit(initial, "ENEMY", "OGN·049/298", "F", "P2");
        initial = initial with {
            ActivePlayerId = "P2", TurnPlayerId = "P2",
            PlayerDecklists = new Dictionary<string, OfficialDecklist> {
                ["P1"] = deck, ["P2"] = deck with { AdditionalLegendCardNos = [Darius] } },
            CardObjects = new Dictionary<string, CardObjectState>(initial.CardObjects) {
                ["F"] = initial.CardObjects["F"] with { ControllerId = "P2" },
                ["ENEMY"] = OfficialGarenConquestBattlefieldCountTests.Printed("ENEMY", "OGN·049/298", "P2"),
                ["BAIT"] = OfficialGarenConquestBattlefieldCountTests.Printed("BAIT", "OGN·012/298", "P1") },
            PlayerZones = initial.PlayerZones.ToDictionary(pair => pair.Key, pair => pair.Key == "P1"
                ? pair.Value with { Base = [..pair.Value.Base, "BAIT"] } : pair.Value),
            ObjectLocations = new Dictionary<string, ObjectLocationState>(initial.ObjectLocations) {
                ["BAIT"] = new("P1", "BASE") }
        };
        initial = AttackDamageDistributionTests.Spell(initial, "TAKE", "SFD·202/221", "P2");
        initial = AttackDamageDistributionTests.Spell(initial, "RETURN", "OGN·104/298", "P1");
        var runes = Enumerable.Range(0, 4).Select(copy => "FUND-" + copy).ToArray();
        foreach (var id in runes)
            initial = initial with {
                CardObjects = new Dictionary<string, CardObjectState>(initial.CardObjects) {
                    [id] = OfficialGarenConquestBattlefieldCountTests.Printed(id, "OGN·007/298", "P1") },
                PlayerZones = initial.PlayerZones.ToDictionary(pair => pair.Key, pair => pair.Key == "P1"
                    ? pair.Value with { Base = [..pair.Value.Base, id] } : pair.Value),
                ObjectLocations = new Dictionary<string, ObjectLocationState>(initial.ObjectLocations) {
                    [id] = new("P1", "BASE") }
            };
        var game = new Driver(initial) { RecoverAfterEveryCommand = false };
        await game.Act("P2", new HideCardCommand("TAKE", "SFD·202/221", "BATTLEFIELD:F", ["STANDBY_A"]));
        await game.Act("P2", new EndTurnCommand());
        await game.TapRunes("P1", runes);
        await game.Act("P1", new RecycleRuneCommand(runes[0]));
        await game.Act("P1", new PlayCardCommand("HUNT", "UNL-184/219", ["HOST"])); await game.Top();
        await game.Act("P1", new PlayCardCommand("HOST", Neeko, [], Destination: "BATTLEFIELD:F"));
        var playSkill = Assert.Single(game.State.StackItems);
        var playReceipt = Assert.Single(game.State.CardPlays.Resolved, play => play.PlayId == playSkill.StackItemId);
        Assert.Equal(Neeko, playReceipt.CardNo);
        Assert.Equal("P1", playReceipt.PlayerId);
        Assert.Equal("HOST", playReceipt.Source.ObjectId);
        var source = playReceipt.Source;
        string? originalLegend = null;
        if (!beforeResolution)
        {
            await game.Top();
            originalLegend = Assert.Single(game.State.PlayerZones["P1"].LegendZone);
            await game.Act("P1", new PlayCardCommand("RETURN", "OGN·104/298", ["BAIT"]));
        }
        await game.Act("P1", new PassPriorityCommand());
        await game.Act("P2", new PlayCardCommand("TAKE", "SFD·202/221", ["HOST"])); await game.Top();
        Assert.Equal("P1", game.State.CardObjects["HOST"].OwnerId);
        Assert.Equal("P2", game.State.CardObjects["HOST"].ControllerId);
        Assert.Equal(source.Generation, game.State.CardObjects["HOST"].ObjectGeneration);
        Assert.Equal("P1", Assert.Single(game.State.StackItems).ControllerId);
        if (beforeResolution)
        {
            Assert.Equal(playSkill.StackItemId, Assert.Single(game.State.StackItems).StackItemId);
            Assert.Equal(playReceipt, Assert.Single(game.State.CardPlays.Resolved, play => play.PlayId == playSkill.StackItemId));
        }
        await game.ColdCheckpoint(); await game.Top();
        var legend = Assert.Single(game.State.PlayerZones["P1"].LegendZone);
        if (originalLegend is not null) Assert.Equal(originalLegend, legend);
        Assert.Equal(Viktor, game.State.CardObjects[legend].CardNo);
        Assert.Equal("P1", game.State.CardObjects[legend].ControllerId);
        Assert.Empty(game.State.PlayerZones["P2"].LegendZone);
        Assert.DoesNotContain(game.State.CardObjects.Values, card => card.CardNo == Darius);
        var duration = Assert.Single(game.State.BoundLegends!);
        Assert.Equal(source, duration.Source); Assert.Equal("P1", duration.PlayerId);
        Assert.Null(duration.DepartedAtTick);
        await game.ColdCheckpoint(); await game.Replay();
    }

    [Fact]
    public async Task MovingTheSameFieldObjectPreservesItsAddedLegend()
    {
        var game = await Position(Viktor);
        await Play(game, "NEEKO"); await game.Top();
        var legend = Assert.Single(game.State.PlayerZones["P1"].LegendZone);
        var generation = game.State.CardObjects["NEEKO"].ObjectGeneration;
        await game.Act("P1", new PlayCardCommand("READY", "UNL-009/219", ["NEEKO"])); await game.Top();
        await game.Act("P1", new MoveUnitCommand("NEEKO", "BASE", "BATTLEFIELD:BF", []));
        Assert.Equal(generation, game.State.CardObjects["NEEKO"].ObjectGeneration);
        Assert.Contains(legend, game.State.PlayerZones["P1"].LegendZone);
        Assert.Null(Assert.Single(game.State.BoundLegends!).DepartedAtTick);
        await game.ColdCheckpoint(); await game.Replay();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReturningTheLegendSourceEndsItsStaticGrantBeforeTheSameInstructionCreatesAUnit(bool returnsNeeko)
    {
        var position = (await Position("SFD·197/221")).State;
        var game = new Driver(position with {
            CardObjects = new Dictionary<string, CardObjectState>(position.CardObjects) {
                ["BF"] = OfficialGarenConquestBattlefieldCountTests.Printed("BF", "SFD·207/221", "P2"),
                ["UNIT"] = position.CardObjects["UNIT"] with { CardNo = "OGN·175/298" } }
        }) { RecoverAfterEveryCommand = false };
        await Play(game, "NEEKO"); await game.Top();
        var legend = Assert.Single(game.State.PlayerZones["P1"].LegendZone);
        await game.Act("P1", new PlayCardCommand("READY", "UNL-009/219", ["NEEKO"])); await game.Top();
        var conqueror = returnsNeeko ? "NEEKO" : "UNIT";
        await game.Act("P1", new MoveUnitCommand(conqueror, "BASE", "BATTLEFIELD:BF", []));
        await game.Act("P1", new PassFocusCommand());
        await game.Act("P2", new PassFocusCommand());
        var payment = Assert.IsType<PendingPaymentState>(game.State.PendingPayment);
        Assert.Contains(legend, game.State.PlayerZones["P1"].LegendZone);
        await game.ColdCheckpoint();
        var eventStart = game.Events().Length;
        await game.Act("P1", new PayCostCommand(payment.PaymentId, payment.PaymentWindow, [$"RETURN_UNIT:{conqueror}"]));
        var departureTick = game.State.Tick;
        await game.Top();
        var events = game.Events().Skip(eventStart).Select(recovered => recovered.Event).ToArray();
        var created = Assert.Single(events, ev => ev.Kind == "UNIT_TOKEN_CREATED");
        var token = game.State.CardObjects[Assert.IsType<string>(created.Payload["tokenObjectId"])];
        Assert.Contains(conqueror, game.State.PlayerZones["P1"].Hand);
        Assert.Equal(!returnsNeeko, token.Tags.Contains(CardEquipmentKeywordNames.Tempered));
        Assert.Equal(!returnsNeeko, Assert.IsType<bool>(created.Payload["azirTempered"]));
        Assert.Equal(!returnsNeeko, events.Any(ev => ev.Kind == "TRIGGER_QUEUED"
            && Equals(ev.Payload.GetValueOrDefault("effectKind"), "PLAYED_UNIT_WEAPONMASTER")));
        Assert.Equal(!returnsNeeko, game.State.CardObjects.ContainsKey(legend));
        var binding = Assert.Single(game.State.BoundLegends!);
        Assert.Equal(returnsNeeko, binding.DepartedAtTick is not null);
        if (returnsNeeko)
        {
            Assert.False(game.State.ObjectLocations.ContainsKey(legend));
            Assert.Empty(game.State.PlayerZones["P1"].LegendZone);
            Assert.Equal(departureTick, binding.DepartedAtTick);
        }
        await game.ColdCheckpoint(); await game.Replay();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExistingSandSoldiersKeepTheStaticGrantOnlyWhileTheAddedLegendRemains(bool returnsNeeko)
    {
        var position = (await Position("SFD·197/221")).State;
        position = AttackDamageDistributionTests.Spell(position, "SAND", "SFD·031/221", "P1");
        var game = new Driver(position) { RecoverAfterEveryCommand = false };
        await Play(game, "NEEKO"); await game.Top();
        var legend = Assert.Single(game.State.PlayerZones["P1"].LegendZone);
        await game.Act("P1", new PlayCardCommand("SAND", "SFD·031/221", [])); await game.Top();
        var soldier = Assert.Single(game.State.CardObjects.Values,
            card => card.TokenFactoryCardNo == P6TokenFactoryCatalog.SandSoldierTokenCardNo);
        Assert.Contains(CardEquipmentKeywordNames.Tempered, soldier.Tags);
        Assert.Null(game.State.PendingCardChoice);
        Assert.Empty(game.State.StackItems);
        await game.ColdCheckpoint();

        var returned = returnsNeeko ? "NEEKO" : "UNIT";
        await game.Act("P1", new PlayCardCommand("RETURN", "OGN·104/298", [returned])); await game.Top();
        var remainingSoldier = game.State.CardObjects[soldier.ObjectId];
        Assert.Equal(soldier.ObjectGeneration, remainingSoldier.ObjectGeneration);
        Assert.Equal(soldier.TokenFactoryCardNo, remainingSoldier.TokenFactoryCardNo);
        Assert.Equal(!returnsNeeko, remainingSoldier.Tags.Contains(CardEquipmentKeywordNames.Tempered));
        Assert.Contains(returned, game.State.PlayerZones["P1"].Hand);
        Assert.Equal(!returnsNeeko, game.State.CardObjects.ContainsKey(legend));
        Assert.Equal(returnsNeeko, Assert.Single(game.State.BoundLegends!).DepartedAtTick is not null);
        await game.ColdCheckpoint(); await game.Replay();
    }

    private static IReadOnlyList<string> HistoryErrors(Driver game, MatchState state, MatchReplayFrame? spectator = null)
    {
        var sequence = game.Events().Last().Sequence;
        var snapshots = ResolutionResult.BuildSnapshots(state);
        var prompts = ResolutionResult.BuildPrompts(state);
        var views = state.Seats.Keys.ToDictionary(player => player, player => new RecoveredPlayerView(player,
            state.Tick, sequence, snapshots[player], state.Tick, sequence, prompts[player]));
        spectator ??= MatchReplayRedactor.BuildSpectatorFrame(state.RoomId, state.Tick, sequence, [], state);
        return MatchRecoveryValidator.Validate(state.RoomId, sequence, game.Commands(), game.Events(), views, state, state.Tick, spectator);
    }

    private static IEnumerable<string> Strings(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.String) yield return element.GetString()!;
        else if (element.ValueKind == JsonValueKind.Array)
            foreach (var child in element.EnumerateArray())
                foreach (var value in Strings(child)) yield return value;
        else if (element.ValueKind == JsonValueKind.Object)
            foreach (var property in element.EnumerateObject())
                foreach (var value in Strings(property.Value)) yield return value;
    }

    [Fact]
    public async Task SunkenTempleKeepsThePowerButHidesTheReturnedNeekoAndHerDepartedLegend()
    {
        var initial = (await Position(Viktor)).State;
        var game = new Driver(initial with {
            CardObjects = new Dictionary<string, CardObjectState>(initial.CardObjects) {
                ["BF"] = OfficialGarenConquestBattlefieldCountTests.Printed("BF", "SFD·218/221", "P2"),
                ["UNIT"] = OfficialGarenConquestBattlefieldCountTests.Printed("UNIT", "OGN·049/298", "P1") with { ControllerId = "P1" } },
            ObjectLocations = new Dictionary<string, ObjectLocationState>(initial.ObjectLocations) {
                ["BF"] = new("P2", "BATTLEFIELD", "BF"), ["UNIT"] = new("P1", "BASE") } });
        await Play(game, "NEEKO"); await game.Top();
        var legend = Assert.Single(game.State.PlayerZones["P1"].LegendZone);
        await game.Act("P1", new MoveUnitCommand("UNIT", "BASE", "BATTLEFIELD:BF", []));
        await game.Act("P1", new PassFocusCommand()); await game.Act("P2", new PassFocusCommand());
        var payment = Assert.IsType<PendingPaymentState>(game.State.PendingPayment);
        await game.Act("P1", new PayCostCommand(payment.PaymentId, payment.PaymentWindow, ["PAY"]));
        await game.Act("P1", new PlayCardCommand("RETURN", "OGN·104/298", ["NEEKO"])); await game.Top();

        Assert.Contains("NEEKO", game.State.PlayerZones["P1"].Hand);
        Assert.False(game.State.CardObjects.ContainsKey(legend));
        var captured = Assert.Single(game.State.StackItems).BattlefieldConquestMight!;
        Assert.Contains("NEEKO", captured.Frame.CardObjects.Keys);
        Assert.Contains(legend, captured.Frame.CardObjects.Keys);
        var opponent = JsonSerializer.Serialize(game.SnapshotFor("P2"), JsonSerializerOptions.Web);
        Assert.DoesNotContain(JsonSerializer.Serialize("NEEKO"), opponent, StringComparison.Ordinal);
        Assert.DoesNotContain(JsonSerializer.Serialize(legend), opponent, StringComparison.Ordinal);
        foreach (var viewer in new[] { "P1", "P2" })
        {
            var row = Assert.IsType<Dictionary<string, object?>>(Assert.Single(game.SnapshotFor(viewer).Stack));
            var summary = Assert.IsType<BattlefieldConquestMightView>(row["battlefieldConquestMight"]);
            Assert.Equal(5, summary.RequiredPowerThreshold);
            Assert.Equal(5, Assert.Single(summary.PowerfulUnitMights));
        }
        await game.ColdCheckpoint();
        var draw = game.State.PlayerZones["P1"].MainDeck.First();
        await game.Top();
        Assert.Contains(draw, game.State.PlayerZones["P1"].Hand);
        await game.ColdCheckpoint();
    }

    [Fact]
    public async Task AnActualConquestDrawSurvivesTheDepartureOfItsNeekoBoundLegend()
    {
        var initial = (await Position("OGS·023/024")).State;
        initial = initial with { CardObjects = new Dictionary<string, CardObjectState>(initial.CardObjects) {
            ["UNIT"] = initial.CardObjects["UNIT"] with { CardNo = "OGN·175/298" } } };
        foreach (var id in new[] { "EXTRA1", "EXTRA2", "EXTRA3" })
        {
            initial = initial with { CardObjects = new Dictionary<string, CardObjectState>(initial.CardObjects) {
                [id] = OfficialGarenConquestBattlefieldCountTests.Printed(id, "OGN·219/298", "P1") } };
            initial = LocalDestructionRecallTests.At(initial, id, "P1", "BASE");
        }
        var game = new Driver(initial) { RecoverAfterEveryCommand = false };
        await Play(game, "NEEKO"); await game.Top();
        var legend = Assert.Single(game.State.PlayerZones["P1"].LegendZone);
        await game.Act("P1", new MoveUnitCommand("UNIT", "BASE", "BATTLEFIELD:BF", [],
            ["UNIT", "EXTRA1", "EXTRA2", "EXTRA3"]));
        await game.Act("P1", new PassFocusCommand()); await game.Act("P2", new PassFocusCommand());
        Assert.Equal(legend, Assert.Single(game.State.StackItems).SourceObjectId);
        Assert.Equal("MINIMUM_UNITS_DRAW", game.State.StackItems.Single().LegendConquest!.Kind);
        var draws = game.State.PlayerZones["P1"].MainDeck.Take(2).ToArray();
        Assert.Equal(2, draws.Length);
        await game.ColdCheckpoint();
        await game.Act("P1", new PlayCardCommand("RETURN", "OGN·104/298", ["NEEKO"])); await game.Top();
        Assert.False(game.State.CardObjects.ContainsKey(legend));
        Assert.NotNull(Assert.Single(game.State.BoundLegends!).DepartedAtTick);
        await game.ColdCheckpoint(); await game.Top();
        Assert.All(draws, id => Assert.Contains(id, game.State.PlayerZones["P1"].Hand));
        await game.ColdCheckpoint(); await game.Replay();
    }

    [Fact]
    public async Task ATargetSelectionTriggerAlreadyPaidSurvivesItsActualNeekoBoundLegendLeaving()
    {
        var initial = (await Position("SFD·195/221")).State;
        initial = initial with { CardObjects = new Dictionary<string, CardObjectState>(initial.CardObjects) {
            ["UNIT"] = initial.CardObjects["UNIT"] with { IsExhausted = true } } };
        initial = AttackDamageDistributionTests.Spell(initial, "BOOST", "SFD·034/221", "P1");
        var game = new Driver(initial) { RecoverAfterEveryCommand = false };
        await Play(game, "NEEKO"); await game.Top();
        var legend = Assert.Single(game.State.PlayerZones["P1"].LegendZone);
        await game.Act("P1", new PlayCardCommand("BOOST", "SFD·034/221", ["UNIT"]));
        var payment = Assert.IsType<PendingPaymentState>(game.State.PendingPayment);
        await game.Act("P1", new PayCostCommand(payment.PaymentId, payment.PaymentWindow, ["PAY"]));
        Assert.True(game.State.CardObjects[legend].IsExhausted);
        await game.Act("P1", new PlayCardCommand("RETURN", "OGN·104/298", ["NEEKO"])); await game.Top();
        Assert.False(game.State.CardObjects.ContainsKey(legend));
        Assert.True(game.State.CardObjects["UNIT"].IsExhausted);
        await game.ColdCheckpoint(); await game.Top();
        Assert.False(game.State.CardObjects["UNIT"].IsExhausted);
        await game.Top(); await game.ColdCheckpoint(); await game.Replay();
    }

    [Fact]
    public async Task ExplorerRemembersBothEnemySelectionsBeforeNeekoEntered()
    {
        var setup = await Position("SFD·199/221");
        var state = RadGearTestPosition.Put(setup.State, "FOE", "OGN·142/298", "P2", "BASE");
        var game = new Driver(AttackDamageDistributionTests.Spell(state, "SPELL", "OGN·029/298", "P1"));
        await game.Act("P1", new PlayCardCommand("SPELL", "OGN·029/298", ["FOE", "FOE"]));
        await game.Top();
        await Play(game, "NEEKO"); await game.Top();
        var source = Assert.Single(game.State.PlayerZones["P1"].LegendZone);
        var before = game.State.PlayerZones["P1"].Hand.Count;
        await game.Act("P1", new LegendActCommand(source, LegendActionAbilityCatalog.EzrealLegendAbilityId, [], []));
        await game.Top();
        Assert.Equal(before + 1, game.State.PlayerZones["P1"].Hand.Count);
    }

    [Fact]
    public async Task TheExplorerCountIsPrivateBeforeNeekoEnters()
    {
        var setup = await Position("SFD·199/221");
        var state = RadGearTestPosition.Put(setup.State, "FOE", "OGN·142/298", "P2", "BASE");
        var game = new Driver(AttackDamageDistributionTests.Spell(state, "SPELL", "OGN·029/298", "P1"));
        await game.Act("P1", new PlayCardCommand("SPELL", "OGN·029/298", ["FOE", "FOE"]));
        Assert.Contains("EZREAL_ENEMY_TARGETS_THIS_TURN:P1:2", game.State.UntilEndOfTurnEffects);
        var events = game.Events().Select(entry => entry.Event).ToArray();
        foreach (var view in new object[] { ResolutionResult.BuildSnapshots(game.State)["P2"], game.PromptFor("P2"), events,
            MatchReplayRedactor.BuildSpectatorFrame(game.State.RoomId, game.State.Tick, game.Events().Last().Sequence, events, game.State) })
            Assert.DoesNotContain(Strings(JsonSerializer.SerializeToElement(view)), text =>
                text.Contains("EZREAL", StringComparison.OrdinalIgnoreCase) || text.Contains("SFD·199", StringComparison.Ordinal));
    }

    private static Task Play(Driver game, string id)
        => game.Act("P1", new PlayCardCommand(id, Neeko, [], Destination: "BASE"));

    private static async Task<Driver> Position(params string[] pool)
    {
        var catalog = await OfficialCardCatalog.LoadRuntimeAsync();
        var deck = PreconstructedDeckCatalog.Build(catalog).Single(item => item.Id == "jhin-lowcurve").Decklist;
        var main = deck.MainDeck.ToArray();
        main[Array.FindLastIndex(main, no => no != deck.ChampionCardNo)] = Neeko;
        deck = deck with { MainDeck = main, AdditionalLegendCardNos = pool.Length == 0 ? null : pool };
        var state = ConquestLifecycleRegressionTests.State("OGN·296/298", 0);
        var cards = state.CardObjects.ToDictionary(); var locations = state.ObjectLocations.ToDictionary();
        foreach (var id in new[] { "NEEKO", "SECOND", "THIRD" }) {
            cards[id] = OfficialGarenConquestBattlefieldCountTests.Printed(id, Neeko, "P1");
            locations[id] = new("P1", "HAND");
        }
        state = state with { CardObjects = cards, ObjectLocations = locations,
            PlayerZones = state.PlayerZones.ToDictionary(pair => pair.Key, pair => pair.Key == "P1"
                ? pair.Value with { Hand = ["NEEKO", "SECOND", "THIRD"] } : pair.Value),
            PlayerDecklists = new Dictionary<string, OfficialDecklist> { ["P1"] = deck },
            RunePools = new Dictionary<string, RunePool> { ["P1"] = new(50, 50), ["P2"] = new(50, 50) } };
        state = AttackDamageDistributionTests.Spell(state, "RETURN", "OGN·104/298", "P1");
        state = AttackDamageDistributionTests.Spell(state, "READY", "UNL-009/219", "P1");
        return new(state) { RecoverAfterEveryCommand = false };
    }
}
