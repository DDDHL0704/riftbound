using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class AkshanLocationOpeningTests
{
    private const string Akshan = "SFD·109/221";
    private const string Ball = "RAD·146/167";
    private const string Ally = "OGN·175/298";
    private const string Stairs = "OGN·276/298";
    private const string Hills = "OGN·297/298";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AkshanMovesTheEnemyBallToHisBaseBeforeTakingControl(bool entersBattlefield)
    {
        var game = await BattlefieldOpening.Start($"akshan-location-opening-{entersBattlefield}", Stairs, Hills,
            p1Roles: ("RAD·153/167", "RAD·109/167"), p1MainCards: [Akshan, Akshan, Akshan, Ally, Ally, Ally],
            p2Roles: ("RAD·145/167", "RAD·042/167"), p2MainCards: [Ball, Ball, Ball],
            catalog: await OfficialCardCatalog.LoadRuntimeAsync());
        for (var round = 0; round < 35 && (InHand("P1", Akshan) is null || InHand("P1", Ally) is null
            || InHand("P2", Ball) is null || ReadyRunes("P1").Length < 6
            || ReadyRunes("P1").Count(card => card.Tags.Contains("COLOR:orange")) < 2
            || ReadyRunes("P2").Length < 6); round++)
            await game.Round();

        var home = game.Battlefield("P1", Stairs);
        var away = game.Battlefield("P2", Hills);
        var ally = Assert.IsType<string>(InHand("P1", Ally));
        var akshan = Assert.IsType<string>(InHand("P1", Akshan));
        var ball = Assert.IsType<string>(InHand("P2", Ball));

        await Play("P1", new PlayCardCommand(ally, Ally, [], Destination: "BASE"), 3);
        await game.PassResponses();
        await game.Act("P1", new EndTurnCommand());
        await Play("P2", new PlayCardCommand(ball, Ball, [], Destination: $"BATTLEFIELD:{away}"), 5, power: 1);
        await Choose("P2", ["DRAW"]);
        await game.PassResponses();
        await game.Act("P2", new EndTurnCommand());

        await game.MoveToUncontrolledBattlefield(ally, home);
        await game.PassResponses();
        await game.Act("P1", new EndTurnCommand());
        await Choose("P2", [ball]);
        var payment = Assert.IsType<PendingPaymentState>(game.State.PendingPayment);
        await game.Act("P2", new TapRuneCommand(ReadyRunes("P2").First().ObjectId));
        await game.Act("P2", new PayCostCommand(payment.PaymentId, payment.PaymentWindow, ["PAY"]));
        await game.PassResponses();
        while (game.State.FocusPlayerId is { } focus)
            await game.Act(focus, new PassFocusCommand());
        await game.PassResponses();
        Assert.NotNull(game.State.CardObjects[ball].LegendEquipmentUnit);
        Assert.Equal(new ObjectLocationState("P2", "BATTLEFIELD", away), game.State.ObjectLocations[ball]);
        await game.Act("P2", new EndTurnCommand());

        var beforeTheft = game.Events.Count();
        var destination = entersBattlefield ? $"BATTLEFIELD:{home}" : "BASE";
        await Play("P1", new PlayCardCommand(akshan, Akshan, [], Destination: destination), 4, power: 2, trait: "orange",
            extraCost: "SPEND_POWER:2:ORANGE");
        Assert.Equal(entersBattlefield ? home : null, game.State.ObjectLocations[akshan].BattlefieldObjectId);
        Assert.Equal(0, game.State.RunePools["P1"].PowerByTrait.GetValueOrDefault(RuneTrait.Orange));

        var theft = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Equal("TRIGGER_CONFIRMATION", theft.ChoiceWindow);
        Assert.Equal(akshan, theft.SourceObjectId);
        Assert.Equal(ball, Assert.Single(theft.LegalObjectIds));
        await Choose("P1", [ball]);

        Assert.Equal("P2", game.State.CardObjects[ball].ControllerId);
        Assert.Equal(away, game.State.ObjectLocations[ball].BattlefieldObjectId);
        await game.RestoreFromJournal();
        await game.PassResponses();

        Assert.Equal(new ObjectLocationState("P1", "BASE"), game.State.ObjectLocations[ball]);
        Assert.Equal("P1", game.State.CardObjects[ball].ControllerId);
        Assert.Equal("P2", game.State.CardObjects[ball].OwnerId);
        Assert.Null(game.State.CardObjects[ball].AttachedToObjectId);
        var events = game.Events.Skip(beforeTheft).ToArray();
        var move = Assert.Single(events, evt => evt.Kind == "UNIT_MOVED_TO_BASE"
            && Equals(evt.Payload.GetValueOrDefault("equipmentObjectId"), ball));
        var takeControl = Assert.Single(events, evt => evt.Kind == "EQUIPMENT_CONTROL_CHANGED");
        Assert.Equal("P2", move.Payload["playerId"]);
        Assert.Equal("P1", move.Payload["movingPlayerId"]);
        Assert.True(Array.IndexOf(events, move) < Array.IndexOf(events, takeControl));
        Assert.DoesNotContain(events, evt => evt.Kind == "UNIT_EVENT_TRIGGERED"
            && Equals(evt.Payload.GetValueOrDefault("sourceObjectId"), ball));
        Assert.Null(game.State.PendingCardChoice);
        await game.Replay();

        string? InHand(string player, string cardNo) => game.State.PlayerZones[player].Hand
            .FirstOrDefault(id => game.State.CardObjects[id].CardNo == cardNo);

        CardObjectState[] ReadyRunes(string player) => game.State.PlayerZones[player].Base
            .Select(id => game.State.CardObjects[id])
            .Where(card => !card.IsExhausted && card.Tags.Contains(CardObjectTags.RuneCard)).ToArray();

        Task Choose(string player, string[] ids)
        {
            var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
            Assert.Equal(player, choice.PlayerId);
            return game.Act(player, new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ids));
        }

        async Task Play(string player, PlayCardCommand command, int mana, int power = 0,
            string? trait = null, string? extraCost = null)
        {
            var runes = ReadyRunes(player);
            var recycle = runes.Where(card => trait is null || card.Tags.Contains($"COLOR:{trait}")).Take(power).ToArray();
            Assert.Equal(power, recycle.Length);
            var taps = runes.Except(recycle).Take(mana).Select(card => $"TAP_RUNE:{card.ObjectId}");
            string[] resources = [.. taps, .. recycle.Select(card => $"RECYCLE_RUNE:{card.ObjectId}")];
            var play = command with { OptionalCosts = extraCost is null ? resources : [.. resources, extraCost] };
            var quote = await game.Quote(player, play);
            Assert.True(quote.CanPay, quote.Message);
            await game.Act(player, play);
        }
    }
}
