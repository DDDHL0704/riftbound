using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;
using static Riftbound.ConformanceTests.DuelBecomesBattleTests;
using static Riftbound.ConformanceTests.RadGearTestPosition;
using static Riftbound.ConformanceTests.RadUnitEffectTestFixture;

namespace Riftbound.ConformanceTests;

// The journal driver cold-restores, retries and replays every accepted command.
public sealed class BattlefieldStepTimingTests
{
    private static long Sequence(Driver game, string kind) =>
        Assert.Single(game.Events(), e => e.Event.Kind == kind).Sequence;

    [Fact]
    public async Task WalkAcceptsADuelImmediatelyAfterCounteringAkalisMovementSkill()
    {
        var state = Place(Create(), "ALLY", "P1", "BATTLEFIELD", "BF");
        state = Place(state, "ENEMY", "P2", "BATTLEFIELD", "OTHER");
        state = Put(state, "AKALI", "VEN·021", "P1", "BASE");
        var game = new Driver(Put(state, "COUNTER", "SFD·045/221", "P2", "HAND"));
        var checks = new BattlefieldWalkChecks();
        async Task Step(string player, GameCommand command)
        {
            var before = game.State;
            var result = await game.TryAct(player, command);
            Assert.True(result.Accepted, result.ErrorMessage);
            checks.Step(1, before, player, command, result);
        }
        await Step("P1", new MoveUnitCommand("AKALI", "BASE", "BATTLEFIELD:OTHER"));
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        await Step("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["ENEMY"]));
        var skill = Assert.Single(game.State.StackItems);
        Assert.Equal("AKALI", skill.SourceObjectId);
        if (game.State.PriorityPlayerId == "P1") await Step("P1", new PassPriorityCommand());
        await Step("P2", new PlayCardCommand("COUNTER", "SFD·045/221", [skill.StackItemId]));
        await Step(game.State.PriorityPlayerId!, new PassPriorityCommand());
        await Step(game.State.PriorityPlayerId!, new PassPriorityCommand());
        var countered = Assert.Single(game.Events(), e => e.Event.Kind == "STACK_ITEM_COUNTERED");
        var duel = Assert.Single(game.Events(), e => e.Event.Kind == "SPELL_DUEL_STARTED");
        Assert.Equal(skill.StackItemId, countered.Event.Payload["stackItemId"]);
        Assert.Equal(countered.Tick, duel.Tick);
        Assert.True(countered.Sequence < duel.Sequence);
        Assert.Equal(1, checks.Duels);
        Assert.Equal(0, game.State.CardObjects["ENEMY"].Damage);
        Assert.Equal("P1", game.State.FocusPlayerId);
        await game.Replay();
    }

    // CN 309.2, 319.5, 323.5, 468.2–5. Seat of Power counts the fields
    // currently controlled when its conquest ability resolves.
    [Fact]
    public async Task LastBreathResponseVacatesTheOtherFieldBeforeSeatOfPowerConquest()
    {
        var state = Place(Create(), "ALLY", "P1", "BATTLEFIELD", "BF");
        state = Put(state, "OTHER", "SFD·217/221", "P2", "BATTLEFIELD", "OTHER");
        state = Put(state, "SENTINEL", "OGN·096/298", "P2", "BATTLEFIELD", "OTHER");
        state = Put(state, "SERGEANT", "OGN·219/298", "P1", "BASE");
        state = Put(state, "RUNE", "UNL-R04", "P1", "RUNE_DECK");
        var game = new Driver(Put(state, "BACK", "OGN·104/298", "P1", "HAND"));
        await game.Act("P1", new MoveUnitCommand("SERGEANT", "BASE", "BATTLEFIELD:OTHER"));
        await PassTheFocus(game);
        await game.Act("P1", new DeclareBattleCommand("OTHER", ["SERGEANT"], ["SENTINEL"], ["COMBAT_ASSIGNMENT"]));
        Assert.Equal("CLEANUP_TRIGGERS", game.State.PendingBattleResult!.Stage);
        Assert.Equal("SENTINEL", Assert.Single(game.State.StackItems).SourceObjectId);
        await Until(game, () => game.State.PriorityPlayerId == "P1");
        await game.Act("P1", new PlayCardCommand("BACK", "OGN·104/298", ["ALLY"]));
        await game.Top();
        Assert.Contains("ALLY", game.State.PlayerZones["P1"].Hand);
        Assert.Equal("P1", game.State.BattlefieldStates["BF"].ControllerId);
        Assert.Equal("SENTINEL", Assert.Single(game.State.StackItems).SourceObjectId);
        await game.Top();
        Assert.Null(game.State.BattlefieldStates["BF"].ControllerId);
        Assert.Equal("P1", game.State.BattlefieldStates["OTHER"].ControllerId);
        Assert.Equal("OTHER", Assert.Single(game.State.StackItems).SourceObjectId);
        var lost = Sequence(game, "BATTLEFIELD_CONTROL_LOST");
        Assert.True(Sequence(game, "CARD_DRAWN") < lost);
        Assert.True(lost < Sequence(game, "BATTLE_RESULT_DETERMINED"));
        Assert.True(lost < Sequence(game, "BATTLEFIELD_CONQUERED"));
        await game.Top();
        Assert.Null(game.State.PendingBattleResult);
        Assert.Equal(1, game.State.PlayerScores["P1"]);
        Assert.Equal(["ALLY"], game.State.PlayerZones["P1"].Hand);
        Assert.Equal(state.PlayerZones["P1"].MainDeck, game.State.PlayerZones["P1"].MainDeck);
        Assert.Equal("P2", Assert.Single(game.Events(), e => e.Event.Kind == "CARD_DRAWN").Event.Payload["playerId"]);
        await game.Replay();
    }

    // CN 310.1, 315.2–4, 323.7–12. The saved step is the next task, not
    // the source of the ability being answered. It resumes only after combat.
    [Theory]
    [InlineData("SCORE", false)]
    [InlineData("SCORE", true)]
    [InlineData("CHANNEL", false)]
    [InlineData("MAIN", false)]
    public async Task BeginningAmbushFinishesBeforeTheNextTurnStep(string nextStep, bool extraTurn)
    {
        var defender = extraTurn ? "P1" : "P2";
        var attacker = extraTurn ? "P2" : "P1";
        var beforeHold = nextStep == "SCORE";
        var state = Create(beforeHold ? "OGN·296/298" : "OGN·280/298");
        state = CommonTriggerTimingTests.Change(state, "OTHER", field => field with { ControllerId = null });
        state = Place(state, "BF", defender, "BATTLEFIELD", "BF");
        state = Put(state, "PORO", "OGN·210/298", defender, "BATTLEFIELD", "BF");
        state = Put(state, "RENGAR", "UNL-120/219", attacker, "HAND");
        if (beforeHold)
        {
            Assert.True(P6TokenFactoryCatalog.TryGetByCardNo(P6TokenFactoryCatalog.FaerieTokenCardNo, out var faerie));
            state = CommonTriggerTimingTests.Change(state, extraTurn ? "ALLY" : "ENEMY",
                card => faerie.CreateObject(card.ObjectId, defender, defender, false));
            state = state with { PlayerScores = new Dictionary<string, int> { [defender] = 7, [attacker] = 0 } };
        }
        if (nextStep == "MAIN") state = Put(state, "GEM", "UNL-074/219", defender, "BASE");
        if (extraTurn) state = Put(state, "WARP", "OGN·122/298", defender, "HAND");
        var runes = Enumerable.Range(1, 6).Select(i => "FUND-" + i).ToArray();
        foreach (var id in runes) state = Put(state, id, "UNL-R04", attacker, "BASE");
        foreach (var id in new[] { "R1", "R2" }) state = Put(state, id, "UNL-R01", defender, "RUNE_DECK");

        var game = new Driver(state);
        if (extraTurn)
        {
            await game.Act("P1", new PlayCardCommand("WARP", "OGN·122/298", []));
            await game.Top();
            Assert.Equal(defender, game.State.ExtraTurnPlayerId);
        }
        await game.Act("P1", new EndTurnCommand());
        Assert.Equal(defender, game.State.TurnPlayerId);
        if (beforeHold) Assert.NotNull(Assert.Single(game.State.StackItems).EphemeralStart);
        else Assert.Equal("BF", Assert.Single(game.State.StackItems).SourceObjectId);
        if (nextStep == "MAIN")
        {
            // The held draw makes the normal draw the second one, triggering Frozen Gem.
            await game.Top();
            var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
            await game.Act(defender, new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["ENEMY"]));
            Assert.Equal("GEM", Assert.Single(game.State.StackItems).SourceObjectId);
        }
        Assert.Equal(nextStep, game.State.TurnStartStep);
        await Until(game, () => game.State.PriorityPlayerId == attacker);
        await game.TapRunes(attacker, runes.Take(5));
        await game.Act(attacker, new RecycleRuneCommand(runes[5]));
        await game.Act(attacker, new PlayCardCommand("RENGAR", "UNL-120/219", [], Destination: "BATTLEFIELD:BF"));
        await game.Top();
        Assert.Equal("RENGAR", Assert.Single(game.State.BattleState.AttackerObjectIds));
        Assert.Equal(attacker, game.State.FocusPlayerId);
        Assert.Equal("当前玩家可让过焦点", game.PromptFor(attacker).Reason);
        foreach (var player in new[] { attacker, defender })
        {
            var timing = game.SnapshotFor(player).Timing;
            Assert.Equal(MatchPhases.TurnStart, timing["phase"]);
            Assert.Equal(nextStep, timing["turnStartStep"]);
            Assert.Equal(TimingStates.SpellDuelOpen, timing["timingState"]);
        }
        Assert.DoesNotContain(game.Events(), e => e.Event.Kind == "MAIN_PHASE_BEGAN");
        if (nextStep != "MAIN") Assert.DoesNotContain(game.Events(), e => e.Event.Kind == "RUNES_CALLED");
        var hash = MatchStateHasher.Hash(game.State);
        var denied = await game.TryAct(defender, new PassPriorityCommand());
        Assert.False(denied.Accepted);
        Assert.Empty(denied.Events);
        Assert.Equal(hash, MatchStateHasher.Hash(game.State));
        await PassTheFocus(game);
        Assert.Equal(nextStep, game.State.TurnStartStep);
        Assert.Contains(CommandTypes.DeclareBattle, game.PromptFor(attacker).EnabledActions());
        await game.Act(attacker, new DeclareBattleCommand("BF", ["RENGAR"], ["PORO"], ["COMBAT_ASSIGNMENT"]));

        Assert.Null(game.State.TurnStartStep);
        Assert.Equal((MatchPhases.Main, defender, defender), (game.State.Phase, game.State.TurnPlayerId, game.State.ActivePlayerId));
        Assert.Equal(MatchStatuses.InProgress, game.State.Status);
        Assert.Equal(attacker, game.State.BattlefieldStates["BF"].ControllerId);
        Assert.Equal(beforeHold ? 7 : 1, game.State.PlayerScores[defender]);
        Assert.Equal(beforeHold ? 0 : 1, game.Events().Count(e => e.Event.Kind == "BATTLEFIELD_HELD"));
        Assert.Single(game.Events(), e => e.Event.Kind == "TURN_START_BEGAN");
        Assert.Empty(game.State.PlayerZones[defender].RuneDeck);
        Assert.Equal(state.PlayerZones[defender].MainDeck.Take(beforeHold ? 1 : 2), game.State.PlayerZones[defender].Hand);
        var closed = Sequence(game, "BATTLE_CLOSED");
        var channel = Sequence(game, "RUNES_CALLED");
        Assert.Equal(nextStep == "MAIN", channel < closed);
        Assert.True(closed < Sequence(game, "MAIN_PHASE_BEGAN"));
        await game.Replay();
    }

    // CN 315.2–4, 323.7–12. In each case the same Ambush interrupts the
    // remaining turn-start tasks. Only a battle during Hold is in the beginning phase.
    [Theory]
    [InlineData("CHANNEL", true)]  // Imperial Willow's Hold
    [InlineData("DRAW", false)]   // the eighth rune makes Yi mighty
    [InlineData("MAIN", false)]   // Frozen Gem after the normal draw
    public async Task AmbushDeathUsesThePhaseOfTheInterruptedTask(string next, bool beginning)
    {
        var state = Create("OGN·280/298") with { TurnPlayerId = "P2", ActivePlayerId = "P2",
            RunePools = new Dictionary<string, RunePool> { ["P1"] = RunePool.Empty, ["P2"] = RunePool.Empty } };
        state = CommonTriggerTimingTests.Change(state, "OTHER", field => field with { ControllerId = null });
        state = Place(state, "ENEMY", "P2", "MAIN_DECK");
        state = Put(state, "ALLY", "UNL-172/219", "P1", "BATTLEFIELD", "BF");
        state = Put(state, "SHARD", "UNL-174/219", "P1", "BASE");
        state = Put(state, "RENGAR", "UNL-120/219", "P2", "HAND");
        if (next == "MAIN") state = Put(state, "GEM", "UNL-074/219", "P1", "BASE");
        if (next == "DRAW")
        {
            state = Put(state, "YI", "OGS·004/024", "P1", "BASE");
            state = Put(state, "FIORA", "SFD·205/221", "P1", "LEGEND");
            for (var i = 0; i < 6; i++) state = Put(state, "READY" + i, "UNL-R01", "P1", "BASE");
        }
        foreach (var id in new[] { "R1", "R2" }) state = Put(state, id, "UNL-R01", "P1", "RUNE_DECK");
        var runes = Enumerable.Range(0, 6).Select(i => "RED" + i).ToArray();
        foreach (var id in runes) state = Put(state, id, "UNL-R04", "P2", "BASE");

        var game = new Driver(state);
        await game.Act("P2", new EndTurnCommand());
        Assert.Equal("BF", Assert.Single(game.State.StackItems).SourceObjectId);
        if (!beginning)
        {
            await game.Top();
            var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
            if (next == "DRAW")
            {
                var skill = Assert.Single(game.State.StackItems).MightySkill!;
                Assert.Equal(("YI", 4, 8), (skill.Unit.ObjectId, skill.BeforeMight, skill.AfterMight));
            }
            await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow,
                next == "MAIN" ? ["ALLY"] : choice.LegalObjectIds.Take(1).ToArray()));
            Assert.Equal(next == "MAIN" ? "GEM" : "FIORA", Assert.Single(game.State.StackItems).SourceObjectId);
        }
        await Until(game, () => game.State.PriorityPlayerId == "P2");
        await game.TapRunes("P2", runes.Take(5));
        await game.Act("P2", new RecycleRuneCommand(runes[5]));
        await game.Act("P2", new PlayCardCommand("RENGAR", "UNL-120/219", [], Destination: "BATTLEFIELD:BF"));
        await Until(game, () => game.State.FocusPlayerId != null);
        await PassTheFocus(game);
        Assert.Equal(next, game.State.TurnStartStep);
        Assert.Equal(next == "MAIN" ? 2 : 1, game.State.PlayerZones["P1"].Hand.Count);
        Assert.Equal(next == "MAIN" ? 5 : 3, CoreRuleEngine.ResolveCurrentFieldUnitPower(game.State, game.State.CardObjects["ALLY"]));
        Assert.Equal(6, CoreRuleEngine.ResolveCurrentFieldUnitPower(game.State, game.State.CardObjects["RENGAR"]));
        await game.Act("P2", new DeclareBattleCommand("BF", ["RENGAR"], ["ALLY"], ["COMBAT_ASSIGNMENT"]));
        Assert.Contains("ALLY", game.State.PlayerZones["P1"].Graveyard);
        Assert.Equal(beginning, game.State.DeathLedger!.StartPhaseUnitControllers?.Contains("P1") == true);
        Assert.Equal(beginning ? 1 : 0, game.Events().Count(e => e.Event.Kind == "TRIGGER_QUEUED"
            && Equals(e.Event.Payload.GetValueOrDefault("sourceObjectId"), "SHARD")));
        if (beginning)
        {
            await Until(game, () => game.State.PendingRuleChoice != null);
            await HousecleaningChoiceTests.Choose(game, "P2", "RENGAR");
        }
        await Until(game, () => game.State.Phase == MatchPhases.Main);
        Assert.Equal(beginning ? null : "P2", game.State.BattlefieldStates["BF"].ControllerId);
        Assert.Equal(beginning ? 0 : 1, game.State.PlayerScores["P2"]);
        Assert.Equal(beginning, game.State.PlayerZones["P2"].Graveyard.Contains("RENGAR"));
        Assert.Equal(state.PlayerZones["P1"].MainDeck.Take(beginning ? 4 : 3), game.State.PlayerZones["P1"].Hand);
        Assert.Single(game.Events(), e => e.Event.Kind == "BATTLEFIELD_HELD");
        Assert.Single(game.Events(), e => e.Event.Kind == "MAIN_PHASE_BEGAN");
        await game.Replay();
    }
}
