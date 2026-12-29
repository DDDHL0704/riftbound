using System.Text;
using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;
using static Riftbound.ConformanceTests.RadGearTestPosition;

namespace Riftbound.ConformanceTests;

// CN 467.2.a-c, c.4.a/c.5; VEN FAQ's finite prevention + Lotus example.
public sealed class CombatOriginalDamageBudgetTests
{
    private const string Double = "DAMAGE_RECEIVED_DOUBLED_THIS_TURN";
    private const string Order = "BATTLE_DAMAGE_REPLACEMENT_ORDER:";

    [Theory]
    [InlineData(3, 0, 1, 2)] [InlineData(3, 1, 1, 1)]
    [InlineData(5, 0, 1, 3)] [InlineData(5, 0, 2, 2)]
    [InlineData(9, 0, 3, 2)] [InlineData(1, 0, 3, 1)]
    [InlineData(0, 0, 1, 1)] [InlineData(7, 2, 2, 2)]
    public void PromptUsesTheSmallestOriginalAmountRatherThanTheDoubledMarkedAmount(int power, int marked, int doubles, int expected)
    {
        var state = PooledPosition(power, marked, doubles);
        var before = MatchStateHasher.Hash(state);
        var metadata = ResolutionResult.BuildPrompts(state)["P1"].View!.Metadata!;
        Assert.Equal(expected, Assert.IsAssignableFrom<IReadOnlyDictionary<string, int>>(metadata["lethalDamageThreshold"])["D1"]);
        Assert.Equal(before, MatchStateHasher.Hash(state));
    }

    [Fact]
    public async Task IndependentSourcesShareOneOriginalBudgetAndTheFinalEventIsNotDoubledAgain()
    {
        var state = PooledPosition(5, 0, 2);
        var engine = new CoreRuleEngine();
        var valid = new AssignCombatDamageCommand("battle:BF", "BF",
            [new("A1", "D1", 1), new("A1", "D2", 1), new("A2", "D1", 1), new("A2", "D2", 1)]);
        var invalid = valid with { Assignments = [new("A1", "D1", 2), new("A2", "D1", 1), new("A2", "D2", 1)] };
        await Reject(state, "P1", invalid);
        var first = await engine.ResolveAsync(state, new("raw-pool-first", "P1", CommandTypes.AssignCombatDamage), valid, default);
        Assert.True(first.Accepted, first.ErrorMessage);
        Assert.All(first.State.CardObjects.Values, c => Assert.Equal(0, c.Damage));
        var second = await engine.ResolveAsync(first.State, new("raw-pool-second", "P2", CommandTypes.AssignCombatDamage),
            new AssignCombatDamageCommand("battle:BF", "BF", [new("D1", "A1", 2), new("D1", "A2", 3), new("D2", "A2", 4)]), default);
        Assert.True(second.Accepted, second.ErrorMessage);
        Assert.Equal(8, Damage(second.Events, "D1"));
        Assert.Equal(2, Damage(second.Events, "D2"));
    }

    [Theory]
    [InlineData(1)] [InlineData(2)]
    public async Task RealLotusPlaysAndNormalBattleCommandsKeepTheOriginalPool(int doubles)
    {
        var game = await Opening(doubles, shield: false);
        var minimum = doubles == 1 ? 2 : 1;
        Assert.Equal(minimum, Threshold(game.State, "ENEMY"));
        await game.Act("P1", new AssignCombatDamageCommand("battle:OTHER", "OTHER",
            doubles == 1 ? [new("ALLY", "ENEMY", 1), new("ALLY", "ENEMY2", 3), new("A2", "ENEMY", 1), new("A2", "ENEMY2", 3)]
                : [new("ALLY", "ENEMY", 1), new("ALLY", "ENEMY2", 3), new("A2", "ENEMY2", 4)]));
        await Defender(game);
        Assert.Equal(4, Damage(game.Events().Select(e => e.Event), "ENEMY"));
        Assert.Equal(doubles == 1 ? 6 : 7, Damage(game.Events().Select(e => e.Event), "ENEMY2"));
        await game.Replay();
    }

    [Theory]
    [InlineData(1)] [InlineData(2)]
    public async Task AutomaticBattleCommandsKeepTheirRawBudgetAndApplyReplacementsOnce(int doubles)
    {
        var game = await Opening(doubles, shield: false, manual: false);
        Assert.Equal(doubles == 1 ? 8 : 16, Damage(game.Events().Select(e => e.Event), "ENEMY"));
        var damage = Assert.Single(game.Events(), e => e.Event.Kind == "DAMAGE_APPLIED"
            && Equals(e.Event.Payload.GetValueOrDefault("targetObjectId"), "ENEMY")).Event.Payload;
        Assert.Equal(4, Convert.ToInt32(damage["combatPower"]));
        Assert.DoesNotContain(game.Commands(), c => c.CommandType == CommandTypes.AssignCombatDamage);
        Assert.Null(game.State.PendingRuleChoice);
        Assert.DoesNotContain(game.State.UntilEndOfTurnEffects, e => e.StartsWith(Order));
        await game.Replay();
    }

    [Theory]
    [InlineData(true)] [InlineData(false)]
    public async Task AutomaticBattleWaitsForTheRecipientThenAppliesItsChosenOrderOnce(bool doubleFirst)
    {
        var game = await Opening(1, shield: true, manual: false);
        var pending = Assert.IsType<RuleChoiceContinuation>(game.State.PendingRuleChoice);
        Assert.Equal("P2", pending.Request.PlayerId);
        var selected = doubleFirst ? "DOUBLE" : pending.Request.Options.Single(o => o.Id.StartsWith("DAMAGE_PREVENTION_THIS_TURN:")).Id;
        await game.Act("P2", new PayCostCommand(pending.Request.Id, "RULE_REPLACEMENT", [selected]));
        Assert.Equal(doubleFirst ? 1 : 0, Damage(game.Events().Select(e => e.Event), "ENEMY"));
        Assert.Null(game.State.PendingRuleChoice);
        Assert.DoesNotContain(game.State.UntilEndOfTurnEffects, e => e.StartsWith(Order));
        await game.Replay();
    }

    // The order is used up with the damage. The battle is still open while a skill waits, or stays open when the game ends.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheChosenOrderIsGoneOnceTheAutomaticDamageIsDealt(bool wins)
    {
        const string sentinel = "OGN·096/298", mech = "OGN·088/298", vanguard = "OGN·219/298";
        var game = await Opening(1, shield: true, manual: false, change: state => state with {
            CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
                ["ALLY"] = OfficialGarenConquestBattlefieldCountTests.Printed("ALLY", mech, "P1"),
                ["ENEMY"] = OfficialGarenConquestBattlefieldCountTests.Printed("ENEMY", wins ? vanguard : sentinel, "P2") },
            PlayerScores = new Dictionary<string, int>(state.PlayerScores) { ["P1"] = wins ? 7 : 0 },
            UntilEndOfTurnEffects = wins ? [BattlefieldTaskMarkers.ScoreGainedThisTurn("BF", "P1")] : [] });
        var pending = Assert.IsType<RuleChoiceContinuation>(game.State.PendingRuleChoice);
        await game.Act("P2", new PayCostCommand(pending.Request.Id, "RULE_REPLACEMENT", ["DOUBLE"]));
        Assert.Contains("ENEMY", game.State.PlayerZones["P2"].Graveyard);
        Assert.DoesNotContain(game.State.UntilEndOfTurnEffects, e => e.StartsWith(Order));
        if (wins) Assert.Equal((MatchStatuses.Finished, "P1"), (game.State.Status, game.State.WinnerPlayerId));
        else
        {
            // 绝念：抽一张牌
            var hand = game.State.PlayerZones["P2"].Hand.Count;
            Assert.Equal("ENEMY", Assert.Single(game.State.StackItems).SourceObjectId);
            await game.Top();
            Assert.Equal(hand + 1, game.State.PlayerZones["P2"].Hand.Count);
            Assert.Equal(1, game.State.PlayerScores["P1"]);
        }
        await game.Replay();
    }

    [Theory]
    [InlineData(true)] [InlineData(false)]
    public async Task TheRecipientChoosesReplacementOrderBeforeAllocationAndTheCapturedOrderSurvivesRecovery(bool doubleFirst)
    {
        var game = await Opening(1, shield: true);
        var pending = Assert.IsType<RuleChoiceContinuation>(game.State.PendingRuleChoice);
        Assert.Equal("P2", pending.Request.PlayerId); Assert.Equal("DAMAGE_REPLACEMENT_ORDER", pending.Request.Kind);
        Assert.Equal(2, pending.Request.Options.Count);
        await Reject(game.State, "P1", new PayCostCommand(pending.Request.Id, "RULE_REPLACEMENT", ["DOUBLE"]));
        var selected = doubleFirst ? "DOUBLE" : pending.Request.Options.Single(o => o.Id.StartsWith("DAMAGE_PREVENTION_THIS_TURN:")).Id;
        await game.Act("P2", new PayCostCommand(pending.Request.Id, "RULE_REPLACEMENT", [selected]));
        Assert.Equal(doubleFirst ? 6 : 9, Threshold(game.State, "ENEMY"));
        var marker = Assert.Single(game.State.UntilEndOfTurnEffects, e => e.StartsWith(Order));
        foreach (var snapshot in ResolutionResult.BuildSnapshots(game.State).Values)
            Assert.DoesNotContain(Order, JsonSerializer.Serialize(snapshot));
        var forged = JsonSerializer.Deserialize<JsonElement>(Convert.FromBase64String(marker[Order.Length..]));
        var encodedOrder = Encoding.UTF8.GetString(Convert.FromBase64String(marker[Order.Length..]));
        foreach (var replacement in new[] { "\"DOUBLE:9\"", "null" })
        {
            var badOrder = encodedOrder.Replace("\"DOUBLE\"", replacement, StringComparison.Ordinal);
            var bad = game.State with { UntilEndOfTurnEffects = game.State.UntilEndOfTurnEffects.Where(e => e != marker)
                .Append(Order + Convert.ToBase64String(Encoding.UTF8.GetBytes(badOrder))).Order(StringComparer.Ordinal).ToArray() };
            Assert.Contains(MatchRecoveryValidator.ValidateComponentStateAndViews(bad), e => e.Contains("invalid combat damage replacement order"));
            await Reject(bad, "P1", new AssignCombatDamageCommand("battle:OTHER", "OTHER", [new("ALLY", "ENEMY", 4), new("A2", "ENEMY", 4)]));
        }
        Assert.True(forged.GetProperty("Targets").GetArrayLength() > 0);
        await game.Act("P1", new AssignCombatDamageCommand("battle:OTHER", "OTHER",
            doubleFirst ? [new("ALLY", "ENEMY", 4), new("A2", "ENEMY", 2), new("A2", "ENEMY2", 2)]
                : [new("ALLY", "ENEMY", 4), new("A2", "ENEMY", 4)]));
        await Defender(game);
        Assert.Equal(doubleFirst ? 5 : 2, Damage(game.Events().Select(e => e.Event), "ENEMY"));
        Assert.DoesNotContain(game.State.UntilEndOfTurnEffects, e => e.StartsWith(Order));
        await game.Replay();
    }

    [Fact]
    public async Task DamageReplacementPrecedesAllocationAndTheResultingDeathOpensTriggerOrdering()
    {
        var game = await Opening(1, shield: true, change: state =>
            Put(Put(state, "PYKE1", "UNL-145/219", "P1", "BATTLEFIELD", "BF"),
                "PYKE2", "UNL-145/219", "P1", "BATTLEFIELD", "BF"));
        var choice = Assert.IsType<RuleChoiceContinuation>(game.State.PendingRuleChoice);
        Assert.Equal("DAMAGE_REPLACEMENT_ORDER", choice.Request.Kind);
        Assert.False(ResolutionResult.HasOpenBattleDamageAssignmentWindow(game.State));
        Assert.False(ResolutionResult.HasOpenBattleDamageAssignmentWindow(CoreRuleEngine.VisibleRuleChoiceState(game.State, "P2")));
        await game.ColdCheckpoint();
        await game.Act("P2", new PayCostCommand(choice.Request.Id, "RULE_REPLACEMENT", ["DOUBLE"]));
        Assert.True(ResolutionResult.HasOpenBattleDamageAssignmentWindow(game.State));
        await game.Act("P1", new AssignCombatDamageCommand("battle:OTHER", "OTHER",
            [new("ALLY", "ENEMY", 4), new("A2", "ENEMY", 2), new("A2", "ENEMY2", 2)]));
        await Defender(game);

        Assert.Contains("ENEMY", game.State.PlayerZones["P2"].Graveyard);
        Assert.Equal(2, game.State.TriggerQueue.Count);
        Assert.Contains(CommandTypes.OrderTriggers, game.PromptFor("P1").EnabledActions());
        Assert.False(ResolutionResult.HasOpenBattleDamageAssignmentWindow(game.State));
        await game.ColdCheckpoint();
        await game.Act("P1", new OrderTriggersCommand(OrderedTriggerIds: CoreRuleEngine.TriggerResolutionOrderIds(game.State)));
        await game.Top();
        await game.Top();
        Assert.Equal(2, game.State.PlayerZones["P1"].Base.Count(id => game.State.CardObjects[id].Tags.Contains("金币")));
        await game.ColdCheckpoint();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EndingTheGameEarlyClearsTheCapturedBattleOrder(bool byRuling)
    {
        var game = await Opening(1, shield: true, ranked: byRuling);
        var p = game.State.PendingRuleChoice!;
        await game.Act("P2", new PayCostCommand(p.Request.Id, "RULE_REPLACEMENT", ["DOUBLE"]));
        Assert.Contains(game.State.UntilEndOfTurnEffects, e => e.StartsWith(Order));
        if (byRuling) await game.LoseGame("P1");
        else await game.Act("P1", new SurrenderCommand());
        Assert.DoesNotContain(game.State.UntilEndOfTurnEffects, e => e.StartsWith(Order));
        await game.Replay();
    }

    [Theory]
    [InlineData("DOUBLE,DOUBLE:2", 3, 5)]
    [InlineData("DOUBLE,FINITE", 5, 6)]
    [InlineData("FINITE", 8, 4)]
    public async Task FinitePreventionMayBeBeforeBetweenOrAfterTwoIndependentDoublers(string choices, int minimum, int marked)
    {
        var game = await Opening(2, shield: true);
        foreach (var requested in choices.Split(','))
        {
            var choice = game.State.PendingRuleChoice!;
            var option = requested == "FINITE" ? choice.Request.Options.Single(o => o.Id.StartsWith("DAMAGE_PREVENTION_THIS_TURN:")).Id : requested;
            await game.Act("P2", new PayCostCommand(choice.Request.Id, "RULE_REPLACEMENT", [option]));
        }
        Assert.Null(game.State.PendingRuleChoice);
        Assert.Equal(minimum, Threshold(game.State, "ENEMY"));
        var assignments = new List<CombatDamageAssignmentDto>();
        var remaining = minimum;
        foreach (var source in new[] { "ALLY", "A2" })
        {
            var amount = Math.Min(4, remaining); remaining -= amount;
            if (amount > 0) assignments.Add(new(source, "ENEMY", amount));
            if (amount < 4) assignments.Add(new(source, "ENEMY2", 4 - amount));
        }
        await game.Act("P1", new AssignCombatDamageCommand("battle:OTHER", "OTHER", assignments));
        await Defender(game);
        Assert.Equal(marked, Damage(game.Events().Select(e => e.Event), "ENEMY"));
        Assert.Equal(8 - minimum, Damage(game.Events().Select(e => e.Event), "ENEMY2"));
        await game.Replay();
    }

    [Fact]
    public async Task IdenticalFiniteShieldsKeepTheChosenSourceAndOneBudgetAcrossAllCombatContributors()
    {
        var game = await Opening(0, shield: true, shieldCopies: 2);
        var choice = game.State.PendingRuleChoice!;
        Assert.Equal("P2", choice.Request.PlayerId);
        var chosen = choice.Request.Options[1].Id;
        await game.Act("P2", new PayCostCommand(choice.Request.Id, "RULE_REPLACEMENT", [chosen]));
        Assert.Equal(18, Threshold(game.State, "ENEMY"));
        await game.Act("P1", new AssignCombatDamageCommand("battle:OTHER", "OTHER", [new("ALLY", "ENEMY", 4), new("A2", "ENEMY", 4)]));
        await Defender(game);
        Assert.Equal(0, Damage(game.Events().Select(e => e.Event), "ENEMY"));
        Assert.DoesNotContain(game.State.CardObjects["ENEMY"].UntilEndOfTurnEffects, e => e.StartsWith(chosen + ":"));
        Assert.Contains(game.State.CardObjects["ENEMY"].UntilEndOfTurnEffects, e => e.StartsWith("DAMAGE_PREVENTION_THIS_TURN:") && e.EndsWith(":6"));
        await game.Replay();
    }

    private static MatchState PooledPosition(int power, int marked, int doubles)
    {
        var state = OfficialPooledCombatDamageTests.Position(defenderOnePower: power, defenderTwoPower: 4, bulwark: true);
        return state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            ["D1"] = state.CardObjects["D1"] with { Damage = marked,
                UntilEndOfTurnEffects = Enumerable.Range(1, doubles).Select(i => i == 1 ? Double : Double + ":" + i).Order(StringComparer.Ordinal).ToArray() } } };
    }

    private static int Threshold(MatchState state, string id)
        => Assert.IsAssignableFrom<IReadOnlyDictionary<string, int>>(ResolutionResult.BuildPrompts(state)["P1"].View!.Metadata!["lethalDamageThreshold"])[id];
    private static int Damage(IEnumerable<GameEvent> events, string target)
        => events.Where(e => e.Kind == "DAMAGE_APPLIED" && Equals(e.Payload.GetValueOrDefault("targetObjectId"), target))
            .Sum(e => Convert.ToInt32(e.Payload["damage"]));
    private static async Task<Driver> Opening(int doubles, bool shield, int shieldCopies = 1, bool manual = true, bool ranked = false,
        Func<MatchState, MatchState>? change = null)
    {
        var state = Put(Create("OGN·297/298"), "OTHER", "OGN·297/298", "P2", "BATTLEFIELD", "OTHER");
        if (ranked) state = state with { SessionOptions = MatchSessionOptions.ForRanked("P1", "P2") };
        state = RadUnitEffectTestFixture.Place(state, "ENEMY", "P2", "BATTLEFIELD", "OTHER");
        if (manual)
            state = Put(Put(state, "A2", "OGN·219/298", "P1", "BASE"), "ENEMY2", "OGN·219/298", "P2", "BATTLEFIELD", "OTHER");
        for (var i = 1; i <= doubles; i++) state = Put(state, "LOTUS" + i, "UNL-013/219", "P1", "HAND");
        if (shield) for (var i = 0; i < shieldCopies; i++) state = Put(state, "SHIELD" + i, "VEN·126", "P1", "HAND");
        var game = new Driver(change?.Invoke(state) ?? state);
        if (shield) for (var i = 0; i < shieldCopies; i++) { await game.Act("P1", new PlayCardCommand("SHIELD" + i, "VEN·126", ["ENEMY"])); await game.Top(); }
        for (var i = 1; i <= doubles; i++) { await game.Act("P1", new PlayCardCommand("LOTUS" + i, "UNL-013/219", ["ENEMY"])); await game.Top(); }
        await game.Act("P1", new MoveUnitCommand("ALLY", "BASE", "BATTLEFIELD:OTHER", [], manual ? ["ALLY", "A2"] : []));
        await game.Act(game.State.FocusPlayerId!, new PassFocusCommand());
        await game.Act(game.State.FocusPlayerId!, new PassFocusCommand());
        await game.Act("P1", new DeclareBattleCommand("OTHER", manual ? ["ALLY", "A2"] : ["ALLY"],
            manual ? ["ENEMY", "ENEMY2"] : ["ENEMY"], ["COMBAT_ASSIGNMENT"]));
        return game;
    }
    private static Task Defender(Driver game) => game.Act("P2", new AssignCombatDamageCommand("battle:OTHER", "OTHER",
        [new("ENEMY", "ALLY", 4), new("ENEMY2", "A2", 4)]));
}
