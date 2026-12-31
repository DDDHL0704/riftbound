using System.Text.Json;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Game = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class ActivationHistoryOpeningTests
{
    private const string Ally = "OGN·175/298", Udyr = "OGN·157/298", Rookie = "OGN·136/298";

    [Theory]
    [InlineData("RAD·114/167")]
    [InlineData("RAD·114a/167")]
    public async Task EachRivenPaysOnceAndSeesEachOtherFriendlyExhaustion(string no)
    {
        const string ability = "RAD_114_EXHAUST_FRIENDLY_READY_UNIT";
        var game = await Open(("SFD·185/221", "SFD·148/221"), no, Ally);
        var ally = Hand(game, Ally).First();
        await Play(game, ally, Ally, 3);
        await game.Round();
        var units = Hand(game, no).Take(2).ToArray();
        foreach (var id in units) await Play(game, id, no, 5, RuneTrait.Purple);
        await Use(units[0], ally);
        Assert.True(game.State.CardObjects[ally].IsExhausted);
        Assert.False(game.State.CardObjects[units[0]].IsExhausted);
        Assert.All(units, id => Assert.Equal(6, game.State.CardObjects[id].Power));
        await game.RestoreFromJournal();
        Assert.Contains(ability, Prompt(game));
        await Use(units[1], units[0]);
        Assert.True(game.State.CardObjects[units[0]].IsExhausted);
        Assert.False(game.State.CardObjects[units[1]].IsExhausted);
        Assert.Equal(6, game.State.CardObjects[units[0]].Power);
        Assert.Equal(7, game.State.CardObjects[units[1]].Power);
        Assert.DoesNotContain(ability, Prompt(game));
        await game.Round();
        Assert.All(units, id => Assert.Equal(5, game.State.CardObjects[id].Power));
        await Use(units[0], ally);
        await game.Replay();

        async Task Use(string source, string cost)
        {
            await game.Act("P1", new ActivateAbilityCommand(source, ability, [source],
                OptionalCosts: ["EXHAUST_FRIENDLY_UNIT:" + cost]));
            await game.PassResponses();
        }
    }

    [Theory]
    [InlineData("CONSUME_BOON_ROAM_SELF", "CONSUME_BOON_READY_SELF")]
    [InlineData("CONSUME_BOON_READY_SELF", "CONSUME_BOON_ROAM_SELF")]
    public async Task ANewBoonCanPayForTheOtherModeWithoutRefreshingTheFirst(string first, string second)
    {
        var game = await Open(("OGN·257/298", "OGN·078/298"), Rookie, Udyr);
        var unit = Hand(game, Udyr).First();
        await Play(game, unit, Udyr, 6, RuneTrait.Orange);
        foreach (var mode in new[] { first, second })
        {
            await Play(game, Hand(game, Rookie).First(), Rookie, 2, target: unit);
            Assert.Equal(1, game.State.CardObjects[unit].BoonCount);
            Assert.Contains(mode, Prompt(game));
            if (mode == second)
            {
                await game.RestoreFromJournal();
                Assert.DoesNotContain(first, Prompt(game));
            }
            await game.Act("P1", new ActivateAbilityCommand(unit, mode, []));
            Assert.Equal(0, game.State.CardObjects[unit].BoonCount);
            await game.PassResponses();
        }
        Assert.False(game.State.CardObjects[unit].IsExhausted);
        Assert.Contains("ROAM", game.State.CardObjects[unit].UntilEndOfTurnEffects);
        await game.Round();
        Assert.DoesNotContain("ROAM", game.State.CardObjects[unit].UntilEndOfTurnEffects);
        Assert.DoesNotContain(game.State.UntilEndOfTurnEffects, e => e.StartsWith("PRINTED_ACTIVATION_USED:", StringComparison.Ordinal));
        await game.Replay();
    }

    private static string Prompt(Game game) => JsonSerializer.Serialize(game.PromptFor("P1"));
    private static IEnumerable<string> Hand(Game game, string no) =>
        game.State.PlayerZones["P1"].Hand.Where(id => game.State.CardObjects[id].CardNo == no);
    private static CardObjectState[] Runes(Game game) => game.State.PlayerZones["P1"].Base
        .Select(id => game.State.CardObjects[id]).Where(c => !c.IsExhausted && c.Tags.Contains(CardObjectTags.RuneCard)).ToArray();

    private static async Task<Game> Open((string Legend, string Champion) roles, string pair, string single)
    {
        var game = await Game.Start("activation-history", "OGN·276/298", "OGN·294/298", p1Roles: roles,
            p1MainCards: [pair, pair, pair, single, single, single], catalog: await OfficialCardCatalog.LoadRuntimeAsync(),
            seed: Game.EarlyPairsSeed);
        for (var turn = 0; turn < 34; turn++)
        {
            if (Runes(game).Length == 12 && Hand(game, pair).Count() >= 2 && Hand(game, single).Any()) return game;
            await game.Round();
        }
        throw new InvalidOperationException("Required units were not drawn.");
    }

    private static async Task Play(Game game, string id, string no, int mana, string? trait = null, string? target = null)
    {
        var runes = Runes(game);
        var costs = runes.Take(mana).Select(r => $"TAP_RUNE:{r.ObjectId}").ToList();
        if (trait is not null) costs.Add("RECYCLE_RUNE:" + runes.First(r => r.Tags.Contains($"COLOR:{trait}")).ObjectId);
        await game.Act("P1", new PlayCardCommand(id, no, [], Destination: "BASE", OptionalCosts: costs));
        if (target is not null)
        {
            var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
            Assert.Contains(target, choice.LegalObjectIds);
            await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, [target]));
        }
        await game.PassResponses();
    }
}
