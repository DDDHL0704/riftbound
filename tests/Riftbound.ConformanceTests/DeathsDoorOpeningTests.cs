using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class DeathsDoorOpeningTests
{
    [Theory]
    [InlineData("VEN·166", 1)]
    [InlineData("OGN·294/298", 0)]
    public async Task BothPlayersGainManaOnlyWhenTheBattleStartsAtDeathsDoor(string cardNo, int gain)
    {
        const string door = "VEN·166";
        var other = cardNo == door ? "OGN·294/298" : door;
        var game = await BattlefieldOpening.Start($"deaths-door-opening-{cardNo}", cardNo, other);
        var field = game.Battlefield("P1", cardNo);
        var fieldWithDoor = cardNo == door ? field : game.Battlefield("P2", door);

        var defender = await game.PlayUnitToBase();
        await game.Act("P1", new EndTurnCommand());
        var attacker = await game.PlayUnitToBase("P2");
        await game.Act("P2", new EndTurnCommand());
        await game.MoveToUncontrolledBattlefield(defender, field);
        await game.PassResponses();
        Assert.Equal("P1", game.State.BattlefieldStates[field].ControllerId);
        Assert.DoesNotContain(game.Events, evt => evt.Kind == "MANA_GAINED"
            && Equals(fieldWithDoor, evt.Payload.GetValueOrDefault("sourceObjectId")));

        await game.Act("P1", new EndTurnCommand());
        var manaBefore = game.State.RunePools.ToDictionary(entry => entry.Key, entry => entry.Value.Mana);
        await game.Act("P2", new MoveUnitCommand(attacker, "BASE", $"BATTLEFIELD:{field}", []));
        Assert.Equal("P2", game.State.FocusPlayerId);
        Assert.Equal(field, game.State.SpellDuelState.BattlefieldObjectId);
        Assert.Empty(game.State.StackItems);
        Assert.Empty(game.State.TriggerQueue);
        foreach (var player in new[] { "P1", "P2" })
            Assert.Equal(manaBefore[player] + gain, game.State.RunePools[player].Mana);

        while (game.State.FocusPlayerId is { } focused)
            await game.Act(focused, new PassFocusCommand());
        if (game.PromptFor("P2").EnabledActions().Contains(CommandTypes.DeclareBattle))
            await game.Act("P2", new DeclareBattleCommand(field, [attacker], [defender], ["COMBAT_ASSIGNMENT"]));

        var grants = game.Events.Where(evt => evt.Kind == "MANA_GAINED"
            && Equals(fieldWithDoor, evt.Payload.GetValueOrDefault("sourceObjectId"))).ToArray();
        Assert.Equal(gain == 0 ? Array.Empty<string>() : ["P1", "P2"],
            grants.Select(evt => Assert.IsType<string>(evt.Payload["playerId"])).Order(StringComparer.Ordinal).ToArray());
        Assert.All(grants, evt => Assert.Equal(1, Assert.IsType<int>(evt.Payload["mana"])));
        await game.Replay();
    }
}
