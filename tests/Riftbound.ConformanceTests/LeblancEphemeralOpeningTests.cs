using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class LeblancEphemeralOpeningTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task LeblancSuppressesEphemeralOnlyForAnAllyAtHerBattlefield(
        bool leblancAtBattlefield, bool shareBattlefield)
    {
        const string leblancCard = "UNL-090/219", allyCard = "OGN·052/298", spell = "OGN·069/298";
        const string homeCard = "OGN·276/298", awayCard = "OGN·297/298";
        var game = await BattlefieldOpening.Start($"leblanc-ephemeral-{leblancAtBattlefield}-{shareBattlefield}",
            homeCard, awayCard, p1Roles: ("UNL-189/219", "UNL-082/219"),
            p1MainCards: [leblancCard, leblancCard, leblancCard, allyCard, allyCard, allyCard, spell, spell, spell]);
        for (var round = 0; round < 30 && (InHand(leblancCard) is null || InHand(allyCard) is null
            || InHand(spell) is null || ReadyRunes().Length < 6 || !ReadyRunes().Any(IsGreen)); round++)
            await game.Round();

        var leblanc = Assert.IsType<string>(InHand(leblancCard));
        var ally = Assert.IsType<string>(InHand(allyCard));
        await Play(new PlayCardCommand(leblanc, leblancCard, [], Destination: "BASE"), 4);
        await Play(new PlayCardCommand(ally, allyCard, [], Destination: "BASE"), 2);
        await game.Round();

        var home = game.Battlefield("P1", homeCard);
        var away = game.Battlefield("P2", awayCard);
        if (leblancAtBattlefield)
        {
            await game.MoveToUncontrolledBattlefield(leblanc, home);
            await game.PassResponses();
            if (shareBattlefield)
                await game.Act("P1", new MoveUnitCommand(ally, "BASE", $"BATTLEFIELD:{home}"));
            else
                await game.MoveToUncontrolledBattlefield(ally, away);
            await game.PassResponses();
        }

        Assert.Equal(leblancAtBattlefield ? home : null, game.State.ObjectLocations[leblanc].BattlefieldObjectId);
        var allyLocation = game.State.ObjectLocations[ally];
        Assert.Equal(shareBattlefield ? home : leblancAtBattlefield ? away : null, allyLocation.BattlefieldObjectId);
        var green = ReadyRunes().First(IsGreen);
        await Play(new PlayCardCommand(Assert.IsType<string>(InHand(spell)), spell, [ally]), 3, green);
        Assert.Contains(CardObjectTags.Ephemeral, game.State.CardObjects[ally].Tags);

        await game.Round();
        await game.PassResponses();
        if (shareBattlefield)
        {
            Assert.DoesNotContain(ally, game.State.PlayerZones["P1"].Graveyard);
            Assert.Equal(allyLocation, game.State.ObjectLocations[ally]);
            Assert.Contains(CardObjectTags.Ephemeral, game.State.CardObjects[ally].Tags);
        }
        else
            Assert.Contains(ally, game.State.PlayerZones["P1"].Graveyard);

        await game.Replay();

        string? InHand(string card) => game.State.PlayerZones["P1"].Hand
            .FirstOrDefault(id => game.State.CardObjects[id].CardNo == card);

        CardObjectState[] ReadyRunes() => game.State.PlayerZones["P1"].Base.Select(id => game.State.CardObjects[id])
            .Where(rune => !rune.IsExhausted && rune.Tags.Contains(CardObjectTags.RuneCard)).ToArray();

        static bool IsGreen(CardObjectState rune) => rune.Tags.Contains("COLOR:green");

        async Task Play(PlayCardCommand command, int mana, CardObjectState? recycle = null)
        {
            var taps = ReadyRunes().Where(rune => rune.ObjectId != recycle?.ObjectId).Take(mana)
                .Select(rune => $"TAP_RUNE:{rune.ObjectId}").ToArray();
            command = command with { OptionalCosts = recycle is null ? taps : [.. taps, $"RECYCLE_RUNE:{recycle.ObjectId}"] };
            var quote = await game.Quote("P1", command);
            Assert.True(quote.CanPay, quote.Message);
            await game.Act("P1", command);
            await game.PassResponses();
        }
    }
}
