using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Riftbound.Persistence;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

// CN 323.13, 462.1, 466.2: a duel over a battlefield where only one player had units becomes the duel of a battle as soon as it is
// open with units of both there. The driver restores and replays the match after every command.
public sealed class DuelBecomesBattleTests
{
    private const string Wind = "OGN·173/298", Moonfall = "UNL-198/219", Rengar = "UNL-120/219",
        Pirate = "OGN·130/298", Fiora = "SFD·110/221", Return = "OGN·104/298";

    [Theory]
    [InlineData("moved by its owner", "P1", "ENEMY", "ALLY,ENEMY")]
    [InlineData("moved by the attacker", "P2", "ENEMY", "ENEMY")]
    [InlineData("ambush", "P1", "RENGAR", "ALLY")]
    public async Task AUnitThatArrivesInTheDuelStartsTheBattle(string arrival, string focus, string defender, string killed)
    {
        var state = RadGearTestPosition.Put(Position(), "MOON", Moonfall, "P1", "HAND");
        var game = new Driver(RadGearTestPosition.Put(state, "RENGAR", Rengar, "P2", "HAND"));
        await Contest(game, "ALLY");
        if (arrival == "moved by its owner") await Arrive(game, "ENEMY");
        else if (arrival == "moved by the attacker") await game.Act("P1", new PlayCardCommand("MOON", Moonfall, ["OTHER", "ENEMY"]));
        else
        {
            await game.Act("P1", new PassFocusCommand());
            await game.Act("P2", new PlayCardCommand("RENGAR", Rengar, [], Destination: "BATTLEFIELD:OTHER"));
        }
        await Settle(game);

        // Whoever contested the battlefield attacks. The focus passes after the chain that was played, as after any other.
        AssertBattle(game, focus, ["ALLY"], [defender]);
        await FightHereAndElsewhere(game, ["ALLY"], [defender]);
        Assert.Equal(killed.Split(','), Dead(game.State));
        Assert.Single(game.Events(), e => e.Event.Kind == "BATTLE_ROLES_ESTABLISHED");
        Assert.Single(game.Events(), e => e.Event.Kind == "SPELL_DUEL_STARTED");
    }

    [Fact]
    public async Task TheAttackersSkillIsPlacedFirstAndTheDefenderKeepsTheFocus()
    {
        var state = RadGearTestPosition.Put(Position(), "PIRATE", Pirate, "P1", "BASE");
        state = RadGearTestPosition.Put(state, "FIORA", Fiora, "P2", "BASE");
        state = RadGearTestPosition.Put(state, "MOON", Moonfall, "P1", "HAND");
        var game = new Driver(state);
        await Contest(game, "PIRATE");
        await game.Act("P1", new PlayCardCommand("MOON", Moonfall, ["OTHER", "FIORA"]));
        await Until(game, () => game.State.StackItems.Count == 2);

        Assert.Equal(["PIRATE", "FIORA"], game.State.StackItems.Select(item => item.SourceObjectId));
        Assert.Equal(["PIRATE"], game.State.BattleState.AttackerObjectIds);
        await Settle(game);
        Assert.Equal(["FIORA", "PIRATE"], Triggers(game, "TRIGGER_RESOLVED"));
        AssertBattle(game, "P2", ["PIRATE"], ["FIORA"]);
        // Moonfall leaves Fiora 1, alone against one she doubles that, and the pirate's shot hits her for 1.
        Assert.Equal((2, 1), (game.State.CardObjects["FIORA"].Power, game.State.CardObjects["FIORA"].Damage));
        await FightHereAndElsewhere(game, ["PIRATE"], ["FIORA"]);
        Assert.Equal(["FIORA"], Dead(game.State));
    }

    [Fact]
    public async Task ASkillForThisBattleOnlyIsNoLongerMissed()
    {
        var game = new Driver(RadGearTestPosition.Put(Position(), "FIORA", Fiora, "P1", "BASE"));
        await Contest(game, "FIORA");
        await Arrive(game, "ENEMY");
        await Settle(game);

        AssertBattle(game, "P1", ["FIORA"], ["ENEMY"]);
        Assert.Equal(6, game.State.CardObjects["FIORA"].Power);
        await FightHereAndElsewhere(game, ["FIORA"], ["ENEMY"]);
        Assert.Equal(["ENEMY"], Dead(game.State));
        Assert.Equal("P1", game.State.CardObjects["OTHER"].ControllerId);
    }

    [Fact]
    public async Task TheBattlefieldPaysOnceAndTheDuelDoesNotStartAgain()
    {
        var game = new Driver(RadGearTestPosition.Put(Position("VEN·166"), "DIANA", "UNL-079/219", "P1", "BASE"));
        await Contest(game, "DIANA");
        Assert.DoesNotContain(game.Events(), e => e.Event.Kind == "MANA_GAINED");
        await Arrive(game, "ENEMY");
        await Settle(game);

        AssertBattle(game, "P1", ["DIANA"], ["ENEMY"]);
        Assert.Equal(["P1", "P2"], game.Events().Where(e => e.Event.Kind == "MANA_GAINED").Select(e => e.Event.Payload["playerId"]));
        Assert.Equal(["DIANA", "OTHER"], Triggers(game, "TRIGGER_QUEUED"));
        await FightHereAndElsewhere(game, ["DIANA"], ["ENEMY"]);
        Assert.Equal(["P1", "P2"], game.Events().Where(e => e.Event.Kind == "MANA_GAINED").Select(e => e.Event.Payload["playerId"]));
    }

    [Fact]
    public async Task ASkillEarnedOnArrivalComesBeforeTheBattle()
    {
        var game = new Driver(RadGearTestPosition.Put(Position(), "DRUMMER", "OGN·222/298", "P2", "BASE"));
        await Contest(game, "ALLY");
        await Arrive(game, "DRUMMER");
        await Until(game, () => game.State.StackItems.All(item => item.SourceObjectId != "P2-WIND"));

        // The chain goes on, so the duel is not open yet.
        Assert.Equal("DRUMMER", Assert.Single(game.State.StackItems).SourceObjectId);
        Assert.False(game.State.BattleState.IsActive);
        await Settle(game);
        var defenders = game.State.BattlefieldStates["OTHER"].OccupantObjectIds.Where(id => id != "ALLY").ToArray();
        Assert.Equal(2, defenders.Length);
        AssertBattle(game, "P1", ["ALLY"], defenders);
        Assert.Single(game.Events(), e => e.Event.Kind == "BATTLE_ROLES_ESTABLISHED");
    }

    [Fact]
    public async Task AUnitThatLeavesBeforeTheChainEndsStartsNothingAndALaterOneDoes()
    {
        var state = RadGearTestPosition.Put(Position(), "HURRICANE", "OGN·133/298", "P2", "HAND");
        state = RadGearTestPosition.Put(state, "RENGAR", Rengar, "P2", "HAND");
        state = RadGearTestPosition.Put(state, "RETURN", Return, "P2", "HAND");
        var game = new Driver(state);
        await Contest(game, "ALLY");
        await game.Act("P1", new PassFocusCommand());
        await game.Act("P2", new PlayCardCommand("HURRICANE", "OGN·133/298", []));
        await Until(game, () => game.State.PriorityPlayerId == "P2");
        await game.Act("P2", new PlayCardCommand("RENGAR", Rengar, [], Destination: "BATTLEFIELD:OTHER"));
        await Until(game, () => game.State.PriorityPlayerId == "P2" && game.State.ObjectLocations["RENGAR"].Zone == "BATTLEFIELD");
        Assert.False(game.State.BattleState.IsActive);
        await game.Act("P2", new PlayCardCommand("RETURN", Return, ["RENGAR"]));
        await Settle(game);

        Assert.Equal("HAND", game.State.ObjectLocations["RENGAR"].Zone);
        Assert.Equal(TimingStates.SpellDuelOpen, game.State.TimingState);
        Assert.False(game.State.BattleState.IsActive);
        Assert.DoesNotContain(game.Events(), e => e.Event.Kind == "BATTLE_ROLES_ESTABLISHED");
        if (game.State.FocusPlayerId == "P1") await game.Act("P1", new PassFocusCommand());
        await game.Act("P2", new PlayCardCommand("P2-WIND", Wind, ["ENEMY"], Destination: "BATTLEFIELD:OTHER"));
        await Settle(game);
        AssertBattle(game, "P1", ["ALLY"], ["ENEMY"]);
        Assert.Single(game.Events(), e => e.Event.Kind == "BATTLE_ROLES_ESTABLISHED");
    }

    [Fact]
    public async Task AUnitAtAnotherBattlefieldLeavesTheDuelAsItIs()
    {
        var game = new Driver(Position());
        await Contest(game, "ALLY");
        await Arrive(game, "ENEMY", "BF");
        await Settle(game);

        Assert.Equal((TimingStates.SpellDuelOpen, "OTHER"), (game.State.TimingState, game.State.SpellDuelState.BattlefieldObjectId));
        Assert.False(game.State.BattleState.IsActive);
        await PassTheFocus(game);
        Assert.Equal("P1", game.State.CardObjects["OTHER"].ControllerId);
        Assert.Equal("BF", game.State.SpellDuelState.BattlefieldObjectId);
        Assert.DoesNotContain(game.Events(), e => e.Event.Kind == "BATTLE_ROLES_ESTABLISHED");
    }

    [Fact]
    public async Task WhenOneSideLeavesAgainNobodyFights()
    {
        var game = new Driver(RadGearTestPosition.Put(Position(), "RETURN", Return, "P2", "HAND"));
        await Contest(game, "ALLY");
        await Arrive(game, "ENEMY");
        await Settle(game);
        AssertBattle(game, "P1", ["ALLY"], ["ENEMY"]);
        await game.Act("P1", new PassFocusCommand());
        await game.Act("P2", new PlayCardCommand("RETURN", Return, ["ENEMY"]));
        await Settle(game);
        await PassTheFocus(game);

        Assert.DoesNotContain(game.Events(), e => e.Event.Kind == "DAMAGE_APPLIED");
        Assert.Equal("P1", game.State.CardObjects["OTHER"].ControllerId);
        Assert.False(game.State.BattleState.IsActive);
        Assert.False(game.State.CardObjects["ALLY"].IsAttacking);
    }

    // An older version left such a duel without a battle. One player has passed since, and that stands.
    [Fact]
    public async Task ADuelSavedWithBothSidesThereTurnsWithTheNextCommand()
    {
        var earlier = new Driver(Position());
        await Contest(earlier, "ALLY");
        var saved = RadUnitEffectTestFixture.Place(earlier.State, "ENEMY", "P2", "BATTLEFIELD", "OTHER");
        Assert.False(saved.BattleState.IsActive);
        var game = new Driver(saved);
        await game.Act("P1", new PassFocusCommand());

        Assert.Equal(["P1"], game.State.PassedFocusPlayerIds);
        Assert.Equal("P2", game.State.FocusPlayerId);
        Assert.Equal(["ALLY"], game.State.BattleState.AttackerObjectIds);
        Assert.Equal(["ENEMY"], game.State.BattleState.DefenderObjectIds);
        await FightHereAndElsewhere(game, ["ALLY"], ["ENEMY"]);
        Assert.Equal(["ALLY", "ENEMY"], Dead(game.State));
    }

    internal static MatchState Position(string field = "OGN·275/298")
    {
        var state = RadGearTestPosition.Put(RadGearTestPosition.Create(), "OTHER", field, "P2", "BATTLEFIELD", "OTHER");
        foreach (var player in new[] { "P1", "P2" })
            foreach (var card in new[] { "-WIND", "-SPARE" }) state = RadGearTestPosition.Put(state, player + card, Wind, player, "HAND");
        return state;
    }

    internal static async Task Contest(Driver game, string unit)
    {
        await game.Act("P1", new MoveUnitCommand(unit, "BASE", "BATTLEFIELD:OTHER", []));
        await Settle(game);
        Assert.Equal(("OTHER", "P1"), (game.State.SpellDuelState.BattlefieldObjectId, game.State.FocusPlayerId));
        Assert.False(game.State.BattleState.IsActive);
    }

    private static async Task Arrive(Driver game, string unit, string field = "OTHER")
    {
        await game.Act("P1", new PassFocusCommand());
        await game.Act("P2", new PlayCardCommand("P2-WIND", Wind, [unit], Destination: "BATTLEFIELD:" + field));
    }

    internal static void AssertBattle(Driver game, string focus, string[] attackers, string[] defenders)
    {
        var state = game.State;
        Assert.Equal((TimingStates.SpellDuelOpen, focus), (state.TimingState, state.FocusPlayerId));
        Assert.Empty(state.PassedFocusPlayerIds);
        Assert.Equal(attackers, state.BattleState.AttackerObjectIds);
        Assert.Equal(defenders, state.BattleState.DefenderObjectIds);
        // Each player still holds a spell for duels, and could play it.
        Assert.Contains(CommandTypes.PlayCard, game.PromptFor(focus).EnabledActions());
        Assert.All(state.Seats.Keys, player => Assert.DoesNotContain(CommandTypes.DeclareBattle, game.PromptFor(player).EnabledActions()));
    }

    // The attacker confirms the fight once the duel is over, as in every battle, and nobody can respond any more.
    private static async Task<MatchState> Fight(MatchState state, string[] attackers, string[] defenders,
        Func<string, GameCommand, Task<MatchState>> act)
    {
        while (state.FocusPlayerId is { } focus) state = await act(focus, new PassFocusCommand());
        Assert.Equal("BATTLE_TASKS", state.PendingTaskQueue.Phase);
        state = await act("P1", new DeclareBattleCommand("OTHER", attackers, defenders, ["COMBAT_ASSIGNMENT"]));
        Assert.Null(state.PriorityPlayerId);
        Assert.False(state.BattleState.IsActive);
        return state;
    }

    private static async Task FightHereAndElsewhere(Driver game, string[] attackers, string[] defenders)
    {
        var saved = Assert.IsType<MatchState>(ResumedMatchState.In("NEW-ROOM", game.State));
        var room = await new InMemoryMatchSessionRegistry(new CoreRuleEngine(), NoopMatchJournal.Instance)
            .CreateDevelopmentResumeAsync("NEW-ROOM", saved, default);
        var step = 0;
        var elsewhere = await Fight(saved, attackers, defenders, async (player, command) =>
        {
            var result = await room.SubmitAsync(player, $"next-{step++}", command, JsonSerializer.SerializeToElement(command,
                command.GetType(), new JsonSerializerOptions(JsonSerializerDefaults.Web)), default);
            Assert.True(result.Accepted, result.ErrorMessage);
            return result.State;
        });
        var here = await Fight(game.State, attackers, defenders, async (player, command) =>
        {
            await game.Act(player, command);
            return game.State;
        });
        Assert.Equal(JsonSerializer.Serialize(here.PlayerZones), JsonSerializer.Serialize(elsewhere.PlayerZones));
    }

    internal static async Task PassTheFocus(Driver game)
    {
        await game.Act(game.State.FocusPlayerId!, new PassFocusCommand());
        await game.Act(game.State.FocusPlayerId!, new PassFocusCommand());
    }

    internal static Task Settle(Driver game) => Until(game, () => game.State.FocusPlayerId is not null);

    internal static async Task Until(Driver game, Func<bool> reached)
    {
        for (var step = 0; !reached(); step++)
        {
            Assert.InRange(step, 0, 20);
            if (game.State.PendingCardChoice is { } choice)
                await game.Act(choice.PlayerId, new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, choice.LegalObjectIds.Take(1).ToArray()));
            else if (game.State.PendingPayment is { } payment)
                await game.Act(payment.PlayerId!, new PayCostCommand(payment.PaymentId!, payment.PaymentWindow!, ["DECLINE"]));
            else if (ResolutionResult.HasOpenOrderTriggersWindow(game.State))
                await game.Act(ResolutionResult.OrderTriggersOrderingPlayerId(game.State)!,
                    new OrderTriggersCommand(OrderedTriggerIds: CoreRuleEngine.TriggerResolutionOrderIds(game.State)));
            else await game.Act(game.State.PriorityPlayerId!, new PassPriorityCommand());
        }
    }

    internal static string[] Dead(MatchState state)
        => state.PlayerZones.Values.SelectMany(zones => zones.Graveyard).Where(id => state.CardObjects[id].Power > 0).Order(StringComparer.Ordinal).ToArray();

    internal static string[] Triggers(Driver game, string kind)
        => game.Events().Where(e => e.Event.Kind == kind).Select(e => (string)e.Event.Payload["sourceObjectId"]!).ToArray();
}
