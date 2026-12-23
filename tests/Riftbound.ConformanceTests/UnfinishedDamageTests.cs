using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;
using static Riftbound.ConformanceTests.RadGearTestPosition;

namespace Riftbound.ConformanceTests;

// CN 321, 418.6.b: a unit made lethal by a spell that stops for a choice dies once the spell is done, and still by that spell.
public sealed class UnfinishedDamageTests
{
    private const string Encore = "RAD·152/167";
    private const string Phoenix = "OGN·037/298";

    private static MatchState Position()
    {
        var state = Create() with { CardPlays = new(5, [], []),
            RunePools = new Dictionary<string, RunePool> {
                ["P1"] = new(30, 30, new Dictionary<string, int> { ["red"] = 30 }), ["P2"] = new(30, 30) } };
        state = Put(state, "SPELL", Encore, "P1", "HAND");
        state = Put(state, "VICTIM", "OGN·219/298", "P2", "BATTLEFIELD", "OTHER");
        // Spells deal 1 more at this battlefield (OGN·296), so their two damage are three, and lethal.
        return CommonTriggerTimingTests.Change(state, "VICTIM", unit => unit with { Damage = 1 });
    }

    private static MatchState WithPhoenix() => Put(Position(), "PHOENIX", Phoenix, "P1", "GRAVEYARD");

    private static void Lethal(Driver game)
    {
        Assert.Equal(4, game.State.CardObjects["VICTIM"].Damage);
        Assert.Contains("VICTIM", game.State.PlayerZones["P2"].Battlefields);
    }

    // The first effect damages the unit; the second stops to look at the deck.
    private static async Task<Driver> LookAtTheDeck(MatchState state)
    {
        var game = new Driver(state);
        await game.Act("P1", new PlayCardCommand("SPELL", Encore, [], ModeChoices: [new("DAMAGE", ["VICTIM"]), new("LOOK", [])]));
        await game.Top(); Lethal(game);
        return game;
    }

    private static Task Take(Driver game)
    {
        var look = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        return game.Act("P1", new ChooseCardsCommand(look.ChoiceId, look.ChoiceWindow, [look.LegalObjectIds[0]]));
    }

    private static async Task PlayThePhoenix(Driver game)
    {
        Assert.Contains("VICTIM", game.State.PlayerZones["P2"].Graveyard); Assert.Null(game.State.UnfinishedDamage);
        var cost = Assert.IsType<PendingPaymentState>(game.State.PendingPayment);
        Assert.Equal("PHOENIX", Assert.Single(game.State.StackItems, item => item.StackItemId == cost.ResolvingStackItemId).SourceObjectId);
        await game.Act("P1", new PayCostCommand(cost.PaymentId, cost.PaymentWindow, ["PAY"])); await game.Top();
        await game.Act("P1", new PlayCardCommand("PHOENIX", Phoenix, []));
        while (game.State.StackItems.Any(item => item.SourceObjectId == "PHOENIX")) await game.Top();
        Assert.Contains("PHOENIX", game.State.PlayerZones["P1"].Base);
    }

    [Fact]
    public async Task ThePhoenixSeesTheKillAfterALookAtTheDeck()
    {
        var game = await LookAtTheDeck(WithPhoenix());
        await Take(game);
        await PlayThePhoenix(game); await game.Replay();
    }

    [Fact]
    public async Task ThePhoenixSeesTheKillAfterTokensAreCopied()
    {
        var game = new Driver(Put(WithPhoenix(), "ZILEAN", "UNL-086/219", "P1", "BATTLEFIELD", "BF"));
        await game.Act("P1", new PlayCardCommand("SPELL", Encore, [], ModeChoices: [new("DAMAGE", ["VICTIM"]), new("MINIONS", [])]));
        await game.Top(); Lethal(game);
        var copy = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Equal("TOKEN_ENTRY_REPLACEMENT", copy.ChoiceWindow);
        await game.Act("P1", new ChooseCardsCommand(copy.ChoiceId, copy.ChoiceWindow, ["ZILEAN"]));
        await game.PlaceTokensInBase();
        await PlayThePhoenix(game); await game.Replay();
    }

    // OGN·072: 每当你摧毁一名被眩晕的敌方单位时，你可以选择让此牌变为休眠状态，以此抽一张牌。
    [Fact]
    public async Task TheAltarDrawsForAStunnedUnitKilledAfterALookAtTheDeck()
    {
        var state = Put(Position(), "ALTAR", "OGN·072/298", "P1", "BASE");
        var game = await LookAtTheDeck(CommonTriggerTimingTests.Change(state, "VICTIM", unit => unit with { UntilEndOfTurnEffects = ["STUNNED"] }));
        await Take(game);
        Assert.Contains("VICTIM", game.State.PlayerZones["P2"].Graveyard);
        var exhaust = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        await game.Act("P1", new ChooseCardsCommand(exhaust.ChoiceId, exhaust.ChoiceWindow, ["ALTAR"]));
        var hand = game.State.PlayerZones["P1"].Hand.Count;
        await game.Top();
        Assert.Equal(hand + 1, game.State.PlayerZones["P1"].Hand.Count); await game.Replay();
    }

    [Theory]
    [InlineData("empty")] [InlineData("item")] [InlineData("target")] [InlineData("player")]
    public async Task ASaveCannotKeepDamageThatNoUnfinishedItemDealt(string change)
    {
        var game = await LookAtTheDeck(WithPhoenix());
        var damage = Assert.Single(game.State.UnfinishedDamage!);
        Assert.Equal("VICTIM", damage.Target.ObjectId); Assert.Equal("P1", damage.Attribution.ResponsiblePlayerId);
        IReadOnlyList<UnfinishedDamage> forged = change switch {
            "empty" => [], "item" => [damage with { Attribution = damage.Attribution with { InstanceId = "STACK-OTHER" } }],
            "target" => [damage with { Target = damage.Target with { Generation = -1 } }],
            _ => [damage with { Attribution = damage.Attribution with { ResponsiblePlayerId = "P3" } }] };
        Assert.Contains(ArmamentGrantedCombatTriggerTests.Errors(game, game.State with { UnfinishedDamage = forged }),
            error => error.Contains("invalid damage of an unfinished item", StringComparison.Ordinal));
    }
}
