using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class DuelingStanceOpeningTests
{
    [Theory]
    [InlineData(false, false, 2)]
    [InlineData(false, true, 1)]
    [InlineData(true, false, 2)]
    [InlineData(true, true, 1)]
    public async Task DuelingStanceCountsOtherFriendlyUnitsAtTheTargetsLocation(
        bool targetOnBattlefield, bool allyAtTargetLocation, int bonus)
    {
        const string stance = "OGN·046/298", poro = "OGN·210/298", fieldCard = "OGN·276/298";
        var game = await BattlefieldOpening.Start($"dueling-stance-{targetOnBattlefield}-{allyAtTargetLocation}",
            fieldCard, "OGN·294/298", p1Roles: ("OGN·261/298", "OGN·238/298"),
            p1MainCards: [poro, poro, poro, stance, stance, stance]);
        for (var round = 0; round < 33 && (Hand(poro).Length < 2 || Hand(stance).Length == 0 || ReadyRunes().Count < 5); round++)
            await game.Round();

        var units = Hand(poro);
        Assert.True(units.Length >= 2);
        var target = units[0];
        var ally = units[1];
        var field = game.Battlefield("P1", fieldCard);
        await Play(new PlayCardCommand(target, poro, [], Destination: "BASE"), 2);
        await Play(new PlayCardCommand(ally, poro, [], Destination: "BASE"), 2);
        await game.Round();

        if (targetOnBattlefield)
            await game.MoveToUncontrolledBattlefield(target, field);
        if (targetOnBattlefield == allyAtTargetLocation)
        {
            if (game.State.BattlefieldStates[field].ControllerId is null)
                await game.MoveToUncontrolledBattlefield(ally, field);
            else
                await game.Act("P1", new MoveUnitCommand(ally, "BASE", $"BATTLEFIELD:{field}"));
        }
        await game.PassResponses();
        Assert.Equal(targetOnBattlefield ? field : null, game.State.ObjectLocations[target].BattlefieldObjectId);
        Assert.Equal(allyAtTargetLocation, game.State.ObjectLocations[target].BattlefieldObjectId
            == game.State.ObjectLocations[ally].BattlefieldObjectId);

        await Play(new PlayCardCommand(Assert.Single(Hand(stance).Take(1)), stance, [target]), 1);
        Assert.Equal(bonus, game.State.CardObjects[target].UntilEndOfTurnPowerModifier);
        Assert.Equal(0, game.State.CardObjects[ally].UntilEndOfTurnPowerModifier);
        await game.Replay();

        string[] Hand(string cardNo) => game.State.PlayerZones["P1"].Hand
            .Where(id => game.State.CardObjects[id].CardNo == cardNo).ToArray();

        IReadOnlyList<ActionPromptChoiceDto> ReadyRunes() => (game.PromptFor("P1").Candidates ?? [])
            .SingleOrDefault(candidate => candidate.Enabled && candidate.Action == CommandTypes.TapRune)?.Sources ?? [];

        async Task Play(PlayCardCommand command, int mana)
        {
            var taps = ReadyRunes().Take(mana).Select(rune => $"TAP_RUNE:{rune.Id}").ToArray();
            command = command with { OptionalCosts = taps };
            var quote = await game.Quote("P1", command);
            Assert.True(quote.CanPay, quote.Message);
            await game.Act("P1", command);
            await game.PassResponses();
        }
    }
}
