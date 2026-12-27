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
    [Fact]
    public async Task CreatingTokensOrdersTheIndexesWithoutReorderingTheHandOrBase()
    {
        var state = Put(Put(Create(), "Z", "OGN·219/298", "P1", "HAND"), "A", "OGN·219/298", "P1", "HAND");
        state = Put(Put(state, "Z-UNIT", "OGN·219/298", "P1", "BASE"), "A-UNIT", "OGN·219/298", "P1", "BASE");
        var game = new Driver(Put(state, "UNITY", "RAD·127/167", "P1", "HAND"));
        await game.Act("P1", new PlayCardCommand("UNITY", "RAD·127/167", []));
        await game.Top();
        Assert.Equal(game.State.CardObjects.Keys.Order(StringComparer.Ordinal), game.State.CardObjects.Keys);
        Assert.Equal(game.State.ObjectLocations.Keys.Order(StringComparer.Ordinal), game.State.ObjectLocations.Keys);
        Assert.Equal(new[] { "Z", "A" }, game.State.PlayerZones["P1"].Hand);
        Assert.Equal(state.PlayerZones["P1"].Base, game.State.PlayerZones["P1"].Base.Take(3));
        Assert.Equal(5, game.State.PlayerZones["P1"].Base.Count);
        await game.ColdCheckpoint();
    }

    [Theory]
    [InlineData("MIGHT_REACHED", "TRIGGER_QUEUED")]
    [InlineData("OPPONENT_MOVED", "TRIGGER_QUEUED")]
    [InlineData("FRIEND_MOVED", "TRIGGER_QUEUED")]
    [InlineData("ENEMY_MOVED", "TRIGGER_QUEUED")]
    [InlineData("HOLD", "TRIGGER_QUEUED")]
    [InlineData("ENEMIES_READIED", "UNIT_READIED")]
    [InlineData("COPIES_ENDED", "UNIT_COPY_ENDED")]
    [InlineData("LATE_PARTICIPANTS", "BATTLE_CLOSED")]
    [InlineData("CONTROL_GAINED", "UNIT_CONTROL_EFFECT_CAPTURED")]
    [InlineData("CONTROL_LOST", "BATTLEFIELD_CONTROL_LOST")]
    [InlineData("TOKENS_KILLED", "TOKEN_CEASED_TO_EXIST")]
    public async Task TheOrderOfASaveChangesNothing(string position, string eventKind)
    {
        var (state, player, command) = await BeforeTheLastCommand(position);
        var live = await Submit(state, player, command);
        if (position == "LATE_PARTICIPANTS")
        {
            var closed = Assert.Single(live.Events, e => e.Kind == eventKind);
            var participants = Assert.IsAssignableFrom<IReadOnlyList<string>>(closed.Payload["participantObjectIds"]);
            Assert.Contains("CAT1", participants);
            Assert.Contains("CAT2", participants);
        }
        else Assert.Equal(2, live.Events.Count(e => e.Kind == eventKind));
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
            case "ENEMIES_READIED":
            {
                state = Put(state, "SECOND", "OGN·219/298", "P2", "BASE");
                state = state with { CardObjects = state.CardObjects.ToDictionary(p => p.Key,
                    p => p.Key is "ENEMY" or "SECOND" ? p.Value with { IsExhausted = true } : p.Value) };
                var game = new Driver(Put(state, "RAIDER", "RAD·019/167", "P1", "HAND"));
                await game.Act("P1", new PlayCardCommand("RAIDER", "RAD·019/167", [], Destination: "BASE"));
                await game.Act(game.State.PriorityPlayerId!, new PassPriorityCommand());
                return (game.State, game.State.PriorityPlayerId!, new PassPriorityCommand());
            }
            case "COPIES_ENDED":
            {
                state = Two(state, "OGN·219/298", "P1");
                foreach (var host in new[] { "ONE", "TWO" }) state = Put(state, "GLASSES-" + host, "VEN·137", "P1", "BASE");
                var game = new Driver(Put(state, "BEAM", "OGN·022/298", "P1", "HAND"));
                foreach (var host in new[] { "ONE", "TWO" })
                {
                    await game.Act("P1", new AssembleEquipmentCommand("GLASSES-" + host, host, ["ASSEMBLE_YELLOW"]));
                    await game.Top();
                    var request = game.State.PendingRuleChoice!.Request;
                    await game.Act("P1", new PayCostCommand(request.Id, "RULE_REPLACEMENT", ["COPY:ALLY"]));
                }
                await game.Act("P1", new PlayCardCommand("BEAM", "OGN·022/298", []));
                await game.Act("P1", new PassPriorityCommand());
                return (game.State, "P2", new PassPriorityCommand());
            }
            case "LATE_PARTICIPANTS":
            {
                state = Put(Put(state, "WINNER", "UNL-114/219", "P1", "BASE"), "DEFENDER", "OGN·175/298", "P2", "BATTLEFIELD", "OTHER");
                state = Put(Put(state, "CAT1", "SFD·025/221", "P1", "HAND"), "CAT2", "SFD·025/221", "P2", "HAND");
                var game = new Driver(state with { CardPlays = new(5, [], []) });
                await game.Act("P1", new MoveUnitCommand("WINNER", "BASE", "BATTLEFIELD:OTHER", []));
                await BattleLimitedTestSupport.PassFocus(game);
                await game.Act("P1", new DeclareBattleCommand("OTHER", ["WINNER"], ["DEFENDER"], ["COMBAT_ASSIGNMENT"]));
                Assert.Equal("P1", game.State.PendingBattleResult!.WinnerPlayerId);
                foreach (var (player, cat) in new[] { ("P1", "CAT1"), ("P2", "CAT2") })
                {
                    if (game.State.PriorityPlayerId != player) await game.Act(game.State.PriorityPlayerId!, new PassPriorityCommand());
                    await game.Act(player, new PlayCardCommand(cat, "SFD·025/221", [], Destination: "BATTLEFIELD:OTHER"));
                }
                while (game.State.StackItems.Count > 1) await game.Top();
                await game.Act(game.State.PriorityPlayerId!, new PassPriorityCommand());
                return (game.State, game.State.PriorityPlayerId!, new PassPriorityCommand());
            }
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
            {
                var game = new Driver(OnBothFields(state, "OGN·067/298"));
                await game.Act("P1", new EndTurnCommand());
                while (game.State.PriorityPlayerId is { } player) await game.Act(player, new PassPriorityCommand());
                return (game.State, "P2", new EndTurnCommand());
            }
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
