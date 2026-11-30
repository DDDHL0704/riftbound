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
