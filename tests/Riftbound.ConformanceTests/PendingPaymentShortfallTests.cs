using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;
using static Riftbound.ConformanceTests.RadGearTestPosition;
using static Riftbound.ConformanceTests.TriggerPowerRecyclePaymentTests;

namespace Riftbound.ConformanceTests;

// The PAY_COST prompt says what the pool lacks, counted for what the payment is for.
public sealed class PendingPaymentShortfallTests
{
    private const string Arcana = "RAD·010/167", Restorer = "RAD·120/167", Mech = "OGN·088/298", Wellspring = "UNL-186/219";

    // Only the payer is told. Usable is what this payment may spend, restricted resources included.
    // The command taps and recycles as many of the runes offered first as are missing.
    internal static PayCostCommand Shortfall(MatchState state, int mana, int power, bool payable, (int Mana, int Power) usable = default)
    {
        var payment = state.PendingPayment!;
        var prompts = ResolutionResult.BuildPrompts(state);
        Assert.All(prompts.Where(prompt => prompt.Key != payment.PlayerId),
            prompt => { var json = JsonSerializer.Serialize(prompt.Value); Assert.DoesNotContain("missingMana", json, StringComparison.Ordinal);
                Assert.DoesNotContain("usablePool", json, StringComparison.Ordinal); });
        var pay = Assert.Single(prompts[payment.PlayerId].Candidates!, candidate => candidate.Action == CommandTypes.PayCost).Metadata!;
        Assert.Equal((object?)mana, pay["missingMana"]);
        Assert.Equal((object?)power, pay["missingPower"]);
        Assert.Equal((object?)payable, pay["payable"]);
        var pool = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(pay["usablePool"]);
        Assert.Equal(((object?)usable.Mana, (object?)usable.Power), (pool["mana"], pool["power"]));
        Assert.Equal(state.RunePools[payment.PlayerId].PowerByTrait, Assert.IsAssignableFrom<IReadOnlyDictionary<string, int>>(pool["powerByTrait"]));
        var offered = Assert.IsAssignableFrom<IEnumerable<string>>(pay["paymentResourceActionIds"]).ToArray();
        return Pay(state, [..offered.Where(id => id.StartsWith("TAP_RUNE:", StringComparison.Ordinal)).Take(mana),
            payment.LegalPaymentChoiceIds[0],
            ..offered.Where(id => id.StartsWith("RECYCLE_RUNE:", StringComparison.Ordinal)).Take(power)]);
    }

    private static async Task Settle(MatchState state, PayCostCommand command, bool accepted)
    {
        if (!accepted) { await Reject(state, state.PendingPayment!.PlayerId, command); return; }
        var result = await new CoreRuleEngine().ResolveAsync(state,
            new("shortfall", state.PendingPayment!.PlayerId, command.CmdType), command, default);
        Assert.True(result.Accepted, result.ErrorMessage);
        Assert.Contains(result.Events, e => e.Kind is "COST_PAID");
    }

    [Theory]
    [InlineData("ordinary", true)]
    [InlineData("ordinary", false)]
    [InlineData("insight", true)]
    [InlineData("insight", false)]
    [InlineData("tempered", true)]
    [InlineData("tempered", false)]
    public async Task MissingManaIsPayableWhileARuneCanBeTapped(string window, bool ready)
    {
        var state = await PendingPaymentRuneTapTests.Open(window);
        if (!ready)
            foreach (var rune in state.CardObjects.Values.Where(card => card.Tags.Contains(CardObjectTags.RuneCard)).ToArray())
                state = CommonTriggerTimingTests.Change(state, rune.ObjectId, card => card with { IsExhausted = true });
        await Settle(state, Shortfall(state, 1, 0, ready), ready);
    }

    // 牧人的传家宝 asks for experience, which no rune makes up: nothing to tap or recycle, and still not payable.
    [Fact]
    public async Task MissingExperienceLeavesNothingForRunesToPay()
    {
        var confirmed = await TemperedPlayTriggerAuditTests.Confirm(TemperedPlayTriggerAuditTests.PositionFor(gear: "UNL-158/219") with {
            PlayerExperience = new Dictionary<string, int>() });
        var state = (await OfficialGraveyardRecastTests.Top(Pool(confirmed.State, RunePool.Empty))).State;
        Assert.Equal("TEMPERED_EQUIPMENT_PAYMENT", state.PendingPayment!.PaymentWindow);
        await Settle(state, Shortfall(state, 0, 0, false), false);
    }

    // 百炼 takes one power off, so its payment never lacks power. Equipment that asks for more needs runes to recycle offered there.
    [Fact]
    public void NoEquipmentAsksForPowerThatTemperedLeavesToPay()
        => Assert.All(RuntimeCardBehaviorSpecs.Entries, spec => Assert.True(
            !AssembleEquipmentProfileCatalog.TryGet(spec.CardNo, out var profile) || profile.PowerCost <= 1, spec.CardNo));

    // 菲奥娜 names every rune of the payer, so the one of the right color has to come first.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARuneOfTheRightColorComesFirstWhereTheWindowNamesTheRunes(bool yellow)
    {
        var state = (await TriggerPaymentTests.ResolveFioraPowerfulReadyTriggerAsync(
            Runes(TriggerPaymentTests.BuildFioraPowerfulReadyState(includeYellowRune: yellow), ("A-RED", RuneTrait.Red, false)),
            new CoreRuleEngine())).State;
        Assert.Equal("MIGHTY_SKILL_COST", state.PendingPayment!.PaymentWindow);
        Assert.Contains("RECYCLE_RUNE:A-RED", state.PendingPayment.PaymentResourceActionIds);
        await Settle(state, Shortfall(state, 0, 1, yellow), yellow);
    }

    // 不朽凤凰 costs one mana and one red power. Official FAQ: power for playing units pays, for this is playing it.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ResourcesForPlayingUnitsPayToPlayTheUnitItself(bool forUnits)
    {
        var game = new Driver(Pool(DestructionGraveyardFamilyTests.Position(smallTarget: true), forUnits
            ? new(1, 0, new Dictionary<string, int> { [RuneTrait.Red] = 1 }, unitOrEquipmentPlayOnlyPower: 1, unitPlayOrUnitAbilityOnlyMana: 1)
            : new(0, 0, spellOnlyMana: 2, spellOnlyPower: 2)));
        await game.Act("P1", new PlayCardCommand("RAY", DestructionGraveyardFamilyTests.Ray, ["TARGET"]));
        await game.Top();
        Assert.Equal("TRIGGER_COST_CONFIRMATION", game.State.PendingPayment!.PaymentWindow);
        if (!forUnits) { await Reject(game.State, "P1", Shortfall(game.State, 1, 1, false)); return; }
        await game.Act("P1", Shortfall(game.State, 0, 0, true, (1, 1)));
        var pool = game.State.RunePools["P1"];
        Assert.Equal((0, 0), (pool.TotalStoredMana, pool.TotalStoredPower));
        var paid = game.Events().Last(e => e.Event.Kind == "COST_PAID").Event.Payload;
        Assert.Equal((1, 1), (Convert.ToInt32(paid["unitPlayOrUnitAbilityOnlyManaSpent"]), Convert.ToInt32(paid["unitOrEquipmentPlayOnlyPowerSpent"])));
        await game.Top();
        await game.Act("P1", new PlayCardCommand("PHOENIX", DestructionGraveyardFamilyTests.Phoenix, []));
        Assert.Contains("PHOENIX", game.State.PlayerZones["P1"].Base);
        await game.Replay();
    }

    // 细心的修复师 is played for one yellow power. Power for playing spells does not pay for a unit.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PowerForPlayingUnitsPaysTheReplacedCostOfAUnit(bool forUnits)
    {
        var game = new Driver(Pool(Put(Put(Create(), "RESTORER", Restorer, "P1", "GRAVEYARD"), "MECH", Mech, "P1", "HAND"),
            forUnits ? new(7, 0, unitOrEquipmentPlayOnlyPower: 1) : new(7, 0, spellOnlyPower: 1)));
        await game.Act("P1", new PlayCardCommand("MECH", Mech, [], Destination: "BASE"));
        await game.Top();
        Assert.Equal("TRIGGER_TARGET_COST", game.State.PendingPayment!.PaymentWindow);
        await game.Act("P1", Pay(game.State, "PAY"));
        await game.Top();
        Assert.Equal(1, game.State.RunePools["P1"].TotalStoredPower);
        var play = new PlayCardCommand("RESTORER", Restorer, [], Destination: "BASE");
        if (!forUnits)
        {
            await Reject(game.State, "P1", play);
            await game.ColdCheckpoint();
            return;
        }
        await game.Act("P1", play);
        Assert.Equal(0, game.State.RunePools["P1"].TotalStoredPower);
        Assert.Contains("RESTORER", game.State.PlayerZones["P1"].Base);
        await game.Replay();
    }

    [Fact]
    public async Task DrakeDiscountReducesTheAlternativeManaOnlyWhenArcanaIsPlayed()
    {
        const string drake = "OGN·031/298";
        var state = Put(Put(Create(), "ARCANA", Arcana, "P1", "GRAVEYARD"), "MECH", Mech, "P1", "HAND");
        var game = new Driver(Pool(Put(state, "DRAKE", drake, "P1", "HAND"), new(13, 3)));
        await game.Act("P1", new PlayCardCommand("DRAKE", drake, []));
        await game.Top();
        Assert.Null(game.State.PendingPayment);
        await game.Act("P1", new PlayCardCommand("MECH", Mech, []));
        await game.Act("P1", Pay(game.State, "PAY"));
        await game.Top();
        await game.ColdCheckpoint();

        var play = new PlayCardCommand("ARCANA", Arcana, ["MECH"]);
        var quote = new CoreRuleEngine().PreviewPlayCard(game.State, "P1", PlayCostPreviewTests.Request(game.State, play));
        Assert.True(quote.CanPay, quote.Message);
        Assert.Equal(0, quote.Cost!.Mana);
        Assert.Equal(2, quote.Cost.PowerByTrait[RuneTrait.Red]);
        Assert.Equal(2, game.State.RunePools["P1"].TotalPower);
        await game.Act("P1", play);
        Assert.Equal(0, Assert.Single(game.State.StackItems).PlayCost!.PaidMana);
        Assert.Equal(0, game.State.RunePools["P1"].TotalPower);
        await game.Top();
        Assert.Contains("ARCANA", game.State.PlayerZones["P1"].Banished);
        await game.Replay();
    }

    // 禁忌秘术 is played for one mana and two red power, as a spell.
    [Fact]
    public async Task ResourcesForPlayingSpellsPayTheReplacedCostOfASpell()
    {
        var state = Put(Put(Create(), "ARCANA", Arcana, "P1", "GRAVEYARD"), "MECH", Mech, "P1", "HAND");
        state = CommonTriggerTimingTests.Change(state, "ALLY", ally => ally with { IsExhausted = true });
        var game = new Driver(Runes(Pool(state, new(7, 0, spellOnlyMana: 1, spellOnlyPower: 1)),
            ("A-BLUE", RuneTrait.Blue, false), ("B-RED", RuneTrait.Red, false)));
        await game.Act("P1", new PlayCardCommand("MECH", Mech, [], Destination: "BASE"));
        await game.Top();
        Assert.Equal("TRIGGER_TARGET_COST", game.State.PendingPayment!.PaymentWindow);
        await game.Act("P1", Pay(game.State, "PAY"));
        await game.Top();
        await game.Act("P1", new PlayCardCommand("ARCANA", Arcana, ["ALLY"], OptionalCosts: ["RECYCLE_RUNE:B-RED"]));
        Assert.Contains("B-RED", game.State.PlayerZones["P1"].RuneDeck);
        Assert.Equal((0, 0), (game.State.RunePools["P1"].TotalStoredMana, game.State.RunePools["P1"].TotalStoredPower));
        await game.Top();
        Assert.False(game.State.CardObjects["ALLY"].IsExhausted);
        await game.Replay();
    }

    // 涌泉之恨 pays one power of any kind to be played from the graveyard, as 不朽凤凰 does.
    [Fact]
    public async Task PowerForPlayingSpellsPaysToPlayTheSpellAgain()
    {
        var state = Put(Create("OGN·275/298"), "WELLSPRING", Wellspring, "P1", "HAND");
        state = Put(Put(state, "A", "OGN·219/298", "P2", "BATTLEFIELD", "OTHER"), "B", "OGN·219/298", "P2", "BATTLEFIELD", "OTHER");
        var game = new Driver(Pool(CommonTriggerTimingTests.Change(state, "A", unit => unit with { Power = 3 }), new(4, 0, spellOnlyPower: 2)));
        await game.Act("P1", new PlayCardCommand("WELLSPRING", Wellspring, ["A"]));
        await game.Top();
        await game.Act("P1", Shortfall(game.State, 0, 0, true, (0, 1)));
        Assert.Equal(0, game.State.RunePools["P1"].TotalStoredPower);
        await game.Top();
        await game.Act("P1", new PlayCardCommand("WELLSPRING", Wellspring, ["B"]));
        await game.Top();
        Assert.Contains("B", game.State.PlayerZones["P2"].Graveyard);
        await game.Replay();
    }

    [Theory]
    [InlineData("RECYCLE_RUNE:RED", "TAP_RUNE:BLUE", "RUNE_RECYCLED", "RUNE_TAPPED")]
    [InlineData("TAP_RUNE:BLUE", "RECYCLE_RUNE:RED", "RUNE_TAPPED", "RUNE_RECYCLED")]
    public async Task RunesAreTappedAndRecycledInTheOrderSubmitted(string first, string second, string firstEvent, string secondEvent)
    {
        var game = new Driver(Runes(Pool(DestructionGraveyardFamilyTests.Position(smallTarget: true),
            new(1, 0, new Dictionary<string, int> { [RuneTrait.Red] = 1 })), ("RED", RuneTrait.Red, false), ("BLUE", RuneTrait.Blue, true)));
        await game.Act("P1", new PlayCardCommand("RAY", DestructionGraveyardFamilyTests.Ray, ["TARGET"]));
        await game.Top();
        await game.Act("P1", Pay(game.State, first, "PAY", second));
        Assert.Equal(new[] { firstEvent, secondEvent, "COST_PAID" }, game.Events().Select(e => e.Event.Kind)
            .Where(kind => kind is "RUNE_TAPPED" or "RUNE_RECYCLED" or "COST_PAID").TakeLast(3));
        await game.Replay();
    }
}
