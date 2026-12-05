using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class CurrentMightLocationOpeningTests
{
    private const string Wildclaw = "UNL-057/219";
    private const string Vilemaw = "UNL-060/219";
    private const string VilemawAlt = "UNL-060a/219";
    private const string Poro = "OGN·052/298";
    private const string Rearguard = "OGN·010/298";
    private const string Starfall = "OGN·029/298";
    private const string Stairs = "OGN·276/298";
    private const string Hills = "OGN·297/298";

    [Fact]
    public async Task WildclawProtectionFollowsItsCurrentLocation()
    {
        var game = await BattlefieldOpening.Start("wildclaw-location-opening", Stairs, Hills,
            p1MainCards: [Starfall, Starfall, Starfall],
            p2Roles: ("OGN·257/298", "OGN·078/298"),
            p2MainCards: [Wildclaw, Wildclaw, Wildclaw, Poro, Poro, Poro]);
        for (var round = 0; round < 30 && (InHand(game, "P1", Starfall) is null
            || InHand(game, "P2", Wildclaw) is null || InHand(game, "P2", Poro) is null
            || ReadyRunes(game, "P2").Length < 8 || ReadyRunes(game, "P1", "red").Length < 2
            || ReadyRunes(game, "P2", "green").Length < 2); round++)
            await game.Round();

        var spell = Assert.IsType<string>(InHand(game, "P1", Starfall));
        var beast = Assert.IsType<string>(InHand(game, "P2", Wildclaw));
        var poro = Assert.IsType<string>(InHand(game, "P2", Poro));
        await game.Act("P1", new EndTurnCommand());
        await Cast(game, "P2", new PlayCardCommand(poro, Poro, [], Destination: "BASE"), 2);
        await game.Act("P2", new EndTurnCommand());
        await game.Act("P1", new EndTurnCommand());
        await Cast(game, "P2", new PlayCardCommand(beast, Wildclaw, [], Destination: "BASE"), 6, "green");
        await game.Act("P2", new EndTurnCommand());

        var cast = new PlayCardCommand(spell, Starfall, [poro, poro]);
        Assert.False((await game.Quote("P1", Fund(game, "P1", cast, 2, "red"))).IsValid);

        var field = game.Battlefield("P2", Hills);
        await game.Act("P1", new EndTurnCommand());
        await game.MoveToUncontrolledBattlefield(poro, field, "P2");
        await game.PassResponses();
        await game.Act("P2", new EndTurnCommand());
        Assert.Equal("BASE", game.State.ObjectLocations[beast].Zone);
        Assert.True((await game.Quote("P1", Fund(game, "P1", cast, 2, "red"))).CanPay);

        await game.Act("P1", new EndTurnCommand());
        await game.Act("P2", new MoveUnitCommand(beast, "BASE", $"BATTLEFIELD:{field}"));
        await game.PassResponses();
        await game.Act("P2", new EndTurnCommand());
        Assert.False((await game.Quote("P1", Fund(game, "P1", cast, 2, "red"))).IsValid);

        // The source and the protected unit can occupy two different battlefields.
        var other = game.Battlefield("P1", Stairs);
        await game.Act("P1", new EndTurnCommand());
        await game.Act("P2", new MoveUnitCommand(beast, $"BATTLEFIELD:{field}", $"BATTLEFIELD:{other}", ["ROAM"]));
        while (game.State.FocusPlayerId is { } focus)
            await game.Act(focus, new PassFocusCommand());
        await game.PassResponses();
        await game.Act("P2", new EndTurnCommand());
        Assert.Equal(other, game.State.ObjectLocations[beast].BattlefieldObjectId);
        Assert.Equal(field, game.State.ObjectLocations[poro].BattlefieldObjectId);
        await Cast(game, "P1", cast, 2, "red");

        Assert.Contains(poro, game.State.PlayerZones["P2"].Graveyard);
        Assert.Contains(beast, game.State.PlayerZones["P2"].Battlefields);
        await game.Replay();
    }

    [Theory]
    [InlineData(Vilemaw, "same")]
    [InlineData(VilemawAlt, "same")]
    [InlineData(Vilemaw, "base")]
    [InlineData(Vilemaw, "other")]
    public async Task VilemawSuppressesCombatDamageOnlyAtTheBattlefieldItOccupies(string printing, string placement)
    {
        var game = await BattlefieldOpening.Start($"vilemaw-location-{printing}-{placement}", Stairs, Hills,
            p1MainCards: [Rearguard, Rearguard, Rearguard],
            p2Roles: ("OGN·257/298", "OGN·078/298"),
            p2MainCards: [printing, printing, printing, Poro, Poro, Poro]);
        for (var round = 0; round < 30 && (InHand(game, "P1", Rearguard) is null
            || InHand(game, "P2", Poro) is null || InHand(game, "P2", printing) is null
            || ReadyRunes(game, "P2").Length < 10 || ReadyRunes(game, "P2", "green").Length < 2); round++)
            await game.Round();

        var attacker = Assert.IsType<string>(InHand(game, "P1", Rearguard));
        var defender = Assert.IsType<string>(InHand(game, "P2", Poro));
        var spider = Assert.IsType<string>(InHand(game, "P2", printing));
        await Cast(game, "P1", new PlayCardCommand(attacker, Rearguard, [], Destination: "BASE"), 2);
        await game.Act("P1", new EndTurnCommand());
        await Cast(game, "P2", new PlayCardCommand(defender, Poro, [], Destination: "BASE"), 2);
        await game.Act("P2", new EndTurnCommand());
        await game.Act("P1", new EndTurnCommand());
        await Cast(game, "P2", new PlayCardCommand(spider, printing, [], Destination: "BASE"), 8, "green");
        await game.Act("P2", new EndTurnCommand());
        await game.Act("P1", new EndTurnCommand());

        var contested = game.Battlefield("P1", Stairs);
        await game.MoveToUncontrolledBattlefield(defender, contested, "P2");
        await game.PassResponses();
        if (placement == "same")
        {
            await game.Act("P2", new MoveUnitCommand(spider, "BASE", $"BATTLEFIELD:{contested}"));
            await game.PassResponses();
        }
        if (placement == "other")
        {
            await game.MoveToUncontrolledBattlefield(spider, game.Battlefield("P2", Hills), "P2");
            await game.PassResponses();
        }
        await game.Act("P2", new EndTurnCommand());

        await game.Act("P1", new MoveUnitCommand(attacker, "BASE", $"BATTLEFIELD:{contested}"));
        while (game.State.FocusPlayerId is { } focus)
            await game.Act(focus, new PassFocusCommand());

        var battle = game.State.BattleState;
        Assert.Equal(contested, battle.BattlefieldObjectId);
        var suppressed = placement == "same";
        Assert.Equal(suppressed ? 0 : 2, ResolutionResult.BattleDamagePoolFor(game.State, battle)[attacker]);
        Assert.Equal(2, ResolutionResult.BattleLethalDamageThresholdFor(game.State, battle)[attacker]);
        await game.Act("P1", new DeclareBattleCommand(contested, battle.AttackerObjectIds,
            battle.DefenderObjectIds, ["COMBAT_ASSIGNMENT"]));
        while (game.State.Seats.Keys.Select(game.PromptFor)
            .SingleOrDefault(prompt => prompt.EnabledActions().Contains(CommandTypes.AssignCombatDamage)) is { } assignment)
        {
            await game.Act(assignment.PlayerId, new AssignCombatDamageCommand(battle.BattleId!, contested,
                CombatTestDriver.Assignments(assignment)));
        }
        await game.PassResponses();

        var damageByAttacker = game.Events.Where(evt => evt.Kind == "DAMAGE_APPLIED"
            && evt.Payload.ContainsKey("combatRole") && Equals(evt.Payload["sourceObjectId"], attacker));
        if (suppressed)
            Assert.Empty(damageByAttacker);
        else
            Assert.Equal(2, Assert.Single(damageByAttacker).Payload["damage"]);
        Assert.Contains(attacker, game.State.PlayerZones["P1"].Graveyard);
        await game.Replay();
    }

    private static string? InHand(BattlefieldOpening game, string player, string cardNo) =>
        game.State.PlayerZones[player].Hand.FirstOrDefault(id => game.State.CardObjects[id].CardNo == cardNo);

    private static string[] ReadyRunes(BattlefieldOpening game, string player, string? color = null) =>
        game.State.PlayerZones[player].Base.Where(id => game.State.CardObjects[id] is { IsExhausted: false } card
            && card.Tags.Contains(CardObjectTags.RuneCard) && (color is null || card.Tags.Contains($"COLOR:{color}"))).ToArray();

    private static PlayCardCommand Fund(BattlefieldOpening game, string player, PlayCardCommand command, int mana, string? color)
    {
        var recycled = color is null ? [] : ReadyRunes(game, player, color).Take(2).ToArray();
        var tapped = ReadyRunes(game, player).Except(recycled).Take(mana);
        return command with
        {
            OptionalCosts = [.. tapped.Select(id => $"TAP_RUNE:{id}"), .. recycled.Select(id => $"RECYCLE_RUNE:{id}")]
        };
    }

    private static async Task Cast(BattlefieldOpening game, string player, PlayCardCommand command, int mana, string? color = null)
    {
        command = Fund(game, player, command, mana, color);
        var quote = await game.Quote(player, command);
        Assert.True(quote.CanPay, quote.Message);
        await game.Act(player, command);
        await game.PassResponses();
    }
}
