using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using static Riftbound.ConformanceTests.LocalDestructionRecallTests;

namespace Riftbound.ConformanceTests;

public sealed class BattlefieldCombatOrderTests
{
    [Theory]
    [InlineData("BF", "BF2")]
    [InlineData("BF2", "BF")]
    public async Task TurnPlayerSelectsFirstOfTwoStagedCombats(string first, string second)
    {
        var initial = At(SequentialMovementTests.Position(), "D", "P2", "BASE");
        var game = new VenBasicFlowSpellTests.Driver(initial) { RecoverAfterEveryCommand = false };
        var spell = Assert.IsType<PlayCardCommand>(
            SequentialMovementTests.Command("BATTLEFIELD:BF", "BATTLEFIELD:BF2"));
        await game.PlayQuoted("P1", spell);
        await game.Top();

        var prompt = game.PromptFor("P1");
        Assert.Equal(PromptTypes.CardChoice, prompt.View?.Type);
        Assert.DoesNotContain(CommandTypes.ChooseCards, game.PromptFor("P2").EnabledActions());
        var candidate = Assert.Single(prompt.Candidates!,
            candidate => candidate.Enabled && candidate.Action == CommandTypes.ChooseCards);
        var choices = Assert.Single(candidate.SelectionSteps!);
        Assert.True(choices.Required);
        Assert.Equal(["BF", "BF2"], choices.Choices.Select(choice => choice.Id));
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.False(game.State.SpellDuelState.IsActive);
        Assert.False(game.State.BattleState.IsActive);
        await game.ColdCheckpoint();
        Assert.Equal(prompt.PromptId, game.PromptFor("P1").PromptId);

        await game.ActRetained(new("P1", "invalid-battlefield", JsonSerializer.SerializeToElement(new
        {
            cmdType = CommandTypes.ChooseCards,
            promptId = prompt.PromptId,
            snapshotTick = prompt.SnapshotTick,
            choiceId = choice.ChoiceId,
            choiceWindow = choice.ChoiceWindow,
            chosenObjectIds = new[] { "A" }
        })), expectedAccepted: false);

        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, [first]));
        Assert.Null(game.State.PendingCardChoice);
        await FinishBattle(game, first);
        Assert.Null(game.State.PendingCardChoice);
        await FinishBattle(game, second);
        Assert.False(game.State.BattleState.IsActive);
        Assert.False(game.State.SpellDuelState.IsActive);
        var lifecycle = game.Events().Select(recovered => recovered.Event)
            .Where(gameEvent => gameEvent.Kind is "SPELL_DUEL_STARTED" or "BATTLE_CLOSED")
            .Select(gameEvent => (gameEvent.Kind, (string)gameEvent.Payload[
                gameEvent.Kind == "SPELL_DUEL_STARTED" ? "battlefieldObjectId" : "battlefieldId"]!));
        Assert.Equal([("SPELL_DUEL_STARTED", first), ("BATTLE_CLOSED", first),
            ("SPELL_DUEL_STARTED", second), ("BATTLE_CLOSED", second)], lifecycle);
        await game.ColdCheckpoint();
    }

    [Theory]
    [InlineData(false, "BF", "OTHER")]
    [InlineData(false, "OTHER", "BF")]
    [InlineData(true, "BF", "OTHER")]
    [InlineData(true, "OTHER", "BF")]
    public async Task TurnPlayerOrdersTwoNonCombatDuelsFromOneChain(bool expiry, string first, string second)
    {
        const string hunt = "UNL-184/219";
        var start = RadGearTestPosition.Create();
        start = start with { CardObjects = new Dictionary<string, CardObjectState>(start.CardObjects) {
            ["BF"] = start.CardObjects["BF"] with { ControllerId = null },
            ["OTHER"] = start.CardObjects["OTHER"] with { ControllerId = null } } };
        if (expiry) start = TurnExpiryBoundaryTests.WithExpiry(start);
        foreach (var player in new[] { "P1", "P2" })
        {
            start = RadGearTestPosition.Put(start, player + "-HUNT", hunt, player, "HAND");
            if (expiry)
                foreach (var suffix in new[] { "-R1", "-R2" })
                    start = RadGearTestPosition.Put(start, player + suffix, "UNL-R04", player, "BASE");
        }
        var game = new VenBasicFlowSpellTests.Driver(start) { RecoverAfterEveryCommand = false };
        if (expiry) await TurnExpiryBoundaryTests.Expire(game);
        async Task Hunt(string player, string target)
        {
            if (expiry)
            {
                await game.TapRunes(player, [player + "-R1", player + "-R2"]);
                await game.Act(player, new RecycleRuneCommand(player + "-R1"));
            }
            await game.Act(player, new PlayCardCommand(player + "-HUNT", hunt, [target]));
        }
        await Hunt("P1", "ALLY");
        await game.Act("P1", new PassPriorityCommand());
        await Hunt("P2", "ENEMY");
        await DuelBecomesBattleTests.Until(game, () => game.State.PendingEffectPlay is not null);
        await game.Act("P2", new PlayCardCommand("ENEMY", "OGN·219/298", [], Destination: "BATTLEFIELD:OTHER"));
        await DuelBecomesBattleTests.Until(game, () => game.State.PendingEffectPlay is not null);
        await game.Act("P1", new PlayCardCommand("ALLY", "OGN·219/298", [], Destination: "BATTLEFIELD:BF"));
        await DuelBecomesBattleTests.Until(game, () => game.State.PendingCardChoice is not null || game.State.SpellDuelState.IsActive);

        Assert.False(game.State.SpellDuelState.IsActive);
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Equal(("P1", CoreRuleEngine.BattlefieldCombatChoiceWindow), (choice.PlayerId, choice.ChoiceWindow));
        Assert.DoesNotContain(CommandTypes.ChooseCards, game.PromptFor("P2").EnabledActions());
        var candidate = Assert.Single(game.PromptFor("P1").Candidates!, c => c.Enabled && c.Action == CommandTypes.ChooseCards);
        Assert.Equal(["BF", "OTHER"], Assert.Single(candidate.SelectionSteps!).Choices.Select(c => c.Id));
        await game.ColdCheckpoint();
        var select = new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, [first]);
        await game.ActRetained(new("P2", "wrong-chooser", JsonSerializer.SerializeToElement(select, JsonSerializerOptions.Web)), false);
        await game.Act("P1", select);
        foreach (var field in new[] { first, second })
        {
            Assert.Null(game.State.PendingCardChoice);
            Assert.Equal("P1", game.State.TurnPlayerId);
            Assert.Equal(field, game.State.SpellDuelState.BattlefieldObjectId);
            Assert.Equal(field == "BF" ? "P1" : "P2", game.State.FocusPlayerId);
            await DuelBecomesBattleTests.PassTheFocus(game);
        }
        Assert.Equal([first, second], game.Events().Where(e => e.Event.Kind == "BATTLEFIELD_CONQUERED")
            .Select(e => (string)e.Event.Payload["battlefieldObjectId"]!));
        Assert.Equal(expiry ? "P2" : "P1", game.State.TurnPlayerId);
        Assert.Equal(MatchPhases.Main, game.State.Phase);
        await game.ColdCheckpoint();
    }

    [Fact]
    public async Task OnlyTheBattleBeingAssignedNamesAnActingPlayer()
    {
        var initial = At(SequentialMovementTests.Position(), "D", "P2", "BASE");
        initial = RadGearTestPosition.Put(initial, "D3", "OGN·219/298", "P2", "BATTLEFIELD", "BF");
        var game = new VenBasicFlowSpellTests.Driver(initial);
        await game.PlayQuoted("P1", Assert.IsType<PlayCardCommand>(
            SequentialMovementTests.Command("BATTLEFIELD:BF", "BATTLEFIELD:BF2")));
        await game.Top();
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["BF"]));
        await DuelBecomesBattleTests.PassTheFocus(game);
        await game.Act("P1", new DeclareBattleCommand("BF", ["A"], ["D2", "D3"], ["COMBAT_ASSIGNMENT"]));
        foreach (var player in new[] { "P1", "P2" })
        {
            foreach (var view in new[] { game.SnapshotFor("P1"), game.SnapshotFor("P2"), ResolutionResult.BuildSpectatorSnapshot(game.State) })
            {
                var tasks = Assert.IsAssignableFrom<IReadOnlyList<Dictionary<string, object?>>>(view.Timing["battlefieldTasks"]);
                var battles = tasks.Where(task => Equals("START_BATTLE", task["kind"])).ToDictionary(task => (string)task["battlefieldObjectId"]!);
                Assert.Equal(player, battles["BF"]["actingPlayerId"]);
                Assert.Null(battles["BF2"]["actingPlayerId"]);
            }
            await game.Act(player, new AssignCombatDamageCommand("battle:BF", "BF", CombatTestDriver.Assignments(game.PromptFor(player))));
        }
        await FinishBattle(game, "BF2");
        await game.ColdCheckpoint();
    }

    private static async Task FinishBattle(VenBasicFlowSpellTests.Driver game, string battlefield)
    {
        Assert.Equal(battlefield, game.State.SpellDuelState.BattlefieldObjectId);
        var attacker = battlefield == "BF" ? "P1" : "P2";
        Assert.Equal(attacker, game.State.FocusPlayerId);
        await game.Act(attacker, new PassFocusCommand());
        await game.Act(game.State.FocusPlayerId!, new PassFocusCommand());
        Assert.Equal(battlefield, game.PromptFor(attacker).View?.RelatedBattlefieldId);
        var attackers = battlefield == "BF" ? new[] { "A" } : ["D"];
        var defenders = battlefield == "BF" ? new[] { "D2" } : ["ANCHOR"];
        await game.Act(attacker, new DeclareBattleCommand(battlefield, attackers, defenders, ["COMBAT_ASSIGNMENT"]));
    }
}
