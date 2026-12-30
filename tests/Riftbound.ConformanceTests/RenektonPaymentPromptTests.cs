using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

public sealed class RenektonPaymentPromptTests
{
    private const string Eagle = "OGN·216/298";
    private const string Legend = "LEGEND_RESOURCE:LEGEND:LEGEND_REACTION_PAY_2_POWER_EXHAUST_GAIN_2_UNIT_MANA";
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task OrdinaryTapsRemainAvailableWhenTheLegendAloneWouldCoverTheFee()
    {
        var state = Position(Eagle, RunePool.Empty);
        foreach (var trait in new[] { "yellow", "orange", "yellow", "orange", "red" })
            state = Rune(state, trait, ready: true);
        var requirement = Requirement(state);
        var taps = Choices(requirement, "TAP_RUNE:");
        Assert.Equal(5, taps.Length);
        Assert.Equal(7, requirement.GetProperty("availableManaWithPaymentResources").GetInt32());
        Assert.Equal(Legend, Assert.Single(Choices(requirement, "LEGEND_RESOURCE:")));
        Assert.Equal(2, requirement.GetProperty("paymentResourcePowerByChoice").GetProperty(Legend)
            .GetProperty("requiredRecycleRuneCount").GetInt32());
        var game = new Driver(state);
        await game.PlayQuoted("P1", Play(Eagle, taps.Take(2).ToArray()));
        Assert.False(game.State.CardObjects["LEGEND"].IsExhausted);
        Assert.Equal(2, game.Events().Count(e => e.Event.Kind == "RUNE_TAPPED"));
        Assert.DoesNotContain(game.Events(), e => e.Event.Kind == "RUNE_RECYCLED");
        await game.ColdCheckpoint();

        var recycled = Choices(requirement, "RECYCLE_RUNE:").Take(2).ToArray();
        var alternate = new Driver(state);
        await alternate.PlayQuoted("P1", Play(Eagle, [.. recycled, Legend]));
        Assert.True(alternate.State.CardObjects["LEGEND"].IsExhausted);
        Assert.Equal(0, alternate.State.RunePools["P1"].TotalStoredPower);
        await alternate.ColdCheckpoint();
    }

    [Theory]
    [InlineData("VEN·141")]
    [InlineData("VEN·190")]
    [InlineData("VEN·190*")]
    public async Task OnlyFundingRouteSuppliesTheOrderedCostsAndDoesNotAdvertiseSpentPower(string printing)
    {
        const string weaver = "VEN·123";
        var state = RadUnitEffectTestFixture.Place(RadGearTestPosition.Create(), "ENEMY", "P2", "BATTLEFIELD", "OTHER");
        state = RadGearTestPosition.Put(state, "CARD", weaver, "P1", "HAND");
        state = WithLegend(state, new(2, 0), printing);
        var game = new Driver(Rune(Rune(state, "yellow"), "yellow"));
        await UnitPlayObserverTestPosition.Duel(game);
        var requirement = Requirement(game.State);
        Assert.Equal(4, requirement.GetProperty("availableManaWithPaymentResources").GetInt32());
        Assert.Equal(0, requirement.GetProperty("availablePowerWithPaymentResources").GetInt32());
        var costs = requirement.GetProperty("requiredOptionalCosts").Deserialize<string[]>()!;
        Assert.Equal(["RECYCLE_RUNE:R1", "RECYCLE_RUNE:R2", Legend + ":POWER_SPEND:yellow:2"], costs);
        await game.PlayQuoted("P1", Play(weaver, costs) with { Destination = "BATTLEFIELD:OTHER" });
        Assert.True(game.State.CardObjects["LEGEND"].IsExhausted);
        Assert.Equal(1, game.State.RunePools["P1"].TotalStoredMana);
        Assert.Equal(0, game.State.RunePools["P1"].TotalStoredPower);
        Assert.Equal(2, game.Events().Count(e => e.Event.Kind == "RUNE_RECYCLED"));
        await game.ColdCheckpoint();
    }

    [Theory]
    [InlineData("UNL-010/219", 1)]
    [InlineData("OGN·063/298", 2)]
    public void UnrelatedPaymentsDoNotOfferUnitMana(string card, int mana)
    {
        var state = Position(card, new(mana, 3));
        var requirement = Requirement(state);
        Assert.Empty(Choices(requirement, "LEGEND_RESOURCE:"));
        Assert.Equal(mana, requirement.GetProperty("availableManaWithPaymentResources").GetInt32());
        var command = new PlayCardCommand("CARD", card, ["HOST"]);
        Assert.True(Quote(state, command).CanPay);
        var shortState = Position(card, new(mana - 1, 3, unitPlayOrUnitAbilityOnlyMana: 2));
        Assert.Empty(Requirements(shortState));
        Assert.False(Quote(shortState, command).CanPay);
    }

    [Fact]
    public void LegendCannotUseTheUnitsOnlyPurplePowerAndEquivalentDebitsCollapse()
    {
        const string unit = "SFD·143/221";
        var state = Position(unit, new(2, 0, new Dictionary<string, int> { ["red"] = 2, ["purple"] = 1 }));
        Assert.Equal(Legend + ":POWER_SPEND:red:2", Assert.Single(Choices(Requirement(state), "LEGEND_RESOURCE:")));
        var mixed = Position(unit, new(2, 2, new Dictionary<string, int> { ["purple"] = 1 }));
        Assert.Equal(Legend + ":POWER_SPEND:A:2", Assert.Single(Choices(Requirement(mixed), "LEGEND_RESOURCE:")));
        var withRune = Rune(Position(unit, new(2, 1, new Dictionary<string, int> { ["red"] = 1 })), "purple");
        var single = Assert.Single(Choices(Requirement(withRune), "LEGEND_RESOURCE:"));
        Assert.True(Quote(withRune, Play(unit, ["RECYCLE_RUNE:R1", single])).CanPay);

        var surplus = Position(Eagle, new(0, 1, new Dictionary<string, int> { ["red"] = 1, ["purple"] = 1 }));
        Assert.Equal(3, Choices(Requirement(surplus), "LEGEND_RESOURCE:").Length);
        Assert.False(Quote(surplus, Play(Eagle, [Legend])).CanPay);
    }

    [Theory]
    [InlineData(true, 2)]
    [InlineData(false, 1)]
    public void ExhaustedOrUnaffordableLegendDoesNotMakeAUnitPlayable(bool exhausted, int power)
    {
        var state = Position(Eagle, new(0, power));
        state = state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            ["LEGEND"] = state.CardObjects["LEGEND"] with { IsExhausted = exhausted } } };
        Assert.Empty(Requirements(state));
        Assert.False(Quote(state, Play(Eagle, [])).CanPay);
        var prompt = ResolutionResult.BuildPrompts(state)["P1"];
        var candidate = Assert.Single(prompt.Candidates!, c => c.Action == CommandTypes.PlayCard);
        Assert.Equal("COST", Assert.Single(JsonSerializer.SerializeToElement(candidate.Metadata, Web)
            .GetProperty("unplayableSources").EnumerateArray()).GetProperty("code").GetString());
    }

    [Fact]
    public async Task UnitSkillOnlyOffersDistinctFundedPayments()
    {
        var state = Position(Eagle, new(0, 2, new Dictionary<string, int> { ["red"] = 1 }));
        state = state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            ["HOST"] = OfficialGarenConquestBattlefieldCountTests.Printed("HOST", P4ActivatedAbilityCatalog.ViCardNo, "P1") } };
        var skill = Assert.Single(Requirements(state, CommandTypes.ActivateAbility),
            r => r.GetProperty("abilityId").GetString() == P4ActivatedAbilityCatalog.ViDoublePowerAbilityId);
        Assert.Equal(2, skill.GetProperty("availableManaWithPaymentResources").GetInt32());
        Assert.Equal(1, skill.GetProperty("availablePowerWithPaymentResources").GetInt32());
        var legend = Assert.Single(Choices(skill, "LEGEND_RESOURCE:"));
        Assert.Equal([legend], skill.GetProperty("requiredOptionalCosts").Deserialize<string[]>()!);
        var game = new Driver(state);
        await game.Act("P1", new ActivateAbilityCommand("HOST", P4ActivatedAbilityCatalog.ViDoublePowerAbilityId, [], [legend]));
        Assert.Equal(0, game.State.RunePools["P1"].TotalStoredPower);
        Assert.True(game.State.CardObjects["LEGEND"].IsExhausted);
        await game.ColdCheckpoint();
    }

    [Theory]
    [InlineData(3, false)]
    [InlineData(4, true)]
    public void HasteCannotReuseThePowerPaidToTheLegend(int power, bool canHaste)
    {
        const string unit = "SFD·143/221";
        var state = Position(unit, new(3, power));
        var requirement = Requirement(state);
        var command = Play(unit, [Legend + ":POWER_SPEND:A:2", HasteOptionalCostNames.HasteReady]);
        Assert.Equal(canHaste, Quote(state, command).CanPay);
        Assert.Equal(canHaste, requirement.GetProperty("optionalCostChoices").EnumerateArray()
            .Any(c => c.GetProperty("id").GetString() == HasteOptionalCostNames.HasteReady));
    }

    [Fact]
    public async Task OnlyAnAmbushUnitCanUseTheLegendWhileResponding()
    {
        var state = await AmbushPermissionTests.Response(AmbushPermissionTests.Position("VEN·123"));
        state = WithLegend(state, new(1, 2), "VEN·141");
        state = RadGearTestPosition.Put(state, "CARD", Eagle, "P1", "HAND");
        Assert.Equal("P1", state.PriorityPlayerId);
        var requirement = Assert.Single(Requirements(state), r => r.GetProperty("cardNo").GetString() == "VEN·123");
        Assert.DoesNotContain(Requirements(state), r => r.GetProperty("cardNo").GetString() == Eagle);
        var costs = requirement.GetProperty("requiredOptionalCosts").Deserialize<string[]>()!;
        Assert.True(Quote(state, new PlayCardCommand("AMBUSH", "VEN·123", [], OptionalCosts: costs,
            Destination: "BATTLEFIELD:F")).CanPay);
        Assert.False(Quote(state, Play(Eagle, costs)).CanPay);
    }

    [Theory]
    [InlineData(true, "P1_TOP", "OGN·142/298", "BASE", 4)]
    [InlineData(false, "UNIT", "OGN·131/298", "BATTLEFIELD:BF", 2)]
    public async Task EffectPlayUsesLegendOnlyForTheRemainingUnitFee(
        bool fromDeck, string unit, string card, string destination, int mana)
    {
        var parent = fromDeck ? SingleDeckPlaySequenceTests.Reinforce : "SFD·111/221";
        var state = fromDeck
            ? DeckPlaySequenceTests.TopCard(SingleDeckPlaySequenceTests.Position(parent), unit, card)
            : RadGearTestPosition.Put(LocalDestructionRecallTests.At(
                VenUnitEntryBasicTests.Position(card), "ALLY", "P1", "BATTLEFIELD", "BF"), "PARENT", parent, "P1", "HAND");
        var game = new Driver(WithLegend(state, fromDeck ? new(7, 2) : new(2, 3), "VEN·141"));
        await game.PlayQuoted("P1", new("PARENT", parent, []));
        await game.Top();
        if (fromDeck)
        {
            var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
            Assert.Contains(unit, choice.LegalObjectIds);
            await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, [unit]));
        }

        Assert.Equal(2, game.State.RunePools["P1"].TotalStoredPower);
        var requirement = Assert.Single(Requirements(game.State), r => r.GetProperty("sourceObjectId").GetString() == unit);
        var costs = requirement.GetProperty("requiredOptionalCosts").Deserialize<string[]>()!;
        Assert.Contains(costs, c => c.StartsWith(Legend, StringComparison.Ordinal));
        var play = new PlayCardCommand(unit, card, [], OptionalCosts: costs, Destination: destination);
        Assert.Equal(mana, Quote(game.State, play).Cost!.Mana);
        await game.PlayQuoted("P1", play);
        Assert.True(game.State.CardObjects["LEGEND"].IsExhausted);
        Assert.Equal(0, game.State.RunePools["P1"].TotalStoredPower);
        Assert.Equal(0, game.State.RunePools["P1"].TotalStoredMana);
        Assert.Equal(fromDeck ? "BASE" : "BATTLEFIELD", game.State.ObjectLocations[unit].Zone);
        await game.ColdCheckpoint();
    }

    [Theory]
    [InlineData("OGN·198/298", 6, 2, "BASE")]
    [InlineData(BanishEffectPlayTests.Hunt, 2, 1, "BATTLEFIELD:F")]
    public async Task ReplayedUnitCanUseRenektonForHasteWithoutSpendingItsRedPower(
        string parent, int mana, int power, string destination)
    {
        const string shark = "UNL-006/219";
        var state = BanishEffectPlayTests.Position(parent, shark);
        if (parent != BanishEffectPlayTests.Hunt)
            state = VenConditionalPlayCostTests.Place(state, "HOST", shark, "P1", "GRAVEYARD");
        var pool = new RunePool(mana, power + 2, new Dictionary<string, int> { [RuneTrait.Red] = 1 });
        var game = new Driver(WithLegend(state, pool, "VEN·141"));
        await game.PlayQuoted("P1", new("HUNT", parent, ["HOST"]));
        await game.Top();

        var row = Assert.Single(Requirements(game.State), r => r.GetProperty("sourceObjectId").GetString() == "HOST");
        var legend = Assert.Single(Choices(row, "LEGEND_RESOURCE:"), id => id == Legend || id == Legend + ":POWER_SPEND:A:2");
        var haste = Assert.Single(row.GetProperty("optionalCostChoices").EnumerateArray(),
            c => c.GetProperty("id").GetString() == HasteOptionalCostNames.HasteReady);
        var play = new PlayCardCommand("HOST", shark, [], OptionalCosts: [legend, haste.GetProperty("id").GetString()!],
            Destination: destination);
        var quote = Quote(game.State, play);
        Assert.True(quote.CanPay, quote.Message);
        Assert.Equal(1, quote.Cost!.Mana);
        Assert.Equal(1, quote.Cost.PowerByTrait[RuneTrait.Red]);
        await game.PlayQuoted("P1", play);
        Assert.True(game.State.CardObjects["LEGEND"].IsExhausted);
        Assert.False(game.State.CardObjects["HOST"].IsExhausted);
        Assert.Equal(1, game.State.RunePools["P1"].UnitPlayOrUnitAbilityOnlyMana);
        Assert.Equal(0, game.State.RunePools["P1"].TotalStoredPower);
        await game.ColdCheckpoint();
    }

    private static MatchState Position(string card, RunePool pool)
        => WithLegend(RestrictedPowerPlayTests.Position(card, false), pool, "VEN·141");

    private static MatchState WithLegend(MatchState initial, RunePool pool, string legend)
    {
        var state = OfficialHoldSequenceTests.AddLegend(initial, legend);
        return state with {
            CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
                ["LEGEND"] = OfficialGarenConquestBattlefieldCountTests.Printed("LEGEND", legend, "P1") },
            RunePools = new Dictionary<string, RunePool>(state.RunePools) { ["P1"] = pool } };
    }

    private static MatchState Rune(MatchState state, string trait, bool ready = false)
    {
        var id = "R" + state.PlayerZones["P1"].Base.Count;
        state = VoluntaryPaymentResourceChoicesTests.WithRune(state, trait, id);
        return state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            [id] = state.CardObjects[id] with { IsExhausted = !ready } } };
    }

    private static PlayCardCommand Play(string card, string[] costs)
        => new("CARD", card, [], OptionalCosts: costs, Destination: "BASE");

    private static PlayCostQuoteDto Quote(MatchState state, PlayCardCommand command)
        => new CoreRuleEngine().PreviewPlayCard(state, "P1", PlayCostPreviewTests.Request(state, command));

    private static JsonElement Requirement(MatchState state) => Assert.Single(Requirements(state));

    private static JsonElement[] Requirements(MatchState state, string action = CommandTypes.PlayCard)
    {
        var prompt = ResolutionResult.BuildPrompts(state)["P1"];
        var candidate = Assert.Single(prompt.Candidates!, c => c.Action == action);
        return JsonSerializer.SerializeToElement(candidate.Metadata, Web).GetProperty("sourceRequirements").EnumerateArray().ToArray();
    }

    private static string[] Choices(JsonElement requirement, string prefix)
        => requirement.GetProperty("paymentResourceChoices").EnumerateArray()
            .Select(c => c.GetProperty("id").GetString()!).Where(id => id.StartsWith(prefix, StringComparison.Ordinal)).ToArray();
}
