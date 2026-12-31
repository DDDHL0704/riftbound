using System.Text.Json;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Game = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class DiscountHistoryOpeningTests
{
    private const string Anomaly = "SFD·083/221", Seal = "OGN·120/298";

    [Theory]
    [InlineData("RAD·068/167", "SFD·143/221", 1, false)]
    [InlineData("RAD·068a/167", "SFD·143a/221", 2, true)]
    public async Task DecliningPreservesEachDiscountAndOnlyActualPaymentsCountForSivir(
        string orianna, string sivir, int copies, bool fullPriceFirst)
    {
        var cards = new[] { orianna, sivir, Anomaly, Seal };
        // Two copies of playsets one, three and four in the first ten draws.
        var game = await Game.Start("paid-power-discounts", "OGN·276/298", "OGN·294/298",
            p1Roles: ("OGN·263/298", "OGN·121/298"),
            p1MainCards: cards.SelectMany(n => Enumerable.Repeat(n, 3)).ToArray(),
            catalog: await OfficialCardCatalog.LoadRuntimeAsync(),
            seed: 42136);

        IEnumerable<string> Hand(string no) =>
            game.State.PlayerZones["P1"].Hand.Where(id => game.State.CardObjects[id].CardNo == no);
        CardObjectState[] Ready() => game.State.PlayerZones["P1"].Base.Select(id => game.State.CardObjects[id])
            .Where(c => !c.IsExhausted && c.Tags.Contains(CardObjectTags.RuneCard)).ToArray();
        for (var turn = 0; turn < 35 && (Ready().Length < 12 || Hand(orianna).Count() < copies || !Hand(sivir).Any()
            || Hand(Anomaly).Count() < copies || Hand(Seal).Count() < 2); turn++)
            await game.Round();

        var units = Hand(orianna).Take(copies).ToArray();
        Assert.Equal(copies, units.Length);
        foreach (var unit in units) await Play(unit, orianna, 5, 0);
        await game.Round();
        Assert.Empty(Discounts());
        var field = game.Battlefield("P1", "OGN·276/298");
        await game.MoveToUncontrolledBattlefield(units[0], field);
        if (copies == 2)
            await game.Act("P1", new MoveUnitCommand(units[1], "BASE", $"BATTLEFIELD:{field}"));

        var observer = Hand(sivir).First();
        await Play(observer, sivir, 4, 1);
        CheckPower(1);
        Assert.Equal(copies, Discounts().Length);
        if (fullPriceFirst)
        {
            await Play(Hand(Seal).First(), Seal, 0, 1);
            CheckPower(2);
            Assert.Equal(copies, Discounts().Length);
        }

        for (var left = copies; left > 0; left--)
        {
            var choice = Discounts().First();
            await Play(Hand(Anomaly).First(), Anomaly, 2, 0, choice);
            await game.RestoreFromJournal();
            CheckPower(fullPriceFirst ? 2 : 1);
            var remaining = Discounts();
            Assert.Equal(left - 1, remaining.Length);
            Assert.DoesNotContain(choice, remaining);
        }
        if (!fullPriceFirst)
        {
            await Play(Hand(Seal).First(), Seal, 0, 1);
            CheckPower(2);
        }
        await game.Round();
        CheckPower(0);
        Assert.Equal(copies, Discounts().Length);
        await game.Replay();

        void CheckPower(int expected)
        {
            Assert.Equal(expected, game.State.RunePools["P1"].PaidPowerThisTurn);
            Assert.Equal(0, game.State.RunePools["P2"].PaidPowerThisTurn);
            Assert.Equal(expected >= 2, game.State.CardObjects[observer].Tags.Contains(CardCombatKeywordNames.Roam));
        }

        string[] Discounts()
        {
            var seal = Hand(Seal).First();
            var prompt = JsonSerializer.SerializeToElement(game.PromptFor("P1"), new JsonSerializerOptions(JsonSerializerDefaults.Web));
            return prompt.GetProperty("candidates").EnumerateArray().Where(c => c.GetProperty("action").GetString() == CommandTypes.PlayCard)
                .SelectMany(c => c.GetProperty("metadata").GetProperty("sourceRequirements").EnumerateArray())
                .Where(r => r.GetProperty("sourceObjectId").GetString() == seal)
                .SelectMany(r => r.GetProperty("optionalCostChoices").EnumerateArray())
                .Select(c => c.GetProperty("id").GetString()!)
                .Where(id => id.StartsWith("USE_PLAY_COST_REDUCTION:", StringComparison.Ordinal)).ToArray();
        }

        async Task Play(string id, string no, int mana, int power, string? choice = null)
        {
            string[] optional = choice is null ? [] : [choice];
            var play = new PlayCardCommand(id, no, [], Destination: "BASE", OptionalCosts: optional);
            var quote = await game.Quote("P1", play);
            Assert.True(quote.IsValid, quote.Message);
            var cost = Assert.IsType<PlayCostBreakdownDto>(quote.Cost);
            Assert.Equal(mana, cost.Mana);
            Assert.Equal(power, cost.GenericPower + cost.PowerByTrait.Values.Sum());
            var ready = Ready();
            var typed = cost.PowerByTrait.SelectMany(pair => ready.Where(r =>
                r.Tags.Contains($"COLOR:{pair.Key}", StringComparer.OrdinalIgnoreCase)).Take(pair.Value)).ToArray();
            var recycle = typed.Concat(ready.Except(typed).Take(cost.GenericPower)).ToArray();
            var taps = ready.Except(recycle).Take(cost.Mana).Select(r => $"TAP_RUNE:{r.ObjectId}");
            await game.Act("P1", play with { OptionalCosts = [.. optional, .. taps, .. recycle.Select(r => $"RECYCLE_RUNE:{r.ObjectId}")] });
            await game.PassResponses();
        }
    }
}
