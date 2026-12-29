using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using static Riftbound.ConformanceTests.RadGearTestPosition;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

public sealed class TurnExpiryBoundaryTests
{
    private const string Smoke = "OGN·093/298";
    internal static MatchState WithExpiry(MatchState state, string responder = "P1")
    {
        state = Put(Put(state, "F", "SFD·205/221", "P1", "LEGEND"), "Z", "UNL-086/219", "P1", "BASE");
        state = Put(state, "SMOKE", Smoke, "P1", "HAND");
        state = Put(state, "F-RESERVE-RUNE", "SFD·R06", "P1", "RUNE_DECK");
        foreach (var id in new[] { "B1", "B2" }) state = Put(state, id, "SFD·R03", responder, "BASE");
        return state;
    }

    private static async Task Choose(Driver game, params string[] ids)
    {
        var c = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        await game.Act(c.PlayerId, new ChooseCardsCommand(c.ChoiceId, c.ChoiceWindow, ids));
    }

    internal static async Task Expire(Driver game)
    {
        await game.Act("P1", new PlayCardCommand("SMOKE", Smoke, ["Z"]));
        await game.Top();
        await game.Act("P1", new EndTurnCommand());
        Assert.Equal(("P1", MatchPhases.TurnEnd), (game.State.TurnPlayerId, game.State.Phase));
        await Choose(game, "F");
        Assert.True(game.State.CardObjects["F"].IsExhausted);
    }

    private static async Task Finish(Driver game)
    {
        await game.Top();
        Assert.Equal(("P2", MatchPhases.Main), (game.State.TurnPlayerId, game.State.Phase));
        Assert.Single(game.Events(), entry => entry.Event.Kind == "TURN_PLAYER_ADVANCED");
        Assert.Equal(0L, game.State.RunePools["P1"].PaidPowerThisTurn);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task NeitherSideCanRestartBattleDuringDamageAssignment(bool expiry, bool attackerSubmitted)
    {
        var start = RadUnitEffectTestFixture.Place(expiry ? WithExpiry(Create()) : Create(), "ENEMY", "P2", "BATTLEFIELD", "OTHER");
        start = Put(start, "GUARD", "OGN·219/298", "P2", "BATTLEFIELD", "OTHER");
        start = Put(start, "RENGAR", "UNL-120/219", "P1", expiry ? "HAND" : "BASE");
        string[] runes = ["O1", "O2", "O3", "O4", "O5"];
        foreach (var id in runes) start = Put(start, id, "UNL-R04", "P1", "BASE");
        var game = new Driver(start);
        if (expiry)
        {
            await Expire(game);
            await game.TapRunes("P1", runes);
            await game.Act("P1", new RecycleRuneCommand("O1"));
            await game.Act("P1", new PlayCardCommand("RENGAR", "UNL-120/219", [], Mode: "AMBUSH", Destination: "BATTLEFIELD:OTHER"));
            await game.Top();
        }
        else await game.Act("P1", new MoveUnitCommand("RENGAR", "BASE", "BATTLEFIELD:OTHER", []));

        await game.Act("P1", new PassFocusCommand());
        await game.Act("P2", new PassFocusCommand());
        var declaration = new DeclareBattleCommand("OTHER", ["RENGAR"], ["ENEMY", "GUARD"], ["COMBAT_ASSIGNMENT"]);
        await game.Act("P1", declaration);
        Task Assign(string player) => game.Act(player, new AssignCombatDamageCommand("battle:OTHER", "OTHER",
            CombatTestDriver.Assignments(game.PromptFor(player))));
        if (attackerSubmitted) await Assign("P1");
        var actor = attackerSubmitted ? "P2" : "P1";
        Assert.Contains(CommandTypes.AssignCombatDamage, game.PromptFor(actor).EnabledActions());
        Assert.DoesNotContain(CommandTypes.DeclareBattle, game.PromptFor(actor).EnabledActions());
        var again = attackerSubmitted
            ? new DeclareBattleCommand("OTHER", ["ENEMY", "GUARD"], ["RENGAR"], ["COMBAT_ASSIGNMENT"])
            : declaration;
        // Legacy commands carry neither a prompt id nor a snapshot tick.
        await game.ActRetained(new(actor, "declare-again", JsonSerializer.SerializeToElement(again, JsonSerializerOptions.Web)), false);
        Assert.Equal(ErrorCodes.PhaseNotAllowed, game.LastRetainedResult!.ErrorCode);
        if (!attackerSubmitted) await Assign("P1");
        await Assign("P2");
        Assert.Single(game.Events(), e => e.Event.Kind == "BATTLE_DECLARED");
        Assert.Single(game.Events(), e => e.Event.Kind == "BATTLE_CLOSED");
        await game.ColdCheckpoint();
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task AContestDuringExpiryIsSettledBeforeTheNextHold(bool ambush, bool swift)
    {
        var start = RadUnitEffectTestFixture.Place(WithExpiry(Create()), "ENEMY", "P2", "BATTLEFIELD", "OTHER");
        start = Put(start, "RENGAR", "UNL-120/219", "P1", "HAND");
        start = Put(start, "CLEAVE", "OGN·004/298", "P1", "HAND");
        string[] runes = ["O1", "O2", "O3", "O4", "O5"];
        foreach (var id in runes) start = Put(start, id, "UNL-R04", "P1", "BASE");
        var game = new Driver(start with { PlayerScores = new Dictionary<string, int> { ["P1"] = 0, ["P2"] = 7 } });
        await Expire(game);
        if (ambush)
        {
            await game.TapRunes("P1", runes);
            await game.Act("P1", new RecycleRuneCommand("O1"));
            await game.Act("P1", new PlayCardCommand("RENGAR", "UNL-120/219", [], Mode: "AMBUSH", Destination: "BATTLEFIELD:OTHER"));
            Assert.Equal("OTHER", game.State.ObjectLocations["RENGAR"].BattlefieldObjectId);
        }
        await game.Top();

        if (ambush)
        {
            Assert.Equal(("P1", MatchPhases.TurnEnd), (game.State.TurnPlayerId, game.State.Phase));
            Assert.Equal("P1", game.State.FocusPlayerId);
            Assert.Equal("OTHER", game.State.BattleState.BattlefieldObjectId);
            Assert.Equal(7, game.State.PlayerScores["P2"]);
            Assert.Null(game.State.WinnerPlayerId);
            if (swift)
            {
                await game.TapRunes("P1", ["B1"]);
                await game.Act("P1", new PlayCardCommand("CLEAVE", "OGN·004/298", ["RENGAR"]));
                await game.Top();
                Assert.True(game.State.SpellDuelState.IsActive);
            }
            await Ven014And030EmpoweredCombatConsumerTests.FinishCombat(game);
            Assert.Contains("ENEMY", game.State.PlayerZones["P2"].Graveyard);
            Assert.Equal(7, game.State.PlayerScores["P2"]);
            Assert.Null(game.State.WinnerPlayerId);
            var kinds = game.Events().Select(e => e.Event.Kind).ToArray();
            Assert.True(Array.IndexOf(kinds, "BATTLE_CLOSED") < Array.LastIndexOf(kinds, "TURN_END_CLEANUP_STARTED"));
            Assert.True(Array.LastIndexOf(kinds, "TURN_END_CLEANUP_STARTED") < Array.IndexOf(kinds, "TURN_PLAYER_ADVANCED"));
        }
        else
        {
            Assert.DoesNotContain(game.Events(), e => e.Event.Kind == "BATTLE_ROLES_ESTABLISHED");
            Assert.Equal(8, game.State.PlayerScores["P2"]);
            Assert.Equal("P2", game.State.WinnerPlayerId);
        }
        Assert.Single(game.Events(), e => e.Event.Kind == "TURN_PLAYER_ADVANCED");
        Assert.Equal("P2", game.State.TurnPlayerId);
        await game.ColdCheckpoint();
    }

    [Fact]
    public async Task PaidPowerSurvivesExpiryUntilTheTurnActuallyPasses()
    {
        var game = new Driver(WithExpiry(Create()));
        await Expire(game);
        Assert.Equal(1L, game.State.RunePools["P1"].PaidPowerThisTurn);
        Assert.Equal(0, game.State.RunePools["P1"].TotalPower);
        Assert.Equal(0, game.State.RunePools["P1"].Mana);
        await Finish(game);
    }

    [Fact]
    public async Task AnExhaustedLegendCannotStrandTheSecondExpiry()
    {
        var game = new Driver(Put(WithExpiry(Create(), "P2"), "RESPONSE", Smoke, "P2", "HAND"));
        await Expire(game);
        await game.Act("P1", new PassPriorityCommand());
        await game.TapRunes("P2", ["B1", "B2"]);
        await game.Act("P2", new RecycleRuneCommand("B1"));
        await game.Act("P2", new PlayCardCommand("RESPONSE", Smoke, ["Z"]));
        await game.Top();
        Assert.Equal(1, game.State.CardObjects["Z"].Power);
        await Finish(game);
        Assert.Equal(5, game.State.CardObjects["Z"].Power);
        Assert.Equal(2, game.Events().Count(e => e.Event.Kind == "POWER_MODIFIER_EXPIRED"));
    }

    [Fact]
    public async Task RivenModeHistoryEndsAtTheHandoffWithoutExpiryTriggers()
    {
        var game = new Driver(Put(Create(), "RIVEN", "RAD·043/167", "P1", "BASE"));
        await game.Act("P1", new MoveUnitCommand("RIVEN", "BASE", "BATTLEFIELD:BF"));
        await Choose(game, "GAIN_BOON");
        await game.Top();
        Assert.Single(game.State.RuleTextModeUses!.Uses);
        await game.Act("P1", new EndTurnCommand());
        Assert.Null(game.State.RuleTextModeUses);
        Assert.Equal("P2", game.State.TurnPlayerId);
    }

    [Fact]
    public async Task BlackMarketRemainsSpentThroughExpiryResponses()
    {
        var game = new Driver(WithExpiry(Create(P4ActivatedAbilityCatalog.BlackMarketCardNo)));
        await game.Act("P1", new ActivateAbilityCommand("BF", P4ActivatedAbilityCatalog.BlackMarketAbilityId, []));
        await game.Top();
        await Expire(game);
        Assert.Contains(game.State.UntilEndOfTurnEffects, id => id.StartsWith("PRINTED_ACTIVATION_USED:"));
        await Finish(game);
        Assert.DoesNotContain(game.State.UntilEndOfTurnEffects, id => id.StartsWith("PRINTED_ACTIVATION_USED:"));
    }

    [Fact]
    public async Task ScuttlerCannotInspectStandbyDuringTheExpiryChain()
    {
        var game = new Driver(WithExpiry(OfficialInformationPermissionTests.Position()));
        await game.Act("P1", new ActivateAbilityCommand("MALZ", P4ActivatedAbilityCatalog.MalzaharResourceAbilityId, ["V"]));
        await game.Top();
        await Choose(game);
        Assert.Single(game.State.FaceDownLookPermissions);
        await Expire(game);
        Assert.Empty(game.State.FaceDownLookPermissions);
        Assert.DoesNotContain("UNL-013/219", System.Text.Json.JsonSerializer.Serialize(game.SnapshotFor("P1")));
        await Finish(game);
    }

    [Fact]
    public async Task JayceCannotWaiveClothArmorManaDuringTheExpiryChain()
    {
        var state = Put(WithExpiry(Create()), "JAYCE", "SFD·084/221", "P1", "HAND");
        state = Put(Put(state, "GEAR", "SFD·059/221", "P1", "BASE"), "ARMOR", "SFD·064/221", "P1", "HAND");
        var game = new Driver(state);
        await game.Act("P1", new PlayCardCommand("JAYCE", "SFD·084/221", []));
        await Choose(game, "GEAR");
        await game.Top();
        var grant = Assert.Single(game.State.EquipmentPlayGrants!);
        await Expire(game);
        Assert.Null(game.State.EquipmentPlayGrants);
        Assert.DoesNotContain("EQUIPMENT_PLAY_PERMISSION:" + grant.Id, System.Text.Json.JsonSerializer.Serialize(game.PromptFor("P1")));
        await Finish(game);
    }

    [Fact]
    public async Task FlashIsStillAkalisSecondMoveDuringExpiry()
    {
        var state = Put(WithExpiry(Create()), "AKALI", "RAD·015/167", "P1", "BASE");
        var game = new Driver(Put(state, "FLASH", "OGS·011/024", "P1", "HAND"));
        await game.Act("P1", new MoveUnitCommand("AKALI", "BASE", "BATTLEFIELD:BF"));
        Assert.Equal(1, game.State.CardObjects["AKALI"].MovementCountThisTurn);
        var top = game.State.PlayerZones["P1"].MainDeck[0];
        await Expire(game);
        await game.TapRunes("P1", ["B1", "B2"]);
        await game.Act("P1", new PlayCardCommand("FLASH", "OGS·011/024", ["AKALI"]));
        await game.Top();
        Assert.Equal(2, game.State.CardObjects["AKALI"].MovementCountThisTurn);
        Assert.Equal(0, game.State.RunePools["P1"].Mana);
        Assert.Equal(TriggerKinds.UnitOrdinalMovementBanishTopPlay, game.State.StackItems[^1].MovementObserver?.Kind);
        await game.Top();
        Assert.Contains(top, game.State.PlayerZones["P1"].Banished);
        await Finish(game);
        Assert.Equal(0, game.State.CardObjects["AKALI"].MovementCountThisTurn);
    }

    [Fact]
    public async Task PykeCannotEarnASecondGoldDuringExpiry()
    {
        var state = Put(WithExpiry(Create()), "PYKE", "UNL-145/219", "P1", "BATTLEFIELD", "BF");
        foreach (var id in new[] { "ONE", "TWO" }) state = Put(state, id, "UNL-002/219", "P2", "BATTLEFIELD", "OTHER");
        state = Put(Put(state, "KILL", "UNL-159/219", "P1", "HAND"), "WIND", "OGN·133/298", "P1", "HAND");
        var game = new Driver(state);
        await game.Act("P1", new PlayCardCommand("KILL", "UNL-159/219", ["ONE"]));
        await game.Top();
        await game.Top();
        Assert.Single(game.State.PlayerZones["P1"].Base, id => game.State.CardObjects[id].Tags.Contains("金币"));
        await Expire(game);
        await game.TapRunes("P1", ["B1"]);
        await game.Act("P1", new PlayCardCommand("WIND", "OGN·133/298", []));
        await game.Top();
        Assert.Contains("TWO", game.State.PlayerZones["P2"].Graveyard);
        Assert.Equal("F", Assert.Single(game.State.StackItems).SourceObjectId);
        await Finish(game);
        Assert.Single(game.State.PlayerZones["P1"].Base, id => game.State.CardObjects[id].Tags.Contains("金币"));
    }

    [Fact]
    public async Task BattleWinRewardExpiresBeforeFioraConfirmationAndCannotReturnOnRecovery()
    {
        var game = new Driver(Put(WithExpiry(Create()), "STAND", "UNL-095/219", "P1", "HAND"));
        await game.Act("P1", new PlayCardCommand("STAND", "UNL-095/219", ["Z"]));
        await game.Top();
        Assert.Single(game.Events(), e => e.Event.Kind == "TURN_BATTLE_WIN_REWARD_CREATED");
        await Expire(game);
        Assert.DoesNotContain(game.State.UntilEndOfTurnEffects, e => e.StartsWith("TURN_BATTLE_WIN_REWARD:", StringComparison.Ordinal));
        await Finish(game);
    }

    [Fact]
    public async Task LastDelayedHoldSkillRetiresBeforeExpiryCreatesAnotherResponseWindow()
    {
        var state = WithExpiry(Put(Create(), "NAMI", "UNL-052/219", "P1", "BATTLEFIELD", "BF"));
        state = Put(state, "AURORA", EndDeckPlayTests.Aurora, "P1", "BASE");
        foreach (var id in state.PlayerZones["P1"].MainDeck.ToArray())
            state = Put(state, id, "OGN·096/298", "P1", "MAIN_DECK");
        var game = new Driver(state with { TurnPlayerId = "P2", ActivePlayerId = "P2" });
        await game.Act("P2", new EndTurnCommand());
        Assert.Single(game.State.StackItems, i => i.UnitEvent?.CardNo == "UNL-052/219");
        await game.Top();
        await game.TapRunes("P1", ["B1", "B2"]);
        await game.Act("P1", new PlayCardCommand("SMOKE", Smoke, ["Z"], OptionalCosts: ["RECYCLE_RUNE:B1"]));
        await game.Top();
        await game.Act("P1", new EndTurnCommand());
        await game.Top();
        var unit = Assert.Single(game.State.PendingEffectPlay!.Sources.Keys);
        await game.Act("P1", new PlayCardCommand(unit, "OGN·096/298", []));
        Assert.Single(game.State.StackItems, i => i.TurnUnitPlayBoon is not null);
        await game.Top();
        var retired = Assert.Single(game.Events(), e => e.Event.Kind == "UNIT_EVENT_TURN_PLAY_SKILL_RETIRED");
        Assert.True(retired.Sequence < game.Events().Last(e => e.Event.Kind == "TURN_END_CLEANUP_STARTED").Sequence);
        Assert.Equal(MatchPhases.TurnEnd, game.State.Phase);
        await Choose(game, "F");
        await game.Top();
        Assert.Equal(("P2", MatchPhases.Main), (game.State.TurnPlayerId, game.State.Phase));
    }
}
