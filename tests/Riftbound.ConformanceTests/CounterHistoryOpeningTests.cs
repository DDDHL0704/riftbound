using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Game = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class CounterHistoryOpeningTests
{
    private const string Tome = "OGN·032/298", Guard = "UNL-122/219", Trap = "UNL-013/219";
    private const string Ray = "OGN·009/298", Deny = "OGN·045/298", Sands = "VEN·039", Draven = "SFD·148/221";

    [Theory]
    [InlineData(false, 4)]
    [InlineData(true, 3)]
    public async Task CounteredSpellsCountForSandsAndGuardAndSpendTheNextSpellBonus(bool counterFirst, int damage)
    {
        // Two Traps from the fourth playset and both opposing counters by turn six.
        var game = await Game.Start("counter-history", "OGN·276/298", "OGN·294/298",
            p1Roles: ("SFD·185/221", Draven), p2Roles: ("UNL-189/219", "UNL-082/219"),
            p1MainCards: [Tome, Tome, Tome, Guard, Guard, Guard, Ray, Ray, Ray, Trap, Trap, Trap],
            p2MainCards: [Sands, Sands, Sands, Deny, Deny, Deny], catalog: await OfficialCardCatalog.LoadRuntimeAsync(),
            seed: 1669);
        IEnumerable<string> Hand(string player, string no) => game.State.PlayerZones[player].Hand
            .Where(id => game.State.CardObjects[id].CardNo == no);
        CardObjectState[] Ready(string player) => game.State.PlayerZones[player].Base.Select(id => game.State.CardObjects[id])
            .Where(c => !c.IsExhausted && c.Tags.Contains(CardObjectTags.RuneCard)).ToArray();
        for (var turn = 0; turn < 34 && (Ready("P1").Length < 12 || Ready("P2").Length < 12
            || !Hand("P1", Tome).Any() || !Hand("P1", Guard).Any() || !Hand("P1", Ray).Any()
            || !Hand("P2", Sands).Any() || counterFirst && (!Hand("P2", Deny).Any() || Hand("P1", Trap).Count() < 2)); turn++)
            await game.Round();

        var unit = Assert.Single(game.State.PlayerZones["P1"].ChampionZone);
        var tome = Hand("P1", Tome).First();
        var guard = Hand("P1", Guard).First();
        await Play("P1", new PlayCardCommand(unit, Draven, [], Destination: "BASE"));
        await Play("P1", new PlayCardCommand(tome, Tome, [], Destination: "BASE"));
        await game.Round();
        await game.MoveToUncontrolledBattlefield(unit, game.Battlefield("P1", "OGN·276/298"));
        await game.Act("P1", new ActivateAbilityCommand(tome, "RAVENBLOOM_TOME_NEXT_SPELL_DAMAGE", []));
        await game.PassResponses();

        if (counterFirst)
        {
            await Respond(Trap, Deny);
            await game.RestoreFromJournal();
            await Respond(Trap, Sands);
            Assert.Equal(2, game.State.CardPlays.Finalized.Count(p => p.PlayerId == "P1"));
            Assert.DoesNotContain(game.State.CardPlays.Resolved, p => p.PlayerId == "P1");
            // Neither spell resolved, but the optional ready cost can already be paid.
            await game.RestoreFromJournal();
            await Play("P1", new PlayCardCommand(guard, Guard, [], Destination: "BASE", OptionalCosts: ["SPEND_POWER:purple:1"]));
            Assert.False(game.State.CardObjects[guard].IsExhausted);
            await Play("P1", new PlayCardCommand(Hand("P1", Ray).First(), Ray, [unit]));
            await game.PassResponses();
        }
        else
        {
            // The target spell cannot itself fulfill the "other spell" condition.
            await Respond(Ray, Sands);
            Assert.Single(game.State.CardPlays.Resolved, p => p.PlayerId == "P1");
        }
        Assert.Equal(damage, game.State.CardObjects[unit].Damage);
        await game.Replay();

        async Task Respond(string spell, string answer)
        {
            await Play("P1", new PlayCardCommand(Hand("P1", spell).First(), spell, [unit]));
            var target = Assert.Single(game.State.StackItems).StackItemId;
            await game.Act("P1", new PassPriorityCommand());
            await Play("P2", new PlayCardCommand(Hand("P2", answer).First(), answer, [target]));
            await game.PassResponses();
        }

        async Task Play(string player, PlayCardCommand command)
        {
            var quote = await game.Quote(player, command);
            Assert.True(quote.IsValid, quote.Message);
            var cost = Assert.IsType<PlayCostBreakdownDto>(quote.Cost);
            var runes = Ready(player);
            var recycle = cost.PowerByTrait.SelectMany(pair => runes.Where(r =>
                r.Tags.Contains($"COLOR:{pair.Key}", StringComparer.OrdinalIgnoreCase)).Take(pair.Value)).ToArray();
            var taps = runes.Except(recycle).Take(cost.Mana).Select(r => $"TAP_RUNE:{r.ObjectId}");
            await game.Act(player, command with { OptionalCosts = [.. (command.OptionalCosts ?? []), .. taps,
                .. recycle.Select(r => $"RECYCLE_RUNE:{r.ObjectId}")] });
        }
    }
}
