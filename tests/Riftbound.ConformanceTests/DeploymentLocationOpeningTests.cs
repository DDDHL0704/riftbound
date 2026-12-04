using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class DeploymentLocationOpeningTests
{
    private const string DreamRoot = "RAD·024/167";
    private const string GravityField = "RAD·062/167";
    private const string Weapons = "RAD·073/167";
    private const string Apprentice = "OGN·084/298";
    private const string Lurker = "OGN·175/298";
    private const string Rearguard = "OGN·010/298";
    private const string Stairs = "OGN·276/298";
    private const string Barracks = "OGN·294/298";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DreamRootDrawsOnlyWhenItsControllerWinsAtTheDeploymentBattlefield(bool sameBattlefield)
    {
        var game = await Open($"dream-root-opening-{sameBattlefield}", DreamRoot,
            ("UNL-189/219", "UNL-082/219"), [Apprentice, Apprentice, Apprentice], Apprentice, 1, 1);
        var home = game.Battlefield("P1", Stairs);
        var away = game.Battlefield("P2", Barracks);
        var attacker = Hand(game, "P1", Apprentice).First();
        var defender = Hand(game, "P2", Rearguard).First();
        await PlayUnit(game, "P1", attacker, Apprentice, 3);
        await game.Act("P1", new EndTurnCommand());
        await PlayUnit(game, "P2", defender, Rearguard, 2);
        await game.Act("P2", new EndTurnCommand());
        await game.Act("P1", new EndTurnCommand());
        await game.MoveToUncontrolledBattlefield(defender, home, "P2");
        await game.PassResponses();
        await game.Act("P2", new EndTurnCommand());

        var root = await Deploy(game, DreamRoot, sameBattlefield ? home : away, 2);
        Assert.Empty(game.State.StackItems);
        var handBefore = game.State.PlayerZones["P1"].Hand.ToArray();
        var deckBefore = game.State.PlayerZones["P1"].MainDeck.ToArray();
        var firstEvent = game.Events.Count();
        await game.Act("P1", new MoveUnitCommand(attacker, "BASE", $"BATTLEFIELD:{home}"));
        await PassFocus(game);
        await game.Act("P1", new DeclareBattleCommand(home, [attacker], [defender], ["COMBAT_ASSIGNMENT"]));
        while (game.State.Seats.Keys.Select(game.PromptFor)
            .SingleOrDefault(prompt => prompt.EnabledActions().Contains(CommandTypes.AssignCombatDamage)) is { } assignment)
        {
            await game.Act(assignment.PlayerId, new AssignCombatDamageCommand(game.State.BattleState.BattleId!, home,
                CombatTestDriver.Assignments(assignment)));
        }

        if (sameBattlefield)
        {
            var item = Assert.Single(game.State.StackItems, entry => entry.SourceObjectId == root);
            Assert.True(item.UnitBattleWinDraw!.ObservesBattlefield);
            Assert.Equal(handBefore, game.State.PlayerZones["P1"].Hand);
            await game.RestoreFromJournal();
        }
        else
            Assert.DoesNotContain(game.State.StackItems, item => item.SourceObjectId == root);
        await game.PassResponses();

        var events = game.Events.Skip(firstEvent).ToList();
        Assert.Contains(events, e => e.Kind == "BATTLEFIELD_CONQUERED" && Equals(e.Payload["playerId"], "P1"));
        Assert.Equal(sameBattlefield ? handBefore.Append(deckBefore[0]) : handBefore, game.State.PlayerZones["P1"].Hand);
        if (sameBattlefield)
        {
            var result = Assert.Single(events, e => e.Kind == "BATTLE_RESULT_DETERMINED");
            var draw = Assert.Single(events, e => e.Kind == "CARD_DRAWN");
            var close = Assert.Single(events, e => e.Kind == "BATTLE_CLOSED");
            Assert.InRange(events.IndexOf(draw), events.IndexOf(result) + 1, events.IndexOf(close) - 1);
        }
        else
            Assert.DoesNotContain(events, e => e.Kind == "CARD_DRAWN");
        await game.Replay();
    }

    [Fact]
    public async Task GravityFieldChargesOnlyForMovingHereAndDrawsAfterOpponentHoldDestroysIt()
    {
        var game = await Open("gravity-field-opening", GravityField, ("UNL-181/219", "UNL-022/219"), [], null, 0, 2);
        var home = game.Battlefield("P1", Stairs);
        var away = game.Battlefield("P2", Barracks);
        var blue = ReadyRunes(game, "P1").First(rune => game.State.CardObjects[rune].Tags.Contains("COLOR:blue"));
        var gear = await Deploy(game, GravityField, home, 5, blue);
        await game.Act("P1", new EndTurnCommand());
        var enemies = Hand(game, "P2", Rearguard).Take(2).ToArray();
        Assert.Equal(2, enemies.Length);
        foreach (var enemy in enemies)
            await PlayUnit(game, "P2", enemy, Rearguard, 2);
        await game.Act("P2", new EndTurnCommand());
        await game.Act("P1", new EndTurnCommand());

        var start = game.Events.Count();
        await game.MoveToUncontrolledBattlefield(enemies[0], away, "P2");
        await game.PassResponses();
        Assert.DoesNotContain(game.Events.Skip(start), e => e.Kind == "COST_PAID");
        var move = new MoveUnitCommand(enemies[1], "BASE", $"BATTLEFIELD:{home}");
        var pool = game.State.RunePools["P2"];
        await game.Act("P2", move);
        var request = Assert.IsType<RuleChoiceContinuation>(game.State.PendingRuleChoice).Request;
        Assert.Equal("P2", request.PlayerId);
        Assert.Equal(1, request.ManaCost);
        Assert.Equal(1, request.PowerCost);
        await SelectMovementCost("DECLINE");
        Assert.Equal(pool, game.State.RunePools["P2"]);
        Assert.False(game.State.CardObjects[enemies[1]].IsExhausted);
        Assert.Contains(enemies[1], game.State.PlayerZones["P2"].Base);

        await game.Act("P2", move);
        var rune = ReadyRunes(game, "P2")[0];
        await SelectMovementCost($"TAP_RUNE:{rune}");
        await SelectMovementCost($"RECYCLE_RUNE:{rune}");
        await SelectMovementCost("PAY");
        Assert.Equal(pool, game.State.RunePools["P2"]);
        Assert.True(game.State.CardObjects[enemies[1]].IsExhausted);
        Assert.Equal(home, game.State.ObjectLocations[enemies[1]].BattlefieldObjectId);
        var payment = Assert.Single(game.Events.Skip(start), e => e.Kind == "COST_PAID");
        Assert.Equal(1, payment.Payload["manaCost"]);
        Assert.Equal(1, payment.Payload["powerCost"]);
        await PassFocus(game);
        await game.PassResponses();
        Assert.Equal("P2", game.State.BattlefieldStates[home].ControllerId);
        Assert.Equal(home, game.State.ObjectLocations[gear].BattlefieldObjectId);

        await game.Act("P2", new EndTurnCommand());
        await game.Act("P1", new EndTurnCommand());
        var handBefore = game.State.PlayerZones["P1"].Hand.ToArray();
        var top = game.State.PlayerZones["P1"].MainDeck[0];
        var hold = Assert.Single(game.State.StackItems, item => item.SourceObjectId == gear);
        Assert.Equal(home, hold.HeldContext?.BattlefieldObjectId);
        Assert.Equal(home, game.State.ObjectLocations[gear].BattlefieldObjectId);
        await game.Act(Assert.IsType<string>(game.State.PriorityPlayerId), new PassPriorityCommand());
        await game.Act(Assert.IsType<string>(game.State.PriorityPlayerId), new PassPriorityCommand());
        Assert.Contains(gear, game.State.PlayerZones["P1"].Graveyard);
        Assert.Contains(game.State.StackItems, item => item.LastBreathDraw?.Source.ObjectId == gear);
        Assert.DoesNotContain(top, game.State.PlayerZones["P1"].Hand);
        await game.PassResponses();
        Assert.Equal(handBefore.Append(top), game.State.PlayerZones["P1"].Hand);
        var draw = Assert.Single(game.LatestEvents, e => e.Kind == "CARD_DRAWN" && Equals(e.Payload["playerId"], "P1"));
        Assert.Equal(1, draw.Payload["count"]);
        await game.Replay();

        async Task SelectMovementCost(string id)
        {
            var current = Assert.IsType<RuleChoiceContinuation>(game.State.PendingRuleChoice).Request;
            Assert.Contains(current.Options, option => option.Id == id);
            await game.Act("P2", new PayCostCommand(current.Id, "RULE_REPLACEMENT", [id]));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WeaponsGiveABoonOnPlayAndOnlyObserveConquestAtTheirBattlefield(bool sameBattlefield)
    {
        var game = await Open($"weapons-opening-{sameBattlefield}", Weapons, ("UNL-201/219", "UNL-119/219"),
            [Lurker, Lurker, Lurker], Lurker, 2, 0);
        var home = game.Battlefield("P1", Stairs);
        var away = game.Battlefield("P2", Barracks);
        var units = Hand(game, "P1", Lurker).Take(2).ToArray();
        Assert.Equal(2, units.Length);
        foreach (var unit in units)
            await PlayUnit(game, "P1", unit, Lurker, 3);
        await game.Round();

        var weapons = await Deploy(game, Weapons, home, 1);
        await ChooseBoonTarget(units[0]);
        Assert.Contains(units[0], game.State.PlayerZones["P1"].Base);
        Assert.Contains(CardObjectTags.Boon, game.State.CardObjects[units[0]].Tags);
        Assert.DoesNotContain(CardObjectTags.Boon, game.State.CardObjects[units[1]].Tags);

        await game.MoveToUncontrolledBattlefield(units[1], sameBattlefield ? home : away);
        if (sameBattlefield)
            await ChooseBoonTarget(units[1]);
        else
        {
            Assert.Null(game.State.PendingCardChoice);
            Assert.DoesNotContain(game.State.StackItems, item => item.SourceObjectId == weapons);
            await game.PassResponses();
        }
        Assert.Equal(sameBattlefield, game.State.CardObjects[units[1]].Tags.Contains(CardObjectTags.Boon));
        await game.Replay();

        async Task ChooseBoonTarget(string unit)
        {
            Assert.Equal(weapons, Assert.Single(game.State.StackItems).SourceObjectId);
            var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
            var candidate = Assert.Single(game.PromptFor("P1").Candidates!,
                action => action.Enabled && action.Action == CommandTypes.ChooseCards);
            Assert.Contains(Assert.Single(candidate.SelectionSteps!).Choices, target => target.Id == unit);
            await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, [unit]));
            Assert.DoesNotContain(CardObjectTags.Boon, game.State.CardObjects[unit].Tags);
            await game.PassResponses();
        }
    }

    private static async Task<BattlefieldOpening> Open(string room, string gear, (string, string) roles,
        IReadOnlyList<string> units, string? ally, int allies, int opponents)
    {
        var game = await BattlefieldOpening.Start(room, Stairs, Barracks, p1Roles: roles,
            p1MainCards: [gear, gear, gear, ..units], p2MainCards: [Rearguard, Rearguard, Rearguard],
            catalog: await OfficialCardCatalog.LoadRuntimeAsync());
        for (var round = 0; round < 32 && (Hand(game, "P1", gear).Length == 0
            || ally is not null && Hand(game, "P1", ally).Length < allies
            || Hand(game, "P2", Rearguard).Length < opponents || ReadyRunes(game, "P1").Length < 8); round++)
            await game.Round();
        Assert.NotEmpty(Hand(game, "P1", gear));
        Assert.True(ReadyRunes(game, "P1").Length >= 8);
        return game;
    }

    private static string[] Hand(BattlefieldOpening game, string player, string cardNo) =>
        game.State.PlayerZones[player].Hand.Where(id => game.State.CardObjects[id].CardNo == cardNo).ToArray();

    private static string[] ReadyRunes(BattlefieldOpening game, string player) =>
        game.State.PlayerZones[player].Base.Where(id =>
            !game.State.CardObjects[id].IsExhausted && game.State.CardObjects[id].Tags.Contains(CardObjectTags.RuneCard)).ToArray();

    private static async Task PlayUnit(BattlefieldOpening game, string player, string id, string cardNo, int mana)
    {
        var taps = ReadyRunes(game, player).Take(mana).Select(rune => $"TAP_RUNE:{rune}").ToArray();
        await PayAndPlay(game, player, new PlayCardCommand(id, cardNo, [], Destination: "BASE", OptionalCosts: taps));
        await game.PassResponses();
    }

    private static async Task<string> Deploy(BattlefieldOpening game, string cardNo, string field, int mana, string? recycle = null)
    {
        var id = Hand(game, "P1", cardNo).First();
        var taps = ReadyRunes(game, "P1").Where(rune => rune != recycle).Take(mana).Select(rune => $"TAP_RUNE:{rune}");
        string[] costs = recycle is null ? [..taps] : [..taps, $"RECYCLE_RUNE:{recycle}"];
        var play = new PlayCardCommand(id, cardNo, [], Destination: $"BATTLEFIELD:{field}", OptionalCosts: costs);
        Assert.False((await game.Quote("P1", play with { Destination = "BASE" })).CanPay);
        await PayAndPlay(game, "P1", play);
        Assert.Equal(field, game.State.ObjectLocations[id].BattlefieldObjectId);
        return id;
    }

    private static async Task PayAndPlay(BattlefieldOpening game, string player, PlayCardCommand play)
    {
        var cost = await game.Quote(player, play);
        Assert.True(cost.CanPay, cost.Message);
        await game.Act(player, play);
    }

    private static async Task PassFocus(BattlefieldOpening game)
    {
        while (game.State.FocusPlayerId is { } focus)
            await game.Act(focus, new PassFocusCommand());
    }
}
