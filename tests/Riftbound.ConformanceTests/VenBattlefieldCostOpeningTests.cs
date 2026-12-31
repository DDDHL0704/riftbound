using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class VenBattlefieldCostOpeningTests
{
    [Fact]
    public async Task HaisuRemovesWardCostAfterTheTargetMovesThere()
    {
        const string fieldCard = "VEN·158", ward = "OGN·013/298", spell = "OGN·004/298";
        var game = await BattlefieldOpening.Start("haisu-cost-opening", fieldCard, "OGN·276/298",
            p1MainCards: [ward, ward, ward], p2MainCards: [spell, spell, spell],
            seed: BattlefieldOpening.EarlyDrawSeed);
        await DrawUntil(game, () => Hand(game, "P1", ward).Length > 0 && Hand(game, "P2", spell).Length >= 2);
        var unit = Hand(game, "P1", ward)[0];
        await PlayUnit(game, unit);

        await game.Act("P1", new EndTurnCommand());
        await Cast(game, "P2", spell, [unit], expectedPower: 1);
        await game.Act("P2", new EndTurnCommand());

        await game.MoveToUncontrolledBattlefield(unit, game.Battlefield("P1", fieldCard));
        await game.PassResponses();
        await game.Act("P1", new EndTurnCommand());
        await Cast(game, "P2", spell, [unit], expectedPower: 0);
        await game.ReplayWithColdRestarts();
    }

    [Fact]
    public async Task SandsweptTombReducesTheSameFriendlySpellOnlyAfterTheTargetMovesThere()
    {
        const string fieldCard = "VEN·164", poro = "OGN·210/298", spell = "OGN·069/298";
        var game = await BattlefieldOpening.Start("sandswept-tomb-cost-opening", fieldCard, "OGN·276/298",
            p1Roles: ("OGN·261/298", "OGN·238/298"), p1MainCards: [poro, poro, poro, spell, spell, spell],
            seed: BattlefieldOpening.EarlyDrawSeed);
        await DrawUntil(game, () => Hand(game, "P1", poro).Length >= 2 && Hand(game, "P1", spell).Length >= 2);
        var poros = Hand(game, "P1", poro);
        await PlayUnit(game, poros[0]);
        await game.Round();
        await PlayUnit(game, poros[1]);
        await Cast(game, "P1", spell, [poros[1]], expectedPower: 1, runeColor: "green");
        await game.Round();
        await game.PassResponses();
        Assert.Contains(poros[1], game.State.PlayerZones["P1"].Graveyard);
        await game.MoveToUncontrolledBattlefield(poros[0], game.Battlefield("P1", fieldCard));
        await game.PassResponses();
        await Cast(game, "P1", spell, [poros[0]], expectedPower: 0);
        await game.ReplayWithColdRestarts();
    }

    [Theory]
    [InlineData("VEN·160", 1)]
    [InlineData("OGN·294/298", 0)]
    public async Task MysticVortexTaxesReactionOnlyDuringItsOwnDuel(string fieldCard, int duelPower)
    {
        const string poro = "OGN·210/298", reaction = "OGN·048/298";
        var game = await BattlefieldOpening.Start($"vortex-cost-opening-{fieldCard}", fieldCard, "OGN·276/298",
            p1Roles: ("OGN·261/298", "OGN·238/298"), p1MainCards: [poro, poro, poro, reaction, reaction, reaction],
            seed: BattlefieldOpening.EarlyDrawSeed);
        await DrawUntil(game, () => Hand(game, "P1", poro).Length > 0 && Hand(game, "P1", reaction).Length > 0);
        var unit = Hand(game, "P1", poro)[0];
        await PlayUnit(game, unit);
        await game.Round();

        var spell = Hand(game, "P1", reaction)[0];
        var outsideDuel = await game.Quote("P1", new PlayCardCommand(spell, reaction, []));
        Assert.Equal(0, Assert.IsType<PlayCostBreakdownDto>(outsideDuel.Cost).GenericPower);
        var field = game.Battlefield("P1", fieldCard);
        await game.Act("P1", new MoveUnitCommand(unit, "BASE", $"BATTLEFIELD:{field}", []));
        Assert.Equal("P1", game.State.FocusPlayerId);
        Assert.Equal(field, game.State.SpellDuelState.BattlefieldObjectId);
        await Cast(game, "P1", reaction, [], duelPower);
        while (game.State.FocusPlayerId is { } focused)
            await game.Act(focused, new PassFocusCommand());
        await game.PassResponses();
        Assert.Equal("P1", game.State.BattlefieldStates[field].ControllerId);
        await game.ReplayWithColdRestarts();
    }

    private static async Task DrawUntil(BattlefieldOpening game, Func<bool> handReady)
    {
        for (var round = 0; round < 33 && (!handReady() || Runes(game, "P1").Length < 8 || Runes(game, "P2").Length < 8); round++)
            await game.Round();
        Assert.True(handReady());
    }

    private static string[] Hand(BattlefieldOpening game, string player, string cardNo) => game.State.PlayerZones[player].Hand
        .Where(id => game.State.CardObjects[id].CardNo == cardNo).ToArray();

    private static CardObjectState[] Runes(BattlefieldOpening game, string player) => game.State.PlayerZones[player].Base
        .Select(id => game.State.CardObjects[id]).Where(card => card.Tags.Contains(CardObjectTags.RuneCard)).ToArray();

    private static async Task PlayUnit(BattlefieldOpening game, string unit)
    {
        var cardNo = game.State.CardObjects[unit].CardNo!;
        var play = new PlayCardCommand(unit, cardNo, [], Destination: "BASE");
        var quote = await game.Quote("P1", play);
        var cost = Assert.IsType<PlayCostBreakdownDto>(quote.Cost);
        var taps = Runes(game, "P1").Where(rune => !rune.IsExhausted).Take(cost.MissingMana)
            .Select(rune => $"TAP_RUNE:{rune.ObjectId}").ToArray();
        play = play with { OptionalCosts = taps };
        quote = await game.Quote("P1", play);
        Assert.True(quote.CanPay, quote.Message);
        await game.Act("P1", play);
        await game.PassResponses();
        Assert.Contains(unit, game.State.PlayerZones["P1"].Base);
    }

    private static async Task Cast(BattlefieldOpening game, string player, string cardNo, IReadOnlyList<string> targets,
        int expectedPower, string? runeColor = null)
    {
        var source = Hand(game, player, cardNo)[0];
        var play = new PlayCardCommand(source, cardNo, targets);
        var quote = await game.Quote(player, play);
        var cost = Assert.IsType<PlayCostBreakdownDto>(quote.Cost);
        Assert.Equal(expectedPower, cost.GenericPower + cost.PowerByTrait.Values.Sum());
        var runes = Runes(game, player);
        var recycle = runes.Where(rune => runeColor is null || rune.Tags.Contains($"COLOR:{runeColor}", StringComparer.OrdinalIgnoreCase))
            .Take(cost.MissingPower).ToArray();
        var payment = runes.Where(rune => !rune.IsExhausted && !recycle.Contains(rune)).Take(cost.MissingMana)
            .Select(rune => $"TAP_RUNE:{rune.ObjectId}");
        play = play with { OptionalCosts = [..payment, ..recycle.Select(rune => $"RECYCLE_RUNE:{rune.ObjectId}")] };
        quote = await game.Quote(player, play);
        Assert.True(quote.CanPay, quote.Message);
        await game.Act(player, play);
        var paid = Assert.Single(game.LatestEvents, evt => evt.Kind == "COST_PAID");
        Assert.Equal(expectedPower, Assert.IsType<int>(paid.Payload["power"]));
        await game.PassResponses();
        Assert.Contains(source, game.State.PlayerZones[player].Graveyard);
    }
}
