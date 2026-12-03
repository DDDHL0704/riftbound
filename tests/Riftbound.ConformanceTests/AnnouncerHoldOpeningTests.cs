using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class AnnouncerHoldOpeningTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnnouncerGrantsBoonsOnlyWhenItHoldsAndOnlyAtItsBattlefield(bool atBattlefield)
    {
        const string announcerCard = "UNL-043/219", poroCard = "OGN·052/298";
        const string homeCard = "OGN·276/298", awayCard = "OGN·297/298";
        var game = await BattlefieldOpening.Start($"announcer-hold-opening-{atBattlefield}", homeCard, awayCard,
            p1Roles: ("OGN·259/298", "OGN·205/298"),
            p1MainCards: [announcerCard, announcerCard, announcerCard, poroCard, poroCard, poroCard]);
        for (var round = 0; round < 30 && (Hand(announcerCard).Length == 0 || Hand(poroCard).Length < 2
            || ReadyRunes().Count < 7); round++)
            await game.Round();

        var announcer = Assert.IsType<string>(Hand(announcerCard).FirstOrDefault());
        var poros = Hand(poroCard).Take(2).ToArray();
        Assert.Equal(2, poros.Length);
        await PlayToBase(announcer, announcerCard, 3);
        foreach (var poro in poros)
            await PlayToBase(poro, poroCard, 2);
        await game.Round();

        var home = game.Battlefield("P1", homeCard);
        var away = game.Battlefield("P2", awayCard);
        await game.MoveToUncontrolledBattlefield(poros[0], home);
        await game.PassResponses();
        await game.MoveToUncontrolledBattlefield(poros[1], away);
        await game.PassResponses();
        if (atBattlefield)
            await game.Act("P1", new MoveUnitCommand(announcer, "BASE", $"BATTLEFIELD:{home}"));

        Assert.Equal(2, game.State.PlayerScores["P1"]);
        await game.Round();
        Assert.Equal(4, game.State.PlayerScores["P1"]);
        Assert.All(poros.Append(announcer), unit => Assert.False(HasBoon(unit)));
        if (atBattlefield)
        {
            var skill = Assert.Single(game.State.StackItems);
            Assert.Equal("HOLD_BOON_ALL", skill.EffectKind);
            Assert.Equal(announcer, skill.SourceObjectId);
            Assert.Empty(skill.TargetObjectIds);
        }
        else
            Assert.Empty(game.State.StackItems);

        await game.PassResponses();
        Assert.Equal(atBattlefield, HasBoon(announcer));
        Assert.Equal(atBattlefield, HasBoon(poros[0]));
        Assert.False(HasBoon(poros[1]));
        await game.Replay();

        bool HasBoon(string unit) => game.State.CardObjects[unit].Tags.Contains(CardObjectTags.Boon);

        string[] Hand(string card) => game.State.PlayerZones["P1"].Hand
            .Where(id => game.State.CardObjects[id].CardNo == card).ToArray();

        IReadOnlyList<ActionPromptChoiceDto> ReadyRunes() => game.PromptFor("P1").Candidates!
            .SingleOrDefault(candidate => candidate.Enabled && candidate.Action == CommandTypes.TapRune)?.Sources ?? [];

        async Task PlayToBase(string unit, string card, int mana)
        {
            var taps = ReadyRunes().Take(mana).Select(rune => $"TAP_RUNE:{rune.Id}").ToArray();
            var play = new PlayCardCommand(unit, card, [], Destination: "BASE", OptionalCosts: taps);
            var quote = await game.Quote("P1", play);
            Assert.True(quote.CanPay, quote.Message);
            await game.Act("P1", play);
            await game.PassResponses();
        }
    }
}
