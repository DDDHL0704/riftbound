using Riftbound.Contracts;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class EnemyBaseMovementOpeningTests
{
    private const string FaceOff = "UNL-107/219";
    private const string Isolate = "UNL-124/219";
    private const string Lurker = "OGN·175/298";
    private const string Rearguard = "OGN·010/298";
    private const string Apprentice = "OGN·084/298";
    private const string HomeCard = "OGN·297/298";
    private const string EnemyFieldCard = "OGN·276/298";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FaceOffUsesTheFriendlyUnitsPowerAtEitherLocation(bool allyAtBattlefield)
    {
        var game = await Start($"face-off-opening-{allyAtBattlefield}", FaceOff);
        var ally = Hand(game, "P1", Lurker)[0];
        await Play(game, "P1", new PlayCardCommand(ally, Lurker, [], Destination: "BASE"), 3);
        await game.Act("P1", new EndTurnCommand());
        var (guards, apprentice) = await PlayEnemies(game);
        await game.Act("P2", new EndTurnCommand());

        var otherField = game.Battlefield("P1", HomeCard);
        var enemyField = game.Battlefield("P2", EnemyFieldCard);
        if (allyAtBattlefield)
            await game.MoveToUncontrolledBattlefield(ally, otherField);

        await game.Act("P1", new EndTurnCommand());
        await game.MoveToUncontrolledBattlefield(guards[0], enemyField, "P2");
        await game.MoveToUncontrolledBattlefield(guards[1], enemyField, "P2");
        await game.MoveToUncontrolledBattlefield(apprentice, enemyField, "P2");
        if (!allyAtBattlefield)
            await game.MoveToUncontrolledBattlefield(guards[2], otherField, "P2");
        await game.Act("P2", new EndTurnCommand());

        var experience = game.State.PlayerExperience.GetValueOrDefault("P1");
        var faceOff = Hand(game, "P1", FaceOff)[0];
        Assert.Equal(allyAtBattlefield ? otherField : null, game.State.ObjectLocations[ally].BattlefieldObjectId);
        var choices = TargetChoices(game, faceOff);
        Assert.Equal(ally, Assert.Single(choices["0"]).Id);
        Assert.Contains(choices["1"], choice => choice.Id == enemyField);
        await Play(game, "P1", new PlayCardCommand(faceOff, FaceOff, [ally, enemyField]), 2);
        Assert.All(guards.Take(2), guard => Assert.Contains(guard, game.State.PlayerZones["P2"].Base));
        Assert.Equal(enemyField, game.State.ObjectLocations[apprentice].BattlefieldObjectId);
        Assert.Equal(allyAtBattlefield ? null : otherField, game.State.ObjectLocations[guards[2]].BattlefieldObjectId);
        Assert.Equal(experience + 1, game.State.PlayerExperience["P1"]);
        await game.Replay();
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    [InlineData(2, 0)]
    public async Task IsolateChecksTheOriginalBattlefieldAfterTheEnemyMoves(int remainingEnemies, int expectedDraws)
    {
        var game = await Start($"isolate-opening-{remainingEnemies}", Isolate);
        await game.Act("P1", new EndTurnCommand());
        var (guards, apprentice) = await PlayEnemies(game);
        await game.Act("P2", new EndTurnCommand());
        await game.Act("P1", new EndTurnCommand());

        var enemyField = game.Battlefield("P2", EnemyFieldCard);
        var otherField = game.Battlefield("P1", HomeCard);
        foreach (var guard in guards.Take(remainingEnemies + 1))
            await game.MoveToUncontrolledBattlefield(guard, enemyField, "P2");
        await game.MoveToUncontrolledBattlefield(apprentice, otherField, "P2");
        await game.Act("P2", new EndTurnCommand());

        var spell = Hand(game, "P1", Isolate)[0];
        var play = new PlayCardCommand(spell, Isolate, [guards[0]]);
        var choices = TargetChoices(game, spell)["0"];
        Assert.Contains(choices, choice => choice.Id == guards[0]);
        if (remainingEnemies < 2)
        {
            Assert.DoesNotContain(choices, choice => choice.Id == guards[^1]);
            Assert.False((await game.Quote("P1", play with { TargetObjectIds = [guards[^1]] })).IsValid);
        }

        var deckCount = game.State.PlayerZones["P1"].MainDeck.Count;
        await Play(game, "P1", play, 2);
        Assert.Contains(guards[0], game.State.PlayerZones["P2"].Base);
        Assert.Equal(otherField, game.State.ObjectLocations[apprentice].BattlefieldObjectId);
        Assert.Equal(deckCount - expectedDraws, game.State.PlayerZones["P1"].MainDeck.Count);
        Assert.Equal(expectedDraws, game.LatestEvents.Count(evt => evt.Kind == "CARD_DRAWN"));
        await game.Replay();
    }

    private static async Task<BattlefieldOpening> Start(string room, string spell)
    {
        var game = await BattlefieldOpening.Start(room, HomeCard, EnemyFieldCard,
            p1Roles: ("UNL-201/219", "UNL-119/219"),
            p1MainCards: [spell, spell, spell, Lurker, Lurker, Lurker],
            p2MainCards: [Rearguard, Rearguard, Rearguard, Apprentice, Apprentice, Apprentice]);
        for (var round = 0; round < 30 && !Ready(); round++)
            await game.Round();
        Assert.True(Ready());
        return game;

        bool Ready() => Hand(game, "P1", spell).Length > 0 && Hand(game, "P1", Lurker).Length > 0
            && Hand(game, "P2", Rearguard).Length == 3 && Hand(game, "P2", Apprentice).Length > 0
            && ReadyRunes(game, "P1").Count >= 9;
    }

    private static async Task<(string[] Guards, string Apprentice)> PlayEnemies(BattlefieldOpening game)
    {
        var guards = Hand(game, "P2", Rearguard);
        var apprentice = Hand(game, "P2", Apprentice)[0];
        foreach (var guard in guards)
            await Play(game, "P2", new PlayCardCommand(guard, Rearguard, [], Destination: "BASE"), 2);
        await Play(game, "P2", new PlayCardCommand(apprentice, Apprentice, [], Destination: "BASE"), 3);
        return (guards, apprentice);
    }

    private static string[] Hand(BattlefieldOpening game, string player, string cardNo) =>
        game.State.PlayerZones[player].Hand.Where(id => game.State.CardObjects[id].CardNo == cardNo).ToArray();

    private static IReadOnlyList<ActionPromptChoiceDto> ReadyRunes(BattlefieldOpening game, string player) =>
        game.PromptFor(player).Candidates!
            .SingleOrDefault(candidate => candidate.Enabled && candidate.Action == CommandTypes.TapRune)?.Sources ?? [];

    private static IReadOnlyDictionary<string, IReadOnlyList<ActionPromptChoiceDto>> TargetChoices(
        BattlefieldOpening game, string spell)
    {
        var play = Assert.Single(game.PromptFor("P1").Candidates!, candidate =>
            candidate.Enabled && candidate.Action == CommandTypes.PlayCard);
        var requirements = Assert.IsAssignableFrom<IEnumerable<IReadOnlyDictionary<string, object?>>>(
            play.Metadata!["sourceRequirements"]);
        var requirement = Assert.Single(requirements, entry => Equals(entry["sourceObjectId"], spell));
        var choices = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(requirement["targetChoicesByIndex"]);
        return choices.ToDictionary(choice => choice.Key,
            choice => Assert.IsAssignableFrom<IReadOnlyList<ActionPromptChoiceDto>>(choice.Value));
    }

    private static async Task Play(BattlefieldOpening game, string player, PlayCardCommand command, int mana)
    {
        var taps = ReadyRunes(game, player).Take(mana).Select(rune => $"TAP_RUNE:{rune.Id}").ToArray();
        command = command with { OptionalCosts = taps };
        var quote = await game.Quote(player, command);
        Assert.True(quote.CanPay, quote.Message);
        await game.Act(player, command);
        await game.PassResponses();
    }
}
