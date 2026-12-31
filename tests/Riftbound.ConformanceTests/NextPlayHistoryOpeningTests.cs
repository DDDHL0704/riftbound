using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Game = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class NextPlayHistoryOpeningTests
{
    private const string Study = "OGN·083/298", Sentinel = "OGN·096/298", Disc = "OGN·021/298", Gate = "SFD·078/221";

    [Theory]
    [InlineData("RAD·139/167", true)]
    [InlineData("RAD·168/167", false)]
    [InlineData("RAD·168*/167", true)]
    public async Task OneSpellCanDrawFourWithoutConsumingTheNextUnitAndOnlyThatUnitDiesAtEnd(string legendNo, bool echo)
    {
        var game = await Game.Start("separate-next-plays", "OGN·276/298", "OGN·294/298",
            p1Roles: (legendNo, "RAD·021/167"), catalog: await OfficialCardCatalog.LoadRuntimeAsync(),
            p1MainCards: [Sentinel, Sentinel, Study, Disc, Gate, Disc, Gate, Disc, Gate], seed: Game.EarlyDrawSeed);
        IEnumerable<string> Hand(string card) => game.State.PlayerZones["P1"].Hand
            .Where(id => game.State.CardObjects[id].CardNo == card);
        IEnumerable<string> Ready() => game.State.PlayerZones["P1"].Base.Where(id =>
            !game.State.CardObjects[id].IsExhausted && game.State.CardObjects[id].Tags.Contains(CardObjectTags.RuneCard));
        string[] Pay(int mana) => Ready().Take(mana).Select(id => $"TAP_RUNE:{id}").ToArray();
        for (var i = 0; i < 30 && (Ready().Count() < 12 || !Hand(Disc).Any() || !Hand(Gate).Any()
            || !Hand(Study).Any() || Hand(Sentinel).Count() < 2); i++) await game.Round();

        var legend = Assert.Single(game.State.PlayerZones["P1"].LegendZone);
        var disc = Hand(Disc).First();
        var gate = Hand(Gate).First();
        await game.Act("P1", new ActivateAbilityCommand(legend, "EMPOWER:0:0", [], Pay(1)));
        await game.PassResponses();
        Assert.True(game.State.CardObjects[legend].IsEmpowered);
        var red = Ready().First(id => game.State.CardObjects[id].Tags.Contains($"COLOR:{RuneTrait.Red}"));
        await game.Act("P1", new RecycleRuneCommand(red));
        await game.Act("P1", new PlayCardCommand(disc, Disc, [], Destination: "BASE", OptionalCosts: Pay(2)));
        await game.Act("P1", new PlayCardCommand(gate, Gate, [], Destination: "BASE", OptionalCosts: Pay(3)));
        await game.Round();

        await game.Act("P1", new LegendActCommand(legend, LegendActionAbilityCatalog.TimeAssassinLegendAbilityId, [], []));
        await game.PassResponses();
        await game.Act("P1", new ActivateAbilityCommand(gate, P4ActivatedAbilityCatalog.NextSpellEchoAbilityId,
            [], ["RECYCLE_RUNE:" + Ready().First()]));
        await game.PassResponses();
        await game.RestoreFromJournal();
        var spell = Hand(Study).First();
        var command = new PlayCardCommand(spell, Study, [], OptionalCosts: echo ? ["ECHO"] : [],
            RepeatChoices: echo ? [new("", [])] : []);
        var quote = await game.Quote("P1", command);
        Assert.True(quote.IsValid, quote.Message);
        Assert.Equal(echo ? 8 : 4, Assert.IsType<PlayCostBreakdownDto>(quote.Cost).Mana);
        await game.Act("P1", command with { OptionalCosts = [.. (command.OptionalCosts ?? []), .. Pay(echo ? 8 : 4)] });
        await game.PassResponses();
        Assert.Equal(echo ? 5 : 3, game.State.DrawLedger.Counts["P1"]);
        Assert.Equal(spell, Assert.Single(game.State.CardPlays.Finalized).Source.ObjectId);
        Assert.Equal(spell, Assert.Single(game.State.CardPlays.Resolved).Source.ObjectId);
        Assert.DoesNotContain(game.State.UntilEndOfTurnEffects, effect => EchoCostRules.IsGrant(effect, "P1"));

        await game.Act("P1", new ActivateAbilityCommand(disc, "SUN_DISC_NEXT_UNIT_READY", []));
        await game.PassResponses();
        var units = Hand(Sentinel).Take(2).ToArray();
        for (var i = 0; i < units.Length; i++)
        {
            var play = new PlayCardCommand(units[i], Sentinel, [], Destination: "BASE");
            var price = await game.Quote("P1", play);
            Assert.True(price.IsValid, price.Message);
            Assert.Equal(2 * i, Assert.IsType<PlayCostBreakdownDto>(price.Cost).Mana);
            await game.Act("P1", play with { OptionalCosts = Pay(2 * i) });
            Assert.Equal(i == 1, game.State.CardObjects[units[i]].IsExhausted);
        }
        await game.RestoreFromJournal();
        var before = game.State.PlayerZones["P1"].Hand.Count;
        await game.Act("P1", new EndTurnCommand());
        Assert.Equal(units[0], Assert.Single(game.State.StackItems).SourceObjectId);
        await game.PassResponses();
        Assert.Contains(units[0], game.State.PlayerZones["P1"].Graveyard);
        Assert.Contains(units[1], game.State.PlayerZones["P1"].Base);
        Assert.Equal(before + 1, game.State.PlayerZones["P1"].Hand.Count);
        await game.Replay();
    }
}
