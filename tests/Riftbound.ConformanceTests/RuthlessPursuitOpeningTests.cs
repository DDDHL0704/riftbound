using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class RuthlessPursuitOpeningTests
{
    private const string Pursuit = "SFD·184/221";
    private const string Dirk = "SFD·009/221";
    private const string Rearguard = "OGN·010/298";
    private const string Stairs = "OGN·276/298";
    private const string Barracks = "OGN·294/298";

    [Theory]
    [InlineData(false, false, true, true)]
    [InlineData(true, false, false, false)]
    [InlineData(true, true, true, true)]
    public async Task PursuitMovesThenOffersAttachmentAndGrantsAnOptionalConquestReturn(
        bool startsAtBattlefield, bool moveToBase, bool attach, bool returnAfterConquest)
    {
        var game = await BattlefieldOpening.Start($"pursuit-opening-{startsAtBattlefield}-{moveToBase}", Stairs, Barracks,
            p1Roles: ("SFD·183/221", "SFD·028/221"),
            p1MainCards: [Pursuit, Pursuit, Pursuit, Dirk, Dirk, Dirk, Rearguard, Rearguard, Rearguard]);
        for (var round = 0; round < 32 && (InHand(Pursuit) is null || InHand(Dirk) is null
            || InHand(Rearguard) is null || Runes().Length < 6 || !Runes().Any(IsRed)); round++)
            await game.Round();

        var spell = Assert.IsType<string>(InHand(Pursuit));
        var gear = Assert.IsType<string>(InHand(Dirk));
        var unit = Assert.IsType<string>(InHand(Rearguard));
        await Play(new PlayCardCommand(unit, Rearguard, [], Destination: "BASE"), 2);
        await game.PassResponses();
        await Play(new PlayCardCommand(gear, Dirk, [], Destination: "BASE"), 1);
        await game.PassResponses();
        await game.Round();

        var home = game.Battlefield("P1", Stairs);
        var away = game.Battlefield("P2", Barracks);
        if (startsAtBattlefield)
        {
            await game.MoveToUncontrolledBattlefield(unit, away);
            await game.PassResponses();
            await game.Round();
        }

        var origin = game.State.ObjectLocations[unit];
        var red = Assert.IsType<string>(Runes().FirstOrDefault(IsRed));
        var cast = new PlayCardCommand(spell, Pursuit, [unit, gear],
            Destination: moveToBase ? "BASE:P1" : $"BATTLEFIELD:{home}");
        var sameLocation = cast with { Destination = startsAtBattlefield ? $"BATTLEFIELD:{away}" : "BASE:P1" };
        Assert.False((await game.Quote("P1", sameLocation)).CanPay);
        await Play(cast, 2, red);
        Assert.Equal(origin, game.State.ObjectLocations[unit]);

        await game.Act(Assert.IsType<string>(game.State.PriorityPlayerId), new PassPriorityCommand());
        await game.Act(Assert.IsType<string>(game.State.PriorityPlayerId), new PassPriorityCommand());
        var attachment = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Equal("MOVEMENT_OPTIONAL_ATTACHMENT", attachment.ChoiceWindow);
        Assert.Equal(gear, Assert.Single(attachment.LegalObjectIds));
        Assert.Equal(0, attachment.RequiredCount);
        Assert.Equal(moveToBase ? null : home, game.State.ObjectLocations[unit].BattlefieldObjectId);
        Assert.Null(game.State.CardObjects[gear].AttachedToObjectId);
        Assert.DoesNotContain(game.Events, e => e.Kind == "TEMPORARY_CONQUEST_ABILITY_GRANTED");

        if (attach && !startsAtBattlefield)
            await game.RestoreFromJournal();
        await game.Act("P1", new ChooseCardsCommand(attachment.ChoiceId, attachment.ChoiceWindow, attach ? [gear] : []));
        Assert.Equal(attach ? unit : null, game.State.CardObjects[gear].AttachedToObjectId);
        Assert.Single(game.Events, e => e.Kind == "TEMPORARY_CONQUEST_ABILITY_GRANTED"
            && Equals(e.Payload["targetObjectId"], unit));

        if (moveToBase)
            await game.Act("P1", new MoveUnitCommand(unit, "BASE", $"BATTLEFIELD:{home}"));
        while (game.State.FocusPlayerId is { } focus)
            await game.Act(focus, new PassFocusCommand());

        var conquest = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Equal("UNIT_GRANTED_CONQUEST_RETURN_BASE", conquest.EffectKind);
        Assert.Equal(unit, Assert.Single(conquest.LegalObjectIds));
        Assert.Equal(0, conquest.RequiredCount);
        Assert.Equal(home, game.State.ObjectLocations[unit].BattlefieldObjectId);
        Assert.Contains(game.Events, e => e.Kind == "BATTLEFIELD_CONQUERED"
            && Equals(e.Payload["battlefieldObjectId"], home) && Equals(e.Payload["playerId"], "P1"));

        await game.Act("P1", new ChooseCardsCommand(conquest.ChoiceId, conquest.ChoiceWindow, returnAfterConquest ? [unit] : []));
        Assert.Equal(home, game.State.ObjectLocations[unit].BattlefieldObjectId);
        await game.PassResponses();
        Assert.Equal(returnAfterConquest ? "BASE" : "BATTLEFIELD", game.State.ObjectLocations[unit].Zone);
        Assert.Equal(attach ? unit : null, game.State.CardObjects[gear].AttachedToObjectId);
        if (attach)
            Assert.Equal(game.State.ObjectLocations[unit], game.State.ObjectLocations[gear]);

        await game.Act("P1", new EndTurnCommand());
        Assert.DoesNotContain(game.State.CardObjects[unit].UntilEndOfTurnEffects,
            effect => effect.StartsWith("GRANTED_CONQUEST_RETURN_BASE|", StringComparison.Ordinal));
        await game.Replay();

        string? InHand(string cardNo) => game.State.PlayerZones["P1"].Hand
            .FirstOrDefault(id => game.State.CardObjects[id].CardNo == cardNo);

        string[] Runes() => game.State.PlayerZones["P1"].Base.Where(id =>
            game.State.CardObjects[id] is { IsExhausted: false } rune && rune.Tags.Contains(CardObjectTags.RuneCard)).ToArray();

        bool IsRed(string id) => game.State.CardObjects[id].Tags.Contains("COLOR:red");

        async Task Play(PlayCardCommand command, int mana, string? recycle = null)
        {
            var costs = Runes().Where(id => id != recycle).Take(mana).Select(id => $"TAP_RUNE:{id}");
            command = command with { OptionalCosts = recycle is null ? costs.ToArray() : [.. costs, $"RECYCLE_RUNE:{recycle}"] };
            var quote = await game.Quote("P1", command);
            Assert.True(quote.CanPay, quote.Message);
            await game.Act("P1", command);
        }
    }
}
