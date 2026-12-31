using System.Text.Json;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class StandbyMovementLocationOpeningTests
{
    private const string Wall = "SFD·043/221";
    private const string TideCaller = "OGN·199/298";
    private const string Poro = "OGN·052/298";
    private const string HomeCard = "OGN·276/298";
    private const string AwayCard = "OGN·294/298";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ShieldWallReturnsOnlyUnitsFromOneLegalBattlefield(bool fromStandby)
    {
        var game = await Start($"shield-wall-location-{fromStandby}", Wall, poroCount: 3);
        var home = game.Battlefield("P1", HomeCard);
        var away = game.Battlefield("P2", AwayCard);
        var allies = Hand(game, Poro);
        foreach (var ally in allies)
        {
            await PlayWithQuote(game, new PlayCardCommand(ally, Poro, [], Destination: "BASE"), mana: 2);
            await game.PassResponses();
        }
        var baseAlly = await game.PlayUnitToBase();
        await game.Round();
        await Move(game, allies[0], home);
        await Move(game, allies[1], home);
        await Move(game, allies[2], away);

        var source = Hand(game, Wall).First();
        if (fromStandby)
            await HideAndWait(game, source, Wall, home);

        var choices = PlayRequirement(game, source).GetProperty("targetChoicesByIndex").GetProperty("0")
            .EnumerateArray().Select(choice => choice.GetProperty("id").GetString()).ToArray();
        Assert.Equal((fromStandby ? allies.Take(2) : allies).Order(StringComparer.Ordinal), choices.Order(StringComparer.Ordinal));
        var cast = new PlayCardCommand(source, Wall, [allies[0], allies[1]],
            OptionalCosts: ManaCosts(game, fromStandby ? 0 : 2));
        Assert.False((await game.Quote("P1", cast with { TargetObjectIds = [allies[0], baseAlly] })).IsValid);
        Assert.False((await game.Quote("P1", cast with { TargetObjectIds = [allies[0], allies[2]] })).IsValid);
        if (fromStandby)
            Assert.False((await game.Quote("P1", cast with { TargetObjectIds = [allies[2]] })).IsValid);

        await PlayWithQuote(game, cast, mana: fromStandby ? 0 : 2);
        Assert.Equal(home, game.State.ObjectLocations[allies[0]].BattlefieldObjectId);
        await game.PassResponses();
        Assert.All(allies.Take(2), ally => Assert.Contains(ally, game.State.PlayerZones["P1"].Base));
        Assert.Equal(away, game.State.ObjectLocations[allies[2]].BattlefieldObjectId);
        Assert.Contains(baseAlly, game.State.PlayerZones["P1"].Base);
        await game.Replay();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TideCallerSwapsWithAUnitAtAnotherLocation(bool fromStandby)
    {
        var game = await Start($"tide-caller-location-{fromStandby}", TideCaller, poroCount: 2);
        var field = game.Battlefield("P1", HomeCard);
        var allies = Hand(game, Poro).Take(2).ToArray();
        foreach (var ally in allies)
        {
            await PlayWithQuote(game, new PlayCardCommand(ally, Poro, [], Destination: "BASE"), mana: 2);
            await game.PassResponses();
        }
        await game.Round();
        await Move(game, allies[0], field);

        var source = Hand(game, TideCaller).First();
        if (fromStandby)
            await HideAndWait(game, source, TideCaller, field);
        await PlayWithQuote(game, new PlayCardCommand(source, TideCaller, [], Destination: fromStandby ? "" : "BASE"),
            mana: fromStandby ? 0 : 2);
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        var prompt = Assert.Single(game.PromptFor("P1").Candidates!, candidate =>
            candidate.Enabled && candidate.Action == CommandTypes.ChooseCards);
        var target = fromStandby ? allies[1] : allies[0];
        var destination = fromStandby ? null : field;
        var origin = fromStandby ? field : null;
        Assert.Equal(target, Assert.Single(Assert.Single(prompt.SelectionSteps!).Choices).Id);
        Assert.Equal(origin, game.State.ObjectLocations[source].BattlefieldObjectId);
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, [target]));
        Assert.Equal(origin, game.State.ObjectLocations[source].BattlefieldObjectId);
        await game.PassResponses();
        Assert.Equal(destination, game.State.ObjectLocations[source].BattlefieldObjectId);
        Assert.Equal(origin, game.State.ObjectLocations[target].BattlefieldObjectId);
        await game.Replay();
    }

    [Fact]
    public async Task EdgeOfNightAttachesToAFriendlyUnitAtItsStandbyBattlefield()
    {
        const string edge = "SFD·139/221";
        var (game, source, home, away, allies) = await PrepareStandbyLocations("edge-standby-location", edge);
        var play = new PlayCardCommand(source, edge, []);
        Assert.False((await game.Quote("P1", play with { Destination = $"BATTLEFIELD:{away}" })).IsValid);
        await PlayWithQuote(game, play, mana: 0);

        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Equal("TRIGGER_CONFIRMATION", choice.ChoiceWindow);
        Assert.Equal(1, choice.RequiredCount);
        Assert.Equal(allies[0], Assert.Single(CurrentChoiceIds(game)));
        Assert.Equal(home, game.State.ObjectLocations[source].BattlefieldObjectId);
        Assert.Null(game.State.CardObjects[source].AttachedToObjectId);
        await game.RestoreFromJournal();
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, [allies[0]]));
        Assert.Null(game.State.CardObjects[source].AttachedToObjectId);
        await game.PassResponses();

        Assert.Equal(allies[0], game.State.CardObjects[source].AttachedToObjectId);
        Assert.Equal(home, game.State.ObjectLocations[source].BattlefieldObjectId);
        Assert.Equal(away, game.State.ObjectLocations[allies[1]].BattlefieldObjectId);
        Assert.Equal("BASE", game.State.ObjectLocations[allies[2]].Zone);
        await game.Replay();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WhirlwindWarriorOffersTemporaryEmpowerOnlyAtItsStandbyBattlefield(bool accept)
    {
        const string warrior = "VEN·099";
        var (game, source, home, _, allies) = await PrepareStandbyLocations($"warrior-standby-location-{accept}", warrior);
        await PlayWithQuote(game, new PlayCardCommand(source, warrior, []), mana: 0);
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Equal(0, choice.RequiredCount);
        var targets = CurrentChoiceIds(game);
        Assert.Contains(allies[0], targets);
        Assert.DoesNotContain(allies[1], targets);
        Assert.DoesNotContain(allies[2], targets);
        Assert.Equal(home, game.State.ObjectLocations[source].BattlefieldObjectId);
        Assert.False(game.State.CardObjects[allies[0]].IsEmpowered);

        await game.RestoreFromJournal();
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, accept ? [allies[0]] : []));
        Assert.False(game.State.CardObjects[allies[0]].IsEmpowered);
        await game.PassResponses();
        Assert.Equal(accept, game.State.CardObjects[allies[0]].IsEmpowered);
        Assert.All(allies.Skip(1), ally => Assert.False(game.State.CardObjects[ally].IsEmpowered));

        await game.Act("P1", new EndTurnCommand());
        await game.PassResponses();
        Assert.All(allies, ally => Assert.False(game.State.CardObjects[ally].IsEmpowered));
        await game.Replay();
    }

    private static async Task<(BattlefieldOpening Game, string Source, string Home, string Away, string[] Allies)>
        PrepareStandbyLocations(string room, string card)
    {
        var game = await Start(room, card, poroCount: 3, catalog: await OfficialCardCatalog.LoadRuntimeAsync());
        var home = game.Battlefield("P1", HomeCard);
        var away = game.Battlefield("P2", AwayCard);
        var allies = Hand(game, Poro);
        foreach (var ally in allies)
        {
            await PlayWithQuote(game, new PlayCardCommand(ally, Poro, [], Destination: "BASE"), mana: 2);
            await game.PassResponses();
        }
        await game.Round();
        await Move(game, allies[0], home);
        await Move(game, allies[1], away);
        var source = Hand(game, card).First();
        await HideAndWait(game, source, card, home);
        return (game, source, home, away, allies);
    }

    private static string[] CurrentChoiceIds(BattlefieldOpening game)
    {
        var prompt = Assert.Single(game.PromptFor("P1").Candidates!, candidate =>
            candidate.Enabled && candidate.Action == CommandTypes.ChooseCards);
        return Assert.Single(prompt.SelectionSteps!).Choices.Select(option => option.Id).ToArray();
    }

    private static async Task<BattlefieldOpening> Start(string room, string card, int poroCount,
        OfficialCardCatalog? catalog = null)
    {
        string[] cards = [card, card, card, Poro, Poro, Poro];
        var game = await BattlefieldOpening.Start(room, HomeCard, AwayCard,
            p1Roles: ("OGN·259/298", "OGN·205/298"), p1MainCards: cards, catalog: catalog,
            seed: BattlefieldOpening.EarlyDrawSeed);
        for (var round = 0; round < 33 && (Hand(game, card).Length == 0 || Hand(game, Poro).Length < poroCount
            || ReadyRunes(game).Length < 9); round++)
            await game.Round();
        Assert.NotEmpty(Hand(game, card));
        Assert.True(Hand(game, Poro).Length >= poroCount);
        return game;
    }

    private static string[] Hand(BattlefieldOpening game, string card)
        => game.State.PlayerZones["P1"].Hand.Where(id => game.State.CardObjects[id].CardNo == card).ToArray();

    private static string[] ReadyRunes(BattlefieldOpening game)
        => game.State.PlayerZones["P1"].Base.Where(id => game.State.CardObjects[id] is { IsExhausted: false } rune
            && rune.Tags.Contains(CardObjectTags.RuneCard)).ToArray();

    private static string[] ManaCosts(BattlefieldOpening game, int mana)
        => ReadyRunes(game).Take(mana).Select(id => $"TAP_RUNE:{id}").ToArray();

    private static async Task PlayWithQuote(BattlefieldOpening game, PlayCardCommand play, int mana)
    {
        play = play with { OptionalCosts = ManaCosts(game, mana) };
        var quote = await game.Quote("P1", play);
        Assert.True(quote.CanPay, quote.Message);
        Assert.Equal(mana, quote.Cost!.Mana);
        await game.Act("P1", play);
    }

    private static async Task Move(BattlefieldOpening game, string unit, string field)
    {
        await game.MoveToUncontrolledBattlefield(unit, field);
        await game.PassResponses();
    }

    private static async Task HideAndWait(BattlefieldOpening game, string source, string card, string field)
    {
        await game.Act("P1", new RecycleRuneCommand(ReadyRunes(game)[0]));
        await game.Act("P1", new HideCardCommand(source, card, $"BATTLEFIELD:{field}", ["STANDBY_A"]));
        Assert.True(game.State.CardObjects[source].IsFaceDown);
        await game.Round();
    }

    private static JsonElement PlayRequirement(BattlefieldOpening game, string source)
    {
        var requirements = game.PromptFor("P1").Candidates!
            .Where(candidate => candidate.Enabled && candidate.Action == CommandTypes.PlayCard)
            .SelectMany(candidate => candidate.Metadata?.GetValueOrDefault("sourceRequirements")
                as IEnumerable<IReadOnlyDictionary<string, object?>> ?? []);
        return JsonSerializer.SerializeToElement(Assert.Single(requirements, row => Equals(source, row["sourceObjectId"])),
            new JsonSerializerOptions(JsonSerializerDefaults.Web));
    }
}
