using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using static Riftbound.ConformanceTests.RadGearTestPosition;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

/// <summary>
/// A match read back from a save lists its cards, battlefields and players in another order than the live one did. Two of the same
/// kind are set off by one command here: they must still come in the same order, or the recorded commands lead to another match.
/// </summary>
public sealed class DictionaryOrderTests
{
    [Theory]
    [InlineData("MIGHT_REACHED", "TRIGGER_QUEUED")]
    [InlineData("OPPONENT_MOVED", "TRIGGER_QUEUED")]
    [InlineData("FRIEND_MOVED", "TRIGGER_QUEUED")]
    [InlineData("ENEMY_MOVED", "TRIGGER_QUEUED")]
    [InlineData("HOLD", "TRIGGER_QUEUED")]
    [InlineData("CONTROL_GAINED", "UNIT_CONTROL_EFFECT_CAPTURED")]
    [InlineData("CONTROL_LOST", "BATTLEFIELD_CONTROL_LOST")]
    [InlineData("TOKENS_KILLED", "TOKEN_CEASED_TO_EXIST")]
    public async Task TheOrderOfASaveChangesNothing(string position, string twice)
    {
        var (state, player, command) = await BeforeTheLastCommand(position);
        var live = await Submit(state, player, command);
        Assert.Equal(2, live.Events.Count(e => e.Kind == twice));
        var read = await Submit(state with
        {
            CardObjects = Backwards(state.CardObjects), ObjectLocations = Backwards(state.ObjectLocations), PlayerZones = Backwards(state.PlayerZones)
        }, player, command);
        Assert.Equal(live.Events.Select(e => (e.Kind, MatchStateHasher.HashValue(e.Payload))), read.Events.Select(e => (e.Kind, MatchStateHasher.HashValue(e.Payload))));
        Assert.Equal(MatchStateHasher.Hash(live.State), MatchStateHasher.Hash(read.State));
    }

    private static async Task<(MatchState State, string Player, GameCommand Command)> BeforeTheLastCommand(string position)
    {
        var state = Create();
        switch (position)
        {
            case "MIGHT_REACHED":
                state = Two(state, "VEN·092", "P1");
                state = state with { CardObjects = state.CardObjects.ToDictionary(card => card.Key,
                    card => card.Value.CardNo == "VEN·092" ? card.Value with { Power = 9 } : card.Value) };
                return await Spell(state, "SFD·151/221", ["ONE", "TWO"]);
            case "OPPONENT_MOVED":
                return (Two(state, "OGN·158/298", "P2"), "P1", new MoveUnitCommand("ALLY", "BASE", "BATTLEFIELD:OTHER", []));
            case "FRIEND_MOVED":
                return (Two(state, "OGN·177/298", "P1"), "P1", new MoveUnitCommand("ALLY", "BASE", "BATTLEFIELD:OTHER", []));
            case "ENEMY_MOVED":
                return await Spell(Two(state, "UNL-133/219", "P1"), "OGN·043/298", ["ENEMY"], "BATTLEFIELD:OTHER");
            case "CONTROL_GAINED":
            {
                state = Put(Put(state, "ONE", "OGN·219/298", "P2", "BATTLEFIELD", "OTHER"),
                    "TWO", "OGN·219/298", "P2", "BATTLEFIELD", "OTHER");
                var control = new Driver(Put(Put(state, "GATE", "SFD·078/221", "P1", "BASE"),
                    "TAKE", "OGN·203/298", "P1", "HAND"));
                await control.Act("P1", new ActivateAbilityCommand("GATE", P4ActivatedAbilityCatalog.NextSpellEchoAbilityId, []));
                await control.Top();
                await control.PlayQuoted("P1", new("TAKE", "OGN·203/298", ["ONE"],
                    OptionalCosts: ["ECHO"], RepeatChoices: [new("", ["TWO"])]));
                await control.Act("P1", new PassPriorityCommand());
                return (control.State, "P2", new PassPriorityCommand());
            }
            case "CONTROL_LOST":
                return await Spell(OnBothFields(state, "OGN·219/298"), "OGS·011/024", ["ONE", "TWO"]);
            case "TOKENS_KILLED":
                state = Put(Put(state, "ONE", "OGN·273/298", "P2", "BATTLEFIELD", "OTHER"), "TWO", "OGN·273/298", "P2", "BATTLEFIELD", "OTHER");
                return await Spell(state, "OGN·250/298", ["ALLY", "OTHER"]);
            case "HOLD":
                var game = new Driver(OnBothFields(state, "OGN·067/298"));
                await game.Act("P1", new EndTurnCommand());
                while (game.State.PriorityPlayerId is { } player) await game.Act(player, new PassPriorityCommand());
                return (game.State, "P2", new EndTurnCommand());
            default: throw new ArgumentOutOfRangeException(nameof(position), position, null);
        }
    }

    private static MatchState Two(MatchState state, string card, string player)
        => Put(Put(state, "ONE", card, player, "BASE"), "TWO", card, player, "BASE");

    private static MatchState OnBothFields(MatchState state, string card)
    {
        state = Put(Put(state, "ONE", card, "P1", "BATTLEFIELD", "BF"), "TWO", card, "P1", "BATTLEFIELD", "OTHER");
        return state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            ["OTHER"] = state.CardObjects["OTHER"] with { ControllerId = "P1" } } };
    }

    // Both have passed but the opponent.
    private static async Task<(MatchState, string, GameCommand)> Spell(MatchState state, string card, string[] targets, string destination = "")
    {
        var game = new Driver(Put(state, "SPELL", card, "P1", "HAND"));
        await game.Act("P1", new PlayCardCommand("SPELL", card, targets, Destination: destination));
        await game.Act("P1", new PassPriorityCommand());
        return (game.State, "P2", new PassPriorityCommand());
    }

    private static Dictionary<string, T> Backwards<T>(IReadOnlyDictionary<string, T> entries) => entries.Reverse().ToDictionary();

    private static async Task<ResolutionResult> Submit(MatchState state, string player, GameCommand command)
    {
        var raw = JsonSerializer.SerializeToElement(command, command.GetType(), new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var result = await new MatchSession(state, new CoreRuleEngine(), NoopMatchJournal.Instance).SubmitAsync(player, "last", command, raw, default);
        Assert.True(result.Accepted, result.ErrorMessage);
        return result;
    }
}
