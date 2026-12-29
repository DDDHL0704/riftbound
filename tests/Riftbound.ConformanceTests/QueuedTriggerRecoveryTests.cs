using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using static Riftbound.ConformanceTests.RadGearTestPosition;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

/// <summary>
/// CN 383.3.d: a player puts their simultaneous triggers in order. A match saved while they are waiting is read back whatever set
/// them off, and goes on from there. The driver saves, checks, restores and replays after every command.
/// </summary>
public sealed class QueuedTriggerRecoveryTests
{
    private const string Harbor = "OGN·143/298", Progress = "SFD·075/221", Ball = "RAD·146/167", Map = "UNL-085/219";

    [Fact]
    public async Task KarloxMillAndBothFiorasWaitForOrderingAcrossRestore()
    {
        var state = Put(VenEmpowerInteractionTests.InBase("VEN·114"), "SMOKE", "OGN·093/298", "P1", "HAND");
        state = Put(state, "MUNDO", "OGN·109/298", "P2", "BASE");
        foreach (var id in new[] { "F1", "F2" }) state = Put(state, id, "SFD·180/221", "P2", "BASE");
        var game = new Driver(state with { RunePools = new Dictionary<string, RunePool>(state.RunePools) { ["P1"] = new(20, 20) } });
        await game.Act("P1", new PlayCardCommand("SMOKE", "OGN·093/298", ["MUNDO"]));
        await game.Top();
        Assert.Equal(2, CurrentPowerTargetTests.DisplayPower(game.State, "MUNDO"));
        await VenEmpowerInteractionTests.EmpowerKarlox(game, 3);
        Assert.Equal(5, CurrentPowerTargetTests.DisplayPower(game.State, "MUNDO"));
        Assert.True(Waiting(game));
        Assert.Single(game.State.TriggerQueue, t => t.TriggeredByEventKind == "EMPOWER_MILL_COMPLETED");
        Assert.Equal(2, game.State.TriggerQueue.Count(t => t.SourceObjectId is "F1" or "F2"));
        await game.ColdCheckpoint();
        while (true)
        {
            if (game.State.PendingCardChoice is { ChoiceWindow: "TRIGGER_CONFIRMATION", PlayerId: "P1" } choice)
                await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, []));
            else if (!await Advance(game)) break;
        }
        Assert.Empty(game.State.TriggerQueue);
        Assert.Empty(game.State.StackItems);
        Assert.Equal(3, game.State.PlayerZones["P2"].Graveyard.Count);
        await game.Replay();
    }

    [Fact]
    public async Task ReplayRejectsAChangedEventKindInTheSavedQueue()
    {
        var initial = Put(Put(Create(), "HERON", "VEN·044", "P1", "BATTLEFIELD", "BF"), "HERON2", "VEN·044", "P1", "BATTLEFIELD", "BF");
        initial = Put(initial, "FIRST", "OGN·083/298", "P1", "HAND");
        var game = new Driver(initial);
        await game.Act("P1", new PlayCardCommand("FIRST", "OGN·083/298", []));
        while (!Waiting(game)) Assert.True(await Advance(game));
        await game.Replay();
        var queue = game.State.TriggerQueue.ToArray();
        queue[0] = queue[0] with { TriggeredByEventKind = "CHANGED_EVENT" };
        var replay = await MatchActionLogReplayer.VerifyFinalStateAsync(initial, game.Commands(),
            game.State with { TriggerQueue = queue }, new CoreRuleEngine(), default, game.Events());
        Assert.False(replay.IsMatch);
        Assert.Equal(MatchStateHasher.Hash(game.State), replay.ReplayedStateHash);
        Assert.Contains(replay.Errors, error => error.Contains("replayed final state hash", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("FIRST_CARD_PLAYED")]
    [InlineData("SECOND_CARD_DRAWN")]
    [InlineData("UNIT_RETURNED_TO_HAND")]
    [InlineData("BOON_GRANTED")]
    [InlineData("OBJECTS_READIED")]
    [InlineData("UNIT_READIED")]
    [InlineData("EQUIPMENT_READIED")]
    [InlineData("ABILITY_ACTIVATED")]
    [InlineData("STACK_ITEM_RESOLVED")]
    [InlineData("ABILITY_RESOLVED")]
    [InlineData("SOURCE_MIGHT_REACHED")]
    [InlineData("BATTLEFIELD_SCORED")]
    [InlineData("SCORE_GAINED")]
    [InlineData("SCORE_GAIN_PREVENTED")]
    [InlineData("BATTLEFIELD_SCORE_REPLACED_BY_DRAW")]
    [InlineData("EQUIPMENT_MOVED_TO_BATTLEFIELD")]
    [InlineData("EQUIPMENT_MOVED_TO_BASE")]
    public async Task TriggersWaitingForTheirOrderAreReadBackAndResolve(string kind)
    {
        var (game, after) = await Set(kind);
        while (!Waiting(game)) Assert.True(await Advance(game), "Nothing waits for an order: "
            + string.Join(", ", game.State.TriggerQueue.Select(trigger => trigger.TriggeredByEventKind)));
        Assert.Contains(game.State.TriggerQueue, trigger => trigger.TriggeredByEventKind == kind);
        await game.ColdCheckpoint();
        while (await Advance(game)) { }
        Assert.Empty(game.State.TriggerQueue);
        Assert.Empty(game.State.StackItems);
        after(game.State);
        await game.Replay();
    }

    private static async Task<(Driver Game, Action<MatchState> After)> Set(string kind)
    {
        var state = Create();
        switch (kind)
        {
            case "FIRST_CARD_PLAYED":
            {
                state = Put(Put(state, "HERON", "VEN·044", "P1", "BATTLEFIELD", "BF"), "HERON2", "VEN·044", "P1", "BATTLEFIELD", "BF");
                var game = new Driver(Put(state, "FIRST", "OGN·083/298", "P1", "HAND"));
                await game.Act("P1", new PlayCardCommand("FIRST", "OGN·083/298", []));
                return (game, s => Assert.Equal(2, s.UntilEndOfTurnEffects.Count(effect => effect.StartsWith("HERON_NEXT_CARD_COST_REDUCTION:", StringComparison.Ordinal))));
            }
            case "SECOND_CARD_DRAWN":
            {
                state = Put(Put(state, "GEM", "UNL-074/219", "P1", "BASE"), "GEM2", "UNL-074/219", "P1", "BASE");
                var game = new Driver(Put(state, "LEARN", "OGN·083/298", "P1", "HAND"));
                await game.Act("P1", new PlayCardCommand("LEARN", "OGN·083/298", []));
                return (game, s => Assert.Equal(8, s.CardObjects["ALLY"].Power));
            }
            case "UNIT_RETURNED_TO_HAND":
            {
                state = Create("UNL-214/219");
                foreach (var id in new[] { "SMALL", "SMALL2" }) state = Put(state, id, "OGN·013/298", "P1", "BATTLEFIELD", "BF");
                foreach (var id in new[] { "RUNE", "RUNE2" }) state = Put(state, id, "UNL-R01", "P1", "RUNE_DECK");
                var game = new Driver(Put(state, "LANTERN", "UNL-132/219", "P1", "HAND"));
                await game.Act("P1", new PlayCardCommand("LANTERN", "UNL-132/219", [], Destination: "BASE"));
                return (game, s => Assert.All(new[] { "RUNE", "RUNE2" }, id => Assert.Contains(id, s.PlayerZones["P1"].Base)));
            }
            case "BOON_GRANTED":
            {
                const string lee = "OGN·078/298";
                state = Put(Put(state, "YARD", "OGN·152/298", "P1", "BASE"), "YARD2", "OGN·152/298", "P1", "BASE");
                var game = new Driver(Put(state, "LEE", lee, "P1", "BASE"));
                await game.Act("P1", new ActivateAbilityCommand("LEE", P4ActivatedAbilityCatalog.GetAll().Single(ability =>
                    ability.SourceCardNo == lee && ability.Kind == ActivatedAbilityKinds.GrantSelfBoon).AbilityId, []));
                return (game, s => {
                    Assert.True(s.CardObjects["YARD"].IsExhausted && s.CardObjects["YARD2"].IsExhausted);
                    Assert.False(s.CardObjects["LEE"].IsExhausted);
                });
            }
            case "OBJECTS_READIED":
            {
                state = Exhausted(Put(Put(state, "HARBOR", Harbor, "P1", "BASE"), "ALLY2", "OGN·219/298", "P1", "BASE"), "ALLY", "ALLY2");
                var game = new Driver(state);
                await game.Act("P1", new EndTurnCommand());
                while (await Advance(game)) { }
                await game.Act("P2", new EndTurnCommand());
                return (game, s => Assert.Equal((5, 5), (s.CardObjects["ALLY"].Power, s.CardObjects["ALLY2"].Power)));
            }
            case "UNIT_READIED":
            {
                state = Exhausted(Put(Put(state, "HARBOR", Harbor, "P1", "BASE"), "HARBOR2", Harbor, "P1", "BASE"), "ALLY");
                var game = new Driver(Put(state, "READY", "OGN·146/298", "P1", "HAND"));
                await game.Act("P1", new PlayCardCommand("READY", "OGN·146/298", ["ALLY"]));
                return (game, s => Assert.Equal(6, s.CardObjects["ALLY"].Power));
            }
            case "EQUIPMENT_READIED":
            {
                state = Put(Put(state, "HARBOR", Harbor, "P1", "BASE"), "HARBOR2", Harbor, "P1", "BASE");
                state = Put(Put(state, "JAYCE", "VEN·149", "P1", "LEGEND"), "GEAR", Ball, "P1", "BASE");
                state = state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) { ["GEAR"] =
                    new("GEAR", cardNo: Ball, power: 4, tags: [CardObjectTags.UnitCard, CardObjectTags.EquipmentCard], ownerId: "P1", controllerId: "P1", isExhausted: true) } };
                var game = new Driver(state);
                await game.Act("P1", new LegendActCommand("JAYCE", LegendActionAbilityCatalog.JayceLegendReadyOneAbilityId, ["GEAR"], ["SPEND_MANA:1"]));
                return (game, s => Assert.Equal(6, s.CardObjects["GEAR"].Power));
            }
            case "ABILITY_ACTIVATED":
            {
                Assert.True(P6TokenFactoryCatalog.TryGetByCardNo("UNL·T05", out var gold));
                state = Put(TwoProgress(state), "GOLD", "SFD·033/221", "P1", "BASE");
                var game = new Driver(state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
                    ["GOLD"] = gold.CreateObject("GOLD", "P1", "P1") } });
                await game.Act("P1", new ActivateAbilityCommand("GOLD", P4ActivatedAbilityCatalog.GetAll()
                    .Single(ability => ability.SourceCardNo == "UNL·T05" && ability.IsResourceSkill).AbilityId, []));
                return (game, s => Assert.Equal((4, 4), (s.CardObjects["PROGRESS"].Power, s.CardObjects["PROGRESS2"].Power)));
            }
            case "STACK_ITEM_RESOLVED":
            {
                state = Put(TwoProgress(state), "HOST", "OGN·017/298", "P1", "BASE");
                state = RadUnitEffectTestFixture.Place(state, "ENEMY", "P2", "BATTLEFIELD", "OTHER");
                var game = new Driver(state);
                await game.Act("P1", new ActivateAbilityCommand("HOST", PrintedExhaustAbilityTests.Ability(state), ["ENEMY"]));
                return (game, s => Assert.Equal((4, 4), (s.CardObjects["PROGRESS"].Power, s.CardObjects["PROGRESS2"].Power)));
            }
            case "ABILITY_RESOLVED":
            {
                // One observes the seven mana of the skill, the other the empowerment it leaves.
                state = Put(Put(state, "NASUS", "VEN·145", "P1", "LEGEND"), "AMBESSA", "VEN·153", "P1", "LEGEND");
                state = Exhausted(Put(Put(state, "CLAW", "VEN·043", "P1", "BASE"), "RUNE", "UNL-R02", "P1", "BASE"), "RUNE");
                var game = new Driver(state);
                await game.Act("P1", new ActivateAbilityCommand("CLAW", "EMPOWER:0:0", []));
                return (game, s => Assert.True(s.CardObjects["NASUS"].IsExhausted && !s.CardObjects["RUNE"].IsExhausted
                    && s.CardObjects["AMBESSA"].IsEmpowered));
            }
            case "SOURCE_MIGHT_REACHED":
            {
                state = Put(Put(state, "CROC", "VEN·092", "P1", "BASE"), "CROC2", "VEN·092", "P1", "BASE");
                state = state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
                    ["CROC"] = state.CardObjects["CROC"] with { Power = 9 }, ["CROC2"] = state.CardObjects["CROC2"] with { Power = 9 } } };
                var game = new Driver(Put(state, "BOND", "SFD·151/221", "P1", "HAND"));
                await game.Act("P1", new PlayCardCommand("BOND", "SFD·151/221", ["CROC", "CROC2"]));
                return (game, s => Assert.True(s.CardObjects["CROC"].IsEmpowered && s.CardObjects["CROC2"].IsEmpowered));
            }
            case "BATTLEFIELD_SCORED":
            {
                state = (await OfficialBattlefieldReplacementTests.CreateBrush(OfficialBattlefieldReplacementTests.Position())).State;
                state = OfficialBattlefieldReplacementTests.NextHold(OfficialBattlefieldReplacementTests.WithoutLegend(state));
                var game = new Driver(Put(state, "ILLAOI", "VEN·109", "P1", "BATTLEFIELD", "BF"));
                await game.Act("P1", new PassPriorityCommand());
                return (game, s => {
                    Assert.Equal("OGN·296/298", s.CardObjects["BF"].CardNo);
                    Assert.Contains(s.CardObjects.Values, card => card.ObjectId != "UNIT" && card.Power == 1 && card.ControllerId == "P1");
                });
            }
            case "SCORE_GAINED" or "SCORE_GAIN_PREVENTED" or "BATTLEFIELD_SCORE_REPLACED_BY_DRAW":
            {
                state = Put(Put(state, "MAP", Map, "P2", "BASE"), "MAP2", Map, "P2", "BASE");
                if (kind == "SCORE_GAIN_PREVENTED")
                    state = Put(Put(state, "THIRD", "OGN·294/298", "P2", "BATTLEFIELD", "THIRD"), "TIANNA", "SFD·060/221", "P2", "BATTLEFIELD", "THIRD");
                if (kind == "BATTLEFIELD_SCORE_REPLACED_BY_DRAW")
                    state = state with { PlayerScores = new Dictionary<string, int> { ["P1"] = 7, ["P2"] = 0 } };
                var game = new Driver(state);
                await game.Act("P1", new MoveUnitCommand("ALLY", "BASE", "BATTLEFIELD:OTHER", []));
                return (game, s => Assert.Equal(2, s.PlayerZones["P2"].Hand.Count));
            }
            case "EQUIPMENT_MOVED_TO_BATTLEFIELD":
            {
                const string order = "RAD·033/167", mode = "MOVE_DEPLOYED_EQUIPMENT";
                state = Put(Put(state, "SPELL", order, "P1", "HAND"), "GATE", "SFD·078/221", "P1", "BASE");
                state = Deployed(Put(Put(state, "BALL", Ball, "P1", "BASE"), "BALL2", Ball, "P1", "BASE"), "BALL", "BALL2");
                var game = new Driver(state);
                await game.Act("P1", new ActivateAbilityCommand("GATE", P4ActivatedAbilityCatalog.NextSpellEchoAbilityId, []));
                await game.Top();
                await game.PlayQuoted("P1", new PlayCardCommand("SPELL", order, ["BALL", "BF"], mode, ["ECHO"], Destination: "BATTLEFIELD:BF")
                    { RepeatChoices = [new(mode, ["BALL2", "BF"], Destination: "BATTLEFIELD:BF")] });
                return (game, s => Assert.Equal(2, s.PlayerZones["P1"].Hand.Count));
            }
            case "EQUIPMENT_MOVED_TO_BASE":
            {
                // Taking the equipment makes Ornn powerful, so both friendly Fioras need an order.
                state = Put(state, "FIORA2", "SFD·180/221", "P1", "BASE");
                state = Put(Put(state, "ORNN", "SFD·085/221", "P1", "BASE"), "FIORA", "SFD·180/221", "P1", "BASE");
                state = Deployed(Put(state, "BALL", Ball, "P2", "BATTLEFIELD", "OTHER"), "BALL");
                var game = new Driver(Put(state, "AKSHAN", "SFD·109/221", "P1", "HAND"));
                await game.Act("P1", new PlayCardCommand("AKSHAN", "SFD·109/221", [], OptionalCosts: ["SPEND_POWER:2:ORANGE"], Destination: "BASE"));
                return (game, s => Assert.Equal("P1", s.CardObjects["BALL"].ControllerId));
            }
            default: throw new ArgumentOutOfRangeException(nameof(kind), kind, null);
        }
    }

    private static MatchState TwoProgress(MatchState state)
        => Put(Put(state, "PROGRESS", Progress, "P1", "BASE"), "PROGRESS2", Progress, "P1", "BASE");

    private static MatchState Exhausted(MatchState state, params string[] ids) => Change(state, ids, card => card with { IsExhausted = true });

    private static MatchState Deployed(MatchState state, params string[] ids)
        => Change(state, ids, card => card with { Tags = [.. card.Tags, CardEquipmentKeywordNames.Deploy] });

    private static MatchState Change(MatchState state, string[] ids, Func<CardObjectState, CardObjectState> change)
        => state with { CardObjects = state.CardObjects.ToDictionary(card => card.Key, card => ids.Contains(card.Key) ? change(card.Value) : card.Value) };

    private static bool Waiting(Driver game) => ResolutionResult.HasOpenOrderTriggersWindow(game.State);

    /// <summary>Answers whatever is asked: takes every offer, puts simultaneous triggers in the opposite order, and otherwise passes.</summary>
    private static async Task<bool> Advance(Driver game)
    {
        var state = game.State;
        if (state.PendingRuleChoice is { Request: { } request })
            await game.Act(request.PlayerId, new PayCostCommand(request.Id, "RULE_REPLACEMENT", [request.Options[0].Id]));
        else if (state.PendingCardChoice is { } choice)
            await game.Act(choice.PlayerId, new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow,
                choice.LegalObjectIds.Contains("DRAW") ? ["DRAW"] : choice.LegalObjectIds.Take(Math.Max(1, choice.RequiredCount)).ToArray()));
        else if (state.PendingPayment is { } payment)
            await game.Act(payment.PlayerId, new PayCostCommand(payment.PaymentId, payment.PaymentWindow,
                [payment.LegalPaymentChoiceIds.First(id => id != "DECLINE")]));
        else if (Waiting(game))
            await game.Act(ResolutionResult.OrderTriggersOrderingPlayerId(state)!,
                new OrderTriggersCommand(OrderedTriggerIds: CoreRuleEngine.TriggerOrderGroups(state).SelectMany(group => group.Reverse()).ToArray()));
        else if (state.PriorityPlayerId is { } priority) await game.Act(priority, new PassPriorityCommand());
        else if (state.SpellDuelState is { IsActive: true, FocusPlayerId: { } focus }) await game.Act(focus, new PassFocusCommand());
        else return false;
        return true;
    }
}
