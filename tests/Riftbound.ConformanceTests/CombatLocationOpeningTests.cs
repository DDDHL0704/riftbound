using System.Text.Json;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class CombatLocationOpeningTests
{
    private const string Berserker = "SFD·131/221";
    private const string Surfer = "VEN·004";
    private const string Apprentice = "OGN·084/298";
    private const string Rearguard = "OGN·010/298";
    private const string Instructor = "OGN·087/298";
    private const string Home = "OGN·276/298";
    private const string Away = "OGN·294/298";

    [Theory]
    [InlineData("RAD·042/167", "BASE")]
    [InlineData("RAD·042/167", "BATTLE")]
    [InlineData("RAD·042a/167", "ELSEWHERE")]
    [InlineData("RAD·042a/167", "BATTLE")]
    public async Task OriannaDealsCombatDamageOnlyBesideFriendlyEquipment(string printing, string location)
    {
        const string extractor = "RAD·052/167";
        const string orb = "OGN·090/298";
        var gearCard = location == "BASE" ? orb : extractor;
        var game = await BattlefieldOpening.Start($"orianna-equipment-opening-{printing}-{location}", Home, Away,
            p1Roles: ("RAD·145/167", printing), p1MainCards: [gearCard, gearCard, gearCard],
            p2MainCards: [Rearguard, Rearguard, Rearguard], catalog: await OfficialCardCatalog.LoadRuntimeAsync());
        await WaitForCards(game, () => Hand(game, "P1", gearCard).Length > 0 && Hand(game, "P2", Rearguard).Length > 0);

        var battlefield = game.Battlefield("P1", Home);
        var orianna = Assert.Single(game.State.PlayerZones["P1"].ChampionZone);
        await PlayPermanent(game, "P1", orianna, printing, 3, "BASE");
        await game.Act("P1", new EndTurnCommand());
        var defender = await PlayUnit(game, "P2", Rearguard, 2);
        await game.Act("P2", new EndTurnCommand());
        await game.Act("P1", new EndTurnCommand());
        await MoveAndPass(game, "P2", defender, battlefield);
        await game.Act("P2", new EndTurnCommand());

        var local = location == "BATTLE";
        var gear = Hand(game, "P1", gearCard).First();
        var equipmentField = local ? battlefield : game.Battlefield("P2", Away);
        var destination = location == "BASE" ? "BASE" : $"BATTLEFIELD:{equipmentField}";
        await PlayPermanent(game, "P1", gear, gearCard, 1, destination);
        Assert.Equal(location == "BASE" ? null : equipmentField, game.State.ObjectLocations[gear].BattlefieldObjectId);
        Assert.Null(game.State.CardObjects[gear].AttachedToObjectId);
        Assert.Equal("BASE", game.State.ObjectLocations[orianna].Zone);

        await game.Act("P1", new MoveUnitCommand(orianna, "BASE", $"BATTLEFIELD:{battlefield}"));
        await Declare(game, battlefield);
        await AssignDamage(game, battlefield);
        await game.PassResponses();

        var damage = game.Events.Where(e => e.Kind == "DAMAGE_APPLIED"
            && Equals(e.Payload.GetValueOrDefault("combatRole"), "ATTACKER")
            && Equals(e.Payload.GetValueOrDefault("sourceObjectId"), orianna)).ToArray();
        Assert.Equal(local ? 4 : 0, damage.Sum(e => Assert.IsType<int>(e.Payload["damage"])));
        Assert.Equal(local, game.State.PlayerZones["P2"].Graveyard.Contains(defender));
        Assert.Contains(game.Events, e => e.Kind == "BATTLE_CLOSED");
        await game.Replay();
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task BerserkerCountsOnlyEnemiesAtItsBattlefield(int localEnemies)
    {
        var game = await BattlefieldOpening.Start($"berserker-opening-{localEnemies}", Home, Away,
            p1Roles: ("UNL-197/219", "UNL-149/219"), p1MainCards: [Berserker, Berserker, Berserker],
            p2MainCards: [Rearguard, Rearguard, Rearguard], catalog: await OfficialCardCatalog.LoadRuntimeAsync());
        await WaitForCards(game, () => Hand(game, "P1", Berserker).Length > 0 && Hand(game, "P2", Rearguard).Length == 3);
        var home = game.Battlefield("P1", Home);
        var away = game.Battlefield("P2", Away);
        var berserker = await PlayUnit(game, "P1", Berserker, 5);
        await game.Act("P1", new EndTurnCommand());
        var enemies = new List<string>();
        for (var i = 0; i < 3; i++)
            enemies.Add(await PlayUnit(game, "P2", Rearguard, 2));
        await game.Act("P2", new EndTurnCommand());
        await game.Act("P1", new EndTurnCommand());

        await MoveAndPass(game, "P2", enemies[0], away);
        foreach (var enemy in enemies.Skip(1).Take(localEnemies))
            await MoveAndPass(game, "P2", enemy, home);
        await game.Act("P2", new EndTurnCommand());

        Assert.Contains(berserker, game.State.PlayerZones["P1"].Base);
        Assert.Equal(0, Assault());
        Assert.Equal(away, game.State.ObjectLocations[enemies[0]].BattlefieldObjectId);
        if (localEnemies == 1)
            Assert.Contains(enemies[2], game.State.PlayerZones["P2"].Base);

        await game.Act("P1", new MoveUnitCommand(berserker, "BASE", $"BATTLEFIELD:{home}"));
        Assert.True(game.State.CardObjects[berserker].IsAttacking);
        Assert.Equal(localEnemies, Assault());
        await Declare(game, home);
        await AssignDamage(game, home);
        await game.PassResponses();

        var damage = game.Events.Where(e => e.Kind == "DAMAGE_APPLIED"
            && Equals(e.Payload.GetValueOrDefault("combatRole"), "ATTACKER")
            && Equals(e.Payload.GetValueOrDefault("sourceObjectId"), berserker)).ToArray();
        Assert.NotEmpty(damage);
        Assert.Equal(4 + localEnemies, damage.Sum(e => Assert.IsType<int>(e.Payload["damage"])));
        Assert.All(damage, e => Assert.Contains(Assert.IsType<string>(e.Payload["targetObjectId"]), enemies.Skip(1).Take(localEnemies)));
        Assert.False(game.State.CardObjects[berserker].IsAttacking);
        await game.Replay();

        int Assault() => CardCombatKeywordRules.KeywordAmount(game.State.CardObjects[berserker].Tags, CardCombatKeywordNames.Assault);
    }

    [Theory]
    [InlineData("BASE")]
    [InlineData("ELSEWHERE")]
    [InlineData("BATTLE")]
    public async Task SurferIgnoresBulwarkOnlyInTheBattleAtItsCurrentLocation(string location)
    {
        var game = await BattlefieldOpening.Start($"surfer-opening-{location}", Home, Away,
            p1MainCards: [Surfer, Surfer, Surfer, Apprentice, Apprentice, Apprentice],
            p2MainCards: [Rearguard, Rearguard, Rearguard, Instructor, Instructor, Instructor],
            catalog: await OfficialCardCatalog.LoadRuntimeAsync());
        await WaitForCards(game, () => Hand(game, "P1", Surfer).Length > 0
            && Hand(game, "P1", Apprentice).Length > 0 && Hand(game, "P2", Rearguard).Length > 0
            && Hand(game, "P2", Instructor).Length > 0);
        var home = game.Battlefield("P1", Home);
        var away = game.Battlefield("P2", Away);
        var surfer = await PlayUnit(game, "P1", Surfer, 3);
        var local = location == "BATTLE";
        var attacker = local ? surfer : await PlayUnit(game, "P1", Apprentice, 3);
        await game.Act("P1", new EndTurnCommand());
        var regular = await PlayUnit(game, "P2", Rearguard, 2);
        var bulwark = await PlayUnit(game, "P2", Instructor, 3);
        await game.Act("P2", new EndTurnCommand());
        if (location == "ELSEWHERE")
            await MoveAndPass(game, "P1", surfer, away);
        await game.Act("P1", new EndTurnCommand());
        await MoveAndPass(game, "P2", regular, home);
        await MoveAndPass(game, "P2", bulwark, home);
        await game.Act("P2", new EndTurnCommand());

        await game.Act("P1", new MoveUnitCommand(attacker, "BASE", $"BATTLEFIELD:{home}"));
        Assert.Equal(local ? home : location == "ELSEWHERE" ? away : null,
            game.State.ObjectLocations[surfer].BattlefieldObjectId);
        await Declare(game, home);
        var prompt = game.PromptFor("P1");
        Assert.Contains(CommandTypes.AssignCombatDamage, prompt.EnabledActions());
        var metadata = JsonSerializer.SerializeToElement(prompt.View!.Metadata);
        Assert.Equal(local ? 1 : 0, metadata.GetProperty("targetPriority").GetProperty(bulwark).GetInt32());
        Assert.Equal(3, metadata.GetProperty("assignableDamagePool").GetProperty(attacker).GetInt32());

        // With Surfer present, the unit without Bulwark may take lethal damage first.
        var first = local ? regular : bulwark;
        var second = local ? bulwark : regular;
        await game.Act("P1", new AssignCombatDamageCommand(game.State.BattleState.BattleId!, home,
            [new(attacker, first, 2), new(attacker, second, 1)]));
        await AssignDamage(game, home);
        await game.PassResponses();

        Assert.Contains(first, game.State.PlayerZones["P2"].Graveyard);
        Assert.Equal(home, game.State.ObjectLocations[second].BattlefieldObjectId);
        await game.Replay();
    }

    private static async Task WaitForCards(BattlefieldOpening game, Func<bool> haveCards)
    {
        // Accumulate both hands before anyone starts earning Hold points.
        for (var round = 0; round < 32 && (!haveCards() || Runes(game, "P1").Length < 6
            || Runes(game, "P2").Length < 6); round++)
            await game.Round();
        Assert.True(haveCards(), "The opening did not draw all required cards.");
    }

    private static string[] Hand(BattlefieldOpening game, string player, string card)
        => game.State.PlayerZones[player].Hand.Where(id => game.State.CardObjects[id].CardNo == card).ToArray();

    private static string[] Runes(BattlefieldOpening game, string player)
        => game.State.PlayerZones[player].Base.Where(id => !game.State.CardObjects[id].IsExhausted
            && game.State.CardObjects[id].Tags.Contains(CardObjectTags.RuneCard)).ToArray();

    private static async Task<string> PlayUnit(BattlefieldOpening game, string player, string card, int mana)
    {
        var id = Hand(game, player, card)[0];
        await PlayPermanent(game, player, id, card, mana, "BASE");
        return id;
    }

    private static async Task PlayPermanent(BattlefieldOpening game, string player, string id, string card, int mana, string destination)
    {
        var play = new PlayCardCommand(id, card, [], Destination: destination,
            OptionalCosts: Runes(game, player).Take(mana).Select(rune => $"TAP_RUNE:{rune}").ToArray());
        var quote = await game.Quote(player, play);
        Assert.True(quote.CanPay, quote.Message);
        await game.Act(player, play);
        await game.PassResponses();
    }

    private static async Task MoveAndPass(BattlefieldOpening game, string player, string unit, string field)
    {
        await game.MoveToUncontrolledBattlefield(unit, field, player);
        await game.PassResponses();
    }

    private static async Task Declare(BattlefieldOpening game, string field)
    {
        while (game.State.FocusPlayerId is { } focus)
            await game.Act(focus, new PassFocusCommand());
        var battle = game.State.BattleState;
        Assert.Equal(field, battle.BattlefieldObjectId);
        await game.Act("P1", new DeclareBattleCommand(field, battle.AttackerObjectIds, battle.DefenderObjectIds,
            ["COMBAT_ASSIGNMENT"]));
    }

    private static async Task AssignDamage(BattlefieldOpening game, string field)
    {
        while (game.State.Seats.Keys.Select(game.PromptFor)
            .SingleOrDefault(prompt => prompt.EnabledActions().Contains(CommandTypes.AssignCombatDamage)) is { } prompt)
        {
            await game.Act(prompt.PlayerId, new AssignCombatDamageCommand(game.State.BattleState.BattleId!, field,
                CombatTestDriver.Assignments(prompt)));
        }
    }
}
