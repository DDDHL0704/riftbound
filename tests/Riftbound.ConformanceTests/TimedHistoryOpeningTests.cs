using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Game = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class TimedHistoryOpeningTests
{
    private const string Drake = "OGN·031/298", Anvil = "RAD·012/167", ReturnAll = "SFD·147/221", DestroyAll = "OGN·022/298";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NextSpellAndNextEndingPhaseObserveDifferentThingsWhenAnvilLeaves(bool onOwnTurn)
    {
        var roles = ("SFD·185/221", "SFD·148/221");
        var game = await Game.Start("anvil-expiry", "OGN·276/298", "OGN·294/298",
            p1Roles: roles, p2Roles: roles, catalog: await OfficialCardCatalog.LoadRuntimeAsync(),
            p1MainCards: [Drake, Drake, Drake, Anvil, Anvil, Anvil, ReturnAll, ReturnAll, ReturnAll],
            p2MainCards: [DestroyAll, DestroyAll, DestroyAll],
            seed: Game.EarlyPairsSeed);
        IEnumerable<string> Hand(string player, string no) =>
            game.State.PlayerZones[player].Hand.Where(id => game.State.CardObjects[id].CardNo == no);
        CardObjectState[] Runes(string player) => game.State.PlayerZones[player].Base
            .Select(id => game.State.CardObjects[id]).Where(c => c.Tags.Contains(CardObjectTags.RuneCard)).ToArray();
        for (var turn = 0; turn < 34 && (Runes("P1").Length < 12 || Runes("P2").Length < 12
            || !Hand("P1", Drake).Any() || !Hand("P1", Anvil).Any() || Hand("P1", ReturnAll).Count() < 2
            || !Hand("P2", DestroyAll).Any()); turn++)
            await game.Round();

        var anvil = Hand("P1", Anvil).First();
        await CheckNextSpell(8);
        await Play("P1", Hand("P1", Drake).First(), Drake, 6, "red", 1);
        await CheckNextSpell(3);
        await Play("P1", anvil, Anvil, 1, "red", 0);
        var generation = game.State.CardObjects[anvil].ObjectGeneration;
        var first = Assert.Single(game.State.TimedBanishPlayGrants!);
        Assert.Equal(game.State.TurnNumber, first.ExpiringTurnNumber);
        await game.RestoreFromJournal();
        await CheckNextSpell(3);

        if (onOwnTurn)
        {
            // The next spell spends the reduction. Returning the equipment creates
            // a second grant, without losing the card linked to the first grant.
            await Play("P1", Hand("P1", ReturnAll).First(), ReturnAll, 3, "purple", 2);
            Assert.Contains(anvil, Hand("P1", Anvil));
            Assert.True(game.State.CardObjects[anvil].ObjectGeneration > generation);
            await CheckNextSpell(8);
            await Play("P1", anvil, Anvil, 1, "red", 0);
            Assert.True(game.State.CardObjects[anvil].ObjectGeneration > generation);
            var grants = game.State.TimedBanishPlayGrants!;
            Assert.Equal(3, grants.Select(g => g.Card).Distinct().Count());
            Assert.Contains(grants, g => g.Id == first.Id);
            Assert.All(grants, g => Assert.Equal(game.State.TurnNumber, g.ExpiringTurnNumber));
        }
        else
        {
            await game.Act("P1", new EndTurnCommand());
            Assert.Empty(game.State.TimedBanishPlayGrants ?? []);
            await Play("P2", Hand("P2", DestroyAll).First(), DestroyAll, 5, "red", 2);
            Assert.Contains(anvil, game.State.PlayerZones["P1"].Graveyard);
            var leave = Assert.Single(game.State.TimedBanishPlayGrants!);
            Assert.NotEqual(first.Card, leave.Card);
            Assert.Equal("P1", leave.ControllerId);
            Assert.Null(leave.ExpiringTurnNumber);
            await game.RestoreFromJournal();
            await game.Act("P2", new EndTurnCommand());
            var active = Assert.Single(game.State.TimedBanishPlayGrants!);
            Assert.Equal(leave.Card, active.Card);
            Assert.Equal(game.State.TurnNumber, active.ExpiringTurnNumber);
            await CheckNextSpell(8);
        }
        await game.RestoreFromJournal();
        await game.Act("P1", new EndTurnCommand());
        Assert.Empty(game.State.TimedBanishPlayGrants ?? []);
        Assert.Equal(onOwnTurn ? 3 : 2, game.State.PlayerZones["P1"].Banished.Count);
        await game.Replay();

        async Task CheckNextSpell(int mana)
        {
            var quote = await game.Quote("P1", new PlayCardCommand(Hand("P1", ReturnAll).First(), ReturnAll, []));
            Assert.True(quote.IsValid, quote.Message);
            Assert.Equal(mana, Assert.IsType<PlayCostBreakdownDto>(quote.Cost).Mana);
        }

        async Task Play(string player, string id, string no, int mana, string color, int power)
        {
            var runes = Runes(player);
            var recycle = runes.Where(c => c.Tags.Contains($"COLOR:{color}", StringComparer.OrdinalIgnoreCase)).Take(power).ToArray();
            Assert.Equal(power, recycle.Length);
            var taps = runes.Except(recycle).Concat(recycle).Where(c => !c.IsExhausted).Take(mana).ToArray();
            Assert.Equal(mana, taps.Length);
            string[] costs = [.. taps.Select(c => $"TAP_RUNE:{c.ObjectId}"), .. recycle.Select(c => $"RECYCLE_RUNE:{c.ObjectId}")];
            await game.Act(player, new PlayCardCommand(id, no, [], Destination: no is Anvil or Drake ? "BASE" : "", OptionalCosts: costs));
            await game.PassResponses();
        }
    }
}
