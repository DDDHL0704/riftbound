using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class BattlefieldEquipmentOpeningTests
{
    private const string LongSword = "SFD·022/221";
    private const string Poro = "OGN·013/298";
    private const string PoroForgeAttachment = "LEGEND_EXHAUST_ATTACH_CONTROLLED_ARMAMENT_FROM_BATTLEFIELD";

    [Fact]
    public async Task OrnnForgeDiscountStartsOnConquestAndAppliesOnlyToFirstEquipmentEachTurn()
    {
        const string forge = "SFD·213/221";
        var game = await Start("ornn-forge-opening", forge);
        var field = game.Battlefield("P2", forge);
        var (conqueror, host, swords) = await Prepare(game, 3);

        Assert.Equal(2, (await game.Quote("P1", new PlayCardCommand(swords[0], LongSword, []))).Cost!.Mana);
        await game.MoveToUncontrolledBattlefield(conqueror, field);
        await game.PassResponses();
        Assert.Equal("P1", game.State.BattlefieldStates[field].ControllerId);
        await PlaySword(game, swords[0], host, mana: 1);
        await PlaySword(game, swords[1], host, mana: 2);

        await game.Round();
        Assert.Equal(1, (await game.Quote("P1", new PlayCardCommand(swords[2], LongSword, []))).Cost!.Mana);
        await game.ReplayWithColdRestarts();
    }

    [Fact]
    public async Task PoroForgeGrantsLegendAttachmentWhenItsControllerChanges()
    {
        const string forge = "SFD·208/221";
        var game = await Start("poro-forge-opening", forge);
        var field = game.Battlefield("P2", forge);
        var (conqueror, host, swords) = await Prepare(game, 1);
        var sword = Assert.Single(swords);
        await PlaySword(game, sword, host, mana: 2);
        var legend = Assert.Single(game.State.PlayerZones["P1"].LegendZone);
        Assert.False(ForgeIsOffered());

        await game.MoveToUncontrolledBattlefield(conqueror, field);
        await game.PassResponses();
        Assert.Equal("P1", game.State.BattlefieldStates[field].ControllerId);
        Assert.True(ForgeIsOffered());
        await game.Act("P1", new LegendActCommand(legend, PoroForgeAttachment, [conqueror, sword]));
        Assert.True(game.State.CardObjects[legend].IsExhausted);
        Assert.Equal(host, game.State.CardObjects[sword].AttachedToObjectId);
        await game.PassResponses();
        Assert.Equal(conqueror, game.State.CardObjects[sword].AttachedToObjectId);
        Assert.Equal(field, game.State.ObjectLocations[sword].BattlefieldObjectId);
        await game.ReplayWithColdRestarts();

        bool ForgeIsOffered() => game.PromptFor("P1").Candidates!.Any(candidate =>
            candidate.Action == CommandTypes.LegendAct && candidate.Enabled
            && (candidate.Modes ?? []).Any(mode => mode.Id == PoroForgeAttachment));
    }

    private static Task<BattlefieldOpening> Start(string room, string forge) => BattlefieldOpening.Start(
        room, "OGN·297/298", forge, p1MainCards: [LongSword, LongSword, LongSword, Poro, Poro, Poro],
        seed: BattlefieldOpening.EarlyDrawSeed);

    private static async Task<(string Conqueror, string Host, string[] Swords)> Prepare(BattlefieldOpening game, int count)
    {
        // Hold scoring starts only after conquest. Draw all witnesses before moving a unit.
        for (var turn = 0; turn < 37; turn++)
        {
            var hand = game.State.PlayerZones["P1"].Hand;
            var swords = hand.Where(id => game.State.CardObjects[id].CardNo == LongSword).Take(count).ToArray();
            var poros = hand.Where(id => game.State.CardObjects[id].CardNo == Poro).Take(2).ToArray();
            if (swords.Length == count && poros.Length == 2 && game.State.PlayerZones["P1"].Base.Count(id =>
                game.State.CardObjects[id].Tags.Contains(CardObjectTags.RuneCard)) >= 6)
            {
                foreach (var poro in poros)
                {
                    var taps = ManaTaps(game, 2);
                    var play = new PlayCardCommand(poro, Poro, [], OptionalCosts: taps, Destination: "BASE");
                    Assert.True((await game.Quote("P1", play)).CanPay);
                    await game.Act("P1", play);
                    await game.PassResponses();
                }

                await game.Round();
                return (poros[0], poros[1], swords);
            }
            await game.Round();
        }
        throw new InvalidOperationException("The units, swords and payment runes were not drawn in time.");
    }

    private static string[] ManaTaps(BattlefieldOpening game, int mana, string? excludedRune = null) =>
        game.State.PlayerZones["P1"].Base.Where(id => id != excludedRune
            && game.State.CardObjects[id].Tags.Contains(CardObjectTags.RuneCard)
            && !game.State.CardObjects[id].IsExhausted)
            .Take(mana).Select(id => "TAP_RUNE:" + id).ToArray();

    private static async Task PlaySword(BattlefieldOpening game, string sword, string host, int mana)
    {
        var runes = game.State.PlayerZones["P1"].Base.Where(id =>
            game.State.CardObjects[id].Tags.Contains(CardObjectTags.RuneCard)).ToArray();
        var red = runes.First(id => game.State.CardObjects[id].Tags.Contains("COLOR:" + RuneTrait.Red, StringComparer.OrdinalIgnoreCase));
        var taps = ManaTaps(game, mana, red);
        var play = new PlayCardCommand(sword, LongSword, [], OptionalCosts: [..taps, "RECYCLE_RUNE:" + red]);
        var quote = await game.Quote("P1", play);
        Assert.True(quote.CanPay, quote.Message);
        Assert.Equal(mana, quote.Cost!.Mana);
        await game.Act("P1", play);
        var paid = Assert.Single(game.LatestEvents, gameEvent => gameEvent.Kind == "COST_PAID"
            && Equals(gameEvent.Payload.GetValueOrDefault("sourceObjectId"), sword));
        Assert.Equal(mana, paid.Payload["mana"]);
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Contains(host, choice.LegalObjectIds);
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, [host]));
        await game.PassResponses();
        Assert.Equal(host, game.State.CardObjects[sword].AttachedToObjectId);
    }
}
