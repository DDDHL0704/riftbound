using System.Text.Json;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class DeploymentKeywordOpeningTests
{
    private const string Banner = "RAD·002/167";
    private const string Hide = "RAD·044/167";
    private const string Portal = "RAD·087/167";
    private const string Sentinel = "OGN·096/298";
    private const string Lurker = "OGN·175/298";
    private const string Rearguard = "OGN·010/298";
    private const string Stairs = "OGN·276/298";
    private const string Barracks = "OGN·294/298";

    [Theory]
    [InlineData(Banner, "强攻", 1)]
    [InlineData(Hide, "坚守2", 2)]
    public async Task DeploymentGrantsCombatPowerOnlyToFriendlyUnitsAtItsBattlefield(
        string cardNo, string keyword, int bonus)
    {
        var attacking = cardNo == Banner;
        var (game, gear, units, enemy) = await Open(cardNo, Sentinel);
        var field = game.Battlefield("P1", Stairs);
        var fighter = units[0];
        var power = game.State.CardObjects[fighter].Power;
        var enemyPower = game.State.CardObjects[enemy].Power;
        if (attacking)
        {
            await game.Act("P1", new EndTurnCommand());
            await game.MoveToUncontrolledBattlefield(enemy, field, "P2");
            await game.PassResponses();
            await game.Act("P2", new EndTurnCommand());
        }
        else
        {
            await game.MoveToUncontrolledBattlefield(fighter, field);
            await game.PassResponses();
        }

        await Deploy(game, gear, field, attacking ? "red" : "green", attacking ? 1 : 4, attacking ? 1 : 2);
        if (!attacking)
        {
            var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
            Assert.Equal(enemy, Assert.Single(ChoiceIds(game)));
            await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, []));
            Assert.Contains(enemy, game.State.PlayerZones["P2"].Base);
        }
        await game.PassResponses();

        if (!attacking)
            await game.Act("P1", new EndTurnCommand());
        var player = attacking ? "P1" : "P2";
        await game.Act(player, new MoveUnitCommand(attacking ? fighter : enemy, "BASE", $"BATTLEFIELD:{field}"));
        AssertAuraTargets(game, gear, keyword, fighter);
        Assert.Contains(units[1], game.State.PlayerZones["P1"].Base);
        for (var step = 0; game.State.BattleState.IsActive; step++)
        {
            Assert.InRange(step, 0, 12);
            var prompts = game.State.Seats.Keys.Select(game.PromptFor).ToArray();
            if (prompts.SingleOrDefault(p => p.EnabledActions().Contains(CommandTypes.AssignCombatDamage)) is { } assignment)
            {
                if (assignment.PlayerId == "P1")
                {
                    var pool = JsonSerializer.SerializeToElement(assignment.View!.Metadata).GetProperty("assignableDamagePool");
                    Assert.Equal(power + bonus, pool.GetProperty(fighter).GetInt32());
                }
                await game.Act(assignment.PlayerId, new AssignCombatDamageCommand(game.State.BattleState.BattleId!, field,
                    CombatTestDriver.Assignments(assignment)));
            }
            else if (game.State.PriorityPlayerId is { } priority)
                await game.Act(priority, new PassPriorityCommand());
            else if (game.State.FocusPlayerId is { } focus)
                await game.Act(focus, new PassFocusCommand());
            else
            {
                var declaration = Assert.Single(prompts, p => p.EnabledActions().Contains(CommandTypes.DeclareBattle));
                var battle = game.State.BattleState;
                await game.Act(declaration.PlayerId, new DeclareBattleCommand(field, battle.AttackerObjectIds,
                    battle.DefenderObjectIds, ["COMBAT_ASSIGNMENT"]));
            }
        }

        var combatDamage = game.Events.Where(e => e.Kind == "DAMAGE_APPLIED" && e.Payload.ContainsKey("combatRole")).ToArray();
        var friendlyDamage = Assert.Single(combatDamage, e => Equals(e.Payload.GetValueOrDefault("sourceObjectId"), fighter));
        Assert.Equal(enemy, friendlyDamage.Payload["targetObjectId"]);
        Assert.Equal(power + bonus, friendlyDamage.Payload["damage"]);
        var enemyDamage = Assert.Single(combatDamage, e => Equals(e.Payload.GetValueOrDefault("sourceObjectId"), enemy));
        Assert.Equal(fighter, enemyDamage.Payload["targetObjectId"]);
        Assert.Equal(enemyPower, enemyDamage.Payload["damage"]);
        await game.PassResponses();
        await game.Replay();
    }

    [Fact]
    public async Task HuntingHideMovesTheChosenEnemyToTheDeploymentBattlefieldAfterResponses()
    {
        var (game, gear, _, enemy) = await Open(Hide, Sentinel);
        var field = game.Battlefield("P2", Barracks);
        await Deploy(game, gear, field, "green", 4, 2);
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Equal(enemy, Assert.Single(ChoiceIds(game)));
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, [enemy]));
        Assert.Contains(enemy, game.State.PlayerZones["P2"].Base);
        Assert.Equal(gear, Assert.Single(game.State.StackItems).SourceObjectId);
        await game.PassResponses();
        Assert.Equal(field, game.State.ObjectLocations[enemy].BattlefieldObjectId);
        AssertAuraTargets(game, gear, "坚守2");
        while (game.State.FocusPlayerId is { } focus)
            await game.Act(focus, new PassFocusCommand());
        await game.PassResponses();
        await game.Replay();
    }

    [Fact]
    public async Task PortablePortalReadiesOnlyHereAndGrantsRoamUntilTheUnitLeaves()
    {
        var (game, gear, units, enemy) = await Open(Portal, Lurker);
        var home = game.Battlefield("P1", Stairs);
        var away = game.Battlefield("P2", Barracks);
        var traveler = units[0];
        await game.MoveToUncontrolledBattlefield(traveler, home);
        await game.PassResponses();
        Assert.True(game.State.CardObjects[traveler].IsExhausted);
        var orange = Runes(game, "P1").First(rune => rune.Tags.Contains("COLOR:orange"));
        await game.Act("P1", new RecycleRuneCommand(orange.ObjectId));
        await Deploy(game, gear, home, "orange", 2, 0);
        AssertAuraTargets(game, gear, "游走", traveler);

        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Equal(traveler, Assert.Single(ChoiceIds(game)));
        Assert.Contains(enemy, game.State.PlayerZones["P2"].Base);
        Assert.Contains(units[1], game.State.PlayerZones["P1"].Base);
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, [traveler]));
        var payment = Assert.IsType<PendingPaymentState>(game.State.PendingPayment);
        await game.Act("P1", new PayCostCommand(payment.PaymentId, payment.PaymentWindow, ["PAY"]));
        Assert.Equal(0, game.State.RunePools["P1"].TotalPower);
        Assert.True(game.State.CardObjects[traveler].IsExhausted);
        await game.PassResponses();
        Assert.False(game.State.CardObjects[traveler].IsExhausted);

        await game.Act("P1", new MoveUnitCommand(traveler, $"BATTLEFIELD:{home}", $"BATTLEFIELD:{away}", ["ROAM"]));
        while (game.State.FocusPlayerId is { } focus)
            await game.Act(focus, new PassFocusCommand());
        await game.PassResponses();
        Assert.Equal(away, game.State.ObjectLocations[traveler].BattlefieldObjectId);
        AssertAuraTargets(game, gear, "游走");
        await game.Replay();
    }

    private static async Task<(BattlefieldOpening Game, string Gear, string[] Units, string Enemy)> Open(string gear, string unit)
    {
        var roles = gear switch
        {
            Hide => ("UNL-189/219", "UNL-082/219"),
            Portal => ("UNL-201/219", "UNL-119/219"),
            _ => ("UNL-181/219", "UNL-022/219")
        };
        var game = await BattlefieldOpening.Start($"deployment-keyword-{gear}", Stairs, Barracks,
            p1Roles: roles, p1MainCards: [gear, gear, gear, unit, unit, unit],
            p2MainCards: [Rearguard, Rearguard, Rearguard], catalog: await OfficialCardCatalog.LoadRuntimeAsync());
        // Prepare both sides before either player can start scoring for holding.
        for (var round = 0; round < 32 && (Hand("P1", gear).Length == 0 || Hand("P1", unit).Length < 2
            || Hand("P2", Rearguard).Length == 0 || Runes(game, "P1").Length < 8); round++)
            await game.Round();

        var source = Hand("P1", gear).First();
        var units = Hand("P1", unit).Take(2).ToArray();
        Assert.Equal(2, units.Length);
        foreach (var id in units)
            await PlayUnit("P1", id, unit);
        await game.Act("P1", new EndTurnCommand());
        var enemy = Hand("P2", Rearguard).First();
        await PlayUnit("P2", enemy, Rearguard);
        await game.Act("P2", new EndTurnCommand());
        return (game, source, units, enemy);

        string[] Hand(string player, string cardNo) => game.State.PlayerZones[player].Hand
            .Where(id => game.State.CardObjects[id].CardNo == cardNo).ToArray();

        async Task PlayUnit(string player, string id, string cardNo)
        {
            var costs = Runes(game, player).Take(game.State.CardObjects[id].ManaCost)
                .Select(rune => $"TAP_RUNE:{rune.ObjectId}").ToArray();
            await PayAndPlay(game, player, new PlayCardCommand(id, cardNo, [], Destination: "BASE", OptionalCosts: costs));
            await game.PassResponses();
        }
    }

    private static async Task Deploy(BattlefieldOpening game, string gear, string field, string color, int mana, int power)
    {
        var runes = Runes(game, "P1");
        var recycled = runes.Where(rune => rune.Tags.Contains($"COLOR:{color}")).Take(power).ToArray();
        Assert.Equal(power, recycled.Length);
        var taps = runes.Except(recycled).Take(mana).Select(rune => $"TAP_RUNE:{rune.ObjectId}");
        var play = new PlayCardCommand(gear, game.State.CardObjects[gear].CardNo!, [],
            Destination: $"BATTLEFIELD:{field}", OptionalCosts: [..taps, ..recycled.Select(rune => $"RECYCLE_RUNE:{rune.ObjectId}")]);
        Assert.False((await game.Quote("P1", play with { Destination = "BASE" })).CanPay);
        await PayAndPlay(game, "P1", play);
        Assert.Equal(field, game.State.ObjectLocations[gear].BattlefieldObjectId);
    }

    private static async Task PayAndPlay(BattlefieldOpening game, string player, PlayCardCommand play)
    {
        var quote = await game.Quote(player, play);
        Assert.True(quote.CanPay, quote.Message);
        await game.Act(player, play);
    }

    private static CardObjectState[] Runes(BattlefieldOpening game, string player) => game.State.PlayerZones[player].Base
        .Select(id => game.State.CardObjects[id])
        .Where(card => !card.IsExhausted && card.Tags.Contains(CardObjectTags.RuneCard)).ToArray();

    private static IEnumerable<string> ChoiceIds(BattlefieldOpening game) =>
        Assert.Single(Assert.Single(game.PromptFor("P1").Candidates!,
            action => action.Enabled && action.Action == CommandTypes.ChooseCards).SelectionSteps!).Choices.Select(choice => choice.Id);

    private static void AssertAuraTargets(BattlefieldOpening game, string gear, string keyword, params string[] expected)
    {
        var effects = game.State.ContinuousEffects.Where(effect => effect.SourceObjectId == gear
            && effect.Layer == ContinuousEffectLayers.RuleText).ToArray();
        Assert.All(effects, effect => Assert.EndsWith(":" + keyword, effect.EffectId));
        Assert.Equal(expected, effects.Select(effect => effect.TargetObjectId));
    }
}
