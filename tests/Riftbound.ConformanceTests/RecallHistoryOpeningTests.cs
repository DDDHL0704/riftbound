using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Game = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class RecallHistoryOpeningTests
{
    private const string Ally = "OGN·210/298", Vengeance = "OGN·229/298";

    [Theory]
    [InlineData("RAD·020/167", false)]
    [InlineData("RAD·020a/167", true)]
    public async Task RecallKeepsTheUnitAndItsSpentReplacementUntilTheTurnChanges(string no, bool nextTurn)
    {
        var game = await Game.Start("morde-recall", "OGN·276/298", "OGN·294/298",
            p1Roles: ("RAD·143/167", no), p1MainCards: [Ally, Ally, Ally, Vengeance, Vengeance, Vengeance],
            catalog: await OfficialCardCatalog.LoadRuntimeAsync(),
            seed: Game.EarlyPairsSeed);
        IEnumerable<string> Hand(string name) => game.State.PlayerZones["P1"].Hand
            .Where(id => game.State.CardObjects[id].CardNo == name);
        CardObjectState[] Runes() => game.State.PlayerZones["P1"].Base.Select(id => game.State.CardObjects[id])
            .Where(c => !c.IsExhausted && c.Tags.Contains(CardObjectTags.RuneCard)).ToArray();
        for (var turn = 0; turn < 34 && (Runes().Length < 12 || Hand(Ally).Count() < 2 || Hand(Vengeance).Count() < 2); turn++)
            await game.Round();

        var unit = Assert.Single(game.State.PlayerZones["P1"].ChampionZone);
        var allies = Hand(Ally).Take(2).ToArray();
        await Play(unit, no, 7, RuneTrait.Red, 1);
        foreach (var ally in allies) await Play(ally, Ally, 2, RuneTrait.Yellow, 0);
        await game.Round();
        await game.MoveToUncontrolledBattlefield(unit, game.Battlefield("P1", "OGN·276/298"));
        var generation = game.State.CardObjects[unit].ObjectGeneration;
        await Destroy(allies[0]);
        Assert.Equal("BASE", game.State.ObjectLocations[unit].Zone);
        Assert.Equal(generation, game.State.CardObjects[unit].ObjectGeneration);
        Assert.Equal(1, game.State.CardObjects[unit].MovementCountThisTurn);
        Assert.True(game.State.CardObjects[unit].IsExhausted);
        Assert.Equal(1, game.State.DeathLedger.Counts["P1"]);
        await game.RestoreFromJournal();
        if (nextTurn) await game.Round();
        await Destroy(nextTurn ? allies[1] : null);
        Assert.Equal(nextTurn ? 1 : 2, game.State.DeathLedger.Counts["P1"]);
        Assert.Equal(nextTurn, game.State.PlayerZones["P1"].Base.Contains(unit));
        Assert.Equal(!nextTurn, game.State.PlayerZones["P1"].Base.Contains(allies[1]));
        Assert.Contains(allies[0], game.State.PlayerZones["P1"].Graveyard);
        Assert.Contains(nextTurn ? allies[1] : unit, game.State.PlayerZones["P1"].Graveyard);
        await game.Replay();

        async Task Destroy(string? sacrifice)
        {
            await Play(Hand(Vengeance).First(), Vengeance, 4, RuneTrait.Yellow, 2);
            if (sacrifice is not null)
            {
                var request = Assert.IsType<RuleChoiceContinuation>(game.State.PendingRuleChoice).Request;
                var option = Assert.Single(request.Options, c => c.Id == $"SACRIFICE_RECALL:{unit}:{sacrifice}");
                await game.RestoreFromJournal();
                await game.Act("P1", new PayCostCommand(request.Id, "RULE_REPLACEMENT", [option.Id]));
                await game.PassResponses();
            }
            Assert.Null(game.State.PendingRuleChoice);
        }

        async Task Play(string id, string card, int mana, string trait, int count)
        {
            var runes = Runes();
            var recycle = runes.Where(r => r.Tags.Contains($"COLOR:{trait}")).Take(count).ToArray();
            var taps = runes.Except(recycle).Take(mana).Select(r => $"TAP_RUNE:{r.ObjectId}");
            await game.Act("P1", new PlayCardCommand(id, card, card == Vengeance ? [unit] : [],
                Destination: card == Vengeance ? "" : "BASE",
                OptionalCosts: [.. taps, .. recycle.Select(r => $"RECYCLE_RUNE:{r.ObjectId}")]));
            while (game.State.PriorityPlayerId is { } priority) await game.Act(priority, new PassPriorityCommand());
        }
    }
}
