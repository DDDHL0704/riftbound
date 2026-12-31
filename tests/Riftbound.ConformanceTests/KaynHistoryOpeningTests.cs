using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Game = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class KaynHistoryOpeningTests
{
    private const string Ready = "UNL-009/219", Song = "RAD·098/167", Hit = "OGN·009/298";

    [Theory]
    [InlineData("OGN·189/298")]
    [InlineData("RAD·182/167")]
    [InlineData("RAD·182*/167")]
    public async Task AnOpponentsMoveAlsoCountsAndImmunityPersistsPastTwoUntilTurnEnd(string kayn)
    {
        var roles = ("SFD·185/221", "SFD·148/221");
        var game = await Game.Start("kayn-immunity", "OGN·276/298", "OGN·294/298", p1Roles: roles, p2Roles: roles,
            catalog: await OfficialCardCatalog.LoadRuntimeAsync(), p1MainCards: [kayn, kayn, kayn, Ready, Ready, Ready, Hit, Hit, Hit],
            p2MainCards: [Song, Song, Song],
            seed: Game.EarlyPairsSeed);
        IEnumerable<string> Hand(string player, string no) => game.State.PlayerZones[player].Hand
            .Where(id => game.State.CardObjects[id].CardNo == no);
        CardObjectState[] Runes(string player) => game.State.PlayerZones[player].Base.Select(id => game.State.CardObjects[id])
            .Where(c => !c.IsExhausted && c.Tags.Contains(CardObjectTags.RuneCard)).ToArray();
        for (var i = 0; i < 34 && (Runes("P1").Length < 12 || Runes("P2").Length < 12 || !Hand("P1", kayn).Any()
            || !Hand("P1", Ready).Any() || !Hand("P2", Song).Any() || Hand("P1", Hit).Count() < 2); i++)
            await game.Round();

        var unit = Hand("P1", kayn).First();
        await Play("P1", kayn, 6, "BASE", RuneTrait.Purple);
        await game.PassResponses();
        await game.Round();
        await game.MoveToUncontrolledBattlefield(unit, game.Battlefield("P1", "OGN·276/298"));
        Assert.Equal(1, game.State.CardObjects[unit].MovementCountThisTurn);
        await Play("P1", Ready, 2);
        await game.Act("P1", new PassPriorityCommand());
        await Play("P2", Song, 2, "BASE:P1");
        await game.PassResponses();
        Assert.Equal("BASE", game.State.ObjectLocations[unit].Zone);
        Assert.Equal(2, game.State.CardObjects[unit].MovementCountThisTurn);
        Assert.False(game.State.CardObjects[unit].IsExhausted);
        await game.RestoreFromJournal();
        await game.MoveToUncontrolledBattlefield(unit, game.Battlefield("P2", "OGN·294/298"));
        Assert.Equal(3, game.State.CardObjects[unit].MovementCountThisTurn);
        await HitUnit(0);
        await game.Round();
        Assert.Equal(0, game.State.CardObjects[unit].MovementCountThisTurn);
        await HitUnit(3);
        await game.Replay();

        async Task HitUnit(int expected)
        {
            await Play("P1", Hit, 1, trait: RuneTrait.Red);
            await game.PassResponses();
            Assert.Equal(expected, game.State.CardObjects[unit].Damage);
        }

        async Task Play(string player, string no, int mana, string destination = "", string? trait = null)
        {
            var runes = Runes(player);
            var payments = runes.Take(mana).Select(r => $"TAP_RUNE:{r.ObjectId}").ToList();
            if (trait is not null) payments.Add("RECYCLE_RUNE:" + runes.First(c => c.Tags.Contains($"COLOR:{trait}")).ObjectId);
            await game.Act(player, new PlayCardCommand(Hand(player, no).First(), no, no == kayn ? [] : [unit],
                Destination: destination, OptionalCosts: payments));
        }
    }
}
