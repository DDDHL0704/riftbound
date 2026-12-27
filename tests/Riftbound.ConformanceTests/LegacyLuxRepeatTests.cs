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

    // fest-11.jpg confirms an optional additional cost. These arbitrary test
    // prices exercise payment independently of the printed symbols [2][A].
    private static UnitedRepeatScope Preview(int testMana = 3)
        => new(Lux, testMana, Signpost, "RECONSIDER_RETURN_FRIENDLY_CALL_RUNE");

    private static async Task<MatchState> Position(int mana = 20)
    {
        var catalog = await OfficialCardCatalogLoader.LoadFromFileAsync(
            Path.Combine(AppContext.BaseDirectory, "Fixtures", "lgc.en-US.json"));
        var lux = Assert.Single(catalog.Cards, c => c.CardNo == Lux);
        Assert.Equal("Light of Demacia", lux.CardName);
        Assert.Equal("Lux", lux.Hero);
        Assert.StartsWith("During a showdown where you or an ally [United], each spell and ability you play has [Repeat] [2][A].", lux.CardEffect);
        var state = Put(LegacyUnitedTests.Position(), "SIGN", "UNL-045/219", "P1", "BASE");
        state = Put(state, "RETURN", Return, "P1", "HAND");
        state = Put(state, "ANCHOR", "OGN·219/298", "P1", "BATTLEFIELD", "BF");
        foreach (var id in new[] { "A", "B" })
            state = Put(state, id, "OGN·219/298", "P1", "BASE");
        return state with {
            RunePools = new Dictionary<string, RunePool>(state.RunePools) { ["P1"] = new(mana, 20) },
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

    private static bool OffersSkillRepeat(Driver game)
    {
        var skill = Assert.Single(game.PromptFor("P1").Candidates!, c => c.Action == CommandTypes.ActivateAbility);
        var sources = JsonSerializer.SerializeToElement(skill.Metadata!["sourceRequirements"]);
        var sign = Assert.Single(sources.EnumerateArray(), entry => entry.GetProperty("sourceObjectId").GetString() == "SIGN");
        return sign.GetProperty("optionalCostChoices").EnumerateArray().Any(c => c.GetProperty("Id").GetString() == Echo);
    }

    [Fact]
    public async Task ExistingSyndraAndPrintedEchoKeepTheirEntireStreamWithoutTheLegend()
    {
        using var scope = Preview();
        await LegacyUnitedTests.AssertSyndraStream(true);
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(3, true)]
    [InlineData(3, false)]
    public async Task OneActivationPaysTheUnitAndEquipmentOnceAndOnlyRepeatsTheEffect(int price, bool pay)
    {
        using var scope = Preview(price);
        var game = new Driver(await Position(price));
        await LegacyUnitedTests.Open(game);
        Assert.True(OffersSkillRepeat(game));
        var before = game.Events().Length;
        await game.Act("P1", Move(pay ? "B" : null));
        var item = Assert.Single(game.State.StackItems);
        var events = game.Events().Skip(before).Select(row => row.Event).ToArray();
        Assert.Single(events, e => e.Kind == "ABILITY_ACTIVATED");
        Assert.Single(events, e => e.Kind == "STACK_ITEM_ADDED");
        Assert.Single(events, e => e.Kind == "UNIT_EXHAUSTED");
        Assert.Single(events, e => e.Kind == "EQUIPMENT_EXHAUSTED");
        var payment = Assert.Single(events, e => e.Kind == "COST_PAID");
        Assert.Equal(0, payment.Payload["baseManaCost"]);
        Assert.Equal(pay ? price : 0, payment.Payload["totalManaCost"]);
        Assert.Equal(pay, Assert.IsType<string[]>(payment.Payload["optionalCosts"]).Contains(Echo));
        Assert.Equal(pay ? 0 : price, game.State.RunePools["P1"].Mana);
        Assert.Equal(pay ? 2 : 1, item.EffectRepeatCount);
        Assert.Equal(pay, item.OptionalCosts.Contains(Echo));
        Assert.True(game.State.CardObjects["SIGN"].IsExhausted);
        Assert.True(game.State.CardObjects["ANCHOR"].IsExhausted);
        Assert.Equal("BASE", game.State.ObjectLocations["A"].Zone);
        if (pay)
        {
            var plan = Assert.Single(OfficialInsightAndSpellLockTests.Restore(game.State).StackItems).RepeatExecutions!;
            Assert.Equal(["A", "B"], plan.Select(e => Assert.Single(e.TargetObjectIds)));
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
        await game.Top();
        Assert.Contains(returned, game.State.PlayerZones["P1"].Hand);
        Assert.Equal("BF", game.State.ObjectLocations[other].BattlefieldObjectId);
        Assert.Equal(2, game.Events().Count(e => e.Event.Kind == "ABILITY_EXECUTION_COMPLETED"));
        Assert.Equal(Return, Assert.Single(game.State.CardPlays.Finalized).CardNo);
        await game.Replay();
    }

    [Fact]
    public async Task SpellAndSkillInTheSameShowdownEachRequireTheirOwnPayment()
    {
        using var scope = Preview();
        var game = new Driver(await Position(7));
        await LegacyUnitedTests.Open(game);
        await game.Act("P1", Move("A"));
        Assert.Equal(4, game.State.RunePools["P1"].Mana);
        await game.PlayQuoted("P1", new PlayCardCommand("RETURN", Return, ["B"],
            OptionalCosts: [Echo], RepeatChoices: [new("", ["SECOND"])]));
        Assert.Equal(0, game.State.RunePools["P1"].Mana);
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
        var poor = new Driver(await Position(2));
        await LegacyUnitedTests.Open(poor);
        await Reject(poor.State, "P1", Move());
        await poor.Act("P1", Move(null));
        await poor.Top();
        Assert.Equal(2, poor.State.RunePools["P1"].Mana);
        Assert.Equal("BASE", poor.State.ObjectLocations["B"].Zone);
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
        Assert.Equal(mana - 1 - 3, game.State.RunePools["P1"].Mana);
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
