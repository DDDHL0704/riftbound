using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Game = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class InspireResolutionOpeningTests
{
    private const string Spell = "OGN·254/298", Reaction = "UNL-013/219", Unit = "OGN·010/298";
    private const string Counter = "OGN·045/298", Take = "OGN·080/298", Darius = "OGN·027/298";

    [Theory]
    [InlineData(false, null, false, 1)]
    [InlineData(true, null, true, 2)]
    [InlineData(true, Counter, true, 1)]
    [InlineData(false, Take, true, 0)]
    [InlineData(false, Counter, false, 0)]
    public async Task InspireCountsConfirmationsButSecondCardCountsCompletions(
        bool react, string? reply, bool destroyed, int completed)
    {
        var game = await Game.Start($"inspire-{react}-{reply}", "OGN·276/298", "OGN·294/298",
            p1Roles: ("OGN·253/298", Darius), p1MainCards: [Unit, Unit, Unit, Spell, Spell, Spell, Reaction, Reaction, Reaction],
            p2Roles: ("UNL-189/219", "UNL-082/219"), p2MainCards: [Counter, Counter, Counter, Take, Take, Take],
            seed: Game.EarlyPairsSeed);
        string? Hand(string player, string no) =>
            game.State.PlayerZones[player].Hand.FirstOrDefault(id => game.State.CardObjects[id].CardNo == no);
        CardObjectState[] Ready(string player) => game.State.PlayerZones[player].Base.Select(id => game.State.CardObjects[id])
            .Where(card => !card.IsExhausted && card.Tags.Contains(CardObjectTags.RuneCard)).ToArray();
        for (var i = 0; i < 34 && (Ready("P1").Length < 12 || Ready("P2").Length < 12
            || Hand("P1", Unit) is null || Hand("P1", Spell) is null || react && Hand("P1", Reaction) is null
            || reply is not null && Hand("P2", reply) is null); i++)
            await game.Round();

        var target = Hand("P1", Unit)!;
        var champion = Assert.Single(game.State.PlayerZones["P1"].ChampionZone);
        await Play("P1", new PlayCardCommand(champion, Darius, [], Destination: "BASE"));
        await Play("P1", new PlayCardCommand(target, Unit, [], Destination: "BASE"));
        await game.PassResponses();
        Assert.Equal(7, game.State.CardObjects[champion].Power);
        await game.Round();
        Assert.Equal(5, game.State.CardObjects[champion].Power);
        Assert.Empty(game.State.CardPlays.Finalized);
        Assert.Empty(game.State.CardPlays.Resolved);

        await Play("P1", new PlayCardCommand(Hand("P1", Spell)!, Spell, [target]));
        Assert.False(Assert.Single(game.State.StackItems).PlayedAfterAnotherCardThisTurn);
        if (react)
            await Play("P1", new PlayCardCommand(Hand("P1", Reaction)!, Reaction, [target]));
        if (reply is not null)
        {
            var top = game.State.StackItems[^1].StackItemId;
            await game.Act("P1", new PassPriorityCommand());
            await Play("P2", new PlayCardCommand(Hand("P2", reply)!, reply, [top]));
        }
        if (react || reply == Take)
        {
            for (var i = 0; i < 2; i++)
                await game.Act(game.State.PriorityPlayerId!, new PassPriorityCommand());
            if (game.State.PendingRuleChoice is { } selection)
            {
                Assert.Equal("SPELL_CHOICE_REMAKE", selection.Request.Kind);
                await game.Act("P2", new PayCostCommand(selection.Request.Id, "RULE_REPLACEMENT", ["KEEP_ALL"]));
            }
            Assert.Equal(reply == Take ? "P2" : "P1", Assert.Single(game.State.StackItems).ControllerId);
            await game.RestoreFromJournal();
        }
        await game.PassResponses();
        Assert.Equal(destroyed, game.State.PlayerZones["P1"].Graveyard.Contains(target));
        Assert.Equal(!react && reply is null, game.State.UntilEndOfTurnEffects.Any(
            e => e.StartsWith("DAMAGE_DESTRUCTION|", StringComparison.Ordinal)));
        var history = game.State.CardPlays;
        Assert.Equal(react ? 2 : 1, history.Finalized.Count(p => p.PlayerId == "P1"));
        Assert.Equal(completed, history.Resolved.Count(p => p.PlayerId == "P1"));
        Assert.Equal(completed == 2 ? 7 : 5, game.State.CardObjects[champion].Power);
        if (reply == Take)
            Assert.Equal([Take, Spell], history.Resolved.Select(p => p.CardNo));
        await game.Replay();

        async Task Play(string player, PlayCardCommand play)
        {
            var quote = await game.Quote(player, play);
            Assert.True(quote.IsValid, quote.Message);
            var cost = Assert.IsType<PlayCostBreakdownDto>(quote.Cost);
            var runes = Ready(player);
            var typed = cost.PowerByTrait.SelectMany(pair => runes.Where(r =>
                r.Tags.Contains($"COLOR:{pair.Key}", StringComparer.OrdinalIgnoreCase)).Take(pair.Value)).ToArray();
            var recycle = typed.Concat(runes.Except(typed).Take(cost.GenericPower)).ToArray();
            var taps = runes.Except(recycle).Take(cost.Mana).Select(r => $"TAP_RUNE:{r.ObjectId}");
            await game.Act(player, play with { OptionalCosts = [.. taps, .. recycle.Select(r => $"RECYCLE_RUNE:{r.ObjectId}")] });
        }
    }
}
