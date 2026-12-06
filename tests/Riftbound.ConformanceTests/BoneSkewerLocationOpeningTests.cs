using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class BoneSkewerLocationOpeningTests
{
    private const string BoneSkewer = "UNL-139/219";
    private const string Ally = "OGN·175/298";
    private const string Baron = "UNL-147/219";

    [Theory]
    [InlineData(Ally)]
    [InlineData(Baron)]
    public async Task TheSeparateStunFollowsTheOpponentUnitToItsActualEntryLocation(string unitCard)
    {
        const string homeCard = "OGN·276/298", awayCard = "OGN·297/298";
        var game = await BattlefieldOpening.Start($"bone-skewer-location-{unitCard}", homeCard, awayCard,
            p1Roles: ("RAD·153/167", "RAD·109/167"), p1MainCards: [BoneSkewer, BoneSkewer, BoneSkewer],
            p2Roles: ("OGN·259/298", "OGN·205/298"), p2MainCards: [unitCard, unitCard, unitCard],
            catalog: await OfficialCardCatalog.LoadRuntimeAsync());
        for (var round = 0; round < 35 && (InHand("P1", BoneSkewer) is null || InHand("P2", unitCard) is null
            || ReadyRunes().Count() < 3 || !ReadyRunes().Any(card => card.Tags.Contains("COLOR:purple"))); round++)
            await game.Round();

        var field = game.Battlefield("P1", homeCard);
        var otherField = game.Battlefield("P2", awayCard);
        var spell = Assert.IsType<string>(InHand("P1", BoneSkewer));
        var unit = Assert.IsType<string>(InHand("P2", unitCard));
        var runes = ReadyRunes().ToArray();
        var recycle = runes.First(card => card.Tags.Contains("COLOR:purple"));
        var taps = runes.Where(card => card != recycle).Take(2).Select(card => $"TAP_RUNE:{card.ObjectId}");
        var cast = new PlayCardCommand(spell, BoneSkewer, [field],
            OptionalCosts: [.. taps, $"RECYCLE_RUNE:{recycle.ObjectId}"]);
        Assert.Empty(OpponentHandShown());
        await QuoteAndPlay("P1", cast);
        Assert.Empty(OpponentHandShown());
        await game.Act(game.State.PriorityPlayerId!, new PassPriorityCommand());
        await game.Act(game.State.PriorityPlayerId!, new PassPriorityCommand());

        var selection = Assert.IsType<PendingEffectPlayState>(game.State.PendingEffectPlay);
        Assert.Contains(unit, OpponentHandShown());
        await game.Act("P1", new ChooseCardsCommand(selection.ChoiceId, "REVEALED_HAND_PLAY", [unit]));
        var permission = Assert.IsType<PendingEffectPlayState>(game.State.PendingEffectPlay);
        Assert.Equal("P2", permission.PlayerId);
        Assert.Equal(unit, Assert.Single(permission.Sources).Key);

        var play = new PlayCardCommand(unit, unitCard, [], Destination: $"BATTLEFIELD:{field}");
        Assert.False((await game.Quote("P2", play with { Destination = $"BATTLEFIELD:{otherField}" })).IsValid);
        var quote = await QuoteAndPlay("P2", play);
        var cost = Assert.IsType<PlayCostBreakdownDto>(quote.Cost);
        Assert.Equal(0, cost.Mana);
        Assert.Equal(0, cost.GenericPower + cost.PowerByTrait.Values.Sum());

        var actualField = unitCard == Baron
            ? Assert.Single(game.State.CardObjects.Values,
                card => card.TokenFactoryCardNo == P6TokenFactoryCatalog.BaronNestTokenCardNo).ObjectId
            : field;
        Assert.Equal(new ObjectLocationState("P2", "BATTLEFIELD", actualField), game.State.ObjectLocations[unit]);
        Assert.Empty(OpponentHandShown());
        Assert.DoesNotContain("STUNNED", game.State.CardObjects[unit].UntilEndOfTurnEffects);
        var skill = Assert.Single(game.State.StackItems, item => item.SourceObjectId == spell);
        Assert.Empty(skill.TargetObjectIds);
        Assert.Equal(new ObjectBinding(unit, game.State.CardObjects[unit].ObjectGeneration),
            skill.UnitEvent!.SpellInstruction!.PlayedUnit!.Binding);

        await game.RestoreFromJournal();
        await game.PassResponses();
        Assert.Contains("STUNNED", game.State.CardObjects[unit].UntilEndOfTurnEffects);
        Assert.Equal(actualField, game.State.ObjectLocations[unit].BattlefieldObjectId);
        await game.Replay();

        IReadOnlyList<string> OpponentHandShown() => game.SnapshotFor("P1").Table!.Players
            .Single(player => player.PlayerId == "P2").Zones.Hand;

        string? InHand(string player, string cardNo) => game.State.PlayerZones[player].Hand
            .FirstOrDefault(id => game.State.CardObjects[id].CardNo == cardNo);

        IEnumerable<CardObjectState> ReadyRunes() => game.State.PlayerZones["P1"].Base
            .Select(id => game.State.CardObjects[id])
            .Where(card => !card.IsExhausted && card.Tags.Contains(CardObjectTags.RuneCard));

        async Task<PlayCostQuoteDto> QuoteAndPlay(string player, PlayCardCommand command)
        {
            var result = await game.Quote(player, command);
            Assert.True(result.CanPay, result.Message);
            await game.Act(player, command);
            return result;
        }
    }
}
