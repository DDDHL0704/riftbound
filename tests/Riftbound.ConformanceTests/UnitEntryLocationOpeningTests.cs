using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class UnitEntryLocationOpeningTests
{
    private const string Spider = "UNL-117/219";
    private const string Wolf = "UNL-166/219";
    private const string Training = "OGN·058/298";
    private const string Poro = "OGN·052/298";
    private const string Rearguard = "OGN·010/298";
    private const string Stairs = "OGN·276/298";
    private const string Hills = "OGN·297/298";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ASpiderOrItsFriendlyUnitCanEnterTheBattlefieldOfALoneEnemy(bool grantToAnotherUnit)
    {
        var game = await BattlefieldOpening.Start($"spider-entry-{grantToAnotherUnit}", Stairs, Hills,
            p1Roles: ("OGN·257/298", "OGN·078/298"),
            p1MainCards: [Spider, Spider, Spider, Poro, Poro, Poro],
            p2MainCards: [Rearguard, Rearguard, Rearguard]);
        for (var round = 0; round < 30 && (Hand(game, "P1", Spider).Length == 0
            || Hand(game, "P1", Poro).Length == 0 || Hand(game, "P2", Rearguard).Length < 2
            || Runes(game, "P1").Length < 7 || !Runes(game, "P1").Any(r => r.Tags.Contains("COLOR:orange"))); round++)
            await game.Round();

        var spider = Hand(game, "P1", Spider).First();
        var poro = Hand(game, "P1", Poro).First();
        var enemies = Hand(game, "P2", Rearguard).Take(2).ToArray();
        var field = game.Battlefield("P2", Hills);
        var destination = $"BATTLEFIELD:{field}";
        var grantPlay = new PlayCardCommand(poro, Poro, [], Destination: destination);
        Assert.DoesNotContain(destination, Destinations(game, poro));
        if (grantToAnotherUnit)
            await PlayUnit(game, "P1", Fund(game, "P1", new PlayCardCommand(spider, Spider, [], Destination: "BASE"), 6, "orange"));
        await game.Act("P1", new EndTurnCommand());
        foreach (var enemy in enemies)
            await PlayUnit(game, "P2", Fund(game, "P2", new PlayCardCommand(enemy, Rearguard, [], Destination: "BASE"), 2));
        await game.Act("P2", new EndTurnCommand());
        await game.Act("P1", new EndTurnCommand());
        await game.Act("P2", new MoveUnitCommand(enemies[0], "BASE", destination, SourceObjectIds: enemies));
        await PassDuel(game);
        await game.Act("P2", new EndTurnCommand());

        var play = grantToAnotherUnit ? grantPlay : new PlayCardCommand(spider, Spider, [], Destination: destination);
        Assert.DoesNotContain(destination, Destinations(game, play.SourceObjectId));
        Assert.False((await game.Quote("P1", PayForEntry())).IsValid);

        await game.Act("P1", new EndTurnCommand());
        await game.Act("P2", new MoveUnitCommand(enemies[1], "BATTLEFIELD", "BASE"));
        await game.Act("P2", new EndTurnCommand());
        Assert.Contains(destination, Destinations(game, play.SourceObjectId));
        if (!grantToAnotherUnit)
            Assert.False((await game.Quote("P1", Fund(game, "P1", grantPlay, 2))).IsValid);
        await PlayUnit(game, "P1", PayForEntry());

        Assert.Equal(field, game.State.ObjectLocations[play.SourceObjectId].BattlefieldObjectId);
        Assert.Equal(field, game.State.ObjectLocations[enemies[0]].BattlefieldObjectId);
        Assert.Equal("BASE", game.State.ObjectLocations[enemies[1]].Zone);
        if (grantToAnotherUnit)
            Assert.Equal("BASE", game.State.ObjectLocations[spider].Zone);
        await game.Replay();

        PlayCardCommand PayForEntry() => Fund(game, "P1", play,
            grantToAnotherUnit ? 2 : 6, grantToAnotherUnit ? null : "orange");
    }

    [Theory]
    [InlineData("UNL-120/219")]
    [InlineData("UNL-120a/219")]
    public async Task RengarCanAmbushIntoAnEnemyOccupiedBattlefieldDuringResponses(string printing)
    {
        var game = await BattlefieldOpening.Start($"rengar-entry-{printing}", Stairs, Hills,
            p1Roles: ("OGN·257/298", "OGN·078/298"),
            p1MainCards: [printing, printing, printing, Training, Training, Training, Poro, Poro, Poro],
            p2MainCards: [Rearguard, Rearguard, Rearguard]);
        for (var round = 0; round < 30 && (Hand(game, "P1", printing).Length == 0
            || Hand(game, "P1", Training).Length == 0 || Hand(game, "P1", Poro).Length == 0
            || Hand(game, "P2", Rearguard).Length == 0
            || Runes(game, "P1").Length < 8 || !Runes(game, "P1").Any(r => r.Tags.Contains("COLOR:orange"))); round++)
            await game.Round();

        var rengar = Hand(game, "P1", printing).First();
        var ally = Hand(game, "P1", Poro).First();
        var spell = Hand(game, "P1", Training).First();
        var enemy = Hand(game, "P2", Rearguard).First();
        await PlayUnit(game, "P1", Fund(game, "P1", new PlayCardCommand(ally, Poro, [], Destination: "BASE"), 2));
        await game.Act("P1", new EndTurnCommand());
        await PlayUnit(game, "P2", Fund(game, "P2", new PlayCardCommand(enemy, Rearguard, [], Destination: "BASE"), 2));
        await game.Act("P2", new EndTurnCommand());
        await game.Act("P1", new EndTurnCommand());
        var field = game.Battlefield("P2", Hills);
        var destination = $"BATTLEFIELD:{field}";
        await game.MoveToUncontrolledBattlefield(enemy, field, "P2");
        await game.PassResponses();
        await game.Act("P2", new EndTurnCommand());

        var orange = Runes(game, "P1").First(r => r.Tags.Contains("COLOR:orange")).ObjectId;
        var train = new PlayCardCommand(spell, Training, [ally],
            OptionalCosts: Runes(game, "P1").Where(r => r.ObjectId != orange).Take(2)
                .Select(r => $"TAP_RUNE:{r.ObjectId}").ToArray());
        await Play(game, "P1", train);
        Assert.Equal("P1", game.State.PriorityPlayerId);
        Assert.Equal(destination, Assert.Single(Destinations(game, rengar)));

        var play = Fund(game, "P1", new PlayCardCommand(rengar, printing, [], Destination: destination), 5, "orange");
        Assert.False((await game.Quote("P1", play with { Destination = "BASE" })).IsValid);
        await Play(game, "P1", play);
        Assert.Equal(field, game.State.ObjectLocations[rengar].BattlefieldObjectId);
        Assert.Equal(field, game.State.ObjectLocations[enemy].BattlefieldObjectId);
        Assert.Equal("BASE", game.State.ObjectLocations[ally].Zone);
        Assert.Equal(spell, Assert.Single(game.State.StackItems).SourceObjectId);
        await game.PassResponses();
        await game.Replay();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SnowstalkingWolfChecksThatAUnitRemainsAfterItsAmbushCost(bool leavesCompanion)
    {
        var game = await BattlefieldOpening.Start($"snowstalking-wolf-entry-{leavesCompanion}", Stairs, Hills,
            p1Roles: ("OGN·261/298", "OGN·079/298"),
            p1MainCards: [Wolf, Wolf, Wolf, Poro, Poro, Poro]);
        for (var round = 0; round < 30 && (Hand(game, "P1", Wolf).Length == 0 || Hand(game, "P1", Poro).Length < 2
            || Runes(game, "P1").Length < 6 || !Runes(game, "P1").Any(r => r.Tags.Contains("COLOR:yellow"))); round++)
            await game.Round();

        var wolf = Hand(game, "P1", Wolf).First();
        var friends = Hand(game, "P1", Poro).Take(2).ToArray();
        foreach (var friend in friends)
            await PlayUnit(game, "P1", Fund(game, "P1", new PlayCardCommand(friend, Poro, [], Destination: "BASE"), 2));
        await game.Round();

        var field = game.Battlefield("P1", Stairs);
        var destination = $"BATTLEFIELD:{field}";
        await game.Act("P1", new MoveUnitCommand(friends[0], "BASE", destination,
            SourceObjectIds: leavesCompanion ? friends : [friends[0]]));
        Assert.Equal("P1", game.State.FocusPlayerId);
        var play = Fund(game, "P1", new PlayCardCommand(wolf, Wolf, [], Mode: "AMBUSH", Destination: destination), 4, "yellow");
        play = play with { OptionalCosts = [.. play.OptionalCosts!, $"DESTROY_FRIENDLY_TRAIT_UNIT:{friends[0]}"] };
        var quote = await game.Quote("P1", play);
        Assert.Equal(leavesCompanion, quote.CanPay);
        if (leavesCompanion)
        {
            Assert.Contains(destination, Destinations(game, wolf));
            await Play(game, "P1", play);
            Assert.Contains(friends[0], game.State.PlayerZones["P1"].Graveyard);
            Assert.Equal(field, game.State.ObjectLocations[wolf].BattlefieldObjectId);
            Assert.Equal(field, game.State.ObjectLocations[friends[1]].BattlefieldObjectId);
        }
        else
        {
            Assert.Contains(wolf, game.State.PlayerZones["P1"].Hand);
            Assert.Equal(field, game.State.ObjectLocations[friends[0]].BattlefieldObjectId);
        }
        await PassDuel(game);
        await game.Replay();
    }

    private static string[] Hand(BattlefieldOpening game, string player, string cardNo) =>
        game.State.PlayerZones[player].Hand.Where(id => game.State.CardObjects[id].CardNo == cardNo).ToArray();

    private static CardObjectState[] Runes(BattlefieldOpening game, string player) =>
        game.State.PlayerZones[player].Base.Select(id => game.State.CardObjects[id]).Where(rune =>
            !rune.IsExhausted && rune.Tags.Contains(CardObjectTags.RuneCard)).ToArray();

    private static string[] Destinations(BattlefieldOpening game, string id)
    {
        var candidate = game.PromptFor("P1").Candidates?.SingleOrDefault(option => option.Enabled && option.Action == CommandTypes.PlayCard);
        if (candidate?.Sources?.Any(source => source.Id == id) != true)
            return [];
        var requirement = JsonSerializer.SerializeToElement(candidate.Metadata, JsonSerializerOptions.Web)
            .GetProperty("sourceRequirements").EnumerateArray()
            .Single(entry => entry.GetProperty("sourceObjectId").GetString() == id);
        return requirement.GetProperty("destinationChoices").EnumerateArray()
            .Select(choice => Assert.IsType<string>(choice.GetProperty("id").GetString())).ToArray();
    }

    private static PlayCardCommand Fund(BattlefieldOpening game, string player, PlayCardCommand play, int mana, string? color = null)
    {
        var runes = Runes(game, player);
        var power = color is null ? null : runes.First(r => r.Tags.Contains($"COLOR:{color}")).ObjectId;
        var taps = runes.Where(rune => rune.ObjectId != power).Take(mana).Select(rune => $"TAP_RUNE:{rune.ObjectId}");
        return play with { OptionalCosts = power is null ? taps.ToArray() : [.. taps, $"RECYCLE_RUNE:{power}"] };
    }

    private static async Task Play(BattlefieldOpening game, string player, PlayCardCommand play)
    {
        var quote = await game.Quote(player, play);
        Assert.True(quote.CanPay, quote.Message);
        await game.Act(player, play);
    }

    private static async Task PlayUnit(BattlefieldOpening game, string player, PlayCardCommand play)
    {
        await Play(game, player, play);
        await game.PassResponses();
    }

    private static async Task PassDuel(BattlefieldOpening game)
    {
        await game.PassResponses();
        while (game.State.FocusPlayerId is { } actor)
            await game.Act(actor, new PassFocusCommand());
        await game.PassResponses();
    }
}
