using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;
using static Riftbound.ConformanceTests.RadGearTestPosition;

namespace Riftbound.ConformanceTests;

public sealed class TokenMightCatalogTests
{
    private const string Image = "MIRROR-TOKEN-001";
    private const string Return = "OGN·104/298";

    private static readonly Dictionary<string, string[]> Scenarios = new()
    {
        ["ability"] = ["UNL-001/219", "RAD·027/167", "UNL-030/219", "UNL-030a/219", "VEN·125"],
        ["SELF-MIGHT:0"] = ["VEN·092", "VEN·092a", "VEN·177"],
        ["RECYCLE-MIGHT:0"] = ["OGN·036/298", "ARC-001/006", "VEN·167"],
        ["SOURCE-BOON-MIGHT:0"] = ["OGN·164/298", "OGN·164a/298", "SFD·232/221", "SFD·232*/221", "VEN·SP4"],
        ["attack"] = ["OGN·131/298", "OGN·119/298", "OGN·119a/298", "SFD·227/221", "SFD·227*/221", "VEN·SP3",
            "UNL-056/219", "UNL-065/219", "UNL-143/219", "UNL-143a/219", "SFD·020/221", "SFD·020a/221", "VEN·079"],
        ["move"] = ["SFD·038/221", "SFD·112/221", "SFD·137/221", "VEN·038", "VEN·038a", "VEN·033",
            "VEN·095", "UNL-080/219", "RAD·110/167"],
        ["ready"] = ["VEN·071"],
        ["target"] = ["SFD·057/221", "SFD·057a/221", "SFD·225/221", "SFD·225*/221", "VEN·174"],
        ["second"] = ["OGN·027/298", "OGN·027a/298"],
        ["discard"] = ["OGN·202/298", "OGN·202a/298", "ARC-005/006"],
        ["token"] = ["UNL-058/219", "UNL-058a/219"],
        ["death"] = ["UNL-068/219"],
        ["robot"] = ["RAD·057/167"],
        ["defense"] = ["RAD·112/167", "RAD·112a/167"],
        ["spell"] = ["OGN·103/298", "UNL-149/219", "UNL-149a/219", "VEN·183", "OGS·006/024"],
        ["stun"] = ["OGN·059/298"],
        ["unit"] = ["VEN·121"],
        ["exhaust"] = ["RAD·114/167", "RAD·114a/167"],
        ["equipment"] = ["SFD·075/221"],
        ["reduction"] = ["RAD·038/167", "RAD·SP1/005"]
    };

    public static IEnumerable<object[]> Departures()
        => from scenario in Scenarios from no in scenario.Value from before in new[] { true, false }
            select new object[] { scenario.Key, no, before };

    // Start from the resolved Image. A copy acquires the printed face after entering play.
    private static MatchState Board(string scenario, string no)
    {
        var state = Put(Create(), "RETURN", Return, "P1", "HAND");
        var field = no == "SFD·137/221" || scenario == "defense";
        if (scenario == "defense")
        {
            state = Put(state, "GEAR", "SFD·022/221", "P1", "BASE") with { TurnPlayerId = "P2", ActivePlayerId = "P2" };
        }
        if (scenario == "discard")
        {
            state = Put(state, "SPELL", "VEN·008", "P1", "HAND");
            state = Put(state, "FODDER", "VEN·049", "P1", "HAND");
            state = LocalDestructionRecallTests.At(state, "ENEMY", "P2", "BATTLEFIELD", "OTHER");
        }
        if (scenario == "death")
        {
            state = Put(state, "VICTIM", "OGN·001/298", "P1", "BATTLEFIELD", "BF");
            state = Put(state, "SPELL", "OGN·133/298", "P1", "HAND");
        }
        if (scenario is "target" or "ready") state = Put(state, "SPELL", "UNL-009/219", "P1", "HAND");
        if (scenario == "token") state = Put(state, "SPELL", "OGN·094/298", "P1", "HAND");
        if (scenario is "second" or "robot") state = Put(state, "SPELL", "OGN·048/298", "P1", "HAND");
        state = Put(state, Image, no, "P1", field ? "BATTLEFIELD" : "BASE", field ? "BF" : null);
        state = TargetedPowerAbilitySourceContinuityTests.AsCopy(state, Image);
        if (scenario is "attack" or "reduction" || no == "VEN·125")
            state = Put(state, "OPPONENT", "UNL-027/219", "P2", "BATTLEFIELD", "OTHER");
        if (scenario == "RECYCLE-MIGHT:0") state = Put(state, "COST", "OGN·048/298", "P1", "GRAVEYARD");
        if (no == "VEN·125") state = Put(state, "SPELL", "SFD·080/221", "P1", "HAND");
        if (scenario == "spell") state = Put(state, "SPELL", "OGN·114/298", "P1", "HAND");
        if (scenario is "unit" or "second") state = Put(state, "UNIT", "OGN·219/298", "P1", "HAND");
        if (scenario == "stun") state = Put(state, "UNIT", "OGN·051/298", "P1", "HAND");
        if (scenario == "equipment") state = Put(state, "GATE", "SFD·078/221", "P1", "BASE");
        var cards = state.CardObjects.ToDictionary();
        cards[Image] = cards[Image] with { IsEmpowered = no == "VEN·079", Tags = [..cards[Image].Tags, CardObjectTags.Ephemeral] };
        if (scenario == "SOURCE-BOON-MIGHT:0" || no == "RAD·027/167")
        {
            var id = no == "RAD·027/167" ? "ALLY" : Image;
            cards[id] = cards[id] with { Tags = [..cards[id].Tags, CardObjectTags.Boon] };
        }
        if (scenario == "ready") cards[Image] = cards[Image] with { IsExhausted = true };
        if (scenario == "death") cards["VICTIM"] = cards["VICTIM"] with { Power = 1 };
        if (no == "VEN·033")
            cards["P1-D0"] = OfficialGarenConquestBattlefieldCountTests.Printed("P1-D0", "OGN·133/298", "P1");
        return state with { CardObjects = cards };
    }

    private static async Task Open(Driver game, string scenario, string no)
    {
        switch (scenario)
        {
            case "defense":
                await game.Act("P2", new MoveUnitCommand("ENEMY", "BASE", "BATTLEFIELD:BF", []));
                await Choose(game, "GEAR");
                break;
            case "ready":
            case "target":
                await game.Act("P1", new PlayCardCommand("SPELL", "UNL-009/219", [Image]));
                if (scenario == "ready") await game.Top();
                break;
            case "discard":
                await game.Act("P1", HandDiscardObserverTests.DiscardCost());
                break;
            case "robot":
            case "second":
                if (scenario == "second") await game.Act("P1", new PlayCardCommand("UNIT", "OGN·219/298", [], Destination: "BASE"));
                await game.Act("P1", new PlayCardCommand("SPELL", "OGN·048/298", []));
                await game.Top();
                break;
            case "death":
            case "token":
                await game.Act("P1", new PlayCardCommand("SPELL", scenario == "token" ? "OGN·094/298" : "OGN·133/298", []));
                await game.Top();
                if (scenario == "token") await game.PlaceTokensInBase();
                break;
            case "attack":
                await game.Act("P1", new MoveUnitCommand(Image, "BASE", "BATTLEFIELD:OTHER", [],
                    no == "UNL-056/219" ? [Image, "ALLY"] : [Image]));
                break;
            case "move":
                await game.Act("P1", no == "SFD·137/221" ? new MoveUnitCommand(Image, "BATTLEFIELD", "BASE", [])
                    : new MoveUnitCommand(Image, "BASE", "BATTLEFIELD:OTHER", []));
                if (no == "UNL-080/219")
                {
                    // Hwei's unit bonus is a separate skill earned by the actual discard.
                    await game.Top();
                    var discard = game.State.PendingHandChoice!;
                    await game.Act("P1", new ChooseHandCardsCommand(discard.ChoiceId, discard.ChoiceWindow,
                        [discard.LegalObjectIds.First(id => id != "RETURN")]));
                }
                break;
            case "exhaust":
                await game.Act("P1", new MoveUnitCommand("ALLY", "BASE", "BATTLEFIELD:OTHER", []));
                break;
            case "equipment":
                await game.Act("P1", new ActivateAbilityCommand("GATE", P4ActivatedAbilityCatalog.NextSpellEchoAbilityId, []));
                await game.Top();
                break;
            case "unit":
                await game.Act("P1", new PlayCardCommand("UNIT", "OGN·219/298", [], Destination: "BASE"));
                break;
            case "stun":
                await game.Act("P1", new PlayCardCommand("UNIT", "OGN·051/298", ["ENEMY"], Destination: "BASE"));
                await game.Top();
                break;
            case "reduction":
                await game.Act("P1", new MoveUnitCommand(Image, "BASE", "BATTLEFIELD:OTHER", []));
                await Choose(game, "OPPONENT");
                await game.Top();
                break;
            case "spell":
                await game.Act("P1", new PlayCardCommand("SPELL", "OGN·114/298", []));
                await game.Top();
                break;
            case "ability":
                if (no == "VEN·125")
                {
                    await game.Act("P1", new PlayCardCommand("SPELL", "SFD·080/221", ["OPPONENT"]));
                    await game.Top();
                }
                var ability = no is "UNL-030/219" or "UNL-030a/219" ? P4ActivatedAbilityCatalog.ViDoublePowerAbilityId
                    : Assert.Single(P4ActivatedAbilityCatalog.GetAll(), a => a.SourceCardNo == no).AbilityId;
                await game.Act("P1", new ActivateAbilityCommand(Image, ability,
                    no is "UNL-001/219" or "RAD·027/167" ? ["ALLY"] : []));
                break;
            default:
                await game.Act("P1", new ActivateAbilityCommand(Image, scenario, [],
                    scenario == "RECYCLE-MIGHT:0" ? ["RECYCLE_GRAVEYARD_CARD:COST"] : []));
                break;
        }
        if (game.State.PendingCardChoice is not null)
            await Choose(game, scenario == "attack" && no != "UNL-056/219" ? "OPPONENT" : "ALLY");
        if (game.State.PendingPayment is { } payment)
            await game.Act("P1", new PayCostCommand(payment.PaymentId, payment.PaymentWindow,
                [payment.LegalPaymentChoiceIds.Contains("PAY") ? "PAY" : "SPEND_MANA:1"]));
        if (no == "VEN·095")
        {
            // 先确认并支付燃烧，才有让映像在结算前离场的响应窗口。
            var burn = Assert.IsType<RuleChoiceContinuation>(game.State.PendingRuleChoice);
            Assert.Equal("MOVEMENT_OPTIONAL_BURN", burn.Request.Kind);
            await game.ColdCheckpoint();
            await game.Act("P1", new PayCostCommand(burn.Request.Id, "RULE_REPLACEMENT", ["BURN"]));
            Assert.Contains("P1-D0", game.State.PlayerZones["P1"].Graveyard);
        }
        Assert.Equal(Image, game.State.StackItems[^1].SourceObjectId);
    }

    private static async Task Choose(Driver game, string id)
    {
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        await game.Act(choice.PlayerId, new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, [id]));
    }

    [Theory, MemberData(nameof(Departures))]
    public async Task ImageLeavesBeforeOrAfterResolution(string scenario, string no, bool before)
    {
        var game = new Driver(Board(scenario, no));
        await Open(game, scenario, no);
        if (!before)
        {
            await game.Top();
            if (no == "RAD·110/167") Assert.Contains("BASE_MIGHT_THIS_TURN:4", game.State.CardObjects["ALLY"].UntilEndOfTurnEffects);
            else if (scenario == "robot") Assert.Contains("BASE_MIGHT_THIS_TURN:2", game.State.CardObjects[Image].UntilEndOfTurnEffects);
            else Assert.Contains(game.State.CardObjects.Values.SelectMany(c => c.UntilEndOfTurnPowerModifiers),
                m => m.SourceObjectId == Image);
        }
        if (game.State.PriorityPlayerId == "P2") await game.Act("P2", new PassPriorityCommand());
        if (game.State.FocusPlayerId == "P2") await game.Act("P2", new PassFocusCommand());
        await game.Act("P1", new PlayCardCommand("RETURN", Return, [Image]));
        // Irelia also triggers on being targeted by Reconsider itself.
        if (scenario == "target") await game.Top();
        await game.Top();
        Assert.False(game.State.CardObjects.ContainsKey(Image));
        Assert.Equal(no, game.State.DepartedTokensThisTurn![Image].CardNo);
        if (before) await game.Top();
        await game.ColdCheckpoint();
    }

    private static readonly string[] Beginning = ["VEN·005", "VEN·006"];
    private static readonly string[] Standby = ["OGN·167/298", "RAD·090/167", "RAD·090a/167"];

    [Fact]
    public async Task EveryUnitPrintingWithTurnMightHasAScenarioOrAnInapplicableTiming()
    {
        var cards = (await OfficialCardCatalog.LoadRuntimeAsync()).Cards;
        var printed = cards.Where(c => c.CardCategoryList.Any(t => t is "unit" or "hero_unit" or "exclusive_unit"))
            .Where(c => {
                var text = System.Text.RegularExpressions.Regex.Replace(c.CardEffect, "（[^）]*）", "");
                // Dune Drake's printed trigger omits the duration. Its resolved layer expires at turn end.
                return c.CardNo == "OGN·131/298" || (text.Contains("本回合") || text.Contains("回合结束"))
                    && (text.Contains("战力") || text.Contains("{{S}}"));
            }).Select(c => c.CardNo);
        string[] inapplicable = [
            // An Image was already played when it acquired this face. It cannot trigger its own play or pay its extras.
            "OGN·016/298", "OGN·082/298", "OGN·097/298", "OGN·116/298", "OGN·197/298", "OGN·197a/298",
            "OGN·197b/298", "FND-196/298", "SFD·067/221", "SFD·175/221", "UNL-028/219", "UNL-028a/219",
            "VEN·026", "RAD·008/167", "RAD·058/167", "RAD·066/167", "RAD·081/167", "RAD·118/167",
            // Conditional static bonuses and immediate replacements have no independent response window.
            "SFD·143/221", "SFD·143a/221", "UNL-004/219", "UNL-108/219", "VEN·086", "VEN·181",
            // A token cannot be discarded from hand.
            "VEN·094"
        ];
        var covered = Scenarios.Values.SelectMany(ids => ids).Concat(Beginning).Concat(Standby)
            .Append("UNL-027/219") // TokenDepartureTests uses the original Mirror Image play.
            .Append("RAD·040/167"); // TargetedPowerAbilitySourceContinuityTests uses the granted legend skill.
        var expected = covered.Concat(inapplicable).Order().ToArray();
        Assert.True(printed.Order().SequenceEqual(expected), "Missing scenarios: " + string.Join(", ", printed.Except(expected))
            + " / absent printings: " + string.Join(", ", expected.Except(printed)));
    }

    public static IEnumerable<object[]> OtherTimings()
        => from no in Beginning.Concat(Standby) from before in new[] { true, false } select new object[] { no, before };

    [Theory, MemberData(nameof(OtherTimings))]
    public async Task BeginningAndStandbyObservers(string no, bool before)
    {
        if (Beginning.Contains(no))
        {
            var state = BeginningRuneConditionTests.Position(no, 1, 2);
            state = TargetedPowerAbilitySourceContinuityTests.AsCopy(state, "SOURCE");
            var game = new Driver(Put(state, "RETURN", Return, "P1", "HAND"));
            await game.Act("P1", new PassPriorityCommand());
            Assert.NotNull(Assert.Single(game.State.StackItems).BeginningRune);
            if (!before) await game.Top();
            await game.TapRunes("P1", ["P1-CONTROLLED-RUNE-0"]);
            await game.Act("P1", new PlayCardCommand("RETURN", Return, ["SOURCE"]));
            await game.Top();
            if (before) await game.Top();
            Assert.Equal(no, game.State.DepartedTokensThisTurn!["SOURCE"].CardNo);
            await game.ColdCheckpoint();
        }
        else
        {
            var state = StandbySourceRulesTests.Position();
            state = state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
                ["HOST"] = OfficialGarenConquestBattlefieldCountTests.Printed("HOST", no, "P1") } };
            state = TargetedPowerAbilitySourceContinuityTests.AsCopy(state, "HOST");
            var game = await FaceDownPlayTestDriver.Ready(OfficialCopyIdentityTests.AddSpell(state, "RETURN", Return));
            await game.Act("P1", new PlayCardCommand("SHADOW", "OGN·057/298", ["HOST"]));
            await game.Top();
            Assert.NotNull(game.State.StackItems[^1].StandbyObserver);
            if (!before)
            {
                await game.Top();
                // P2 still has the original spell on the chain.
                await game.Act("P2", new PassPriorityCommand());
            }
            await game.Act("P1", new PlayCardCommand("RETURN", Return, ["HOST"]));
            await game.Top();
            if (before) await game.Top();
            Assert.Equal(no, game.State.DepartedTokensThisTurn!["HOST"].CardNo);
            await game.Replay();
        }
    }
}
