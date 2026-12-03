using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class ReturnToBaseLocationOpeningTests
{
    private const string Raider = "OGN·191/298";
    private const string BattleOrFlight = "OGN·168/298";

    [Fact]
    public async Task SirenOnlyOffersFriendlyBattlefieldUnitsAndMovesTheSelectedUnitToBase()
    {
        const string siren = "OGN·184/298", poro = "OGN·052/298";
        const string homeField = "OGN·276/298", enemyField = "OGN·294/298";
        var game = await BattlefieldOpening.Start("siren-return-to-base-opening", homeField, enemyField,
            p1Roles: ("OGN·259/298", "OGN·205/298"), p1MainCards: [siren, siren, siren, poro, poro, poro]);
        var home = game.Battlefield("P1", homeField);
        var away = game.Battlefield("P2", enemyField);
        await game.Act("P1", new EndTurnCommand());
        var enemy = await game.PlayUnitToBase("P2");
        await game.Act("P2", new EndTurnCommand());

        for (var round = 0; round < 33 && (Hand(siren).Length == 0 || Hand(poro).Length < 2 || ReadyRunes().Length < 6); round++)
            await game.Round();

        var source = Assert.Single(Hand(siren).Take(1));
        var allies = Hand(poro);
        Assert.True(allies.Length >= 2);
        await Play(source, siren);
        await Play(allies[0], poro);
        await Play(allies[1], poro);
        await game.Act("P1", new EndTurnCommand());
        await game.MoveToUncontrolledBattlefield(enemy, away, "P2");
        await game.PassResponses();
        await game.Act("P2", new EndTurnCommand());
        await game.MoveToUncontrolledBattlefield(allies[0], home);
        await game.PassResponses();
        await game.Act("P1", new TapRuneCommand(ReadyRunes()[0]));

        var requirements = (game.PromptFor("P1").Candidates ?? [])
            .Where(candidate => candidate.Enabled && candidate.Action == CommandTypes.ActivateAbility)
            .SelectMany(candidate => candidate.Metadata?.GetValueOrDefault("sourceRequirements")
                as IEnumerable<IReadOnlyDictionary<string, object?>> ?? []);
        var requirement = Assert.Single(requirements, row => Equals(source, row["sourceObjectId"]));
        Assert.Equal(1, Assert.IsType<int>(requirement["manaCost"]));
        var byIndex = JsonSerializer.SerializeToElement(requirement["targetChoicesByIndex"], new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var target = Assert.Single(byIndex.GetProperty("0").EnumerateArray()).GetProperty("id").GetString();
        Assert.Equal(allies[0], target);
        var mana = game.State.RunePools["P1"].Mana;
        var ability = Assert.IsType<string>(requirement["abilityId"]);
        await game.Act("P1", new ActivateAbilityCommand(source, ability, [allies[0]]));
        Assert.Equal(mana - 1, game.State.RunePools["P1"].Mana);
        Assert.True(game.State.CardObjects[source].IsExhausted);
        Assert.Equal(home, game.State.ObjectLocations[allies[0]].BattlefieldObjectId);
        await game.PassResponses();
        Assert.All(allies.Take(2), ally => Assert.Contains(ally, game.State.PlayerZones["P1"].Base));
        Assert.True(game.State.CardObjects[allies[0]].IsExhausted);
        Assert.Equal(away, game.State.ObjectLocations[enemy].BattlefieldObjectId);
        await game.Replay();

        string[] Hand(string card) => game.State.PlayerZones["P1"].Hand.Where(id => game.State.CardObjects[id].CardNo == card).ToArray();

        string[] ReadyRunes() => game.State.PlayerZones["P1"].Base.Where(id =>
            !game.State.CardObjects[id].IsExhausted && game.State.CardObjects[id].Tags.Contains(CardObjectTags.RuneCard)).ToArray();

        async Task Play(string id, string card)
        {
            var taps = ReadyRunes().Take(2).Select(rune => $"TAP_RUNE:{rune}").ToArray();
            var play = new PlayCardCommand(id, card, [], OptionalCosts: taps, Destination: "BASE");
            var quote = await game.Quote("P1", play);
            Assert.True(quote.CanPay, quote.Message);
            await game.Act("P1", play);
            await game.PassResponses();
        }
    }

    [Theory]
    [InlineData(Raider, false)]
    [InlineData(Raider, true)]
    [InlineData(BattleOrFlight, false)]
    public async Task TheEffectMovesAnEnemyFromItsBattlefieldToItsOwnBase(string card, bool enterAtBattlefield)
    {
        const string poro = "OGN·052/298", homeField = "OGN·276/298", enemyField = "OGN·294/298";
        var isRaider = card == Raider;
        var mana = isRaider ? 5 : 2;
        var game = await BattlefieldOpening.Start($"return-to-base-{card}-{enterAtBattlefield}",
            homeField, enemyField, p1Roles: ("OGN·259/298", "OGN·205/298"),
            p1MainCards: [card, card, card, poro, poro, poro]);
        var home = game.Battlefield("P1", homeField);
        var away = game.Battlefield("P2", enemyField);
        await game.Act("P1", new EndTurnCommand());
        var enemy = await game.PlayUnitToBase("P2");
        await game.Act("P2", new EndTurnCommand());

        for (var round = 0; round < 33 && (Hand(card) is null || Hand(poro) is null || ReadyRunes().Length < 5); round++)
            await game.Round();

        var friend = Assert.IsType<string>(Hand(poro));
        var allyPlay = new PlayCardCommand(friend, poro, [], OptionalCosts: Taps(2), Destination: "BASE");
        var allyQuote = await game.Quote("P1", allyPlay);
        Assert.True(allyQuote.CanPay, allyQuote.Message);
        await game.Act("P1", allyPlay);
        await game.PassResponses();
        await game.Act("P1", new EndTurnCommand());
        await game.MoveToUncontrolledBattlefield(enemy, away, "P2");
        await game.PassResponses();
        await game.Act("P2", new EndTurnCommand());

        if (enterAtBattlefield)
        {
            await game.MoveToUncontrolledBattlefield(friend, home);
            await game.PassResponses();
        }

        var source = Assert.IsType<string>(Hand(card));
        var destination = enterAtBattlefield ? $"BATTLEFIELD:{home}" : "BASE";
        var play = isRaider
            ? new PlayCardCommand(source, card, [], OptionalCosts: Taps(mana), Destination: destination)
            : new PlayCardCommand(source, card, [enemy], OptionalCosts: Taps(mana));
        if (!isRaider)
            Assert.False((await game.Quote("P1", play with { TargetObjectIds = [friend] })).CanPay);

        var quote = await game.Quote("P1", play);
        Assert.True(quote.CanPay, quote.Message);
        await game.Act("P1", play);
        if (isRaider)
        {
            Assert.Equal(enterAtBattlefield ? home : null, game.State.ObjectLocations[source].BattlefieldObjectId);
            var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
            Assert.Equal(source, choice.SourceObjectId);
            var action = Assert.Single(game.PromptFor("P1").Candidates!,
                candidate => candidate.Enabled && candidate.Action == CommandTypes.ChooseCards);
            var targets = Assert.Single(action.SelectionSteps!).Choices.Select(option => option.Id);
            Assert.Contains(enemy, targets);
            Assert.Equal(enterAtBattlefield, targets.Contains(friend));
            await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, [enemy]));
        }

        Assert.Equal(away, game.State.ObjectLocations[enemy].BattlefieldObjectId);
        await game.PassResponses();
        Assert.Contains(enemy, game.State.PlayerZones["P2"].Base);
        Assert.Equal("P2", game.State.CardObjects[enemy].ControllerId);
        Assert.Contains(game.Events, evt => evt.Kind == "UNIT_MOVED_TO_BASE"
            && Equals(enemy, evt.Payload.GetValueOrDefault("targetObjectId")));
        await game.Replay();

        string? Hand(string cardNo) => game.State.PlayerZones["P1"].Hand
            .FirstOrDefault(id => game.State.CardObjects[id].CardNo == cardNo);

        string[] ReadyRunes() => game.State.PlayerZones["P1"].Base.Where(id =>
            !game.State.CardObjects[id].IsExhausted && game.State.CardObjects[id].Tags.Contains(CardObjectTags.RuneCard)).ToArray();

        string[] Taps(int count) => ReadyRunes().Take(count).Select(id => $"TAP_RUNE:{id}").ToArray();
    }
}
