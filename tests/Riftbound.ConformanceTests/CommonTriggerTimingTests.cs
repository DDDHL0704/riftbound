using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;
using static Riftbound.ConformanceTests.RadGearTestPosition;

namespace Riftbound.ConformanceTests;

// A triggered or activated skill is its own chain item (CN 383.2.c, 377), and an
// observer only sees the event printed on its card.
public sealed class CommonTriggerTimingTests
{
    private const string Vanilla = "OGN·219/298";
    private const string Return = "OGN·104/298";
    private const string Guide = "RAD·057/167";

    internal static MatchState Change(MatchState state, string id, Func<CardObjectState, CardObjectState> change)
        => state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            [id] = change(state.CardObjects[id]) } };

    internal static MatchState Turn(MatchState state, string player)
        => player == "P1" ? state with { CardPlays = new(state.TurnNumber, [], []) }
            : state with { TurnPlayerId = player, ActivePlayerId = player, TurnNumber = 2, CardPlays = new(2, [], []) };

    internal static async Task Respond(Driver game, string player, GameCommand command)
    {
        while (game.State.PriorityPlayerId != player)
            await game.Act(game.State.PriorityPlayerId!, new PassPriorityCommand());
        await game.Act(player, command);
    }

    private static CardObjectState[] Gold(MatchState state)
        => state.CardObjects.Values.Where(c => c.TokenFactoryCardNo is { } no
            && P6TokenFactoryCatalog.TryGetByCardNo(no, out var factory) && factory.TokenFamilyName == "金币").ToArray();

    private static MatchState ElderPosition()
        => Change(Put(Create(), "ELDER", "SFD·047/221", "P1", "BASE"), "ELDER", c => c with { IsExhausted = true });

    [Theory]
    [InlineData("spell")] [InlineData("legend")]
    public async Task MountainApeElderReadiesThroughItsOwnSkillAfterAnyBoonItsControllerGrants(string source)
    {
        var state = ZedLegendBanishTests.Legend(ElderPosition(), "OGN·257/298");
        var game = new Driver(Put(state, "MERCY", "OGN·053/298", "P1", "HAND"));
        await game.Act("P1", source == "spell" ? new PlayCardCommand("MERCY", "OGN·053/298", ["ELDER"])
            : new LegendActCommand("LEGEND", LegendActionAbilityCatalog.LeeSinLegendAbilityId, ["ELDER"], ["SPEND_MANA:1"]));
        await game.Top();
        Assert.Contains(CardObjectTags.Boon, game.State.CardObjects["ELDER"].Tags);
        Assert.True(game.State.CardObjects["ELDER"].IsExhausted);
        Assert.Equal("ELDER", Assert.Single(game.State.StackItems).SourceObjectId);
        await game.Top();
        Assert.False(game.State.CardObjects["ELDER"].IsExhausted);
        Assert.Empty(game.State.StackItems); await game.Replay();
    }

    private const string Copy = "COPY-TOKEN-001";

    private static async Task<Driver> CopiedElderSkill()
    {
        var state = Put(Put(ElderPosition(), "COPY", "UNL-200/219", "P1", "HAND"), "MERCY", "OGN·053/298", "P1", "HAND");
        var game = new Driver(Put(state, "RETURN", Return, "P1", "HAND"));
        await game.Act("P1", new PlayCardCommand("COPY", "UNL-200/219", ["ELDER"]));
        while (game.State.StackItems.Count > 0) await game.Top();
        await game.Act("P1", new PlayCardCommand("MERCY", "OGN·053/298", [Copy])); await game.Top();
        Assert.Equal(Copy, Assert.Single(game.State.StackItems).SourceObjectId);
        return game;
    }

    private static MatchState Without(MatchState state, string id) => state with {
        CardObjects = state.CardObjects.Where(c => c.Key != id).ToDictionary(c => c.Key, c => c.Value),
        ObjectLocations = state.ObjectLocations.Where(l => l.Key != id).ToDictionary(l => l.Key, l => l.Value),
        PlayerZones = state.PlayerZones.ToDictionary(z => z.Key,
            z => z.Value with { Base = z.Value.Base.Where(card => card != id).ToArray() }) };

    // Recovery of this position as both players and a spectator would load it.
    private static IReadOnlyList<string> Recover(Driver game, MatchState state)
    {
        var (events, snapshots, prompts) = (game.Events(), ResolutionResult.BuildSnapshots(state), ResolutionResult.BuildPrompts(state));
        var sequence = events[^1].Sequence;
        return MatchRecoveryValidator.Validate(state.RoomId, sequence, game.Commands(), events, state.Seats.Keys.ToDictionary(p => p,
            p => new RecoveredPlayerView(p, state.Tick, sequence, snapshots[p], state.Tick, sequence, prompts[p])), state, state.Tick,
            MatchReplayRedactor.BuildSpectatorFrame(state.RoomId, state.Tick, sequence, [], state));
    }

    // The same position without its journal, as a match to be continued loads it.
    internal static IReadOnlyList<string> Continue(MatchState state)
    {
        var (snapshots, prompts) = (ResolutionResult.BuildSnapshots(state), ResolutionResult.BuildPrompts(state));
        return MatchRecoveryValidator.ValidateComponentStateAndViews(state, state.Seats.Keys.ToDictionary(p => p,
            p => new RecoveredPlayerView(p, state.Tick, 0, snapshots[p], state.Tick, 0, prompts[p])),
            MatchReplayRedactor.BuildSpectatorFrame(state.RoomId, state.Tick, 0, [], state));
    }

    [Fact]
    public async Task TheSkillOfACopiedElderOutlivesTheToken()
    {
        var game = await CopiedElderSkill();
        await Respond(game, "P1", new PlayCardCommand("RETURN", Return, [Copy])); await game.Top();
        Assert.DoesNotContain(Copy, game.State.CardObjects.Keys);
        Assert.Equal(Copy, Assert.Single(game.State.StackItems).SourceObjectId);
        await game.ColdCheckpoint(); await game.Top();
        Assert.Empty(game.State.StackItems); await game.Replay();
    }

    // Orders waiting skills as they stand, answers the guide's windows and empties the chain.
    internal static async Task Settle(Driver game, string answer)
    {
        for (var step = 0; step < 20; step++)
            if (game.State.PendingPayment is { } payment)
                await game.Act("P1", new PayCostCommand(payment.PaymentId, payment.PaymentWindow, [answer]));
            else if (game.State.TriggerQueue.Count > 0) await game.Act("P1", new OrderTriggersCommand(
                OrderedTriggerIds: game.State.TriggerQueue.Select(t => t.TriggerId).ToArray()));
            else if (game.State.StackItems.Count > 0) await game.Top();
            else return;
        Assert.Fail("The chain never emptied.");
    }

    private static async Task Accept(Driver game)
    {
        if (game.State.PendingPayment is { } payment)
            await game.Act("P1", new PayCostCommand(payment.PaymentId, payment.PaymentWindow, ["PAY"]));
    }

    private static int Might(MatchState state, string id) => CurrentPowerTargetTests.Snapshot(state).GetProperty("players")
        .GetProperty("P1").GetProperty("objects").GetProperty(id).GetProperty("effectivePower").GetInt32();

    // P1 copies the opponent's unit, so only the copy sees what P1 does next.
    private static async Task<Driver> Copied(string unit, string card = "OGN·048/298", string? buried = null)
    {
        var state = Put(Put(Create(), "ORIGINAL", unit, "P2", "BASE"), "COPY", "UNL-200/219", "P1", "HAND");
        if (buried is not null) state = Put(state, "BURIED", buried, "P1", "GRAVEYARD");
        var game = new Driver(Put(Put(state, "CARD", card, "P1", "HAND"), "RETURN", Return, "P1", "HAND"));
        await game.Act("P1", new PlayCardCommand("COPY", "UNL-200/219", ["ORIGINAL"])); await Settle(game, "DECLINE");
        Assert.Equal(unit, game.State.CardObjects[Copy].CardNo);
        return game;
    }

    private static async Task<Driver> CopiedObserverSkill(string observer)
    {
        var game = await Copied(observer);
        await game.Act("P1", new PlayCardCommand("CARD", "OGN·048/298", [])); await game.Top(); await Accept(game);
        Assert.Equal(Copy, Assert.Single(game.State.StackItems).SourceObjectId);
        return game;
    }

    private static async Task ReturnTheCopyAndFinish(Driver game)
    {
        await Respond(game, "P1", new PlayCardCommand("RETURN", Return, [Copy])); await game.Top();
        Assert.DoesNotContain(Copy, game.State.CardObjects.Keys);
        Assert.Equal(Copy, Assert.Single(game.State.StackItems).SourceObjectId);
        await game.ColdCheckpoint(); Assert.Empty(Continue(game.State)); await game.Top();
        Assert.Empty(game.State.StackItems); await game.Replay();
    }

    [Theory]
    [InlineData(Guide)] [InlineData("OGN·103/298")] [InlineData("UNL-149/219")] [InlineData("OGN·027/298")]
    public async Task TheSkillOfACopiedObserverOutlivesTheToken(string observer)
        => await ReturnTheCopyAndFinish(await CopiedObserverSkill(observer));

    [Fact]
    public async Task TheConquestSkillOfACopyOutlivesTheToken()
    {
        var game = await Copied("SFD·116/221");
        await game.Act("P1", new MoveUnitCommand(Copy, "BASE", "BATTLEFIELD:OTHER", []));
        await game.Act("P1", new PassFocusCommand()); await game.Act("P2", new PassFocusCommand());
        var target = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        await game.Act("P1", new ChooseCardsCommand(target.ChoiceId, target.ChoiceWindow, ["ENEMY"]));
        await ReturnTheCopyAndFinish(game);
        // Its damage is read from the unit itself, and that has left (CN 359.3.f.2).
        Assert.Equal(0, game.State.CardObjects["ENEMY"].Damage);
    }

    // The room of a best-of-three keeps each finished game as it ended, but not its journal.
    private static async Task SurrenderAndKeep(Driver game)
    {
        await game.Act("P1", new SurrenderCommand());
        Assert.Empty(MatchRecoveryValidator.ValidateCompletedCoreGame(game.State, OpeningRules.Standard));
    }

    // The last breath of the copy asks P1 for a unit in play, for a card in the graveyard, or shows a hand.
    [Theory]
    [InlineData("UNL-067/219", "ENEMY")] [InlineData("SFD·165/221", "BURIED")] [InlineData("UNL-053/219", null)]
    public async Task TheQuestionOfACopysSkillOutlivesTheToken(string unit, string? answer)
    {
        async Task<(Driver Game, PendingCardChoiceState Choice)> Asked()
        {
            var game = await Copied(unit, "OGN·229/298", "OGN·061/298");
            await game.Act("P1", new PlayCardCommand("CARD", "OGN·229/298", [Copy]));
            while (game.State.PendingCardChoice is null) await game.Top();
            Assert.DoesNotContain(Copy, game.State.CardObjects.Keys);
            Assert.Equal(Copy, game.State.PendingCardChoice.SourceObjectId);
            return (game, game.State.PendingCardChoice);
        }
        async Task<Driver> Answered()
        {
            var (game, choice) = await Asked();
            await game.ColdCheckpoint(); Assert.Empty(Continue(game.State));
            await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, answer is null ? [] : [answer]));
            if (answer != "BURIED") return game;
            // The skill has left the chain and waits for its player to play the unit.
            await game.Top(); Assert.NotNull(game.State.PendingEffectPlay); Assert.Empty(game.State.StackItems);
            await game.ColdCheckpoint(); Assert.Empty(Continue(game.State));
            return game;
        }
        var game = await Answered();
        if (answer == "BURIED") await game.Act("P1", new PlayCardCommand("BURIED", "OGN·061/298", [], Destination: "BASE"));
        await Settle(game, "DECLINE");
        Assert.Equal(answer == "ENEMY", game.State.PlayerZones["P2"].Graveyard.Contains("ENEMY"));
        Assert.Equal(answer == "BURIED", game.State.PlayerZones["P1"].Base.Contains("BURIED"));
        Assert.Equal(answer is null ? 1 : 0, game.State.PlayerExperience.GetValueOrDefault("P1"));
        await game.Replay();
        await SurrenderAndKeep((await Asked()).Game); await SurrenderAndKeep(await Answered());
    }

    // The mage's skill returns a unit and lets its player play a weaker one. The copy can use the skill or be returned by a borrower with a real mage.
    [Theory]
    [InlineData("RAD·115/167", null, Copy)]
    [InlineData("OGN·111/298", "RAD·115/167", Copy)] [InlineData("RAD·115/167", "OGN·111/298", "HOST")]
    public async Task ACardPlayedForASkillThatReturnsItsOwnTokenOutlivesTheToken(string copied, string? other, string user)
    {
        const string poro = "OGN·210/298";
        var state = Put(Put(Create(), "ORIGINAL", copied, "P2", "BASE"), "COPY", "UNL-200/219", "P1", "HAND");
        if (other is not null) state = Put(state, "HOST", other, "P1", "BASE");
        if (user == "HOST") state = Put(state, "LENDER", "RAD·115/167", "P1", "BASE");
        var game = new Driver(Put(state, "PLAY", poro, "P1", "HAND"));
        await game.Act("P1", new PlayCardCommand("COPY", "UNL-200/219", ["ORIGINAL"])); await Settle(game, "DECLINE");
        await game.Act("P1", new ActivateAbilityCommand(user, other is null ? P4ActivatedAbilityCatalog.TranspositionMageAbilityId
            : VenBorrowedDependentAbilityFaqTests.TemplateId(game.State, "免费打出战力更低", user), [Copy]));
        if (user == "HOST") Assert.Equal("LENDER", Assert.Single(game.State.StackItems).BorrowedExhaust!.Donor.Object.ObjectId);
        await game.Top();
        Assert.DoesNotContain(Copy, game.State.CardObjects.Keys); Assert.NotNull(game.State.PendingEffectPlay);
        await game.ColdCheckpoint(); Assert.Empty(Continue(game.State));
        await game.Act("P1", new PlayCardCommand("PLAY", poro, [], Destination: "BASE"));
        Assert.Contains("PLAY", game.State.PlayerZones["P1"].Base); Assert.Empty(game.State.StackItems); await game.Replay();
    }

    // The question which opponent gains the point also names the copy that died in battle.
    [Fact]
    public async Task TheScoreOfACopyThatDiedInBattleOutlivesTheToken()
    {
        const string draven = "SFD·148/221";
        var state = Put(Put(Create(), "ORIGINAL", draven, "P1", "BASE"), "COPY", "UNL-200/219", "P1", "HAND");
        var game = new Driver(Put(state, "DRAGON", "OGN·142/298", "P2", "BATTLEFIELD", "OTHER"));
        await game.Act("P1", new PlayCardCommand("COPY", "UNL-200/219", ["ORIGINAL"])); await Settle(game, "DECLINE");
        await game.Act("P1", new MoveUnitCommand(Copy, "BASE", "BATTLEFIELD:OTHER", []));
        while (game.State.FocusPlayerId is { } player) await game.Act(player, new PassFocusCommand());
        await game.Act("P1", new DeclareBattleCommand("OTHER", [Copy], ["DRAGON"], ["COMBAT_ASSIGNMENT"]));
        Assert.DoesNotContain(Copy, game.State.CardObjects.Keys);
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Equal([Copy], choice.ContextObjectIds);
        await game.ColdCheckpoint(); Assert.Empty(Continue(game.State));
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["P2"])); await game.Top();
        Assert.Equal(1, game.State.PlayerScores["P2"]); await game.Replay();
    }

    [Fact]
    public async Task AGameThatEndedWhileTheSkillOfADepartedTokenWaitedStaysValidInItsSeries()
    {
        var game = await CopiedObserverSkill(Guide);
        await Respond(game, "P1", new PlayCardCommand("RETURN", Return, [Copy])); await game.Top();
        await SurrenderAndKeep(game);
        Assert.Equal(Copy, Assert.Single(game.State.StackItems).SourceObjectId);
    }

    // Spending its own boon kills the damaged copy at once. Its skill then waits next to the original's until P1 orders them.
    [Fact]
    public async Task ASkillWaitingToBeOrderedOutlivesItsToken()
    {
        const string mercy = "OGN·053/298", spark = "OGS·022/024", workout = "OGN·146/298";
        var state = Put(Put(Create(), "ORIGINAL", "SFD·101/221", "P1", "BASE"), "COPY", "UNL-200/219", "P1", "HAND");
        foreach (var (id, card) in new[] { ("MERCY", mercy), ("SPARK", spark), ("WORKOUT", workout) })
            state = Put(state, id, card, "P1", "HAND");
        var game = new Driver(state);
        await game.Act("P1", new PlayCardCommand("COPY", "UNL-200/219", ["ORIGINAL"])); await Settle(game, "DECLINE");
        await game.Act("P1", new PlayCardCommand("MERCY", mercy, [Copy])); await game.Top();
        await game.Act("P1", new PlayCardCommand("SPARK", spark, [Copy])); await game.Top();
        Assert.Equal(8, game.State.CardObjects[Copy].Damage);
        Assert.True(CardBehaviorRegistry.TryGetByCardNo(workout, out var behavior));
        var boon = Assert.Single(CoreRuleEngine.BoonPlayCostChoices(game.State, "P1", behavior)).Id;
        await game.Act("P1", new PlayCardCommand("WORKOUT", workout, ["ALLY"], OptionalCosts: [boon]));
        Assert.DoesNotContain(Copy, game.State.CardObjects.Keys);
        Assert.Equal([Copy, "ORIGINAL"], game.State.TriggerQueue.Select(t => t.SourceObjectId).Order(StringComparer.Ordinal));
        await game.ColdCheckpoint(); Assert.Empty(Continue(game.State)); await Settle(game, "PAY");
        Assert.Equal(2, Gold(game.State).Length); await game.Replay();
    }

    // Both players destroy a unit in turn. While the opponent still chooses, the board they see has already lost the copy.
    [Fact]
    public async Task ASkillOutlivesItsTokenWhileTheResolutionThatDestroyedItStillAsksTheOpponent()
    {
        const string inspector = "UNL-164/219";
        var game = await Copied(Guide, inspector);
        await game.Act("P1", new PlayCardCommand("CARD", inspector, []));
        await game.Act("P1", new OrderTriggersCommand(OrderedTriggerIds: game.State.TriggerQueue
            .OrderBy(t => t.SourceObjectId == Copy).Select(t => t.TriggerId).ToArray()));
        await Accept(game); await game.Top();
        foreach (var (player, unit) in new[] { ("P1", Copy), ("P2", "ENEMY") })
        {
            var choice = Assert.IsType<RuleChoiceContinuation>(game.State.PendingRuleChoice).Request;
            Assert.Equal((player, "EACH_PLAYER_DESTROY_OWN_UNIT"), (choice.PlayerId, choice.Kind));
            await game.Act(player, new PayCostCommand(choice.Id, "RULE_REPLACEMENT", [unit]));
        }
        Assert.DoesNotContain(Copy, game.State.CardObjects.Keys);
        Assert.Equal(Copy, Assert.Single(game.State.StackItems).SourceObjectId);
        await game.Top(); Assert.Empty(game.State.StackItems); await game.Replay();
    }

    // The history notes when a shown token leaves. The guide's skill saw the play itself, which does not change.
    [Fact]
    public async Task TheGuideStillSeesThePlayAfterTheShownTokenLeft()
    {
        const string construct = "RAD·011/167";
        Assert.True(P6TokenFactoryCatalog.TryGetByCardNo("SFD·T01", out var factory));
        var state = Put(Put(Create(), "GUIDE", Guide, "P1", "BASE"), "SHOWN", Vanilla, "P1", "BASE");
        state = Put(Put(state, "CONSTRUCT", construct, "P1", "HAND"), "RETURN", Return, "P1", "HAND");
        var game = new Driver(Change(state, "SHOWN", _ => factory.CreateObject("SHOWN", "P1", "P1")));
        await game.Act("P1", new PlayCardCommand("CONSTRUCT", construct, [], OptionalCosts: ["SHOWCASE:SHOWN"]));
        await Accept(game);
        await Respond(game, "P1", new PlayCardCommand("RETURN", Return, ["SHOWN"])); await game.Top();
        Assert.DoesNotContain("SHOWN", game.State.CardObjects.Keys);
        await game.ColdCheckpoint(); await Settle(game, "DECLINE");
        Assert.Equal(4, Might(game.State, "GUIDE")); await game.Replay();
    }

    [Fact]
    public async Task ATokenThatIsMissingWithoutItsRecordedDepartureIsRejected()
    {
        var game = await CopiedElderSkill();
        Assert.Contains("battlefield unit event source disappearance lacks its original accepted token cessation",
            Recover(game, Without(game.State, Copy)));
        game = await CopiedObserverSkill(Guide);
        Assert.Contains(Recover(game, Without(game.State, Copy)),
            error => error.Contains($"source object {Copy} is missing from object registry"));
    }

    [Fact]
    public async Task AnOpponentsBoonDoesNotReadyMountainApeElder()
    {
        var game = new Driver(Turn(Put(ElderPosition(), "FLOCK", "RAD·027/167", "P2", "BASE"), "P2"));
        await game.Act("P2", new ActivateAbilityCommand("FLOCK", P4ActivatedAbilityCatalog.PrismwingFlockAbilityId, ["ELDER"]));
        await game.Top();
        Assert.Contains(CardObjectTags.Boon, game.State.CardObjects["ELDER"].Tags);
        Assert.True(game.State.CardObjects["ELDER"].IsExhausted);
        Assert.Empty(game.State.StackItems); await game.Replay();
    }

    [Theory]
    [InlineData("OGN·175/298", 3, false)] [InlineData("OGN·175/298", 3, true)]
    [InlineData(Vanilla, 2, false)]
    public async Task YetiBrawlersGoldWaitsForItsConquestSkillToResolve(string defender, int overkill, bool returned)
    {
        var state = Put(Create("OGN·280/298"), "YETI", "UNL-018/219", "P1", "BASE");
        state = Put(state, "OTHER", "OGN·280/298", "P2", "BATTLEFIELD", "OTHER");
        state = Put(state, "DEFENDER", defender, "P2", "BATTLEFIELD", "BF");
        state = Put(state, "RETURN", Return, "P1", "HAND");
        var game = new Driver(Change(state, "BF", c => c with { ControllerId = "P2" }));
        await Conquer(game, "YETI");
        Assert.Equal(overkill, Assert.Single(game.Events(), e => e.Event.Kind == "BATTLEFIELD_CONQUERED")
            .Event.Payload["assignedOverkillDamageToEnemyUnits"]);
        Assert.Empty(Gold(game.State));
        if (overkill < 3) { Assert.Empty(game.State.StackItems); await game.Replay(); return; }
        Assert.Equal("YETI", Assert.Single(game.State.StackItems).SourceObjectId);
        if (returned)
        {
            await Respond(game, "P1", new PlayCardCommand("RETURN", Return, ["YETI"])); await game.Top();
            Assert.Contains("YETI", game.State.PlayerZones["P1"].Hand); Assert.Empty(Gold(game.State));
        }
        await game.Top();
        Assert.Equal(2, Gold(game.State).Length);
        Assert.All(Gold(game.State), gold => {
            Assert.True(gold.IsExhausted); Assert.Equal("P1", gold.ControllerId);
            Assert.Contains(gold.ObjectId, game.State.PlayerZones["P1"].Base); });
        Assert.Empty(game.State.StackItems); await game.Replay();
    }

    private static async Task Conquer(Driver game, string attacker)
    {
        await game.Act("P1", new MoveUnitCommand(attacker, "BASE", "BATTLEFIELD:BF", []));
        for (var step = 0; step < 40; step++)
        {
            if (game.Events().Any(e => e.Event.Kind == "BATTLEFIELD_CONQUERED")) return;
            var prompts = ResolutionResult.BuildPrompts(game.State);
            ActionPromptDto? Enabled(string action) => prompts.Values.FirstOrDefault(p =>
                p.Candidates?.Any(c => c.Action == action && c.Enabled) == true);
            if (Enabled(CommandTypes.AssignCombatDamage) is { } assignment)
                await game.Act(assignment.PlayerId, new AssignCombatDamageCommand(game.State.BattleState.BattleId!,
                    "BF", CombatTestDriver.Assignments(assignment)));
            else if (game.State.PriorityPlayerId is { } priority) await game.Act(priority, new PassPriorityCommand());
            else if (game.State.FocusPlayerId is { } focus) await game.Act(focus, new PassFocusCommand());
            else
            {
                var declare = Enabled(CommandTypes.DeclareBattle); Assert.NotNull(declare);
                await game.Act(declare.PlayerId, new DeclareBattleCommand("BF", game.State.BattleState.AttackerObjectIds,
                    game.State.BattleState.DefenderObjectIds, ["COMBAT_ASSIGNMENT"]));
            }
        }
        Assert.Fail("The attack never reached its conquest.");
    }

    private static string GardenAbility(Driver game, string player)
        => Assert.Single(JsonSerializer.SerializeToElement(game.PromptFor(player), new JsonSerializerOptions(JsonSerializerDefaults.Web))
            .GetProperty("candidates").EnumerateArray().Where(c => c.GetProperty("action").GetString() == CommandTypes.ActivateAbility)
            .SelectMany(c => c.GetProperty("metadata").GetProperty("sourceRequirements").EnumerateArray()),
            r => r.GetProperty("sourceObjectId").GetString() == "UNIT").GetProperty("abilityId").GetString()!;

    [Theory]
    [InlineData("P1")] [InlineData("P2")]
    public async Task MutationGardenPaysTheExhaustionBeforeResponsesAndGivesExperienceAtResolution(string player)
    {
        var other = player == "P1" ? "P2" : "P1";
        var state = Put(Create("UNL-213/219"), "UNIT", Vanilla, player, "BATTLEFIELD", "BF");
        var game = new Driver(Turn(Put(state, "RETURN", Return, player, "HAND"), player));
        await game.Act(player, new ActivateAbilityCommand("UNIT", GardenAbility(game, player), []));
        Assert.True(game.State.CardObjects["UNIT"].IsExhausted);
        Assert.Equal(0, game.State.PlayerExperience.GetValueOrDefault(player));
        Assert.Equal("UNIT", Assert.Single(game.State.StackItems).SourceObjectId);
        await Respond(game, player, new PlayCardCommand("RETURN", Return, ["UNIT"])); await game.Top();
        Assert.Contains("UNIT", game.State.PlayerZones[player].Hand);
        Assert.Equal(0, game.State.PlayerExperience.GetValueOrDefault(player));
        await game.Top();
        Assert.Equal(1, game.State.PlayerExperience[player]);
        Assert.Equal(0, game.State.PlayerExperience.GetValueOrDefault(other));
        Assert.Empty(game.State.StackItems); await game.Replay();
    }

    // "Play a card" is not "play a unit, equipment or skill": only Nasus prints the skill.
    [Theory]
    [InlineData("RAD·057/167", "BASE")] [InlineData("RAD·120/167", "GRAVEYARD")] [InlineData("RAD·010/167", "GRAVEYARD")]
    public async Task ObserversOfPlayedCardsIgnoreASevenManaSkill(string observer, string zone)
    {
        var game = new Driver(Put(Put(Create(), "OBSERVER", observer, "P1", zone), "CLAW", "VEN·043", "P1", "BASE"));
        await game.Act("P1", new ActivateAbilityCommand("CLAW", "EMPOWER:0:0", [])); await game.Top();
        Assert.True(game.State.CardObjects["CLAW"].IsEmpowered);
        Assert.Empty(game.State.StackItems); Assert.Null(game.State.PendingPayment); await game.Replay();
    }

    [Fact]
    public async Task ObserversOfPlayedCardsIgnoreAResourceSkill()
    {
        Assert.True(P6TokenFactoryCatalog.TryGetByCardNo("UNL·T05", out var factory));
        var state = Put(Put(Create(), "OBSERVER", "RAD·057/167", "P1", "BASE"), "GOLD", "SFD·033/221", "P1", "BASE");
        var game = new Driver(Change(state, "GOLD", _ => factory.CreateObject("GOLD", "P1", "P1")));
        await game.Act("P1", new ActivateAbilityCommand("GOLD", P4ActivatedAbilityCatalog.GoldTokenUnlResourceAbilityId, []));
        Assert.DoesNotContain("GOLD", game.State.PlayerZones["P1"].Base);
        Assert.Empty(game.State.StackItems); Assert.Null(game.State.PendingPayment); await game.Replay();
    }

    [Fact]
    public async Task RecoveryRejectsACardObserverThatClaimsASkill()
    {
        const string guide = "RAD·057/167";
        var state = ZedLegendBanishTests.Legend(Put(Create(), "CLAW", "VEN·043", "P1", "BASE"), "VEN·145");
        var game = new Driver(Put(state, "GUIDE", guide, "P1", "HAND"));
        await game.Act("P1", new ActivateAbilityCommand("CLAW", "EMPOWER:0:0", [])); await game.Top();
        var item = Assert.Single(game.State.StackItems); var context = item.HighCostPlayObserver!;
        Assert.NotNull(context.SkillPlay);
        var onField = RadUnitEffectTestFixture.Place(game.State, "GUIDE", "P1", "BASE");
        var binding = new ObjectBinding("GUIDE", onField.CardObjects["GUIDE"].ObjectGeneration);
        var forged = item with { SourceObjectId = "GUIDE", CardNo = guide, EffectKind = CoreRuleEngine.CardPlayBasePowerEffect,
            HighCostPlayObserver = context with { Source = binding, CardNo = guide, FaceRevision = 0,
                RuleTextInstanceId = $"PRINTED:GUIDE:{binding.Generation}", SourceTokenFactoryCardNo = null } };
        Assert.False(CoreRuleEngine.ValidHighCostStack(onField with { StackItems = [forged] }, forged));
    }

    [Theory]
    [InlineData("P1", "RAD·049/167", 1)] [InlineData("P2", "RAD·049/167", 1)]
    [InlineData("P1", "RAD·127/167", 2)] [InlineData("P2", "RAD·127/167", 2)]
    public async Task FlameRaiderMakesEitherPlayersUnitTokensEnterReady(string player, string maker, int count)
    {
        var state = Put(Put(Create(), "RAIDER", "RAD·019/167", "P1", "BASE"), "MAKER", maker, player, "HAND");
        var game = new Driver(Turn(state, player));
        await game.Act(player, new PlayCardCommand("MAKER", maker, []));
        while (game.State.StackItems.Count > 0) await game.Top();
        var tokens = game.State.CardObjects.Values.Where(TokenObjectRules.IsToken).ToArray();
        Assert.Equal(count, tokens.Length);
        Assert.All(tokens, token => { Assert.Contains(token.ObjectId, game.State.PlayerZones[player].Base);
            Assert.False(token.IsExhausted); });
        await game.Replay();
    }

    [Fact]
    public async Task FlameRaiderDoesNotReadyDormantEquipmentTokens()
    {
        var state = Put(Put(Create(), "RAIDER", "RAD·019/167", "P1", "BASE"), "FARE", "RAD·100/167", "P1", "HAND");
        var game = new Driver(Turn(state, "P1"));
        await game.Act("P1", new PlayCardCommand("FARE", "RAD·100/167", []));
        while (game.State.StackItems.Count > 0) await game.Top();
        Assert.True(Assert.Single(Gold(game.State)).IsExhausted); await game.Replay();
    }
}
