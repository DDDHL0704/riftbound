using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Game = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class DiscardHistoryOpeningTests
{
    private const string Soul = "OGN·019/298", Ram = "SFD·012/221", Grenade = "OGN·006/298", One = "OGN·003/298";

    [Fact]
    public async Task RewindTimelineDiscardsThenDrawsStartingWithTheSecondSeatOnItsTurn()
    {
        const string rewind = "OGN·201/298";
        var game = await Game.Start("rewind-order", "OGN·297/298", "OGN·294/298",
            p2Roles: ("OGN·263/298", "OGN·121/298"), p2MainCards: [rewind, rewind, rewind],
            seed: Game.EarlyPairsSeed);
        await game.Act("P1", new EndTurnCommand());
        IEnumerable<string> Sources() => game.State.PlayerZones["P2"].Hand.Where(id => game.State.CardObjects[id].CardNo == rewind);
        CardObjectState[] Runes() => game.State.PlayerZones["P2"].Base.Select(id => game.State.CardObjects[id])
            .Where(c => !c.IsExhausted && c.Tags.Contains(CardObjectTags.RuneCard)).ToArray();
        bool Purple(CardObjectState c) => c.Tags.Contains("COLOR:purple", StringComparer.OrdinalIgnoreCase);
        for (var turn = 1; turn < 6 && (!Sources().Any() || Runes().Length < 4 || !Runes().Any(Purple)); turn++)
        {
            await game.Act("P2", new EndTurnCommand());
            await game.Act("P1", new EndTurnCommand());
        }

        var runes = Runes();
        var power = runes.First(Purple);
        var taps = runes.Where(r => r != power).Take(3).Select(r => "TAP_RUNE:" + r.ObjectId);
        await game.Act("P2", new PlayCardCommand(Sources().First(), rewind, [],
            OptionalCosts: [.. taps, "RECYCLE_RUNE:" + power.ObjectId]));
        await game.RestoreFromJournal();
        var start = game.Events.Count();
        await game.PassResponses();
        var actions = game.Events.Skip(start).Where(e => e.Kind is "CARDS_DISCARDED" or "CARD_DRAWN");
        Assert.Equal(new[] { ("CARDS_DISCARDED", "P2"), ("CARDS_DISCARDED", "P1"), ("CARD_DRAWN", "P2"), ("CARD_DRAWN", "P1") },
            actions.Select(e => (e.Kind, (string)e.Payload["playerId"]!)));
        Assert.All(game.State.PlayerZones.Values, zones => Assert.Equal(4, zones.Hand.Count));
        await game.Replay();
    }

    [Theory]
    [InlineData("OGN·202/298", One, false)]
    [InlineData("OGN·202a/298", One, true)]
    [InlineData("ARC-005/006", "OGN·030/298", false)]
    [InlineData("OGN·202/298", "OGN·030a/298", true)]
    [InlineData("ARC-005/006", "VEN·168", true)]
    public async Task ActualBatchReadiesJinxOnceWhileOnlyAReplacementDiscountsRamAgain(
        string observer, string source, bool replace)
    {
        var cards = new[] { Soul, Ram, Grenade, source };
        var game = await Game.Start("discard-history", "OGN·276/298", "OGN·294/298",
            p1Roles: ("OGN·251/298", observer), p1MainCards: cards.SelectMany(n => Enumerable.Repeat(n, 3)).ToArray(),
            catalog: await OfficialCardCatalog.LoadRuntimeAsync(),
            seed: Game.EarlyPairsSeed);

        IEnumerable<string> Hand(string no) =>
            game.State.PlayerZones["P1"].Hand.Where(id => game.State.CardObjects[id].CardNo == no);
        CardObjectState[] Ready() => game.State.PlayerZones["P1"].Base.Select(id => game.State.CardObjects[id])
            .Where(c => !c.IsExhausted && c.Tags.Contains(CardObjectTags.RuneCard)).ToArray();
        // Jinx checks hand size during the beginning phase, before the regular draw.
        await game.PassResponses();
        for (var turn = 0; turn < 34 && (Ready().Length < 12 || cards.Any(no => !Hand(no).Any())); turn++)
        {
            await game.Round();
            await game.PassResponses();
        }

        var soul = Hand(Soul).First();
        var ram = Hand(Ram).First();
        var grenade = Hand(Grenade).First();
        var jinx = Assert.Single(game.State.PlayerZones["P1"].ChampionZone);
        await Play(soul, Soul);
        await game.PassResponses();
        await game.Round();
        await game.PassResponses();
        await CheckRam(5);
        await Play(jinx, observer);
        await game.PassResponses();
        await CheckRam(4);
        Assert.True(game.State.CardObjects[jinx].IsExhausted);
        CheckDiscard(false);

        await Play(Hand(source).First(), source);
        while (game.State.PriorityPlayerId is { } priority)
            await game.Act(priority, new PassPriorityCommand());
        var selected = new List<string> { grenade };
        if (source != One)
            selected.Add(game.State.PlayerZones["P1"].Hand.First(id => id != ram && game.State.CardObjects[id].CardNo != Grenade));
        foreach (var id in selected)
            await game.Act("P1", SpellResolutionRegressionTests.DiscardChoice(game.State, id));
        var replacement = Assert.IsType<RuleChoiceContinuation>(game.State.PendingRuleChoice).Request;
        Assert.Equal("FLAME_CHOMPERS_DISCARD_REPLACEMENT", replacement.Kind);
        await game.RestoreFromJournal();
        var payment = replace ? replacement.Options.First(o => o.Id.StartsWith("PAY_RED:", StringComparison.Ordinal)).Id : "DECLINE";
        await game.Act("P1", new PayCostCommand(replacement.Id, "RULE_REPLACEMENT", [payment]));
        if (game.State.PendingRuleChoice is { Request.Kind: "TOKEN_PLAY_LOCATION" } placement)
            await game.Act("P1", new PayCostCommand(placement.Request.Id, "RULE_REPLACEMENT", ["BASE"]));
        await game.PassResponses();

        // CN 423: replacing one card in a pair still leaves a single discard event.
        // The replaced card counts toward CN 420.4.b even though it never reached the graveyard.
        var actual = selected.Where(id => !replace || id != grenade).ToArray();
        Assert.Equal(actual.Order(), game.State.PlayerZones["P1"].Graveyard.Order());
        Assert.Equal(replace, game.State.PlayerZones["P1"].Base.Contains(grenade));
        Assert.Equal(actual.Length == 0, game.State.CardObjects[jinx].IsExhausted);
        Assert.Equal(actual.Length == 0 ? 5 : 6, game.State.CardObjects[jinx].Power);
        CheckDiscard(actual.Length != 0);
        Assert.Equal(replace ? 3 : 2, game.State.CardPlays.Finalized.Count);
        await CheckRam(replace ? 2 : 3);
        await game.Round();
        await game.PassResponses();
        await game.RestoreFromJournal();
        CheckDiscard(false);
        Assert.Equal(5, game.State.CardObjects[jinx].Power);
        await CheckRam(5);
        await game.Replay();

        void CheckDiscard(bool enabled)
        {
            var tags = game.State.CardObjects[soul].Tags;
            Assert.Equal(enabled, tags.Contains(CardCombatKeywordNames.Roam));
            Assert.Equal(enabled, tags.Contains(CardCombatKeywordNames.Assault));
        }

        async Task CheckRam(int expected)
        {
            var quote = await game.Quote("P1", new PlayCardCommand(ram, Ram, [], Destination: "BASE"));
            Assert.True(quote.IsValid, quote.Message);
            Assert.Equal(expected, Assert.IsType<PlayCostBreakdownDto>(quote.Cost).Mana);
        }

        async Task Play(string id, string no)
        {
            var play = new PlayCardCommand(id, no, [], Destination: "BASE");
            var quote = await game.Quote("P1", play);
            Assert.True(quote.IsValid, quote.Message);
            var cost = Assert.IsType<PlayCostBreakdownDto>(quote.Cost);
            var runes = Ready();
            var recycle = cost.PowerByTrait.SelectMany(pair => runes.Where(r =>
                r.Tags.Contains($"COLOR:{pair.Key}", StringComparer.OrdinalIgnoreCase)).Take(pair.Value)).ToArray();
            var taps = runes.Except(recycle).Take(cost.Mana).Select(r => $"TAP_RUNE:{r.ObjectId}");
            await game.Act("P1", play with { OptionalCosts = [.. taps, .. recycle.Select(r => $"RECYCLE_RUNE:{r.ObjectId}")] });
        }
    }
}
