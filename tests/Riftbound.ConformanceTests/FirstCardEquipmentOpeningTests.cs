using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Game = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class FirstCardEquipmentOpeningTests
{
    private const string Heron = "VEN·044", Seal = "OGN·120/298", Sentinel = "OGN·096/298";

    [Theory]
    [InlineData("VEN·068", false)]
    [InlineData("VEN·068a", false)]
    [InlineData("VEN·068", true)]
    [InlineData("VEN·068a", true)]
    public async Task FirstCardAndFirstEquipmentAreNotRelativeToTheObserverEntering(string jayce, bool late)
    {
        var game = await Game.Start("first-gear", "OGN·276/298", "OGN·294/298",
            p1Roles: ("UNL-189/219", "UNL-082/219"), catalog: await OfficialCardCatalog.LoadRuntimeAsync(),
            p1MainCards: [Heron, Heron, Heron, Seal, Seal, Seal, jayce, jayce, jayce, Sentinel, Sentinel, Sentinel],
            seed: Game.EarlyPairsSeed);
        IEnumerable<string> Hand(string no) =>
            game.State.PlayerZones["P1"].Hand.Where(id => game.State.CardObjects[id].CardNo == no);
        CardObjectState[] Ready() => game.State.PlayerZones["P1"].Base.Select(id => game.State.CardObjects[id])
            .Where(c => !c.IsExhausted && c.Tags.Contains(CardObjectTags.RuneCard)).ToArray();
        for (var i = 0; i < 34 && (Ready().Length < 12 || !Hand(Heron).Any() || !Hand(jayce).Any()
            || !Hand(Sentinel).Any() || Hand(Seal).Count() < 2); i++)
            await game.Round();

        var bird = Hand(Heron).First();
        await Play(Heron, 7, 0);
        await game.Round();
        var field = game.Battlefield("P1", "OGN·276/298");
        if (late) await Play(Seal, 0, 1);
        await game.MoveToUncontrolledBattlefield(bird, field);
        if (!late) await Play(Sentinel, 2, 0);
        Assert.Single(game.State.CardPlays.Resolved);
        await game.RestoreFromJournal();

        // Heron was either on the battlefield for our first card or still at base.
        // Jayce always sees his own entry. Declining it leaves the gear trigger independent.
        await Play(jayce, late ? 6 : 4, late ? 1 : 0, "SOURCE_PLAY");
        Assert.True(game.State.CardObjects[bird].IsExhausted);
        await Play(Seal, 0, 1, late ? null : "FIRST_EQUIPMENT");
        Assert.Equal(late, game.State.CardObjects[bird].IsExhausted);
        if (!late) await Play(Seal, 0, 1);
        Assert.Equal(late ? 3 : 4, game.State.CardPlays.Resolved.Count);
        await game.Replay();

        async Task Play(string no, int mana, int power, string? readyTrigger = null)
        {
            var play = new PlayCardCommand(Hand(no).First(), no, [], Destination: "BASE");
            var quote = await game.Quote("P1", play);
            Assert.True(quote.IsValid, quote.Message);
            var cost = Assert.IsType<PlayCostBreakdownDto>(quote.Cost);
            Assert.Equal(mana, cost.Mana);
            Assert.Equal(power, cost.GenericPower + cost.PowerByTrait.Values.Sum());
            var runes = Ready();
            var recycle = runes.Where(r => r.Tags.Contains($"COLOR:{RuneTrait.Blue}")).Take(power).ToArray();
            var taps = runes.Except(recycle).Take(mana).Select(r => $"TAP_RUNE:{r.ObjectId}");
            await game.Act("P1", play with { OptionalCosts = [.. taps, .. recycle.Select(c => $"RECYCLE_RUNE:{c.ObjectId}")] });
            if (readyTrigger is not null)
            {
                var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
                Assert.Equal(readyTrigger, Assert.Single(game.State.StackItems).ReadyObjectTrigger!.Timing);
                Assert.Contains(bird, choice.LegalObjectIds);
                await game.RestoreFromJournal();
                await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow,
                    readyTrigger == "FIRST_EQUIPMENT" ? [bird] : []));
            }
            Assert.Null(game.State.PendingCardChoice);
            await game.PassResponses();
        }
    }
}
