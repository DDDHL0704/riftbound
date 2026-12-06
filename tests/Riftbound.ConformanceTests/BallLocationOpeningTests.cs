using System.Text.Json;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class BallLocationOpeningTests
{
    private const string Ball = "RAD·146/167";
    private const string EnemyUnit = "OGN·018/298";
    private const string Home = "OGN·276/298";
    private const string Away = "OGN·297/298";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BallDamagesOnlyEnemiesAtTheBattlefieldWhereItDeploysOrMoves(bool move)
    {
        var game = await BattlefieldOpening.Start($"ball-location-opening-{move}", Home, Away,
            p1Roles: ("RAD·145/167", "RAD·042/167"), p1MainCards: [Ball, Ball, Ball],
            p2MainCards: [EnemyUnit, EnemyUnit, EnemyUnit], catalog: await OfficialCardCatalog.LoadRuntimeAsync());
        for (var round = 0; round < 35 && (InHand("P1", Ball).Length == 0 || InHand("P2", EnemyUnit).Length < 3
            || Runes("P1").Length < 6 || Runes("P2").Length < 9); round++)
            await game.Round();

        var home = game.Battlefield("P1", Home);
        var away = game.Battlefield("P2", Away);
        var ball = InHand("P1", Ball).First();
        var enemies = InHand("P2", EnemyUnit);
        Assert.Equal(3, enemies.Length);
        await game.Act("P1", new EndTurnCommand());
        foreach (var enemy in enemies)
        {
            await Play("P2", enemy, EnemyUnit, "BASE", 3);
            await game.PassResponses();
        }
        await game.Act("P2", new EndTurnCommand());
        await game.Act("P1", new EndTurnCommand());
        await game.MoveToUncontrolledBattlefield(enemies[0], away, "P2");
        await game.PassResponses();
        await game.Act("P2", new MoveUnitCommand(enemies[1], "BASE", $"BATTLEFIELD:{away}"));
        await game.Act("P2", new EndTurnCommand());

        var deployField = move ? home : away;
        await Play("P1", ball, Ball, $"BATTLEFIELD:{deployField}", 5, Runes("P1").Last());
        Assert.Equal(new ObjectLocationState("P1", "BATTLEFIELD", deployField), game.State.ObjectLocations[ball]);
        if (move)
        {
            var handSize = game.State.PlayerZones["P1"].Hand.Count;
            await ChooseMode("DRAW");
            Assert.Equal(handSize, game.State.PlayerZones["P1"].Hand.Count);
            await game.PassResponses();
            Assert.Equal(handSize + 1, game.State.PlayerZones["P1"].Hand.Count);
            await game.Round();

            var animate = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
            Assert.Equal(Assert.Single(game.State.PlayerZones["P1"].LegendZone), animate.SourceObjectId);
            await game.Act("P1", new ChooseCardsCommand(animate.ChoiceId, animate.ChoiceWindow, [ball]));
            var payment = Assert.IsType<PendingPaymentState>(game.State.PendingPayment);
            Assert.Equal(1, payment.ManaCost);
            await game.Act("P1", new TapRuneCommand(Runes("P1").First()));
            await game.Act("P1", new PayCostCommand(payment.PaymentId, payment.PaymentWindow, ["PAY"]));
            await game.PassResponses();
            Assert.NotNull(game.State.CardObjects[ball].LegendEquipmentUnit);

            // Becoming a unit on the open field starts a spell duel before normal movement is available.
            while (game.State.FocusPlayerId is { } focus)
                await game.Act(focus, new PassFocusCommand());
            await game.PassResponses();
            Assert.Equal("P1", game.State.BattlefieldStates[home].ControllerId);

            await game.Act("P1", new MoveUnitCommand(ball, $"BATTLEFIELD:{home}", $"BATTLEFIELD:{away}", ["ROAM"]));
        }

        Assert.Equal(away, game.State.ObjectLocations[ball].BattlefieldObjectId);
        var beforeDamage = game.Events.Count();
        await ChooseMode("DAMAGE");
        Assert.All(enemies, enemy => Assert.Equal(0, game.State.CardObjects[enemy].Damage));
        Assert.NotNull(game.State.PriorityPlayerId);
        await game.RestoreFromJournal();
        await game.PassResponses();

        var damage = game.Events.Skip(beforeDamage).Where(evt => evt.Kind == "DAMAGE_APPLIED").ToArray();
        Assert.Equal(enemies.Take(2).Order(StringComparer.Ordinal),
            damage.Select(evt => Assert.IsType<string>(evt.Payload["targetObjectId"])).Order(StringComparer.Ordinal));
        Assert.All(damage, evt => Assert.Equal(2, Assert.IsType<int>(evt.Payload["damage"])));
        Assert.Contains(enemies[2], game.State.PlayerZones["P2"].Base);
        Assert.Equal(0, game.State.CardObjects[enemies[2]].Damage);
        await game.Replay();

        string[] InHand(string player, string cardNo) => game.State.PlayerZones[player].Hand
            .Where(id => game.State.CardObjects[id].CardNo == cardNo).ToArray();

        string[] Runes(string player) => game.State.PlayerZones[player].Base.Where(id =>
            game.State.CardObjects[id] is { IsExhausted: false } card && card.Tags.Contains(CardObjectTags.RuneCard)).ToArray();

        async Task Play(string player, string source, string cardNo, string destination, int mana, string? recycle = null)
        {
            var taps = Runes(player).Where(id => id != recycle).Take(mana).Select(id => $"TAP_RUNE:{id}");
            string[] costs = recycle is null ? [.. taps] : [.. taps, $"RECYCLE_RUNE:{recycle}"];
            var play = new PlayCardCommand(source, cardNo, [], Destination: destination, OptionalCosts: costs);
            var quote = await game.Quote(player, play);
            Assert.True(quote.CanPay, quote.Message);
            await game.Act(player, play);
        }

        async Task ChooseMode(string mode)
        {
            Assert.Null(game.State.PriorityPlayerId);
            var candidate = Assert.Single(game.PromptFor("P1").Candidates!,
                row => row.Enabled && row.Action == CommandTypes.ChooseCards);
            var metadata = JsonSerializer.SerializeToElement(candidate.Metadata, JsonSerializerOptions.Web);
            Assert.Equal(ball, metadata.GetProperty("sourceObjectId").GetString());
            var window = metadata.GetProperty("choiceWindow").GetString()!;
            Assert.Equal("UNIT_EVENT_MODE_CONFIRMATION", window);
            Assert.Equal(new[] { "DRAW", "DAMAGE" }, metadata.GetProperty("cardChoices").EnumerateArray()
                .Select(choice => choice.GetProperty("id").GetString()).ToArray());
            Assert.DoesNotContain(CommandTypes.ChooseCards, game.PromptFor("P2").EnabledActions());
            await game.Act("P1", new ChooseCardsCommand(metadata.GetProperty("choiceId").GetString()!, window, [mode]));
        }
    }
}
