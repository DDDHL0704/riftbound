using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using static Riftbound.ConformanceTests.OfficialGraveyardRecastTests;
using static Riftbound.ConformanceTests.RadGearTestPosition;
using static Riftbound.ConformanceTests.RadUnitEffectTestFixture;

namespace Riftbound.ConformanceTests;

public sealed class BattlefieldCardScopeTests
{
    private const string Maduli = P4ActivatedAbilityCatalog.GatekeeperMaduliMoveAbilityId;

    // 战场留在带来它的玩家区域，控制权单独记录。待命牌和守军都随实际控制者布置。
    private static async Task<MatchState> Position(string field = "OGN·297/298", string? controller = "P2", string other = "P2")
    {
        var state = Put(Create(field), "RUNE", "UNL-R01", "P1", "BASE");
        state = Put(state, "P2-RUNE", "UNL-R02", "P2", "BASE");
        state = Put(state, "GUARD", "OGN·219/298", other, "BATTLEFIELD", "OTHER");
        state = Put(state, "FACE-DOWN-CARD", "RAD·103/167", other, "HAND");
        state = state with {
            ActivePlayerId = other, TurnPlayerId = other,
            CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
                ["BF"] = state.CardObjects["BF"] with { ControllerId = null },
                ["OTHER"] = state.CardObjects["OTHER"] with { ControllerId = other } } };
        var hidden = await Act(state, other,
            new HideCardCommand("FACE-DOWN-CARD", "RAD·103/167", "BATTLEFIELD:OTHER", ["STANDBY_A"]));
        state = controller is null ? hidden.State : Place(hidden.State, "ENEMY", controller, "BATTLEFIELD", "BF");
        return state with {
            ActivePlayerId = "P1", TurnPlayerId = "P1",
            CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
                ["BF"] = state.CardObjects["BF"] with { ControllerId = controller } } };
    }

    private static MatchState Arm(MatchState state, string host, string? controller = null)
    {
        var at = state.ObjectLocations[host];
        var owner = controller ?? at.PlayerId;
        state = Put(state, "GEAR", "SFD·022/221", owner, at.Zone, at.BattlefieldObjectId);
        state = Place(state, "GEAR", at.PlayerId, at.Zone, at.BattlefieldObjectId);
        return state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            ["GEAR"] = state.CardObjects["GEAR"] with { AttachedToObjectId = host, ControllerId = owner } } };
    }

    private static async Task<ResolutionResult> Play(MatchState state, string no, params string[] targets)
    {
        var played = await Act(Put(state, "CARD", no, "P1", "HAND"), "P1", new PlayCardCommand("CARD", no, targets));
        return await Top(played.State);
    }

    private static async Task<MatchState> BeforeBattle(MatchState state)
    {
        ResolutionResult moved;
        if (state.CardObjects["BF"].ControllerId is null)
        {
            // 虚空突袭让双方单位从基地进入同一处无人控制的战场。
            state = Put(state, "ASSAULT", "UNL-202/219", "P1", "HAND") with {
                RunePools = new Dictionary<string, RunePool>(state.RunePools) {
                    ["P1"] = new(2, 3, new Dictionary<string, int> { [RuneTrait.Orange] = 1 }) } };
            var cast = await Act(state, "P1", new PlayCardCommand("ASSAULT", "UNL-202/219", ["ALLY", "ENEMY"],
                MovementDestinations: ["BATTLEFIELD:BF", "BATTLEFIELD:BF"]));
            moved = await Top(cast.State);
        }
        else
        {
            moved = await Act(state, "P1", new MoveUnitCommand("ALLY", "BASE", "BATTLEFIELD:BF", []));
        }
        Assert.Equal(state.CardObjects["BF"].ControllerId, moved.State.CardObjects["BF"].ControllerId);
        var first = await Act(moved.State, "P1", new PassFocusCommand());
        return (await Act(first.State, "P2", new PassFocusCommand())).State;
    }

    [Theory]
    [InlineData("P2", "P1", "ALLY")]
    [InlineData("P2", "P2", "ENEMY")]
    [InlineData(null, "P1", "ALLY")]
    public async Task BloodAltarLetsTheDyingUnitsControllerPay(string? controller, string player, string dying)
    {
        var state = await Position("UNL-206/219", controller, "P1");
        var strong = dying == "ALLY" ? "ENEMY" : "ALLY";
        state = state with {
            RunePools = new Dictionary<string, RunePool> { ["P1"] = new(0, 3), ["P2"] = new(0, 3) },
            CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
                [strong] = state.CardObjects[strong] with { Power = 6 } } };
        var battle = await Act(await BeforeBattle(state), "P1",
            new DeclareBattleCommand("BF", ["ALLY"], ["ENEMY"], ["COMBAT_ASSIGNMENT"]));
        var choice = Assert.IsType<RuleChoiceContinuation>(battle.State.PendingRuleChoice).Request;
        Assert.Equal(player, choice.PlayerId);
        var option = Assert.Single(choice.Options, o => o.Id == $"ALTAR:{dying}:BF");
        var done = await DestructionOrderTests.Select(battle.State, option.Id);
        Assert.Equal(0, done.State.RunePools[player].TotalPower);
        Assert.Contains(dying, done.State.PlayerZones[player].Base);
        Assert.Equal(0, done.State.CardObjects[dying].Damage);
        Assert.True(done.State.CardObjects[dying].IsExhausted);
    }

    [Fact]
    public async Task UndertowReturnsOnlyVisibleUnitsAndEquipmentToTheirOwners()
    {
        // 卡莎让坠渊之流可以响应另一张法术，先验证回手本身，再由开环清理处理空场。
        var state = await Position(controller: null, other: "P1");
        state = Arm(state, "ALLY", "P2");
        state = Put(state, "LOOSE", "SFD·022/221", "P1", "BASE");
        state = Put(state, "KAISA", "RAD·063/167", "P1", "BASE");
        state = Put(state, "OPEN", "OGN·048/298", "P1", "HAND");
        state = Put(state, "CARD", "SFD·147/221", "P1", "HAND");
        var moved = await Act(state, "P1", new MoveUnitCommand("KAISA", "BASE", "BATTLEFIELD:BF", []));
        var lower = await Act(moved.State, "P1", new PlayCardCommand("OPEN", "OGN·048/298", []));
        var played = await Act(lower.State, "P1", new PlayCardCommand("CARD", "SFD·147/221", []));
        var result = await Top(played.State);
        var after = result.State;
        Assert.Equal("OPEN", Assert.Single(after.StackItems).SourceObjectId);
        Assert.Equal(["ALLY", "ENEMY", "GEAR", "GUARD", "KAISA", "LOOSE"], ReturnedIds(result));
        Assert.Equal(["ALLY", "GUARD", "KAISA", "LOOSE"], after.PlayerZones["P1"].Hand.Order());
        Assert.Equal(["ENEMY", "GEAR"], after.PlayerZones["P2"].Hand.Order());
        Assert.Null(after.CardObjects["GEAR"].AttachedToObjectId);
        foreach (var id in new[] { "RUNE", "P2-RUNE", "BF", "OTHER", "FACE-DOWN-CARD" })
        {
            Assert.Equal(played.State.ObjectLocations[id], after.ObjectLocations[id]);
            Assert.Equal(played.State.CardObjects[id].ControllerId, after.CardObjects[id].ControllerId);
        }
        Assert.True(StandbyRules.ValidPlacement(after, after.CardObjects["FACE-DOWN-CARD"]));
        Assert.Contains("BF", after.PlayerZones["P1"].Battlefields);
        Assert.Contains("OTHER", after.PlayerZones["P2"].Battlefields);
        var cleanup = await Top(after);
        Assert.Null(cleanup.State.CardObjects["OTHER"].ControllerId);
        Assert.Contains("FACE-DOWN-CARD", cleanup.State.PlayerZones["P1"].Graveyard);
    }

    private static string[] ReturnedIds(ResolutionResult result) =>
        result.Events.Where(e => e.Kind is "UNIT_RETURNED_TO_HAND" or "EQUIPMENT_RETURNED_TO_HAND")
            .Select(e => (string)e.Payload["targetObjectId"]!).Order().ToArray();

    [Fact]
    public async Task UndertowFinishesTheGroupBeforeEmptyBattlefieldsLoseControl()
    {
        var result = await Play(Arm(await Position(), "ALLY", "P2"), "SFD·147/221");
        Assert.Equal("ALLY,ENEMY,GEAR,GUARD", string.Join(",", ReturnedIds(result)));
        var kinds = result.Events.Select(e => e.Kind).ToList();
        Assert.True(kinds.FindLastIndex(k => k is "UNIT_RETURNED_TO_HAND" or "EQUIPMENT_RETURNED_TO_HAND")
            < kinds.IndexOf("BATTLEFIELD_CONTROL_LOST"));
        Assert.Contains("BF", result.State.PlayerZones["P1"].Battlefields);
        Assert.Contains("OTHER", result.State.PlayerZones["P2"].Battlefields);
    }

    [Fact]
    public async Task FlowingTimeMirrorOffersBattlefieldUnitsAndEquipmentOnly()
    {
        const string no = "OGN·180/298";
        var state = Put(Arm(await Position(), "ENEMY"), "LOOSE", "SFD·022/221", "P1", "BASE");
        state = Put(state, "CARD", no, "P1", "HAND");
        var play = Assert.Single(ResolutionResult.BuildPrompts(state)["P1"].Candidates!, c => c.Action == CommandTypes.PlayCard);
        Assert.Equal(["ENEMY", "GEAR", "GUARD", "LOOSE"], play.Targets!.Select(c => c.Id).Order());
        foreach (var id in new[] { "BF", "OTHER", "ALLY", "RUNE", "FACE-DOWN-CARD" })
            await Reject(state, "P1", new PlayCardCommand("CARD", no, [id]));
        foreach (var id in new[] { "ENEMY", "GEAR", "LOOSE" })
        {
            var played = await Act(state, "P1", new PlayCardCommand("CARD", no, [id]));
            var resolved = await Top(played.State);
            Assert.Contains(CardObjectTags.Ephemeral, resolved.State.CardObjects[id].Tags);
        }
    }

    [Theory]
    [InlineData(false, 2)]
    [InlineData(true, 0)]
    public async Task StandDefiantCountsOnlyEnemiesHereAtResolution(bool leave, int expected)
    {
        var state = Put(Arm(await Position(), "ENEMY"), "CARD", "SFD·001/221", "P1", "HAND");
        state = Put(state, "RETURN", "OGN·104/298", "P2", "HAND");
        var moved = await Act(state, "P1", new MoveUnitCommand("ALLY", "BASE", "BATTLEFIELD:BF", []));
        var played = await Act(moved.State, "P1", new PlayCardCommand("CARD", "SFD·001/221", ["ALLY"]));
        if (leave)
        {
            var passed = await Act(played.State, "P1", new PassPriorityCommand());
            var response = await Act(passed.State, "P2", new PlayCardCommand("RETURN", "OGN·104/298", ["ENEMY"]));
            played = await Top(response.State);
            Assert.Contains("ENEMY", played.State.PlayerZones["P2"].Hand);
        }
        var result = await Top(played.State);
        Assert.Equal(expected, result.State.CardObjects["ALLY"].UntilEndOfTurnPowerModifier);
    }

    [Theory]
    [InlineData("P2", "P2", 1)]
    [InlineData("P2", "P1", 2)]
    [InlineData("P1", "P1", 3)]
    public async Task KingOfTheHillDrawsOneThenOnePerControlledBattlefield(string controller, string other, int count)
    {
        var state = await Position(controller: controller, other: other);
        var result = await Play(state, "UNL-015/219");
        Assert.Equal(state.PlayerZones["P1"].MainDeck.Take(count), result.State.PlayerZones["P1"].Hand);
        Assert.Equal(count == 1 ? new[] { 1 } : [1, count - 1],
            result.Events.Where(e => e.Kind == "CARD_DRAWN").Select(e => (int)e.Payload["count"]!));
    }

    [Fact]
    public async Task KingOfTheHillUsesBurnoutForTheSecondDraw()
    {
        var state = await Position(other: "P1");
        foreach (var id in state.PlayerZones["P1"].MainDeck.Skip(1))
            state = Place(state, id, "P1", "GRAVEYARD");
        var result = await Play(state, "UNL-015/219");
        Assert.Equal(["CARD_DRAWN", "BURNOUT_APPLIED", "CARD_DRAWN"],
            result.Events.Where(e => e.Kind is "CARD_DRAWN" or "BURNOUT_APPLIED").Select(e => e.Kind));
        Assert.Equal(2, result.State.PlayerZones["P1"].Hand.Count);
        Assert.Equal(1, result.State.PlayerScores["P2"]);
    }

    [Fact]
    public async Task ShowcaseOffersMainDeckCardsButNoBattlefieldOrRune()
    {
        const string no = "RAD·060/167";
        var state = Arm(await Position(controller: null, other: "P1"), "ALLY");
        state = Put(Put(state, "HELD", "OGN·219/298", "P1", "HAND"), "CARD", no, "P1", "HAND");
        Assert.True(CardBehaviorRegistry.TryGetByCardNo(no, out var behavior));
        Assert.Equal(["SHOWCASE:ALLY", "SHOWCASE:GEAR", "SHOWCASE:GUARD", "SHOWCASE:HELD"],
            CoreRuleEngine.ShowcaseChoices(state, "P1", "CARD", behavior));
        foreach (var id in new[] { "BF", "OTHER", "RUNE", "FACE-DOWN-CARD" })
            await Reject(state, "P1", new PlayCardCommand("CARD", no, [], OptionalCosts: ["SHOWCASE:" + id]));
    }

    [Theory]
    [InlineData("RAD·032/167", "SFD·T03")]
    [InlineData("RAD·082/167", "SFD·T01")]
    public async Task ShowcaseOfAUnitOrEquipmentAcceptsAFriendlyToken(string no, string token)
    {
        var state = Put(Create(), "TOKEN", token, "P1", "BASE");
        Assert.True(P6TokenFactoryCatalog.TryGetByCardNo(token, out var factory));
        state = Put(state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            ["TOKEN"] = factory.CreateObject("TOKEN", "P1", "P1") } }, "CARD", no, "P1", "HAND");
        var played = await Act(state, "P1", new PlayCardCommand("CARD", no, ["ENEMY"], OptionalCosts: ["SHOWCASE:TOKEN"]));
        Assert.Equal(token, Assert.Single(played.State.StackItems).Showcase!.TokenFactoryCardNo);
        Restore(played.State);
        var result = await Top(played.State);
        Assert.Contains("CARD", result.State.PlayerZones["P1"].Graveyard);
        // 机器人战力为 3，洪荒咆哮按它造成伤害。
        if (no == "RAD·082/167") Assert.Equal(3, result.State.CardObjects["ENEMY"].Damage);
        Restore(result.State);
    }

    // 据守发生在回合开始阶段，守住一场战斗不算；能量枢纽的付款不该出现在声明战斗里。
    [Fact]
    public async Task DeclaringABattleAtTheEnergyHubTakesNoRunes()
    {
        var state = (await Position("SFD·214/221", "P2", "P1")) with {
            RunePools = new Dictionary<string, RunePool> { ["P1"] = new(0, 3), ["P2"] = new(0, 3) } };
        var ready = await BeforeBattle(state);
        var candidate = Assert.Single(ResolutionResult.BuildPrompts(ready)["P1"].Candidates!,
            c => c.Action == CommandTypes.DeclareBattle);
        var requirement = Assert.Single(Assert.IsAssignableFrom<IEnumerable<IReadOnlyDictionary<string, object?>>>(
            candidate.Metadata!["sourceRequirements"]));
        Assert.DoesNotContain(requirement.Keys, key => key.StartsWith("paymentResource", StringComparison.Ordinal)
            || key.StartsWith("availablePower", StringComparison.Ordinal));
        foreach (var rune in new[] { "RUNE", "P2-RUNE" })
            await Reject(ready, "P1", new DeclareBattleCommand("BF", ["ALLY"], ["ENEMY"], ["COMBAT_ASSIGNMENT", $"RECYCLE_RUNE:{rune}"]));
    }

    private static async Task<MatchState> MaduliPosition(string field, int defense)
    {
        var state = Put(await Position(field), "MADULI", P4ActivatedAbilityCatalog.GatekeeperMaduliCardNo, "P1", "BASE");
        return state with {
            RunePools = new Dictionary<string, RunePool>(state.RunePools) {
                ["P1"] = new(0, 0, new Dictionary<string, int> { [RuneTrait.Purple] = 1 }) },
            CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
                ["ENEMY"] = state.CardObjects["ENEMY"] with { Power = defense },
                ["GUARD"] = state.CardObjects["GUARD"] with { Power = 10 } } };
    }

    private static bool OffersMaduli(MatchState state) => ResolutionResult.BuildPrompts(state)["P1"].Candidates!
        .Any(c => c.Action == CommandTypes.ActivateAbility && c.Enabled && c.Sources!.Any(s => s.Id == "MADULI"));

    private static async Task AssertPaidWithoutMoving(MatchState state)
    {
        Assert.True(OffersMaduli(state));
        var game = new VenBasicFlowSpellTests.Driver(state);
        await game.Act("P1", new ActivateAbilityCommand("MADULI", Maduli, ["BF"]));
        Assert.Equal(0, game.State.RunePools["P1"].TotalPower);
        await game.Top();
        Assert.Contains("MADULI", game.State.PlayerZones["P1"].Base);
        Assert.Contains(game.Events(), e => e.Event.Kind == "ABILITY_NO_EFFECT"
            && Equals(e.Event.Payload["reason"], "INSUFFICIENT_POWER"));
        await game.Replay();
    }

    [Fact]
    public async Task MaduliUsesArmamentForPromptPaymentAndMovement()
    {
        var state = await MaduliPosition("OGN·297/298", 6);
        var command = new ActivateAbilityCommand("MADULI", Maduli, ["BF"]);
        await AssertPaidWithoutMoving(state);
        state = Arm(state, "MADULI");
        Assert.True(OffersMaduli(state));
        var activated = await Act(state, "P1", command);
        var resolved = await Top(activated.State);
        var move = Assert.Single(resolved.Events, e => e.Kind == "UNIT_MOVED_TO_BATTLEFIELD");
        Assert.Equal(8, move.Payload["sourcePower"]);
        Assert.Equal(6, move.Payload["enemyUnitPowerSum"]);
        Assert.Equal("BF", resolved.State.ObjectLocations["MADULI"].BattlefieldObjectId);
    }

    [Fact]
    public async Task MaduliCannotBeatAnEqualGuardAtTrifarianWarCamp()
    {
        var state = await MaduliPosition("OGN·294/298", 5);
        Assert.Equal(6, CoreRuleEngine.ResolveCurrentFieldUnitPower(state, state.CardObjects["ENEMY"]));
        await AssertPaidWithoutMoving(state);
        var command = new ActivateAbilityCommand("MADULI", Maduli, ["BF"]);
        var activated = await Act(Arm(state, "MADULI"), "P1", command);
        var resolved = await Top(activated.State);
        var move = Assert.Single(resolved.Events, e => e.Kind == "UNIT_MOVED_TO_BATTLEFIELD");
        Assert.Equal(6, move.Payload["enemyUnitPowerSum"]);
    }

    [Fact]
    public async Task MaduliRechecksTheGuardsArmamentAtResolutionWithoutRefundingPower()
    {
        var state = Put(await MaduliPosition("OGN·297/298", 4), "SWORD", "SFD·022/221", "P2", "HAND");
        var activated = await Act(state, "P1", new ActivateAbilityCommand("MADULI", Maduli, ["BF"]));
        var passed = await Act(activated.State, "P1", new PassPriorityCommand());
        var response = await Act(passed.State, "P2", new PlayCardCommand("SWORD", "SFD·022/221", ["ENEMY"]));
        var armed = await Top(response.State);
        Assert.Equal("ENEMY", armed.State.CardObjects["SWORD"].AttachedToObjectId);
        var result = await Top(armed.State);
        Assert.Contains("MADULI", result.State.PlayerZones["P1"].Base);
        Assert.Equal(0, result.State.RunePools["P1"].TotalPower);
        Assert.DoesNotContain(result.Events, e => e.Kind == "UNIT_MOVED_TO_BATTLEFIELD");
    }

    [Fact]
    public async Task VinetendrilTakesTheArmedUnitsFullDamage()
    {
        var result = await Play(Arm(await Position(), "ENEMY"), "OGN·149/298", "ENEMY");
        var damage = result.Events.Where(e => e.Kind == "DAMAGE_APPLIED")
            .ToDictionary(e => (string)e.Payload["targetObjectId"]!, e => (int)e.Payload["damage"]!);
        Assert.Equal(6, damage["CARD"]);
        Assert.Equal(6, damage["ENEMY"]);
    }

    [Fact]
    public async Task StandDefiantCannotChooseEquipmentOrStandbyOnItsBattlefield()
    {
        var state = Put(Arm(await Position(other: "P1"), "GUARD"), "CARD", "SFD·001/221", "P1", "HAND");
        foreach (var id in new[] { "GEAR", "FACE-DOWN-CARD", "OTHER" })
            await Reject(state, "P1", new PlayCardCommand("CARD", "SFD·001/221", [id]));
        await Act(state, "P1", new PlayCardCommand("CARD", "SFD·001/221", ["GUARD"]));
    }

    [Fact]
    public async Task ConvergentMutationReachesTheOtherUnitsPowerFromBelowZero()
    {
        // 1 战力的单位被封冻降到 -1，要加 5 才等于另一名单位的 4。
        var state = Put(Put(await Position(), "WEAK", "RAD·001/167", "P1", "BASE"), "FREEZE", "SFD·066/221", "P1", "HAND");
        var frozen = await Top((await Act(state, "P1", new PlayCardCommand("FREEZE", "SFD·066/221", ["WEAK"]))).State);
        Assert.Equal(-2, frozen.State.CardObjects["WEAK"].UntilEndOfTurnPowerModifier);
        Assert.Equal(0, CoreRuleEngine.ResolveCurrentFieldUnitPower(frozen.State, frozen.State.CardObjects["WEAK"]));
        var result = await Play(frozen.State, "OGN·108/298", "WEAK", "ALLY");
        Assert.Equal(4, CoreRuleEngine.ResolveCurrentFieldUnitPower(result.State, result.State.CardObjects["WEAK"]));
        Assert.Equal(3, result.State.CardObjects["WEAK"].UntilEndOfTurnPowerModifier);
    }

    [Fact]
    public async Task ConvergentMutationMatchesCurrentPowerIncludingArmament()
    {
        var state = Arm(Put(await Position(), "SECOND", "OGN·219/298", "P1", "BASE"), "SECOND");
        var result = await Play(state, "OGN·108/298", "ALLY", "SECOND");
        Assert.Equal(6, CoreRuleEngine.ResolveCurrentFieldUnitPower(result.State, result.State.CardObjects["ALLY"]));
        Assert.Equal(2, result.State.CardObjects["ALLY"].UntilEndOfTurnPowerModifier);
    }

    [Fact]
    public async Task SoulStrangleUsesPowerBeforeTheArmamentDetaches()
    {
        var state = Arm(Put(await Position(), "SECOND", "OGN·219/298", "P1", "BASE"), "ALLY");
        var result = await Play(state, "SFD·163/221", "ALLY", "SECOND");
        Assert.Contains("ALLY", result.State.PlayerZones["P1"].Graveyard);
        Assert.Null(result.State.CardObjects["GEAR"].AttachedToObjectId);
        Assert.Equal(6, result.State.CardObjects["SECOND"].UntilEndOfTurnPowerModifier);
    }
}
