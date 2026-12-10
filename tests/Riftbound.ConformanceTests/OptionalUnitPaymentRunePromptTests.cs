using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

public sealed class OptionalUnitPaymentRunePromptTests
{
    private const string Glory = "OGN·207/298";
    private const string Source = "OPTIONAL-PAYMENT-CARD";
    private const string Payer = "BOON-PAYER";
    private const string Ward = "ENEMY-WARD";
    private static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web);

    [Theory]
    [InlineData(PromptTypes.MainAction, false)]
    [InlineData(PromptTypes.StackPriority, false)]
    [InlineData(PromptTypes.SpellDuelFocus, false)]
    [InlineData(PromptTypes.MainAction, true)]
    [InlineData(PromptTypes.StackPriority, true)]
    [InlineData(PromptTypes.SpellDuelFocus, true)]
    public async Task GloryOffersBothPaymentPathsInItsReactionWindows(string window, bool payBoon)
    {
        // An enemy with Ward makes the prompt validate the price of each legal target.
        var player = window == PromptTypes.StackPriority || (window == PromptTypes.SpellDuelFocus && payBoon)
            ? "P2" : "P1";
        var opponent = player == "P1" ? "P2" : "P1";
        var initial = RadSpellDuelReactionTests.Position("OGN·001/298");
        initial = HandDiscardObserverTests.Put(initial, Source, Glory, player, "HAND");
        initial = WithWard(initial, opponent);
        initial = WithBoon(initial, player, Payer);
        initial = WithBoon(initial, player, Payer + "-OTHER");
        var runes = RuneIds(payBoon ? 2 : 3);
        initial = WithReadyRunes(initial, player, runes);
        var game = new Driver(initial);
        if (window == PromptTypes.StackPriority)
        {
            await game.Act("P1", new PlayCardCommand("OPEN", "OGN·048/298", []));
            if (game.State.PriorityPlayerId == "P1") await game.Act("P1", new PassPriorityCommand());
        }
        else if (window == PromptTypes.SpellDuelFocus)
        {
            await RadSpellDuelReactionTests.OpenDuel(game);
            if (player == "P2") await game.Act("P1", new PassFocusCommand());
        }

        Assert.Equal(0, game.State.RunePools[player].Mana);
        Assert.Equal(1, CoreRuleEngine.SpellshieldPowerCostForTarget(game.State, player, Ward));
        var prompt = ResolutionResult.BuildPrompts(game.State)[player];
        Assert.Equal(window, prompt.View?.Type);
        var requirement = OfferedRequirement(prompt);
        var groups = requirement.GetProperty("boonAdditionalCostGroups");
        Assert.Equal(2, groups.GetArrayLength());
        var boon = Assert.Single(groups.EnumerateArray(), group => group.GetProperty("sourceObjectId").GetString() == Payer + "-OTHER");
        Assert.Equal(1, boon.GetProperty("maximumTotalCount").GetInt32());
        var legalTargets = requirement.GetProperty("legalTargetSelections").EnumerateArray()
            .SelectMany(selection => selection.EnumerateArray().Select(target => target.GetString())).ToArray();
        Assert.Contains(Payer, legalTargets);
        Assert.Contains(Ward, legalTargets);
        var costs = payBoon ? [boon.GetProperty("choiceId").GetString()!] : TapChoices(requirement);
        Assert.Equal(payBoon ? 1 : 3, costs.Length);
        var targetPower = game.State.CardObjects[Payer].Power;
        await game.PlayQuoted(player, new PlayCardCommand(Source, Glory, [Payer], OptionalCosts: costs));
        Assert.All(runes, id => Assert.Equal(!payBoon, game.State.CardObjects[id].IsExhausted));
        Assert.Equal(0, game.State.RunePools[player].Mana);
        Assert.Equal(1, BoonRules.Count(game.State.CardObjects[Payer]));
        Assert.Equal(payBoon ? 0 : 1, BoonRules.Count(game.State.CardObjects[Payer + "-OTHER"]));
        await game.Top();
        Assert.Equal(targetPower + 3, game.State.CardObjects[Payer].Power);
        await game.Replay();
    }

    [Fact]
    public void EveryRegisteredOptionalUnitPaymentCardHasAReadyRuneTest()
    {
        var names = CardBehaviorRegistry.GetAll().Where(CoreRuleEngine.HasOptionalUnitPaymentSelection)
            .Select(behavior => behavior.CardNo).Distinct().Order(StringComparer.Ordinal);
        Assert.Equal(new[] { "OGN·146/298", "OGN·150/298", "OGN·207/298", "OGN·231/298", "RAD·125/167", "UNL-170/219" }, names);
    }

    [Fact]
    public void EquivalentBoonWaiversOnlyNeedOnePriceProbe()
    {
        var initial = HandDiscardObserverTests.Put(VenUnitEntryBasicTests.Position("VEN·049"), Source, Glory, "P1", "HAND");
        initial = WithReadyRunes(initial, "P1", RuneIds(3));
        for (var index = 0; index < 8; index++)
            initial = WithBoon(initial, "P1", Payer + index);
        var behavior = Assert.Single(CardBehaviorRegistry.ForCardNo(Glory));
        Assert.Equal(2, CoreRuleEngine.OptionalSacrificePlayCosts(initial, "P1", behavior, Source).Count);
        var requirement = OfferedRequirement(ResolutionResult.BuildPrompts(initial)["P1"]);
        Assert.Equal(8, requirement.GetProperty("boonAdditionalCostGroups").GetArrayLength());
        Assert.Equal(3, requirement.GetProperty("availableManaWithPaymentResources").GetInt32());
        Assert.Equal(3, TapChoices(requirement).Length);
    }

    [Theory]
    [InlineData("OGN·146/298", 2, 0, 0)]
    [InlineData("OGN·146/298", 0, 0, 1)]
    [InlineData("OGN·150/298", 3, 2, 0)]
    [InlineData("OGN·150/298", 3, 0, 2)]
    [InlineData("OGN·231/298", 6, 4, 0)]
    [InlineData("OGN·231/298", 6, 3, 1)]
    [InlineData("RAD·125/167", 7, 1, 0)]
    [InlineData("RAD·125/167", 5, 1, 1)]
    [InlineData("UNL-170/219", 10, 3, 0)]
    [InlineData("UNL-170/219", 4, 0, 1)]
    public async Task RelatedCardsOfferThePayableBranchWithAnEmptyManaPool(string cardNo, int mana, int power, int unitsPaid)
    {
        var initial = HandDiscardObserverTests.Put(VenUnitEntryBasicTests.Position("VEN·049"), Source, cardNo, "P1", "HAND");
        initial = WithWard(initial, "P2");
        // Give Atakhan the actual printed cost of Ledros to reduce.
        initial = RadGearTestPosition.Put(initial, "VICTIM", "OGN·231/298", "P1", "BASE");
        if (cardNo is "OGN·146/298" or "OGN·150/298")
            for (var index = 0; index < Math.Max(1, unitsPaid); index++)
                initial = WithBoon(initial, "P1", Payer + index);
        var runes = RuneIds(mana);
        initial = WithReadyRunes(initial, "P1", runes);
        initial = initial with
        {
            RunePools = new Dictionary<string, RunePool>(initial.RunePools)
            {
                ["P1"] = new(0, 0, new Dictionary<string, int>
                {
                    [cardNo == "OGN·150/298" ? RuneTrait.Orange : RuneTrait.Yellow] = power
                })
            }
        };
        var game = new Driver(initial);
        var requirement = OfferedRequirement(game.PromptFor("P1"));
        var costs = TapChoices(requirement).Take(mana).ToList();
        Assert.Equal(mana, costs.Count);
        if (unitsPaid > 0)
        {
            if (cardNo is "OGN·146/298" or "OGN·150/298")
                costs.AddRange(requirement.GetProperty("boonAdditionalCostGroups").EnumerateArray()
                    .Select(group => group.GetProperty("choiceId").GetString()!));
            else
                costs.Add("DESTROY_FRIENDLY_UNIT:VICTIM");
        }
        await game.PlayQuoted("P1", new PlayCardCommand(Source, cardNo, cardNo == "OGN·146/298" ? ["ALLY"] : [],
            OptionalCosts: costs));
        Assert.All(runes, id => Assert.True(game.State.CardObjects[id].IsExhausted));
        Assert.Equal(RunePool.Empty.Mana, game.State.RunePools["P1"].Mana);
        if (cardNo == "OGN·146/298") await game.Top();
        await game.Replay();
    }

    [Fact]
    public void InTheSamePromptCostRequiresAnUnaffordablePlay()
    {
        var initial = HandDiscardObserverTests.Put(VenUnitEntryBasicTests.Position("VEN·049"), Source, Glory, "P1", "HAND");
        initial = WithReadyRunes(WithBoon(WithWard(initial, "P2"), "P1", Payer), "P1", RuneIds(1));
        var prompt = ResolutionResult.BuildPrompts(initial)["P1"];
        var requirement = OfferedRequirement(prompt);
        var play = Assert.Single(prompt.Candidates!, candidate => candidate.Action == CommandTypes.PlayCard);
        var reasons = JsonSerializer.SerializeToElement(play.Metadata, Wire).GetProperty("unplayableSources");
        var unaffordable = Assert.Single(reasons.EnumerateArray(),
            reason => reason.GetProperty("code").GetString() == "COST");
        Assert.Equal("UNIT", unaffordable.GetProperty("objectId").GetString());

        var engine = new CoreRuleEngine();
        var draw = new PlayCardCommand("UNIT", "VEN·049", [], OptionalCosts: ["TAP_RUNE:" + RuneIds(1)[0]]);
        Assert.False(engine.PreviewPlayCard(initial, "P1", PlayCostPreviewTests.Request(initial, draw)).CanPay);
        var boon = Assert.Single(requirement.GetProperty("boonAdditionalCostGroups").EnumerateArray());
        var glory = new PlayCardCommand(Source, Glory, [Payer], OptionalCosts: [boon.GetProperty("choiceId").GetString()!]);
        Assert.True(engine.PreviewPlayCard(initial, "P1", PlayCostPreviewTests.Request(initial, glory)).CanPay);
    }

    private static JsonElement OfferedRequirement(ActionPromptDto prompt)
    {
        var play = Assert.Single(prompt.Candidates!, candidate => candidate.Action == CommandTypes.PlayCard);
        Assert.Contains(play.Sources!, choice => choice.Id == Source);
        Assert.True(play.Enabled);
        return Assert.Single(JsonSerializer.SerializeToElement(play.Metadata, Wire).GetProperty("sourceRequirements")
            .EnumerateArray(), requirement => requirement.GetProperty("sourceObjectId").GetString() == Source);
    }

    private static string[] TapChoices(JsonElement requirement)
        => requirement.GetProperty("paymentResourceChoices").EnumerateArray()
            .Select(choice => choice.GetProperty("id").GetString()!)
            .Where(id => id.StartsWith("TAP_RUNE:", StringComparison.Ordinal)).ToArray();

    private static string[] RuneIds(int count) => Enumerable.Range(1, count).Select(index => "PAYMENT-RUNE-" + index).ToArray();

    private static MatchState WithReadyRunes(MatchState state, string player, IReadOnlyList<string> ids)
    {
        var cards = new Dictionary<string, CardObjectState>(state.CardObjects);
        var locations = new Dictionary<string, ObjectLocationState>(state.ObjectLocations);
        foreach (var id in ids)
        {
            cards[id] = new(id, cardNo: "OGN·214/298", ownerId: player, controllerId: player,
                tags: [CardObjectTags.RuneCard, "COLOR:yellow"]);
            locations[id] = new(player, "BASE");
        }

        return state with
        {
            CardObjects = cards,
            ObjectLocations = locations,
            PlayerZones = new Dictionary<string, PlayerZones>(state.PlayerZones)
            {
                [player] = state.PlayerZones[player] with { Base = [..state.PlayerZones[player].Base, ..ids] }
            },
            RunePools = new Dictionary<string, RunePool>(state.RunePools) { [player] = RunePool.Empty }
        };
    }

    private static MatchState WithBoon(MatchState state, string player, string id)
    {
        state = RadGearTestPosition.Put(state, id, "UNL-004/219", player, "BASE");
        Assert.True(BoonRules.TryGrant(state.CardObjects[id], state.PlayerZones, state.CardObjects, out var granted));
        return state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) { [id] = granted } };
    }

    private static MatchState WithWard(MatchState state, string player)
    {
        state = RadGearTestPosition.Put(state, Ward, "RAD·125/167", player, "BASE");
        var unit = state.CardObjects[Ward];
        return state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects)
        {
            [Ward] = unit with { Tags = unit.Tags.Append(CardObjectTags.Spellshield).Distinct().ToArray() }
        } };
    }
}
