using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class ShenHoldOpeningTests
{
    private const string Poro = "OGN·052/298";
    private const string Stairs = "OGN·276/298";
    private const string Hills = "OGN·297/298";

    [Theory]
    [InlineData("VEN·042", false)]
    [InlineData("VEN·042a", false)]
    [InlineData("VEN·170", false)]
    [InlineData("VEN·138", true)]
    [InlineData("VEN·138a", true)]
    public async Task ShenRewardsHoldingOnlyWithExactlyOneOtherFriendlyUnitHere(string printing, bool awardsScore)
    {
        var game = await BattlefieldOpening.Start($"shen-hold-opening-{printing}", Stairs, Hills,
            p1Roles: ("OGN·261/298", "OGN·079/298"),
            p1MainCards: [printing, printing, printing, Poro, Poro, Poro]);
        var mana = awardsScore ? 6 : 5;
        var power = awardsScore ? 2 : 1;
        var color = awardsScore ? "yellow" : "green";
        for (var round = 0; round < 30 && (Hand(printing).Length == 0 || Hand(Poro).Length < 2
            || ReadyRunes().Length < mana + power || ReadyRunes(color).Length < power); round++)
            await game.Round();

        var shen = Hand(printing).First();
        var companions = Hand(Poro).Take(2).ToArray();
        foreach (var companion in companions)
            await PlayToBase(companion, Poro, 2, []);
        await game.Round();
        await PlayToBase(shen, printing, mana, ReadyRunes(color).Take(power).ToArray());
        await game.Round();

        var home = game.Battlefield("P1", Stairs);
        var away = game.Battlefield("P2", Hills);
        await game.MoveToUncontrolledBattlefield(shen, home);
        await game.PassResponses();
        Assert.All(companions, id => Assert.Equal("BASE", game.State.ObjectLocations[id].Zone));
        await Hold(expectedBattlefields: 1, expectAbility: false);

        await game.Act("P1", new MoveUnitCommand(companions[0], "BASE", $"BATTLEFIELD:{home}"));
        await game.MoveToUncontrolledBattlefield(companions[1], away);
        await game.PassResponses();
        await Hold(expectedBattlefields: 2, expectAbility: true);

        await game.Act("P1", new MoveUnitCommand(companions[1], $"BATTLEFIELD:{away}", $"BATTLEFIELD:{home}", ["ROAM"]));
        await game.PassResponses();
        await Hold(expectedBattlefields: 1, expectAbility: false);
        await game.Replay();

        string[] Hand(string cardNo) => game.State.PlayerZones["P1"].Hand
            .Where(id => game.State.CardObjects[id].CardNo == cardNo).ToArray();

        string[] ReadyRunes(string? trait = null) => game.State.PlayerZones["P1"].Base
            .Where(id => game.State.CardObjects[id] is { IsExhausted: false } rune
                && rune.Tags.Contains(CardObjectTags.RuneCard)
                && (trait is null || rune.Tags.Contains($"COLOR:{trait}"))).ToArray();

        async Task PlayToBase(string id, string cardNo, int tapCount, string[] recycled)
        {
            var taps = ReadyRunes().Except(recycled).Take(tapCount).Select(id => $"TAP_RUNE:{id}");
            var play = new PlayCardCommand(id, cardNo, [], Destination: "BASE",
                OptionalCosts: [.. taps, .. recycled.Select(id => $"RECYCLE_RUNE:{id}")]);
            var quote = await game.Quote("P1", play);
            Assert.True(quote.CanPay, quote.Message);
            await game.Act("P1", play);
            await game.PassResponses();
        }

        async Task Hold(int expectedBattlefields, bool expectAbility)
        {
            var before = game.State.PlayerZones["P1"];
            var score = game.State.PlayerScores["P1"];
            var prior = game.Events.Count();
            await game.Act("P1", new EndTurnCommand());
            Assert.DoesNotContain(game.Events.Skip(prior), e => e.Kind == "BATTLEFIELD_HELD");
            await game.Act("P2", new EndTurnCommand());
            var holds = game.Events.Skip(prior).Where(e => e.Kind == "BATTLEFIELD_HELD").ToArray();
            Assert.Equal(expectedBattlefields, holds.Length);
            Assert.Contains(holds, e => Equals(e.Payload["battlefieldObjectId"], home));
            Assert.Equal(score + expectedBattlefields, game.State.PlayerScores["P1"]);

            var abilities = game.State.StackItems.Where(item => item.SourceObjectId == shen).ToArray();
            if (expectAbility)
            {
                var ability = Assert.Single(abilities);
                Assert.Equal(awardsScore ? "HOLD_EXACT_OTHER_SCORE" : "HOLD_EXACT_OTHER_DRAW", ability.EffectKind);
                Assert.Equal(1, ability.HeldContext?.RequiredExactOtherFriendlyBattlefieldUnits);
                Assert.Equal(MatchPhases.TurnStart, game.State.Phase);
                Assert.Equal(before.Hand, game.State.PlayerZones["P1"].Hand);
                if (printing is "VEN·042" or "VEN·138")
                    await game.RestoreFromJournal();
            }
            else
            {
                Assert.Empty(abilities);
            }
            await game.PassResponses();
            Assert.Equal(score + expectedBattlefields + (expectAbility && awardsScore ? 1 : 0), game.State.PlayerScores["P1"]);
            Assert.Equal(before.Hand.Concat(before.MainDeck.Take(expectAbility && !awardsScore ? 2 : 1)),
                game.State.PlayerZones["P1"].Hand);
        }
    }
}
