using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class ChosenMovementOpeningTests
{
    private const string BattleCommand = "UNL-101/219";
    private const string PlayfulTentacles = "UNL-054/219";
    private const string Poro = "OGN·052/298";
    private const string Rearguard = "OGN·010/298";
    private const string RecklessSoul = "OGN·019/298";
    private const string Firebrand = "OGN·001/298";
    private const string Stairs = "OGN·276/298";
    private const string Hills = "OGN·297/298";
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task BattleCommandMovesToTheDeclaredBattlefieldAndLetsTheOpponentChooseTheirUnit()
    {
        var game = await BattlefieldOpening.Start("battle-command-opening", Stairs, Hills,
            p1Roles: ("OGN·257/298", "OGN·078/298"),
            p1MainCards: [BattleCommand, BattleCommand, BattleCommand, Poro, Poro, Poro],
            p2MainCards: [Rearguard, Rearguard, Rearguard]);
        for (var round = 0; round < 30 && (Hand(game, "P1", BattleCommand).Length == 0
            || Hand(game, "P1", Poro).Length < 2 || Hand(game, "P2", Rearguard).Length < 2
            || ReadyRunes(game, "P1").Length < 4); round++)
            await game.Round();

        var spell = Hand(game, "P1", BattleCommand).First();
        var friendly = Hand(game, "P1", Poro).Take(2).ToArray();
        var enemies = Hand(game, "P2", Rearguard).Take(2).ToArray();
        foreach (var id in friendly)
            await PlayUnit(game, "P1", id, Poro, 2);
        await game.Act("P1", new EndTurnCommand());
        foreach (var id in enemies)
            await PlayUnit(game, "P2", id, Rearguard, 2);
        await game.Act("P2", new EndTurnCommand());

        var destination = game.Battlefield("P1", Stairs);
        await game.MoveToUncontrolledBattlefield(friendly[0], destination);
        await game.PassResponses();
        Assert.Equal("P1", game.State.BattlefieldStates[destination].ControllerId);

        var cast = WithMana(game, "P1", new PlayCardCommand(spell, BattleCommand, [friendly[1]],
            Destination: $"BATTLEFIELD:{destination}"), 3);
        Assert.Equal(cast.Destination, Assert.Single(ChoiceIds(PlayRequirement(game, spell), "destinationChoices")));
        var away = game.Battlefield("P2", Hills);
        Assert.False((await game.Quote("P1", cast with { Destination = $"BATTLEFIELD:{away}" })).IsValid);
        await Cast(game, "P1", cast);
        Assert.Equal("BASE", game.State.ObjectLocations[friendly[1]].Zone);

        await game.Act(Assert.IsType<string>(game.State.PriorityPlayerId), new PassPriorityCommand());
        await game.Act(Assert.IsType<string>(game.State.PriorityPlayerId), new PassPriorityCommand());
        Assert.DoesNotContain(CommandTypes.PayCost, game.PromptFor("P1").EnabledActions());
        var choice = Assert.Single(game.PromptFor("P2").Candidates!,
            candidate => candidate.Enabled && candidate.Action == CommandTypes.PayCost);
        var payment = JsonSerializer.SerializeToElement(choice.Metadata, WebJson);
        Assert.Equal("RULE_REPLACEMENT", payment.GetProperty("paymentWindow").GetString());
        Assert.Equal(enemies.Select(id => $"MOVE:{id}").Order(), ChoiceIds(payment, "paymentChoices").Order());
        var visible = JsonSerializer.SerializeToElement(game.SnapshotFor("P2"), WebJson);
        Assert.Equal(destination, visible.GetProperty("players").GetProperty("P1").GetProperty("objects")
            .GetProperty(friendly[1]).GetProperty("location").GetProperty("battlefieldObjectId").GetString());

        await game.RestoreFromJournal();
        await game.Act("P2", new PayCostCommand(payment.GetProperty("paymentId").GetString()!,
            "RULE_REPLACEMENT", [$"MOVE:{enemies[1]}"]), verifyColdRetry: true);

        Assert.Equal(destination, game.State.ObjectLocations[friendly[1]].BattlefieldObjectId);
        Assert.Equal(destination, game.State.ObjectLocations[enemies[1]].BattlefieldObjectId);
        Assert.Equal("BASE", game.State.ObjectLocations[enemies[0]].Zone);
        var moves = game.LatestEvents.Where(evt => evt.Kind == "UNIT_MOVED_TO_BATTLEFIELD").ToArray();
        Assert.Equal(new[] { "P1", "P2" }, moves.Select(evt => evt.Payload["movingPlayerId"]));
        Assert.All(moves, evt => Assert.Equal(destination, evt.Payload["battlefieldObjectId"]));
        await game.Replay();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TentaclesMovesAGroupOfEnemiesWithinThePowerLimitToTheSameLocation(bool returnToBase)
    {
        var game = await BattlefieldOpening.Start($"playful-tentacles-opening-{returnToBase}", Stairs, Hills,
            p1Roles: ("OGN·257/298", "OGN·078/298"),
            p1MainCards: [PlayfulTentacles, PlayfulTentacles, PlayfulTentacles, Poro, Poro, Poro],
            p2MainCards: [RecklessSoul, RecklessSoul, RecklessSoul, Firebrand, Firebrand, Firebrand]);
        for (var round = 0; round < 30 && (Hand(game, "P1", PlayfulTentacles).Length == 0
            || Hand(game, "P1", Poro).Length == 0 || Hand(game, "P2", RecklessSoul).Length < 2
            || Hand(game, "P2", Firebrand).Length == 0 || ReadyRunes(game, "P1").Length < 5
            || !ReadyRunes(game, "P1").Any(id => game.State.CardObjects[id].Tags.Contains("COLOR:green"))
            || ReadyRunes(game, "P2").Length < 8); round++)
            await game.Round();

        var spell = Hand(game, "P1", PlayfulTentacles).First();
        var friendly = Hand(game, "P1", Poro).First();
        var enemies = Hand(game, "P2", RecklessSoul).Take(2).ToArray();
        var largeEnemy = Hand(game, "P2", Firebrand).First();
        await PlayUnit(game, "P1", friendly, Poro, 2);
        await game.Act("P1", new EndTurnCommand());
        foreach (var id in enemies)
            await PlayUnit(game, "P2", id, RecklessSoul, 4);
        await game.Act("P2", new EndTurnCommand());
        await game.Act("P1", new EndTurnCommand());
        await PlayUnit(game, "P2", largeEnemy, Firebrand, 5);

        var origin = game.Battlefield("P2", Hills);
        await game.Act("P2", new MoveUnitCommand(enemies[0], "BASE", $"BATTLEFIELD:{origin}",
            SourceObjectIds: returnToBase ? enemies : [enemies[0]]));
        while (game.State.FocusPlayerId is { } focus)
            await game.Act(focus, new PassFocusCommand());
        await game.PassResponses();
        await game.Act("P2", new EndTurnCommand());

        var field = game.Battlefield("P1", Stairs);
        var green = ReadyRunes(game, "P1").First(id => game.State.CardObjects[id].Tags.Contains("COLOR:green"));
        var cast = WithMana(game, "P1", new PlayCardCommand(spell, PlayfulTentacles, enemies,
            Destination: returnToBase ? "BASE:P2" : $"BATTLEFIELD:{field}"), 4, green);
        var requirement = PlayRequirement(game, spell);
        var constraint = requirement.GetProperty("targetGroupConstraint");
        Assert.True(constraint.GetProperty("shareController").GetBoolean());
        Assert.Equal(8, constraint.GetProperty("maxTotalPower").GetInt32());
        var destinations = requirement.GetProperty("destinationChoicesByTargetObjectId");
        Assert.All(enemies, id => Assert.Contains(cast.Destination, ChoiceIds(destinations, id)));

        // Keep the destination independently legal when checking the two group constraints.
        var toField = cast with { Destination = $"BATTLEFIELD:{field}" };
        Assert.False((await game.Quote("P1", toField with { TargetObjectIds = [enemies[0], largeEnemy] })).IsValid);
        Assert.False((await game.Quote("P1", toField with { TargetObjectIds = [enemies[0], friendly] })).IsValid);
        Assert.False((await game.Quote("P1", cast with { Destination = $"BATTLEFIELD:{origin}" })).IsValid);

        var starts = enemies.Select(id => game.State.ObjectLocations[id]).ToArray();
        await Cast(game, "P1", cast);
        Assert.Equal(starts, enemies.Select(id => game.State.ObjectLocations[id]));
        await game.PassResponses();

        Assert.All(enemies, id =>
        {
            var location = game.State.ObjectLocations[id];
            Assert.Equal("P2", location.PlayerId);
            Assert.Equal(returnToBase ? "BASE" : "BATTLEFIELD", location.Zone);
            Assert.Equal(returnToBase ? null : field, location.BattlefieldObjectId);
        });
        Assert.Equal("BASE", game.State.ObjectLocations[largeEnemy].Zone);
        Assert.Equal("BASE", game.State.ObjectLocations[friendly].Zone);
        await game.Replay();
    }

    private static string[] Hand(BattlefieldOpening game, string player, string cardNo) =>
        game.State.PlayerZones[player].Hand.Where(id => game.State.CardObjects[id].CardNo == cardNo).ToArray();

    private static string[] ReadyRunes(BattlefieldOpening game, string player) =>
        game.State.PlayerZones[player].Base.Where(id => game.State.CardObjects[id] is { IsExhausted: false } card
            && card.Tags.Contains(CardObjectTags.RuneCard)).ToArray();

    private static JsonElement PlayRequirement(BattlefieldOpening game, string spell)
    {
        var action = Assert.Single(game.PromptFor("P1").Candidates!,
            candidate => candidate.Enabled && candidate.Action == CommandTypes.PlayCard);
        return Assert.Single(JsonSerializer.SerializeToElement(action.Metadata, WebJson)
            .GetProperty("sourceRequirements").EnumerateArray(),
            requirement => requirement.GetProperty("sourceObjectId").GetString() == spell);
    }

    private static string[] ChoiceIds(JsonElement metadata, string key) =>
        metadata.GetProperty(key).EnumerateArray().Select(choice => Assert.IsType<string>(choice.GetProperty("id").GetString())).ToArray();

    private static PlayCardCommand WithMana(BattlefieldOpening game, string player,
        PlayCardCommand command, int mana, string? recycle = null)
    {
        var taps = ReadyRunes(game, player).Where(id => id != recycle).Take(mana);
        var costs = taps.Select(id => $"TAP_RUNE:{id}");
        return command with { OptionalCosts = recycle is null ? costs.ToArray() : [.. costs, $"RECYCLE_RUNE:{recycle}"] };
    }

    private static async Task Cast(BattlefieldOpening game, string player, PlayCardCommand command)
    {
        var quote = await game.Quote(player, command);
        Assert.True(quote.CanPay, quote.Message);
        await game.Act(player, command);
    }

    private static async Task PlayUnit(BattlefieldOpening game, string player, string id, string cardNo, int mana)
    {
        await Cast(game, player, WithMana(game, player, new PlayCardCommand(id, cardNo, [], Destination: "BASE"), mana));
        await game.PassResponses();
    }
}
