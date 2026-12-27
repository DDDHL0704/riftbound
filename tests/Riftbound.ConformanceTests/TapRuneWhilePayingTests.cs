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
        var state = Put(Put(Create(), "ALLY", "OGN·111/298", "P1", "BASE"), "DONATION", "VEN·133", "P1", "BASE");
        state = Put(Put(state, "READY", Rune, "P1", "BASE"), "SPENT", Rune, "P1", "BASE");
        state = Put(Put(state, "WEAPON", Weapon, "P1", "BASE"), "DISCARD", "OGN·048/298", "P1", "HAND");
        state = Put(state, "REVENGE", Revenge, "P1", "HAND");
        var traits = new Dictionary<string, int> { [RuneTrait.Yellow] = 2 };
        if (hasRedPower) traits[RuneTrait.Red] = 1;
        var game = new Driver(state with
        {
            CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
                ["ALLY"] = state.CardObjects["ALLY"] with { IsEmpowered = true },
                ["DONATION"] = state.CardObjects["DONATION"] with { IsExhausted = true } },
            RunePools = new Dictionary<string, RunePool>(state.RunePools) { ["P1"] = new(20, 0, traits) }
        });
        await game.TapRunes("P1", ["SPENT"]);
        await Arm(game);
        var give = VenBorrowedDependentAbilityFaqTests.TemplateId(game.State, "获得此牌控制权", "ALLY");
        await game.Act("P1", new ActivateAbilityCommand("ALLY", give, ["P2"]));
        await game.Top();
        Assert.Equal("P2", game.State.CardObjects["ALLY"].ControllerId);
        await Destroy(game);

        var replacement = game.State.PendingRuleChoice!.Request;
        Assert.Equal("P2", replacement.PlayerId);
        var recall = Assert.Single(replacement.Options, o => o.Id.StartsWith("PAID_RECALL:ALLY:", StringComparison.Ordinal));
        Assert.DoesNotContain("RUNE:", recall.Id);
        Assert.Equal(0, replacement.PowerCost);
        await Choose(game, recall.Id);
        var request = game.State.PendingRuleChoice!.Request;
        Assert.Equal("P1", request.PlayerId);
        Assert.Equal(hasRedPower, request.Options.Any(o => o.Id == "PAY"));
        foreach (var id in new[] { "READY", "SPENT" })
        {
            var choice = Assert.Single(request.Options, o => o.Id == "PAY:RUNE:" + id);
            Assert.Contains(id, choice.Label);
            Assert.Equal(id, Assert.Single(choice.ObjectIds!));
        }
        Assert.DoesNotContain(request.Options, o => o.Id == "TAP_RUNE:SPENT");
        var mana = game.State.RunePools["P1"].Mana;
        await Choose(game, "TAP_RUNE:READY");
        await game.ColdCheckpoint();
        await Choose(game, payment);
        Assert.Equal(payment != "DECLINE", game.State.PlayerZones["P2"].Base.Contains("ALLY"));
        Assert.Equal(payment == "DECLINE", game.State.PlayerZones["P1"].Graveyard.Contains("ALLY"));
        Assert.Equal(mana + 1, game.State.RunePools["P1"].Mana);
        Assert.Equal(payment == "PAY:RUNE:READY", game.State.PlayerZones["P1"].RuneDeck.Contains("READY"));
        Assert.Equal(payment == "PAY:RUNE:SPENT", game.State.PlayerZones["P1"].RuneDeck.Contains("SPENT"));
        Assert.Equal(hasRedPower && payment != "PAY" ? 1 : 0, game.State.RunePools["P1"].TotalPower);
        await game.Replay();
    }

    [Fact]
    public async Task NothingIsAskedWhenTheRunesCannotPay()
    {
        var game = await Armed("UNL-R03");
        await Destroy(game);
        Assert.Null(game.State.PendingRuleChoice);
        Assert.Contains("ALLY", game.State.PlayerZones["P1"].Graveyard);
    }

    [Theory]
    [InlineData(null, 0)]
    [InlineData(P4ActivatedAbilityCatalog.HoneyfruitCardNo, 6)]
    public async Task AnUnaffordableAltarDoesNotAskForResources(string? extraSource, int experience)
    {
        var game = await Asked("ALTAR", state => extraSource is null ? state
            : Put(state, "RESOURCE", extraSource, "P1", "BASE") with
            {
                PlayerExperience = new Dictionary<string, int>(state.PlayerExperience) { ["P1"] = experience }
            }, mana: 0, altarPower: 0);
        Assert.Null(game.State.PendingRuleChoice);
        Assert.Contains("ALLY", game.State.PlayerZones["P1"].Graveyard);
        Assert.Contains("RUNE", game.State.PlayerZones["P1"].Base);
        Assert.False(game.State.CardObjects["RUNE"].IsExhausted);
        await game.Replay();
    }

    [Fact]
    public async Task BorrowedSteleCanFundTheAltarWithRenektonsUnitMana()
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
        await Choose(game, "RESOURCE:HEIMER:", ":BORROWED_CONVERSION:2");
        await Choose(game, "ALTAR:ALLY:BF");
        Assert.Contains("ALLY", game.State.PlayerZones["P1"].Base);
        Assert.Equal(0, game.State.RunePools["P1"].UnitPlayOrUnitAbilityOnlyMana);
        Assert.Equal(0, game.State.RunePools["P1"].TotalPower);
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

    [Fact]
    public async Task SettCannotBePaidWithManaAlone()
    {
        var game = await Asked("LEGEND", state => Put(state, "CHANNEL", P4ActivatedAbilityCatalog.EnergyChannelCardNo, "P1", "BASE"),
            rune: null);
        Assert.Null(game.State.PendingRuleChoice);
        Assert.Contains("ALLY", game.State.PlayerZones["P1"].Graveyard);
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

    private static async Task Arm(Driver game)
    {
        await game.Act("P1", new ActivateAbilityCommand("WEAPON", P4ActivatedAbilityCatalog.MysteriousWeaponRecallAbilityId, ["ALLY"], ["DISCARD_HAND_CARD:DISCARD"]));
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
