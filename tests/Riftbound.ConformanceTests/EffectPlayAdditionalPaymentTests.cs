using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

public sealed class EffectPlayAdditionalPaymentTests
{
    private const string Harrowing = "OGN·198/298";

    [Theory]
    [InlineData(Harrowing, 0, 1, "MANA", "BASE")]
    [InlineData(BanishEffectPlayTests.Hunt, 1, 0, "POWER-red", "BATTLEFIELD:F")]
    public async Task EzrealReducesOnlyTheHasteComponentMissingAfterTheParentSpell(
        string parent, int mana, int red, string reduction, string destination)
    {
        const string unit = "UNL-006/219";
        var state = BanishEffectPlayTests.Position(parent, unit);
        if (parent == Harrowing) state = VenConditionalPlayCostTests.Place(state, "HOST", unit, "P1", "GRAVEYARD");
        state = RadGearTestPosition.Put(state, "EZREAL", "SFD·149/221", "P1", "BASE");
        var pool = parent == Harrowing
            ? new RunePool(6, 2, new Dictionary<string, int> { [RuneTrait.Red] = 1 })
            : new RunePool(3, 1);
        var game = new Driver(TriggerPowerRecyclePaymentTests.Pool(state, pool));
        await game.PlayQuoted("P1", new("HUNT", parent, ["HOST"]));
        await game.Top();

        var play = Assert.Single(game.PromptFor("P1").Candidates!, c => c.Action == CommandTypes.PlayCard);
        Assert.Contains(play.OptionalCosts!, c => c.Id == HasteOptionalCostNames.HasteReady);
        var command = new PlayCardCommand("HOST", unit, [], Destination: destination, OptionalCosts:
            [HasteOptionalCostNames.HasteReady, "OPTIONAL_COST_REDUCTION:EZREAL:0:ADDITIONAL:" + reduction]);
        var quote = new CoreRuleEngine().PreviewPlayCard(game.State, "P1", PlayCostPreviewTests.Request(game.State, command));
        Assert.Equal(mana, quote.Cost!.Mana);
        Assert.Equal(red, quote.Cost.PowerByTrait.GetValueOrDefault(RuneTrait.Red));
        await game.PlayQuoted("P1", command);
        Assert.False(game.State.CardObjects["HOST"].IsExhausted);
        Assert.Equal(0, game.State.RunePools["P1"].TotalStoredMana);
        Assert.Equal(0, game.State.RunePools["P1"].TotalStoredPower);
        await game.ColdCheckpoint();
    }

    [Theory]
    [InlineData("SFD·022/221", 0)]
    [InlineData("UNL-019/219", 1)]
    public async Task HarrowingWaivesTheUnitFeeButTemperedOnlyRemovesPowerFromEquip(string gear, int equipMana)
    {
        const string unit = "SFD·008/221";
        var state = TemperedPlayTriggerAuditTests.PositionFor(unit, gear);
        state = VenConditionalPlayCostTests.Place(state, "HOST", unit, "P1", "GRAVEYARD");
        state = RadGearTestPosition.Put(state, "REVIVE", Harrowing, "P1", "HAND");
        var game = new Driver(TriggerPowerRecyclePaymentTests.Pool(state, new(6 + equipMana, 2)));
        await game.PlayQuoted("P1", new("REVIVE", Harrowing, ["HOST"]));
        await game.Top();
        await game.PlayQuoted("P1", new("HOST", unit, [], Destination: "BASE"));
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Equal("TEMPERED_CONFIRMATION", choice.ChoiceWindow);
        Assert.Contains("GEAR", choice.LegalObjectIds);
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["GEAR"]));
        Assert.Null(game.State.CardObjects["GEAR"].AttachedToObjectId);
        Assert.Equal(equipMana, game.State.RunePools["P1"].Mana);
        Assert.Equal(0, game.State.RunePools["P1"].TotalStoredPower);
        await game.Top();
        Assert.Equal("HOST", game.State.CardObjects["GEAR"].AttachedToObjectId);
        Assert.Equal(0, game.State.RunePools["P1"].Mana);
        await game.ColdCheckpoint();
    }
}
