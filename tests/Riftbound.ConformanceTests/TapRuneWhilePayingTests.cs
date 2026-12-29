using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using static Riftbound.ConformanceTests.RadGearTestPosition;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

/// <summary>
/// CN 164.2, 430.3: a rune is tapped for 1 mana and recycled for 1 power, both whenever a resolving effect asks to be paid.
/// Whoever recycles a ready rune here may tap it first and keep the mana.
/// </summary>
public sealed class TapRuneWhilePayingTests
{
    private const string Rune = "OGN·007/298";
    private const string Weapon = "OGN·023/298";
    private const string Revenge = "OGN·229/298";

    [Theory]
    [InlineData("SPELL_CONTROL", "PAY:RUNE:RUNE")]
    [InlineData("LEGEND", "SETT:ALLY:LEGEND:RUNE:RUNE")]
    [InlineData("WEAPON", "PAID_RECALL:ALLY:")]
    [InlineData("ALTAR", "RECYCLE_RUNE:RUNE", "ALTAR:ALLY:BF")]
    public async Task ARuneIsTappedBeforeItIsRecycled(string card, params string[] pay)
    {
        var game = await Asked(card);
        var mana = game.State.RunePools["P1"].Mana;
        await Choose(game, "TAP_RUNE:RUNE");
        Assert.True(game.State.PendingRuleChoice!.Request.Preview!.CardObjects["RUNE"].IsExhausted);
        Assert.DoesNotContain(game.State.PendingRuleChoice.Request.Options, option => option.Id == "TAP_RUNE:RUNE");
        foreach (var option in pay) await Choose(game, option);
        if (card == "SPELL_CONTROL")
        {
            await Choose(game, "KEEP_ALL");
            Assert.Equal("P1", Assert.Single(game.State.StackItems).ControllerId);
        }
        else Assert.Contains("ALLY", game.State.PlayerZones["P1"].Base);
        Assert.Equal((mana + 1, 0), (game.State.RunePools["P1"].Mana, game.State.RunePools["P1"].TotalPower));
        Assert.Contains("RUNE", game.State.PlayerZones["P1"].RuneDeck);
        Assert.Single(game.Events(), e => e.Event.Kind == "RUNE_TAPPED");
        await game.Replay();
    }

    [Fact]
    public async Task DecliningTheAltarAfterRecyclingKeepsSivirsSingleTrigger()
    {
        var game = await Asked("ALTAR", state => Put(state, "SIVIR", "SFD·203/221", "P1", "LEGEND"));
        await Choose(game, "RECYCLE_RUNE:RUNE");
        Assert.Contains(game.State.PendingRuleChoice!.Request.Options, o => o.Id == "ALTAR:ALLY:BF");
        await game.ColdCheckpoint();
        await Choose(game, "DECLINE");
        Assert.Contains("ALLY", game.State.PlayerZones["P1"].Graveyard);
        Assert.Contains("RUNE", game.State.PlayerZones["P1"].RuneDeck);
        Assert.Single(game.Events(), e => e.Event.Kind == "RUNE_RECYCLED");
        Assert.Single(game.Events(), e => e.Event.Kind == "TRIGGER_QUEUED"
            && Equals(e.Event.Payload.GetValueOrDefault("effectKind"), "SIVIR_RUNE_RECYCLE_GOLD"));
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["SIVIR"]));
        await game.Top();
        Assert.Single(game.Events(), e => e.Event.Kind == "EQUIPMENT_TOKEN_CREATED");
        await game.Replay();
    }

    [Fact]
    public async Task TheManaOfATappedRunePaysThroughAncientStele()
    {
        var game = await Asked("LEGEND", state => Put(state, "STELE", P4ActivatedAbilityCatalog.AncientSteleCardNo, "P1", "BASE"), mana: 4);
        await Choose(game, "TAP_RUNE:RUNE");
        await Choose(game, "RESOURCE:STELE:", ":" + P4ActivatedAbilityCatalog.AncientSteleConversionOptionalCostPrefix + "1");
        await Choose(game, "SETT:ALLY:LEGEND:ANY");
        Assert.Equal((0, 0), (game.State.RunePools["P1"].Mana, game.State.RunePools["P1"].TotalPower));
        Assert.Contains("RUNE", game.State.PlayerZones["P1"].Base);
        Assert.Contains("ALLY", game.State.PlayerZones["P1"].Base);
        await game.Replay();
    }

    [Theory]
    [InlineData("PAY:RUNE:READY", false)]
    [InlineData("PAY:RUNE:SPENT", true)]
    [InlineData("PAY", true)]
    [InlineData("DECLINE", false)]
    public async Task TheWeaponPayerChoosesTheRuneAfterControlChanges(string payment, bool hasRedPower)
    {
        var game = new Driver(TransferPosition(hasRedPower));
        await TransferAndDestroy(game);
        CheckPayments();
        Assert.DoesNotContain(game.State.PendingRuleChoice!.Request.Options, o => o.Id == "TAP_RUNE:SPENT");
        var mana = game.State.RunePools["P1"].Mana;
        await Choose(game, "TAP_RUNE:READY");
        await game.ColdCheckpoint();
        CheckPayments();
        await Choose(game, payment);
        Assert.Equal(payment != "DECLINE", game.State.PlayerZones["P2"].Base.Contains("ALLY"));
        Assert.Equal(payment == "DECLINE", game.State.PlayerZones["P1"].Graveyard.Contains("ALLY"));
        Assert.Equal(mana + 1, game.State.RunePools["P1"].Mana);
        Assert.Equal(payment == "PAY:RUNE:READY", game.State.PlayerZones["P1"].RuneDeck.Contains("READY"));
        Assert.Equal(payment == "PAY:RUNE:SPENT", game.State.PlayerZones["P1"].RuneDeck.Contains("SPENT"));
        Assert.Equal(hasRedPower && payment != "PAY" ? 1 : 0, game.State.RunePools["P1"].TotalPower);
        await game.Replay();

        void CheckPayments()
        {
            var request = game.State.PendingRuleChoice!.Request;
            Assert.Equal("P1", request.PlayerId);
            var candidate = Assert.Single(game.PromptFor("P1").Candidates!, c => c.Action == CommandTypes.PayCost);
            var choices = Assert.Single(candidate.SelectionSteps!).Choices;
            if (hasRedPower) Check("PAY", ["ALLY"]);
            else Assert.DoesNotContain(choices, c => c.Id == "PAY");
            foreach (var id in new[] { "READY", "SPENT" })
            {
                Assert.Contains(id, Assert.Single(request.Options, o => o.Id == "PAY:RUNE:" + id).Label);
                Check("PAY:RUNE:" + id, ["ALLY", id]);
            }

            void Check(string option, string[] ids)
            {
                Assert.Equal(ids, Assert.Single(request.Options, o => o.Id == option).ObjectIds);
                Assert.Equal(ids, Assert.Single(choices, c => c.Id == option).ObjectIds);
            }
        }
    }

    [Fact]
    public async Task TheUnitControllerOrdersTwoWeaponsButCannotDeclineForTheirPayer()
    {
        var state = Put(Put(TransferPosition(true), "SECOND", Weapon, "P1", "BASE"), "COST", "OGN·048/298", "P1", "HAND");
        var game = new Driver(state);
        await Arm(game, "SECOND", "COST");
        await TransferAndDestroy(game);

        var order = game.State.PendingRuleChoice!.Request;
        Assert.Equal("P2", order.PlayerId);
        Assert.Equal(0, order.PowerCost);
        Assert.Equal(2, order.Options.Count);
        Assert.All(order.Options, o => {
            Assert.StartsWith("PAID_RECALL:ALLY:", o.Id);
            Assert.DoesNotContain("RUNE:", o.Id);
            Assert.Equal("ALLY", Assert.Single(o.ObjectIds!));
        });
        await Choose(game, order.Options[1].Id);
        Assert.Equal("P1", game.State.PendingRuleChoice!.Request.PlayerId);
        await Choose(game, "DECLINE");
        await game.ColdCheckpoint();
        Assert.Equal("P1", game.State.PendingRuleChoice!.Request.PlayerId);
        await Choose(game, "PAY");
        Assert.Contains("ALLY", game.State.PlayerZones["P2"].Base);
        Assert.Equal(0, game.State.RunePools["P1"].TotalPower);
        await game.Replay();
    }

    [Theory]
    [InlineData("PAY")]
    [InlineData("DECLINE")]
    public async Task DecliningSettLeavesTheOtherPlayersWeaponToItsPayer(string answer)
    {
        var state = Put(TransferPosition(true), "SETT", "OGN·269/298", "P2", "LEGEND");
        var game = new Driver(state with {
            CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
                ["ALLY"] = state.CardObjects["ALLY"] with { Tags = [.. state.CardObjects["ALLY"].Tags, CardObjectTags.Boon] } } });
        await TransferAndDestroy(game);
        var order = game.State.PendingRuleChoice!.Request;
        Assert.Equal("P2", order.PlayerId);
        Assert.Contains(order.Options, o => o.Id == "SETT:ALLY:SETT:ANY");
        Assert.Single(order.Options, o => o.Id.StartsWith("PAID_RECALL:ALLY:", StringComparison.Ordinal));
        await Choose(game, "DECLINE");
        await game.ColdCheckpoint();
        Assert.Equal("P1", game.State.PendingRuleChoice!.Request.PlayerId);
        await Choose(game, answer);
        Assert.Null(game.State.PendingRuleChoice);
        Assert.False(game.State.CardObjects["SETT"].IsExhausted);
        Assert.Equal(answer == "PAY", game.State.PlayerZones["P2"].Base.Contains("ALLY"));
        Assert.Equal(answer == "DECLINE", game.State.PlayerZones["P1"].Graveyard.Contains("ALLY"));
        await game.Replay();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NonRedRuneCanFundTheWeaponThroughBothConverters(bool donated)
    {
        var state = Put(TransferPosition(false, "UNL-R03", 3), "ANOMALY", P4ActivatedAbilityCatalog.HextechAnomalyCardNo, "P1", "BASE");
        var game = new Driver(Put(state, "STELE", P4ActivatedAbilityCatalog.AncientSteleCardNo, "P1", "BASE"));
        if (donated) await TransferAndDestroy(game);
        else
        {
            await game.TapRunes("P1", ["SPENT"]);
            await Arm(game);
            await Destroy(game);
        }
        var pool = game.State.PendingRuleChoice!.Request.Preview!.RunePools["P1"];
        Assert.Equal((0, 0), (pool.Mana, pool.TotalPower));
        CheckPreviousPayment(game.State, donated);
        await Choose(game, "RECYCLE_RUNE:SPENT");
        await game.ColdCheckpoint();
        await Choose(game, "RESOURCE:ANOMALY:", ":" + P4ActivatedAbilityCatalog.HextechAnomalyConversionOptionalCostPrefix + "1");
        await Choose(game, "RESOURCE:STELE:", ":" + P4ActivatedAbilityCatalog.AncientSteleConversionOptionalCostPrefix + "1");
        await Choose(game, donated ? "PAY" : "PAID_RECALL:ALLY:");
        Assert.Contains("ALLY", game.State.PlayerZones[donated ? "P2" : "P1"].Base);
        Assert.Contains("SPENT", game.State.PlayerZones["P1"].RuneDeck);
        await game.ColdCheckpoint();
        await game.Replay();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OrnnAloneCannotFundRecallThroughTwoConverters(bool activateFirst)
    {
        var state = Put(Create(), "LEGEND", "SFD·189/221", "P1", "LEGEND");
        state = Put(state, "ANOMALY", P4ActivatedAbilityCatalog.HextechAnomalyCardNo, "P1", "BASE");
        state = Put(state, "STELE", P4ActivatedAbilityCatalog.AncientSteleCardNo, "P1", "BASE");
        state = Put(state, "WEAPON", Weapon, "P1", "BASE");
        state = Put(state, "DISCARD", "OGN·048/298", "P1", "HAND");
        state = Put(state, "REVENGE", Revenge, "P1", "HAND");
        var game = new Driver(state with { RunePools = new Dictionary<string, RunePool>(state.RunePools) { ["P1"] = new(4, 2) } });
        await Arm(game);
        if (activateFirst)
            await game.Act("P1", new LegendActCommand("LEGEND", LegendActionAbilityCatalog.OrnnLegendAbilityId, [], []));
        await Destroy(game);
        Assert.Null(game.State.PendingRuleChoice);
        Assert.Contains("ALLY", game.State.PlayerZones["P1"].Graveyard);
        await game.ColdCheckpoint();
    }

    [Fact]
    public async Task LevelSixHoneyfruitProvidesBothGainsAtTheAltar()
    {
        var state = Put(Create("UNL-206/219"), "FRUIT", P4ActivatedAbilityCatalog.HoneyfruitCardNo, "P1", "BASE");
        state = Put(state, "STELE", P4ActivatedAbilityCatalog.AncientSteleCardNo, "P1", "BASE");
        var game = AltarBattle(state with { PlayerExperience = new Dictionary<string, int> { ["P1"] = 6 } }, new(0, 1));
        await FightAtAltar(game);
        await Choose(game, "RESOURCE:FRUIT:", ":" + P4ActivatedAbilityCatalog.HoneyfruitLevelSixOptionalCostPrefix + "FRUIT");
        await Choose(game, "RESOURCE:STELE:", ":" + P4ActivatedAbilityCatalog.AncientSteleConversionOptionalCostPrefix + "1");
        await Choose(game, "ALTAR:ALLY:BF");
        Assert.Contains("ALLY", game.State.PlayerZones["P1"].Base);
        await game.ColdCheckpoint();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SettWithOneRuneCanSaveTheSecondAllyOrKeepOnlyTheMana(bool save)
    {
        var state = OfficialSettReplacementTests.WithRune(OfficialSettReplacementTests.Position(power: 0, mana: 0, two: true));
        var game = new Driver(state);
        await game.PlayQuoted("P1", new("AOE", "OGN·133/298", []));
        await game.Top();
        await Choose(game, "TAP_RUNE:RUNE");
        await game.ColdCheckpoint();
        foreach (var id in new[] { "D", "D2" })
            Assert.Contains(game.State.PendingRuleChoice!.Request.Options, o => o.Id == $"SETT:{id}:LEGEND:RUNE:RUNE");
        await Choose(game, save ? "SETT:D2:LEGEND:RUNE:RUNE" : "DECLINE");

        var zones = game.State.PlayerZones["P2"];
        Assert.Contains("D", zones.Graveyard);
        Assert.Contains("D2", save ? zones.Base : zones.Graveyard);
        Assert.Contains("RUNE", save ? zones.RuneDeck : zones.Base);
        Assert.Equal(save, game.State.CardObjects["LEGEND"].IsExhausted);
        Assert.Equal(1, game.State.RunePools["P2"].Mana);
        Assert.Equal(0, game.State.RunePools["P2"].TotalStoredPower);
        await game.ColdCheckpoint();
    }

    [Fact]
    public async Task GoldOnlyPayerSeesBothDyingAlliesBeforeChoosingAResource()
    {
        var state = ReplacementResourceTests.AddResource(OfficialSettReplacementTests.Position(power: 0, two: true),
            P4ActivatedAbilityCatalog.GoldTokenUnlCardNo);
        var game = new Driver(state);
        await game.Act("P1", new PlayCardCommand("AOE", "OGN·133/298", []));
        await game.Top();
        var decline = Assert.Single(game.State.PendingRuleChoice!.Request.Options, o => o.Id == "DECLINE");
        Assert.Equal(["D", "D2"], decline.ObjectIds);
        Assert.Contains("D2", decline.Label);
        await Choose(game, "RESOURCE:RESOURCE:");
        await Choose(game, "SETT:D2:");
        Assert.Contains("D2", game.State.PlayerZones["P2"].Base);
        await game.ColdCheckpoint();
    }

    [Fact]
    public async Task AnOldAltarWithoutTheSeparateRuneRecycleReturnsToTheBattleDeclaration()
    {
        var state = Put(Create("UNL-206/219"), "RUNE", Rune, "P1", "BASE");
        state = Put(state, "WEAPON", Weapon, "P1", "BASE");
        state = Put(state, "DISCARD", "OGN·048/298", "P1", "HAND");
        var game = AltarBattle(state, new(20, 2));
        await Arm(game);
        await FightAtAltar(game);
        await game.ColdCheckpoint();
        var pending = Assert.IsType<RuleChoiceContinuation>(game.State.PendingRuleChoice);
        var saved = DevelopmentResumeTests.SavedByTheLastRelease(game.State);
        var old = saved.PendingRuleChoice!;
        var options = old.Request.Options.Where(o => o.Id != "RECYCLE_RUNE:RUNE").ToArray();
        Assert.Equal(old.Request.Options.Count - 1, options.Length);
        Assert.False(old.Origin.CardObjects["RUNE"].IsExhausted);
        var resumed = new Driver(DevelopmentResumeTests.ReadRollback(saved with { PendingRuleChoice =
            old with { Request = old.Request with { Options = options } } }));
        await resumed.Act(pending.Intent.PlayerId, GameCommandJsonMapper.Map(pending.Command));
        Assert.Contains(resumed.State.PendingRuleChoice!.Request.Options, o => o.Id == "RECYCLE_RUNE:RUNE");
        await Choose(resumed, "DECLINE");
        Assert.Null(resumed.State.PendingRuleChoice);
        await resumed.ColdCheckpoint();
    }

    [Fact]
    public async Task GoldOnlyPayerSeesTheProtectedUnitBeforeSpendingAnything()
    {
        var state = Put(TransferPosition(false, "UNL-R03"), "GYRO", "RAD·022/167", "P1", "BASE");
        state = Put(state, "DONATION", "VEN·133", "P1", "HAND");
        foreach (var rune in new[] { "Y1", "Y2", "Y3", "Y4", "Y5" })
            state = Put(state, rune, "UNL-R06", "P1", "BASE");
        var game = new Driver(state);
        await game.Act("P1", new ActivateAbilityCommand("GYRO", "RAD_022_EXHAUST_CREATE_GOLD", []));
        await game.Top();
        await game.Act("P1", new EndTurnCommand());
        await game.Act("P2", new EndTurnCommand());
        await game.TapRunes("P1", ["Y1", "Y2", "Y3", "Y4", "Y5"]);
        await game.Act("P1", new PlayCardCommand("DONATION", "VEN·133", []));
        await game.Act("P1", new RecycleRuneCommand("Y4"));
        await game.Act("P1", new RecycleRuneCommand("Y5"));
        await TransferAndDestroy(game);
        await game.ColdCheckpoint();
        var payment = Assert.Single(game.PromptFor("P1").Candidates!, c => c.Action == CommandTypes.PayCost);
        var choices = Assert.Single(payment.SelectionSteps!).Choices;
        Assert.DoesNotContain(choices, c => c.Id.StartsWith("PAY", StringComparison.Ordinal));
        var decline = Assert.Single(choices, c => c.Id == "DECLINE");
        Assert.Equal(["ALLY"], decline.ObjectIds);
        Assert.Contains("黑默丁格", decline.Label);
        CheckPreviousPayment(game.State, donated: true);
        await Choose(game, "RESOURCE:");
        await Choose(game, "PAY");
        Assert.Contains("ALLY", game.State.PlayerZones["P2"].Base);
        await game.ColdCheckpoint();
        await game.Replay();
    }

    private static void CheckPreviousPayment(MatchState state, bool donated)
    {
        var pending = state.PendingRuleChoice!;
        var old = pending.Request.Options.Where(o => !o.Id.StartsWith("RECYCLE_RUNE:", StringComparison.Ordinal))
            .Select(o => o.Id == "DECLINE" ? new RuleChoiceOption("DECLINE",
                donated ? "不支付召回费用" : "放弃由你决定的可选替换") : o).ToArray();
        var previous = DevelopmentResumeTests.SavedByTheLastRelease(state);
        var choice = previous.PendingRuleChoice!;
        DevelopmentResumeTests.ReadRollback(previous with { PendingRuleChoice = choice with
        {
            Request = choice.Request with { Options = old }
        } });
    }

    private static MatchState TransferPosition(bool hasRedPower, string rune = Rune, int mana = 20)
    {
        var state = Put(Put(Create(), "ALLY", "OGN·111/298", "P1", "BASE"), "DONATION", "VEN·133", "P1", "BASE");
        state = Put(Put(state, "READY", rune, "P1", "BASE"), "SPENT", rune, "P1", "BASE");
        state = Put(Put(state, "WEAPON", Weapon, "P1", "BASE"), "DISCARD", "OGN·048/298", "P1", "HAND");
        state = Put(state, "REVENGE", Revenge, "P1", "HAND");
        var traits = new Dictionary<string, int> { [RuneTrait.Yellow] = 2 };
        if (hasRedPower) traits[RuneTrait.Red] = 1;
        return state with
        {
            CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
                ["ALLY"] = state.CardObjects["ALLY"] with { IsEmpowered = true },
                ["DONATION"] = state.CardObjects["DONATION"] with { IsExhausted = true } },
            RunePools = new Dictionary<string, RunePool>(state.RunePools) { ["P1"] = new(mana, 0, traits) }
        };
    }

    private static async Task TransferAndDestroy(Driver game)
    {
        await game.TapRunes("P1", ["SPENT"]);
        await Arm(game);
        var give = VenBorrowedDependentAbilityFaqTests.TemplateId(game.State, "获得此牌控制权", "ALLY");
        await game.Act("P1", new ActivateAbilityCommand("ALLY", give, ["P2"]));
        await game.Top();
        Assert.Equal("P2", game.State.CardObjects["ALLY"].ControllerId);
        await Destroy(game);
    }

    [Fact]
    public async Task NonRedPowerWithoutAConverterDoesNotOfferTheWeapon()
    {
        var game = await Armed("UNL-R03");
        await Destroy(game);
        Assert.Null(game.State.PendingRuleChoice);
        Assert.Contains("ALLY", game.State.PlayerZones["P1"].Graveyard);
        await game.ColdCheckpoint();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OneReadyRuneIsBelowTheAltarCostEvenWithStele(bool withStele)
    {
        var game = await Asked("ALTAR", state => withStele
            ? Put(state, "RESOURCE", P4ActivatedAbilityCatalog.AncientSteleCardNo, "P1", "BASE") : state,
            mana: 0, altarPower: 0);
        Assert.Null(game.State.PendingRuleChoice);
        Assert.Contains("ALLY", game.State.PlayerZones["P1"].Graveyard);
        Assert.Contains("RUNE", game.State.PlayerZones["P1"].Base);
        Assert.False(game.State.CardObjects["RUNE"].IsExhausted);
        await game.Replay();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task TwoRunesWithoutConversionCannotFundTheAltar(int mana)
    {
        var game = await Asked("ALTAR", state => Put(state, "SECOND", Rune, "P1", "BASE"),
            mana: mana, altarPower: 0);
        Assert.Null(game.State.PendingRuleChoice);
        Assert.Contains("ALLY", game.State.PlayerZones["P1"].Graveyard);
        Assert.All(new[] { "RUNE", "SECOND" }, id => Assert.Contains(id, game.State.PlayerZones["P1"].Base));
        await game.ColdCheckpoint();
        await game.Replay();
    }

    [Fact]
    public async Task ChangedAltarQuestionRestartsAtDeclarationAndReplaysThePaymentOnce()
    {
        var game = await Asked("ALTAR", state => Put(state, "SECOND", Rune, "P1", "BASE"),
            mana: 0, altarPower: 1);
        await Choose(game, "RECYCLE_RUNE:RUNE");
        await game.ColdCheckpoint();
        var saved = DevelopmentResumeTests.SavedByTheLastRelease(game.State);
        var pending = saved.PendingRuleChoice!;
        var options = pending.Request.Options.Where(o => o.Id != "RECYCLE_RUNE:SECOND").ToArray();
        Assert.Equal(pending.Request.Options.Count - 1, options.Length);
        var resumed = new Driver(DevelopmentResumeTests.ReadRollback(saved with { PendingRuleChoice =
            pending with { Request = pending.Request with { Options = options } } }));

        Assert.Contains("RUNE", resumed.State.PlayerZones["P1"].Base);
        Assert.Equal(1, resumed.State.RunePools["P1"].TotalPower);
        await resumed.Act(pending.Intent.PlayerId, GameCommandJsonMapper.Map(pending.Command));
        await Choose(resumed, "RECYCLE_RUNE:RUNE");
        await Choose(resumed, "RECYCLE_RUNE:SECOND");
        await Choose(resumed, "ALTAR:ALLY:BF");
        Assert.Contains("ALLY", resumed.State.PlayerZones["P1"].Base);
        Assert.Equal(0, resumed.State.RunePools["P1"].TotalPower);
        await resumed.ColdCheckpoint();
    }

    [Fact]
    public async Task BorrowedSteleCannotFundTheAltarWithRenektonsUnitMana()
    {
        var state = Put(Create("UNL-206/219"), "LEGEND", "VEN·141", "P1", "LEGEND");
        state = Put(Put(state, "STELE", P4ActivatedAbilityCatalog.AncientSteleCardNo, "P1", "BASE"),
            "HEIMER", "OGN·111/298", "P1", "BASE");
        var game = AltarBattle(state, new(0, 3));
        await game.Act("P1", new ActivateAbilityCommand("STELE", P4ActivatedAbilityCatalog.AncientSteleResourceAbilityId,
            [], [P4ActivatedAbilityCatalog.AncientSteleConversionOptionalCostPrefix + "0"]));
        await game.Act("P1", new LegendActCommand("LEGEND", LegendActionAbilityCatalog.RenektonLegendAbilityId, []));
        await FightAtAltar(game);
        var pool = game.State.RunePools["P1"];
        Assert.Equal((0, 2, 1), (pool.Mana, pool.UnitPlayOrUnitAbilityOnlyMana, pool.TotalPower));
        Assert.Null(game.State.PendingRuleChoice);
        Assert.Contains("ALLY", game.State.PlayerZones["P1"].Graveyard);
        await game.ColdCheckpoint();
    }

    [Fact]
    public async Task BorrowingOrnnDoesNotProvideTheMissingPowerForTheAltar()
    {
        var state = Put(Create("UNL-206/219"), "LEGEND", "SFD·189/221", "P1", "LEGEND");
        state = Put(Put(state, "STELE", P4ActivatedAbilityCatalog.AncientSteleCardNo, "P1", "BASE"),
            "HEIMER", "OGN·111/298", "P1", "BASE");
        var game = AltarBattle(state, new(0, 2));
        await FightAtAltar(game);
        Assert.Null(game.State.PendingRuleChoice);
        Assert.Contains("ALLY", game.State.PlayerZones["P1"].Graveyard);
        Assert.Equal(2, game.State.RunePools["P1"].TotalPower);
        await game.ColdCheckpoint();
    }

    [Fact]
    public async Task ConsecutiveAltarResourcesCommitOnlyOnceWhileTheBattleIsPaused()
    {
        var game = await Asked("ALTAR", state =>
            Put(Put(state, "SECOND", Rune, "P1", "BASE"), "THIRD", Rune, "P1", "BASE"),
            mana: 0, altarPower: 0);
        await Choose(game, "TAP_RUNE:RUNE");
        foreach (var rune in new[] { "RUNE", "SECOND", "THIRD" })
        {
            await Choose(game, "RECYCLE_RUNE:" + rune);
            Assert.Contains(rune, game.State.PlayerZones["P1"].RuneDeck);
        }
        Assert.Equal((1, 3), (game.State.RunePools["P1"].Mana, game.State.RunePools["P1"].TotalPower));
        Assert.DoesNotContain("ALLY", game.State.PlayerZones["P1"].Base);
        await game.ColdCheckpoint();
        await Choose(game, "ALTAR:ALLY:BF");
        Assert.Contains("ALLY", game.State.PlayerZones["P1"].Base);
        Assert.Equal((1, 0), (game.State.RunePools["P1"].Mana, game.State.RunePools["P1"].TotalPower));
        Assert.Single(game.Events(), e => e.Event.Kind == "RUNE_TAPPED");
        Assert.Equal(3, game.Events().Count(e => e.Event.Kind == "RUNE_RECYCLED"));
        await game.ColdCheckpoint();
        await game.Replay();
    }

    [Fact]
    public async Task TheAltarCanUseBothGainsFromOneRuneThroughStele()
    {
        var game = await Asked("ALTAR", state => Put(state, "STELE", P4ActivatedAbilityCatalog.AncientSteleCardNo, "P1", "BASE"),
            mana: 1, altarPower: 0);
        await Choose(game, "TAP_RUNE:RUNE");
        await Choose(game, "RESOURCE:STELE:", ":" + P4ActivatedAbilityCatalog.AncientSteleConversionOptionalCostPrefix + "2");
        await Choose(game, "RECYCLE_RUNE:RUNE");
        await Choose(game, "ALTAR:ALLY:BF");
        Assert.Contains("ALLY", game.State.PlayerZones["P1"].Base);
        Assert.Equal((0, 0), (game.State.RunePools["P1"].Mana, game.State.RunePools["P1"].TotalPower));
        await game.Replay();
    }

    [Theory]
    [InlineData(P4ActivatedAbilityCatalog.FocusSigilCardNo, false)]
    [InlineData(P4ActivatedAbilityCatalog.RageSigilCardNo, true)]
    public async Task TheWeaponRequiresAnAvailableRedOrWildcardSource(string sigil, bool payable)
    {
        var game = new Driver(Put((await Armed("UNL-R03")).State, "SIGIL", sigil, "P1", "BASE"));
        await Destroy(game);
        if (payable)
        {
            await Choose(game, "RESOURCE:SIGIL:");
            await Choose(game, "PAID_RECALL:ALLY:");
        }
        Assert.Null(game.State.PendingRuleChoice);
        Assert.Equal(payable, game.State.PlayerZones["P1"].Base.Contains("ALLY"));
        await game.Replay();
    }

    // P1 is asked to pay and has a ready red rune, but no power to pay with.
    private static async Task<Driver> Asked(string card, Func<MatchState, MatchState>? with = null, int mana = 20,
        int altarPower = 2, string? rune = Rune)
    {
        if (card == "WEAPON")
        {
            var armed = await Armed();
            await Destroy(armed);
            return armed;
        }
        var state = Create(card == "ALTAR" ? "UNL-206/219" : "OGN·296/298");
        if (rune is not null) state = Put(state, "RUNE", rune, "P1", "BASE");
        if (with is not null) state = with(state);
        if (card == "SPELL_CONTROL")
        {
            state = Put(Put(state, "SPELL", "OGN·095/298", "P2", "HAND"), "MIRROR", "VEN·152", "P1", "HAND");
            state = state with { ActivePlayerId = "P2", TurnPlayerId = "P2", RunePools = new Dictionary<string, RunePool>(state.RunePools) { ["P1"] = new(mana, 1) } };
            var game = new Driver(state);
            await game.Act("P2", new PlayCardCommand("SPELL", "OGN·095/298", ["ALLY"]));
            await game.Act("P2", new PassPriorityCommand());
            await game.Act("P1", new PlayCardCommand("MIRROR", "VEN·152", [game.State.StackItems.Single().StackItemId]));
            await game.Top();
            return game;
        }
        if (card == "ALTAR")
        {
            var battle = AltarBattle(state, new(mana, altarPower));
            await FightAtAltar(battle);
            return battle;
        }
        state = Put(Put(state, "LEGEND", "OGN·269/298", "P1", "LEGEND"), "REVENGE", Revenge, "P1", "HAND");
        state = state with
        {
            CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
                ["ALLY"] = state.CardObjects["ALLY"] with { Tags = [.. state.CardObjects["ALLY"].Tags, CardObjectTags.Boon] } },
            RunePools = new Dictionary<string, RunePool>(state.RunePools) { ["P1"] = new(mana, 2) }
        };
        var destroyed = new Driver(state);
        await Destroy(destroyed);
        return destroyed;
    }

    private static Driver AltarBattle(MatchState state, RunePool pool)
    {
        state = Put(Put(state, "ALLY", "OGN·210/298", "P1", "BASE"), "ENEMY", "OGN·219/298", "P2", "BATTLEFIELD", "BF");
        // The defender controls the Altar before P1 initiates the battle.
        return new Driver(state with
        {
            CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
                ["BF"] = state.CardObjects["BF"] with { ControllerId = "P2" } },
            RunePools = new Dictionary<string, RunePool>(state.RunePools) { ["P1"] = pool }
        });
    }

    private static async Task FightAtAltar(Driver battle)
    {
        await battle.Act("P1", new MoveUnitCommand("ALLY", "BASE", "BATTLEFIELD:BF", []));
        await BattleLimitedTestSupport.PassFocus(battle);
        var combat = battle.State.BattleState;
        await battle.Act("P1", new DeclareBattleCommand("BF", combat.AttackerObjectIds, combat.DefenderObjectIds, ["COMBAT_ASSIGNMENT"]));
    }

    // 来路不明的武器 has been used on ALLY this turn.
    private static async Task<Driver> Armed(string rune = Rune)
    {
        var state = Put(Put(Create(), "RUNE", rune, "P1", "BASE"), "WEAPON", Weapon, "P1", "BASE");
        state = Put(Put(state, "DISCARD", "OGN·048/298", "P1", "HAND"), "REVENGE", Revenge, "P1", "HAND");
        var game = new Driver(state with { RunePools = new Dictionary<string, RunePool>(state.RunePools) { ["P1"] = new(20, 2) } });
        await Arm(game);
        return game;
    }

    private static async Task Arm(Driver game, string weapon = "WEAPON", string discard = "DISCARD")
    {
        await game.Act("P1", new ActivateAbilityCommand(weapon, P4ActivatedAbilityCatalog.MysteriousWeaponRecallAbilityId, ["ALLY"], ["DISCARD_HAND_CARD:" + discard]));
        await game.Top();
    }

    private static async Task Destroy(Driver game)
    {
        await game.Act("P1", new PlayCardCommand("REVENGE", Revenge, ["ALLY"]));
        await game.Top();
    }

    private static Task Choose(Driver game, string start, string end = "")
    {
        var request = game.State.PendingRuleChoice!.Request;
        var option = Assert.Single(request.Options, option => end.Length == 0 && option.Id == start
            || (end.Length > 0 || start.EndsWith(':')) && option.Id.StartsWith(start, StringComparison.Ordinal) && option.Id.EndsWith(end, StringComparison.Ordinal));
        return game.Act(request.PlayerId, new PayCostCommand(request.Id, "RULE_REPLACEMENT", [option.Id]));
    }
}
