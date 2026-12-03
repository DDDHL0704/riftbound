using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class ControlRecallLocationOpeningTests
{
    private const string Takeover = "SFD·202/221";
    private const string TakenForARide = "OGN·203/298";

    [Theory]
    [InlineData(Takeover)]
    [InlineData(TakenForARide)]
    public async Task RecallUsesTheControllerAtTheTimeOfTheInstruction(string card)
    {
        const string homeCard = "OGN·276/298", awayCard = "OGN·294/298";
        var temporary = card == Takeover;
        var roles = temporary ? ("SFD·201/221", "SFD·088/221") : ("UNL-201/219", "UNL-119/219");
        var game = await BattlefieldOpening.Start($"control-recall-opening-{card}", homeCard, awayCard,
            p1Roles: roles, p1MainCards: [card, card, card]);
        await game.Act("P1", new EndTurnCommand());
        var unit = await game.PlayUnitToBase("P2");
        await game.Act("P2", new EndTurnCommand());
        for (var round = 0; round < 33 && (SpellInHand() is null || ReadyRunes().Length < 11); round++)
            await game.Round();

        var source = Assert.IsType<string>(SpellInHand());
        var play = new PlayCardCommand(source, card, [unit]);
        Assert.False((await game.Quote("P1", play)).IsValid);
        await game.Act("P1", new EndTurnCommand());
        var away = game.Battlefield("P2", awayCard);
        await game.MoveToUncontrolledBattlefield(unit, away, "P2");
        await game.PassResponses();
        await game.Act("P2", new EndTurnCommand());

        var price = Assert.IsType<PlayCostBreakdownDto>((await game.Quote("P1", play)).Cost);
        var runes = ReadyRunes();
        var typed = price.PowerByTrait.SelectMany(entry => runes.Where(rune =>
            rune.Tags.Contains($"COLOR:{entry.Key}", StringComparer.OrdinalIgnoreCase)).Take(entry.Value)).ToArray();
        var recycle = typed.Concat(runes.Except(typed).Take(price.GenericPower)).ToArray();
        var taps = runes.Except(recycle).Take(price.Mana).Select(rune => $"TAP_RUNE:{rune.ObjectId}");
        play = play with { OptionalCosts = [.. taps, .. recycle.Select(rune => $"RECYCLE_RUNE:{rune.ObjectId}")] };
        var quote = await game.Quote("P1", play);
        Assert.True(quote.CanPay, quote.Message);
        var generation = game.State.CardObjects[unit].ObjectGeneration;
        var wasExhausted = game.State.CardObjects[unit].IsExhausted;
        await game.Act("P1", play);
        Assert.Equal("P2", game.State.CardObjects[unit].ControllerId);
        await game.PassResponses();
        while (game.State.FocusPlayerId is { } focus)
        {
            await game.Act(focus, new PassFocusCommand());
            await game.PassResponses();
        }
        Assert.Equal("P1", game.State.CardObjects[unit].ControllerId);
        Assert.Equal(temporary ? away : null, game.State.ObjectLocations[unit].BattlefieldObjectId);
        Assert.Equal(!temporary && wasExhausted, game.State.CardObjects[unit].IsExhausted);
        Assert.Equal(temporary, game.Events.Any(entry => entry.Kind == "DELAYED_CONTROL_LOSS_SCHEDULED"
            && Equals(entry.Payload.GetValueOrDefault("sourceObjectId"), source)));

        await game.Act("P1", new EndTurnCommand(), verifyColdRetry: true);
        if (temporary)
        {
            Assert.Equal("P1", game.State.TurnPlayerId);
            Assert.Equal("P1", game.State.CardObjects[unit].ControllerId);
            Assert.Equal(away, game.State.ObjectLocations[unit].BattlefieldObjectId);
            Assert.DoesNotContain(game.Events, entry => entry.Kind == "UNIT_CONTROL_RETURNED");
            await game.PassResponses();
            var recall = Assert.Single(game.Events, entry => entry.Kind == "UNIT_RECALLED_TO_CONTROLLER_BASE");
            Assert.Equal("P2", recall.Payload["controllerId"]);
            Assert.Equal(unit, recall.Payload["targetObjectId"]);
        }

        var controller = temporary ? "P2" : "P1";
        Assert.Equal("P2", game.State.CardObjects[unit].OwnerId);
        Assert.Equal(controller, game.State.CardObjects[unit].ControllerId);
        Assert.Contains(unit, game.State.PlayerZones[controller].Base);
        Assert.Equal(generation, game.State.CardObjects[unit].ObjectGeneration);
        Assert.DoesNotContain(game.Events, entry => entry.Kind == "UNIT_MOVED_TO_BASE"
            && Equals(entry.Payload.GetValueOrDefault("targetObjectId"), unit));
        await game.Replay();

        string? SpellInHand() => game.State.PlayerZones["P1"].Hand.FirstOrDefault(id =>
            game.State.CardObjects[id].CardNo == card);

        CardObjectState[] ReadyRunes() => game.State.PlayerZones["P1"].Base
            .Select(id => game.State.CardObjects[id])
            .Where(rune => !rune.IsExhausted && rune.Tags.Contains(CardObjectTags.RuneCard)).ToArray();
    }
}
