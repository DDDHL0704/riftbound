using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Game = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class ExhaustionHistoryOpeningTests
{
    [Theory]
    [InlineData("RAD·065/167", 3, true)]
    [InlineData("RAD·065a/167", 3, false)]
    [InlineData("RAD·065/167", 2, false)]
    public async Task ThreeAtOnceOffersOneDrawAndOnlyAnAcceptedDrawUsesTheAllowance(
        string singer, int firstGroup, bool acceptFirst)
    {
        string[] allies = ["OGN·210/298", "OGN·096/298", "OGN·216/298", "SFD·155/221"];
        var game = await Game.Start("simultaneous-taps", "OGN·276/298", "OGN·294/298",
            p1Roles: ("RAD·151/167", singer), p1MainCards: allies.SelectMany(n => Enumerable.Repeat(n, 3)).ToArray(),
            catalog: await OfficialCardCatalog.LoadRuntimeAsync(),
            seed: Game.EarlyPairsSeed);
        IEnumerable<string> Hand() => game.State.PlayerZones["P1"].Hand.Where(id => allies.Contains(game.State.CardObjects[id].CardNo));
        CardObjectState[] Runes() => game.State.PlayerZones["P1"].Base.Select(id => game.State.CardObjects[id])
            .Where(c => !c.IsExhausted && c.Tags.Contains(CardObjectTags.RuneCard)).ToArray();
        for (var turn = 0; turn < 34 && (Runes().Length < 12 || Hand().Count() < 5); turn++)
            await game.Round();
        var source = Assert.Single(game.State.PlayerZones["P1"].ChampionZone);
        var units = Hand().Take(5).Prepend(source).ToArray();
        Assert.Equal(6, units.Length);
        for (var index = 0; index < units.Length; index++)
        {
            if (index == 3) await game.Round();
            var runes = Runes();
            var costs = runes.Take(index == 0 ? 4 : 2).Select(c => $"TAP_RUNE:{c.ObjectId}").ToList();
            if (index == 0) costs.Add("RECYCLE_RUNE:" + runes.First(r => r.Tags.Contains($"COLOR:{RuneTrait.Blue}")).ObjectId);
            await game.Act("P1", new PlayCardCommand(units[index], game.State.CardObjects[units[index]].CardNo!,
                [], Destination: "BASE", OptionalCosts: costs));
            await game.PassResponses();
        }
        await game.Round();
        var home = "BATTLEFIELD:" + game.Battlefield("P1", "OGN·276/298");
        var away = "BATTLEFIELD:" + game.Battlefield("P2", "OGN·294/298");
        await Move(units[..firstGroup], home, firstGroup == 3 ? acceptFirst : null);
        if (firstGroup < 3) await Move(units[firstGroup..3], home, null);
        Assert.Equal(acceptFirst ? 2 : 1, game.State.DrawLedger.Counts["P1"]);
        await game.RestoreFromJournal();
        await Move(units[3..], away, acceptFirst ? null : true);
        Assert.Equal(2, game.State.DrawLedger.Counts["P1"]);
        await game.Round();
        await Move(units[..3], "BASE", true);
        Assert.Equal(2, game.State.DrawLedger.Counts["P1"]);
        await game.Replay();

        async Task Move(string[] group, string destination, bool? take)
        {
            await game.Act("P1", new MoveUnitCommand(group[0], destination == "BASE" ? "BATTLEFIELD" : "BASE",
                destination, SourceObjectIds: group));
            if (take is { } accept)
            {
                var c = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
                Assert.Equal("TRIGGER_OPTIONAL_CONFIRMATION", c.ChoiceWindow);
                Assert.Equal(source, c.SourceObjectId);
                await game.Act("P1", new ChooseCardsCommand(c.ChoiceId, c.ChoiceWindow, accept ? [source] : []));
            }
            Assert.Null(game.State.PendingCardChoice);
            await game.PassResponses();
            while (game.State.FocusPlayerId is { } player) await game.Act(player, new PassFocusCommand());
            Assert.All(group, unit => Assert.True(game.State.CardObjects[unit].IsExhausted));
        }
    }
}
