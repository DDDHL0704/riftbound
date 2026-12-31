using System.Text.Json;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;
using static Riftbound.ConformanceTests.RadGearTestPosition;

namespace Riftbound.ConformanceTests;

public sealed class LegacyLuxRepeatTests
{
    private const string Lux = "LGC·223/239", Echo = "ECHO:SOURCE:LEGEND";
    private const string Signpost = "FORGOTTEN_SIGNPOST_EXHAUST_MOVE_FRIENDLY_UNIT";
    private const string Exhaust = CoreRuleEngine.ExhaustFriendlyUnitOptionalCostPrefix + "ANCHOR";
    private const string Return = "OGN·104/298";
    private const string Rune = "P1-RUNE-OGN-089-298-01";
    private const string TapRune = "TAP_RUNE:" + Rune, RecycleRune = "RECYCLE_RUNE:" + Rune;

    private const string Strength = "SFD·034/221";
    private static UnitedRepeatScope Preview() => new(Signpost);

    private static async Task<MatchState> Position(int mana = 20, int power = 20)
    {
        var catalog = await OfficialCardCatalogLoader.LoadFromFileAsync(
            Path.Combine(AppContext.BaseDirectory, "Fixtures", "lgc.json"));
        var lux = Assert.Single(catalog.Cards, c => c.CardNo == Lux);
        Assert.Equal("德玛西亚之光", lux.CardName);
        Assert.Equal("拉克丝", lux.Hero);
        Assert.Equal("在一场你或一名盟友{{结阵}}过的法术对决期间，你打出的每个法术和技能都具有{{回响}}{{2}}{{A}}。\n"
            + "（如果该法术对决以不少于两名友方单位开始，则你可以选择支付此额外费用，以重复其效果。）", lux.CardEffect);
        var state = Put(LegacyUnitedTests.Position(), "SIGN", "UNL-045/219", "P1", "BASE");
        state = Put(state, "RETURN", Return, "P1", "HAND");
        state = Put(state, "ANCHOR", "OGN·219/298", "P1", "BATTLEFIELD", "BF");
        foreach (var id in new[] { "A", "B" })
            state = Put(state, id, "OGN·219/298", "P1", "BASE");
        return state with {
            RunePools = new Dictionary<string, RunePool>(state.RunePools) { ["P1"] = new(mana, power) },
            CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
                ["LEGEND"] = PrintedCardFactory.Create("LEGEND", "P1", lux) },
            PlayerZones = new Dictionary<string, PlayerZones>(state.PlayerZones) {
                ["P1"] = state.PlayerZones["P1"] with { LegendZone = ["LEGEND"] } },
            ObjectLocations = new Dictionary<string, ObjectLocationState>(state.ObjectLocations) {
                ["LEGEND"] = new("P1", "LEGEND") } };
    }

    private static ActivateAbilityCommand Move(string? repeat = "B")
        => new("SIGN", Signpost, ["A"], repeat is null ? [Exhaust] : [Exhaust, Echo]) {
            RepeatTargetObjectIds = repeat is null ? null : [repeat] };

    private static JsonElement SignRequirement(Driver game)
    {
        var skill = Assert.Single(game.PromptFor("P1").Candidates!, c => c.Action == CommandTypes.ActivateAbility);
        var sources = JsonSerializer.SerializeToElement(skill.Metadata!["sourceRequirements"]);
        return Assert.Single(sources.EnumerateArray(), entry => entry.GetProperty("sourceObjectId").GetString() == "SIGN");
    }

    private static bool OffersSkillRepeat(Driver game)
        => SignRequirement(game).GetProperty("optionalCostChoices").EnumerateArray().Any(c => c.GetProperty("Id").GetString() == Echo);

    [Fact]
    public async Task ExistingSyndraAndPrintedEchoKeepTheirEntireStreamWithoutTheLegend()
    {
        using var scope = Preview();
        await LegacyUnitedTests.AssertSyndraStream(true);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OneActivationPaysTheUnitAndEquipmentOnceAndOnlyRepeatsTheEffect(bool pay)
    {
        using var scope = Preview();
        var game = new Driver(await Position(2, 1));
        await LegacyUnitedTests.Open(game);
        var choice = Assert.Single(SignRequirement(game).GetProperty("optionalCostChoices").EnumerateArray(),
            entry => entry.GetProperty("Id").GetString() == Echo);
        Assert.Contains("2 法力 + 1 任意符能", choice.GetProperty("Label").GetString());
        var before = game.Events().Length;
        var cards = game.State.CardObjects;
        await game.Act("P1", Move(pay ? "B" : null));
        var item = Assert.Single(game.State.StackItems);
        Assert.Equal(StackObjectRules.ActivationId(item.SimpleActivation!.AcquiredTick, "SIGN", "PRINTED"), item.StackItemId);
        var events = game.Events().Skip(before).Select(row => row.Event).ToArray();
        Assert.Single(events, e => e.Kind == "ABILITY_ACTIVATED");
        Assert.Single(events, e => e.Kind == "STACK_ITEM_ADDED");
        Assert.Single(events, e => e.Kind == "UNIT_EXHAUSTED");
        Assert.Single(events, e => e.Kind == "EQUIPMENT_EXHAUSTED");
        var payment = Assert.Single(events, e => e.Kind == "COST_PAID");
        Assert.Equal(0, payment.Payload["baseManaCost"]);
        Assert.Equal(pay ? 2 : 0, payment.Payload["totalManaCost"]);
        Assert.Equal(pay, Assert.IsType<string[]>(payment.Payload["optionalCosts"]).Contains(Echo));
        Assert.Equal(pay ? 0 : 2, game.State.RunePools["P1"].Mana);
        Assert.Equal(pay ? 1 : 0, payment.Payload["totalPowerCost"]);
        Assert.Equal(pay ? 1 : 0, payment.Payload["genericPower"]);
        Assert.Equal(pay ? 0 : 1, game.State.RunePools["P1"].TotalPower);
        Assert.Equal(pay ? 2 : 1, item.EffectRepeatCount);
        Assert.Equal(pay, item.OptionalCosts.Contains(Echo));
        Assert.True(game.State.CardObjects["SIGN"].IsExhausted);
        Assert.True(game.State.CardObjects["ANCHOR"].IsExhausted);
        Assert.Equal("BASE", game.State.ObjectLocations["A"].Zone);
        if (pay)
        {
            Assert.Equal(2, payment.Payload["repeatMana"]);
            Assert.Equal(1, payment.Payload["repeatPower"]);
            var plan = Assert.Single(OfficialInsightAndSpellLockTests.Restore(game.State).StackItems).RepeatExecutions!;
            Assert.Equal(["A", "B"], plan.Select(e => Assert.Single(e.TargetObjectIds)));
            Assert.All(plan, execution => {
                var id = Assert.Single(execution.TargetObjectIds);
                Assert.Equal(cards[id].ObjectGeneration, execution.TargetGenerations[id]);
            });
            var forged = item with { RepeatExecutions = [plan[0], plan[0]] };
            Assert.Contains("skill repeat differs from accepted payment",
                ArmamentGrantedCombatTriggerTests.Errors(game, game.State with { StackItems = [forged] }));
        }
        await game.ColdCheckpoint();
        await game.Top();
        Assert.Equal("BF", game.State.ObjectLocations["A"].BattlefieldObjectId);
        Assert.Equal(pay ? "BF" : null, game.State.ObjectLocations["B"].BattlefieldObjectId);
        Assert.Equal(pay ? 2 : 1, game.Events().Count(e => e.Event.Kind == "ABILITY_RESOLVED"));
        Assert.DoesNotContain(game.Events(), e => e.Event.Kind == "SPELL_EXECUTION_COMPLETED");
        Assert.Empty(game.State.CardPlays.Finalized);
        await game.ColdCheckpoint();
        await game.Replay();
    }

    [Theory]
    [InlineData("A", "B")]
    [InlineData("B", "A")]
    public async Task EachExecutionRechecksItsOwnTargetAfterAResponse(string returned, string other)
    {
        using var scope = Preview();
        var game = new Driver(await Position());
        await LegacyUnitedTests.Open(game);
        await game.Act("P1", Move());
        await game.PlayQuoted("P1", new PlayCardCommand("RETURN", Return, [returned]));
        await game.Top();
        Assert.Contains(returned, game.State.PlayerZones["P1"].Hand);
        await game.ColdCheckpoint();
        foreach (var snapshot in new[] { game.SnapshotFor("P2"), ResolutionResult.BuildSpectatorSnapshot(game.State) })
        {
            var skill = JsonSerializer.SerializeToElement(Assert.Single(snapshot.Stack));
            var rows = skill.GetProperty("repeatExecutions");
            var hidden = rows[returned == "A" ? 0 : 1];
            Assert.Equal("HIDDEN", hidden.GetProperty("targetObjectIds")[0].GetString());
            Assert.Equal(JsonValueKind.Null, hidden.GetProperty("targetValidity")[0].ValueKind);
            Assert.Equal(other, rows[other == "A" ? 0 : 1].GetProperty("targetObjectIds")[0].GetString());
        }
        await game.Top();
        Assert.Contains(returned, game.State.PlayerZones["P1"].Hand);
        Assert.Equal("BF", game.State.ObjectLocations[other].BattlefieldObjectId);
        Assert.Equal(2, game.Events().Count(e => e.Event.Kind == "ABILITY_EXECUTION_COMPLETED"));
        Assert.Equal(Return, Assert.Single(game.State.CardPlays.Finalized).CardNo);
        await game.Replay();
    }

    [Fact]
    public async Task RepeatTargetIsChosenBeforeTheSignpostExhaustsTheUnitForPayment()
    {
        using var scope = Preview();
        var state = Put(await Position(), "IRELIA", "SFD·057/221", "P1", "BASE");
        var game = new Driver(Put(state, "RIVEN", "RAD·114/167", "P1", "BASE"));
        await LegacyUnitedTests.Open(game);
        await CommonTriggerTimingTests.Settle(game, "PAY");
        var riven = game.State.CardObjects["RIVEN"].Power;
        var irelia = game.State.CardObjects["IRELIA"].Power;
        await game.Act("P1", Move("IRELIA"));
        // CN 403.2, 405, 383.4.b. Only the repeat targets Irelia. The later cost triggers Riven.
        Assert.Empty(game.State.TriggerQueue);
        Assert.Equal(["SIGN", "IRELIA", "RIVEN"], game.State.StackItems.Select(i => i.SourceObjectId));
        await game.ColdCheckpoint();
        await game.Top();
        Assert.Equal(riven + 1, game.State.CardObjects["RIVEN"].Power);
        Assert.Equal(irelia, game.State.CardObjects["IRELIA"].Power);
        await game.Top();
        Assert.Equal(irelia + 1, game.State.CardObjects["IRELIA"].Power);
        await game.Top();
        Assert.Equal("BF", game.State.ObjectLocations["IRELIA"].BattlefieldObjectId);
        await game.Replay();
    }

    [Fact]
    public async Task SpellAndSkillInTheSameShowdownEachRequireTheirOwnPayment()
    {
        using var scope = Preview();
        var game = new Driver(await Position(5, 2));
        await LegacyUnitedTests.Open(game);
        await game.Act("P1", Move("A"));
        Assert.Equal(3, game.State.RunePools["P1"].Mana);
        Assert.Equal(1, game.State.RunePools["P1"].TotalPower);
        await game.PlayQuoted("P1", new PlayCardCommand("RETURN", Return, ["B"],
            OptionalCosts: [Echo], RepeatChoices: [new("", ["SECOND"])]));
        Assert.Equal(0, game.State.RunePools["P1"].Mana);
        Assert.Equal(0, game.State.RunePools["P1"].TotalPower);
        await game.Top();
        Assert.Single(game.State.BattleState.AttackerObjectIds);
        Assert.True(UnitedScope.MetAtOpening(game.State, "P1", Lux, "UNITED"));
        await game.ColdCheckpoint();
        await game.Top();
        Assert.Equal("BF", game.State.ObjectLocations["A"].BattlefieldObjectId);
        var events = game.Events();
        foreach (var kind in new[] { "ABILITY_EXECUTION_COMPLETED", "SPELL_EXECUTION_COMPLETED" })
            Assert.Equal([0, 1], events.Where(row => row.Event.Kind == kind)
                .Select(row => Assert.IsType<int>(row.Event.Payload["executionIndex"])));
        Assert.Single(game.State.CardPlays.Finalized);
        await game.Replay();
    }

    [Fact]
    public async Task InvalidOrUnpaidRepeatCannotSpendTheOriginalCosts()
    {
        using var scope = Preview();
        var game = new Driver(await Position());
        await LegacyUnitedTests.Open(game);
        foreach (var id in new[] { "ENEMY", "ANCHOR", "SIGN", "missing" })
            await Reject(game.State, "P1", Move(id));
        await Reject(game.State, "P1", Move() with { RepeatTargetObjectIds = ["A", "B"] });
        await Reject(game.State, "P1", Move() with { OptionalCosts = [Exhaust] });
        await Reject(game.State, "P1", Move() with { OptionalCosts = [Exhaust, Echo, Echo] });
        await Reject(game.State, "P1", Move() with { OptionalCosts = [Echo] });
        await Reject(game.State, "P1", Move() with { RepeatTargetObjectIds = null });
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 0)]
    public async Task MissingEitherResourceCannotPayForTheRepeat(int mana, int power)
    {
        using var scope = Preview();
        var game = new Driver(await Position(mana, power));
        await LegacyUnitedTests.Open(game);
        Assert.False(OffersSkillRepeat(game));
        await Reject(game.State, "P1", Move());
        var spell = new Driver(await Position(mana + 1, power));
        await LegacyUnitedTests.Open(spell);
        var play = new PlayCardCommand("RETURN", Return, ["A"], OptionalCosts: [Echo],
            RepeatChoices: [new("", ["B"])]);
        var quote = new CoreRuleEngine().PreviewPlayCard(spell.State, "P1", PlayCostPreviewTests.Request(spell.State, play));
        Assert.False(quote.CanPay);
        Assert.Equal(2 - mana, quote.Cost!.MissingMana);
        Assert.Equal(1 - power, quote.Cost.MissingPower);
        await Reject(spell.State, "P1", play);
        await spell.ColdCheckpoint();
        await game.Act("P1", Move(null));
        await game.Top();
        Assert.Equal(mana, game.State.RunePools["P1"].Mana);
        Assert.Equal(power, game.State.RunePools["P1"].TotalPower);
        Assert.Equal("BASE", game.State.ObjectLocations["B"].Zone);
        await game.Replay();
    }

    [Fact]
    public async Task ASpireOnAnotherFieldDiscountsTheSkillEchoButKeepsItsPower()
    {
        using var scope = Preview();
        var game = new Driver(Put(await Position(1, 1), "BF", "SFD·211/221", "P1", "BATTLEFIELD", "BF"));
        await LegacyUnitedTests.Open(game);
        Assert.Equal("OTHER", game.State.SpellDuelState.BattlefieldObjectId);
        var choice = Assert.Single(SignRequirement(game).GetProperty("optionalCostChoices").EnumerateArray(),
            entry => entry.GetProperty("Id").GetString() == Echo);
        Assert.Contains("1 法力 + 1 任意符能", choice.GetProperty("Label").GetString());
        var before = game.Events().Length;
        await game.Act("P1", Move());
        var payment = Assert.Single(game.Events().Skip(before), row => row.Event.Kind == "COST_PAID").Event.Payload;
        Assert.Equal(1, payment["repeatMana"]);
        Assert.Equal(1, payment["totalManaCost"]);
        Assert.Equal(1, payment["repeatPower"]);
        Assert.Equal(1, payment["totalPowerCost"]);
        Assert.Equal(0, game.State.RunePools["P1"].Mana);
        Assert.Equal(0, game.State.RunePools["P1"].TotalPower);
        await game.ColdCheckpoint();
        await game.Top();
        Assert.Equal("BF", game.State.ObjectLocations["A"].BattlefieldObjectId);
        Assert.Equal("BF", game.State.ObjectLocations["B"].BattlefieldObjectId);
        await game.Replay();
    }

    [Fact]
    public async Task OneRuneAloneDoesNotOfferAnUnaffordableRepeatOrItsRuneActions()
    {
        using var scope = Preview();
        var game = new Driver(Put(await Position(0, 0), Rune, "OGN·089/298", "P1", "BASE"));
        await LegacyUnitedTests.Open(game);
        var prompt = SignRequirement(game);
        Assert.DoesNotContain(prompt.GetProperty("optionalCostChoices").EnumerateArray(),
            c => c.GetProperty("Id").GetString() is Echo or TapRune or RecycleRune);
        Assert.Empty(prompt.GetProperty("paymentResourceChoices").EnumerateArray());
        await Reject(game.State, "P1", Move() with { OptionalCosts = [Exhaust, Echo, TapRune, RecycleRune] });
        await game.Act("P1", Move(null));
        await game.ColdCheckpoint();
        await game.Top();
        Assert.Equal("BF", game.State.ObjectLocations["A"].BattlefieldObjectId);
        Assert.Equal("BASE", game.State.ObjectLocations["B"].Zone);
        Assert.False(game.State.CardObjects[Rune].IsExhausted);
        await game.Replay();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AFreeSkillOffersTheRuneActionsNeededOnlyByItsRepeat(bool spire)
    {
        using var scope = Preview();
        var state = Put(await Position(spire ? 0 : 1, 0), Rune, "OGN·089/298", "P1", "BASE");
        if (spire) state = Put(state, "BF", "SFD·211/221", "P1", "BATTLEFIELD", "BF");
        var game = new Driver(state);
        await LegacyUnitedTests.Open(game);
        Assert.True(OffersSkillRepeat(game));
        Assert.Equal(1, SignRequirement(game).GetProperty("availablePowerWithPaymentResources").GetInt32());
        var choices = SignRequirement(game).GetProperty("paymentResourceChoices").EnumerateArray()
            .Select(choice => choice.GetProperty("Id").GetString()).ToArray();
        Assert.Contains(TapRune, choices);
        Assert.Contains(RecycleRune, choices);
        await game.Act("P1", Move() with { OptionalCosts = [Exhaust, Echo, TapRune, RecycleRune] });
        Assert.Contains(Rune, game.State.PlayerZones["P1"].RuneDeck);
        Assert.Equal(0, game.State.RunePools["P1"].Mana);
        Assert.Equal(0, game.State.RunePools["P1"].TotalPower);
        await game.ColdCheckpoint();
        await game.Top();
        Assert.Equal("BF", game.State.ObjectLocations["B"].BattlefieldObjectId);
        await game.Replay();
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task PrintedAndUnitedEchoAreIndependentlyQuotedPaidAndResolved(bool printed, bool granted)
    {
        using var scope = Preview();
        var game = new Driver(Put(await Position(6, 1), "SPELL", Strength, "P1", "HAND"));
        await LegacyUnitedTests.Open(game);
        var candidate = Assert.Single(game.PromptFor("P1").Candidates!, c => c.Action == CommandTypes.PlayCard);
        var rows = JsonSerializer.SerializeToElement(candidate.Metadata!["sourceRequirements"], JsonSerializerOptions.Web);
        var row = Assert.Single(rows.EnumerateArray(), r => r.GetProperty("sourceObjectId").GetString() == "SPELL");
        var options = row.GetProperty("optionalCostChoices").EnumerateArray();
        Assert.Contains(options, c => c.GetProperty("id").GetString() == "ECHO");
        var lux = Assert.Single(options, c => c.GetProperty("id").GetString() == Echo);
        Assert.Equal("德玛西亚之光回响：2 法力 + 1 任意符能", lux.GetProperty("label").GetString());
        var costs = new List<string>();
        if (printed) costs.Add("ECHO");
        if (granted) costs.Add(Echo);
        var play = new PlayCardCommand("SPELL", Strength, ["ALLY"], OptionalCosts: costs,
            RepeatChoices: costs.Count switch { 0 => null, 1 => [new("", ["A"])], _ => [new("", ["A"]), new("", ["B"])] });
        var quote = new CoreRuleEngine().PreviewPlayCard(game.State, "P1", PlayCostPreviewTests.Request(game.State, play));
        Assert.True(quote.CanPay, quote.Message);
        Assert.Equal(2 + costs.Count * 2, quote.Cost!.Mana);
        Assert.Equal(granted ? 1 : 0, quote.Cost.GenericPower);
        await game.PlayQuoted("P1", play);
        var receipt = Assert.Single(game.Events(), e => e.Event.Kind == "COST_PAID"
            && Equals(e.Event.Payload.GetValueOrDefault("sourceObjectId"), "SPELL")).Event.Payload;
        Assert.Equal(quote.Cost.Mana, receipt["totalManaCost"]);
        Assert.Equal(quote.Cost.GenericPower, receipt["totalPowerCost"]);
        Assert.Equal(costs, Assert.IsType<string[]>(receipt["optionalCosts"]));
        Assert.Equal(6 - quote.Cost.Mana, game.State.RunePools["P1"].Mana);
        Assert.Equal(1 - quote.Cost.GenericPower, game.State.RunePools["P1"].TotalPower);
        var item = Assert.Single(game.State.StackItems);
        Assert.Equal(1 + costs.Count, item.EffectRepeatCount);
        await game.ColdCheckpoint();
        var before = game.State.CardObjects;
        await game.Top();
        Assert.Equal(before["ALLY"].Power + 2, game.State.CardObjects["ALLY"].Power);
        Assert.Equal(before["A"].Power + (costs.Count >= 1 ? 2 : 0), game.State.CardObjects["A"].Power);
        Assert.Equal(before["B"].Power + (costs.Count == 2 ? 2 : 0), game.State.CardObjects["B"].Power);
        // 普通结算也加战力，只有逐次执行的法术才记录每次完成事件。
        var completed = game.Events().Where(e => e.Event.Kind == "SPELL_EXECUTION_COMPLETED");
        if (costs.Count == 0)
        {
            Assert.Null(item.RepeatExecutions);
            Assert.Empty(completed);
        }
        else
            Assert.Equal(Enumerable.Range(0, 1 + costs.Count),
                completed.Select(e => Assert.IsType<int>(e.Event.Payload["executionIndex"])));
        Assert.Single(game.State.CardPlays.Finalized);
        await game.Replay();
    }

    [Fact]
    public async Task OnlyAnExplicitGrantAtTheControllersUnitedOpeningEnablesTheChoice()
    {
        var initial = await Position();
        Assert.False(PrintedCardFactory.TryCreate("LEGEND", "P1", Lux, out _));
        Assert.DoesNotContain((await OfficialCardCatalog.LoadRuntimeAsync()).Cards, c => c.CardNo == Lux);
        using (new UnitedScope((Lux, "UNITED")))
        {
            var game = new Driver(initial);
            await LegacyUnitedTests.Open(game);
            Assert.True(UnitedScope.MetAtOpening(game.State, "P1", Lux, "UNITED"));
            await Reject(game.State, "P1", Move());
        }
        using (Preview())
        {
            await Reject(initial, "P1", Move());
            var game = new Driver(initial);
            await LegacyUnitedTests.Open(game, group: false);
            Assert.False(OffersSkillRepeat(game));
            await Reject(game.State, "P1", Move());
        }
        Assert.False(UnitedRepeatScope.Enabled);
    }

    [Fact]
    public async Task SpellUsesExistingPaymentAndRepeatWithoutDuplicatingPlayHistory()
    {
        using var scope = Preview();
        var game = new Driver(await Position());
        await LegacyUnitedTests.Open(game);
        var mana = game.State.RunePools["P1"].Mana;
        await game.PlayQuoted("P1", new PlayCardCommand("RETURN", Return, ["A"],
            OptionalCosts: [Echo], RepeatChoices: [new("", ["B"])]));
        Assert.Equal(mana - 1 - 2, game.State.RunePools["P1"].Mana);
        Assert.Equal(2, Assert.Single(game.State.StackItems).EffectRepeatCount);
        await game.ColdCheckpoint();
        await game.Top();
        Assert.Contains("A", game.State.PlayerZones["P1"].Hand);
        Assert.Contains("B", game.State.PlayerZones["P1"].Hand);
        Assert.Equal(2, game.Events().Count(e => e.Event.Kind == "SPELL_EXECUTION_COMPLETED"));
        Assert.Equal(Return, Assert.Single(game.State.CardPlays.Finalized).CardNo);
        Assert.Equal(Return, Assert.Single(game.State.CardPlays.Resolved).CardNo);
        await game.Replay();
    }
}
