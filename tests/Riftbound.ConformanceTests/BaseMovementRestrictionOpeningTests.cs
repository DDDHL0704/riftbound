using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class BaseMovementRestrictionOpeningTests
{
    private const string Reckoner = "SFD·014/221";
    private const string Sentinel = "UNL-111/219";
    private const string ReturnToHand = "OGN·104/298";
    private const string Flash = "OGS·011/024";
    private const string HomeCard = "OGN·276/298";
    private const string AwayCard = "OGN·294/298";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReckonerBlocksMovementFromAnSeparateBattlefieldUntilItLeavesPlay(bool sourceAtBattlefield)
    {
        const string legionary = "OGN·010/298";
        var game = await BattlefieldOpening.Start($"reckoner-movement-{sourceAtBattlefield}", HomeCard, AwayCard,
            p1MainCards: [Reckoner, Reckoner, Reckoner, ReturnToHand, ReturnToHand, ReturnToHand,
                legionary, legionary, legionary]);
        await WaitForCards(game, Reckoner, ReturnToHand);
        for (var round = 0; round < 30 && Allies().Length < 2; round++)
            await game.Round();

        var home = game.Battlefield("P1", HomeCard);
        var away = game.Battlefield("P2", AwayCard);
        var allies = Allies();
        Assert.Equal(2, allies.Length);
        var homeUnit = allies[0];
        var awayUnit = allies[1];
        await Play(game, new PlayCardCommand(homeUnit, legionary, [], Destination: "BASE"), 2);
        await Play(game, new PlayCardCommand(awayUnit, legionary, [], Destination: "BASE"), 2);
        await game.Round();
        await game.MoveToUncontrolledBattlefield(homeUnit, home);
        await game.PassResponses();
        await game.MoveToUncontrolledBattlefield(awayUnit, away);
        await game.PassResponses();
        await game.Round();
        Assert.NotNull(MoveToBaseFromPrompt(game, awayUnit));

        var source = InHand(game, Reckoner)!;
        var destination = sourceAtBattlefield ? $"BATTLEFIELD:{home}" : "BASE";
        await Play(game, new PlayCardCommand(source, Reckoner, [], Destination: destination), 5);
        Assert.Equal(sourceAtBattlefield ? home : null, game.State.ObjectLocations[source].BattlefieldObjectId);
        Assert.Null(MoveToBaseFromPrompt(game, awayUnit));

        await Play(game, new PlayCardCommand(InHand(game, ReturnToHand)!, ReturnToHand, [source]), 1);
        Assert.Contains(source, game.State.PlayerZones["P1"].Hand);
        var move = Assert.IsType<MoveUnitCommand>(MoveToBaseFromPrompt(game, awayUnit));
        await game.Act("P1", move);
        Assert.Contains(awayUnit, game.State.PlayerZones["P1"].Base);
        Assert.Equal(home, game.State.ObjectLocations[homeUnit].BattlefieldObjectId);
        await game.Replay();

        string[] Allies() => game.State.PlayerZones["P1"].Hand
            .Where(id => game.State.CardObjects[id].CardNo == legionary).Take(2).ToArray();
    }

    [Fact]
    public async Task FlashMovesTheOtherUnitButLeavesTheSentinelAtTheBattlefield()
    {
        var game = await BattlefieldOpening.Start("sentinel-movement-restriction", HomeCard, AwayCard,
            p1Roles: ("UNL-201/219", "UNL-119/219"),
            p1MainCards: [Sentinel, Sentinel, Sentinel, Flash, Flash, Flash]);
        await WaitForCards(game, Sentinel, Flash);
        var home = game.Battlefield("P1", HomeCard);
        var source = InHand(game, Sentinel)!;
        await Play(game, new PlayCardCommand(source, Sentinel, [], Destination: "BASE"), 1);
        var ally = await game.PlayUnitToBase();
        Assert.NotEqual(Sentinel, game.State.CardObjects[ally].CardNo);
        await game.Round();
        await game.MoveToUncontrolledBattlefield(source, home);
        await game.PassResponses();
        await game.MoveToUncontrolledBattlefield(ally, home);
        await game.PassResponses();
        await game.Round();

        Assert.False(game.State.CardObjects[source].IsExhausted);
        Assert.Null(MoveToBaseFromPrompt(game, source));
        Assert.NotNull(MoveToBaseFromPrompt(game, ally));
        await Play(game, new PlayCardCommand(InHand(game, Flash)!, Flash, [source, ally]), 2);
        Assert.Equal(home, game.State.ObjectLocations[source].BattlefieldObjectId);
        Assert.Contains(ally, game.State.PlayerZones["P1"].Base);
        await game.Replay();
    }

    private static async Task WaitForCards(BattlefieldOpening game, string unit, string spell)
    {
        for (var round = 0; round < 33 && (InHand(game, unit) is null || InHand(game, spell) is null
            || ReadyRunes(game).Length < 6); round++)
            await game.Round();
        Assert.NotNull(InHand(game, unit));
        Assert.NotNull(InHand(game, spell));
    }

    private static string? InHand(BattlefieldOpening game, string card)
        => game.State.PlayerZones["P1"].Hand.FirstOrDefault(id => game.State.CardObjects[id].CardNo == card);

    private static string[] ReadyRunes(BattlefieldOpening game)
        => game.State.PlayerZones["P1"].Base.Where(id =>
            game.State.CardObjects[id] is { IsExhausted: false } rune && rune.Tags.Contains(CardObjectTags.RuneCard)).ToArray();

    private static async Task Play(BattlefieldOpening game, PlayCardCommand command, int mana)
    {
        command = command with { OptionalCosts = ReadyRunes(game).Take(mana).Select(id => $"TAP_RUNE:{id}").ToArray() };
        var quote = await game.Quote("P1", command);
        Assert.True(quote.CanPay, quote.Message);
        await game.Act("P1", command);
        await game.PassResponses();
    }

    private static MoveUnitCommand? MoveToBaseFromPrompt(BattlefieldOpening game, string unit)
    {
        var requirements = game.PromptFor("P1").Candidates!
            .Where(candidate => candidate.Enabled && candidate.Action == CommandTypes.MoveUnit)
            .SelectMany(candidate => JsonSerializer.SerializeToElement(candidate.Metadata, new JsonSerializerOptions(JsonSerializerDefaults.Web))
                .GetProperty("sourceRequirements").EnumerateArray());
        foreach (var requirement in requirements)
        {
            if (requirement.GetProperty("sourceObjectId").GetString() != unit
                || !requirement.GetProperty("destinationChoices").EnumerateArray().Any(choice => choice.GetProperty("id").GetString() == "BASE"))
                continue;

            var origin = Assert.IsType<string>(requirement.GetProperty("origin").GetString());
            return new MoveUnitCommand(unit, origin, "BASE", requirement.GetProperty("requiredOptionalCosts").Deserialize<string[]>());
        }
        return null;
    }
}
