using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class BattlefieldDamageOpeningTests
{
    [Fact]
    public async Task VoidGateAddsDamageToEachActualRecipientAtThatBattlefield()
    {
        const string voidGate = "OGN·296/298", otherField = "OGN·297/298", spell = "OGN·133/298";
        var game = await BattlefieldOpening.Start("void-gate-opening", voidGate, otherField,
            p1Roles: ("SFD·193/221", "SFD·054/221"), p1MainCards: [spell, spell, spell]);
        var gate = game.Battlefield("P1", voidGate);
        var other = game.Battlefield("P2", otherField);
        var first = await game.PlayUnitToBase();
        await game.Act("P1", new EndTurnCommand());
        var enemy = await game.PlayUnitToBase("P2");
        await game.Act("P2", new EndTurnCommand());
        var second = await game.PlayUnitToBase();

        // Draw and ready the units before taking control so Hold cannot end the game.
        await game.Round();
        for (var turn = 0; turn < 20 && SpellInHand() is null; turn++)
            await game.Round();
        var source = Assert.IsType<string>(SpellInHand());
        var inBase = await game.PlayUnitToBase();
        await game.Act("P1", new EndTurnCommand());
        await game.MoveToUncontrolledBattlefield(enemy, other, "P2");
        await game.PassResponses();
        await game.Act("P2", new EndTurnCommand());
        await game.MoveToUncontrolledBattlefield(first, gate);
        await game.PassResponses();
        await game.MoveToUncontrolledBattlefield(second, gate);
        await game.PassResponses();

        var rune = game.State.PlayerZones["P1"].Base.First(id =>
            game.State.CardObjects[id].Tags.Contains(CardObjectTags.RuneCard)
            && !game.State.CardObjects[id].IsExhausted);
        var play = new PlayCardCommand(source, spell, [], OptionalCosts: ["TAP_RUNE:" + rune]);
        var quote = await game.Quote("P1", play);
        Assert.True(quote.CanPay, quote.Message);
        Assert.False(quote.RequiresTargetSelection);
        await game.Act("P1", play);
        Assert.Empty(Assert.Single(game.State.StackItems).TargetObjectIds);
        await game.PassResponses();

        var damage = game.Events.Where(gameEvent => gameEvent.Kind == "DAMAGE_APPLIED"
            && Equals(gameEvent.Payload.GetValueOrDefault("sourceObjectId"), source))
            .ToDictionary(gameEvent => (string)gameEvent.Payload["targetObjectId"]!,
                gameEvent => (int)gameEvent.Payload["damage"]!);
        Assert.Equal(3, damage.Count);
        Assert.Equal(2, damage[first]);
        Assert.Equal(2, damage[second]);
        Assert.Equal(1, damage[enemy]);
        Assert.DoesNotContain(inBase, damage.Keys);
        await game.ReplayWithColdRestarts();

        string? SpellInHand() => game.State.PlayerZones["P1"].Hand.FirstOrDefault(id =>
            game.State.CardObjects[id].CardNo == spell);
    }
}
