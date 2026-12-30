using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

public sealed class BattlefieldDefenseRoleTests
{
    [Theory]
    [InlineData("P1", true)]
    [InlineData("P2", true)]
    [InlineData("P1", false)]
    [InlineData("P2", false)]
    public async Task PlunderOffersTheDefenderAChoiceBeforeDamage(string battlefieldOwner, bool move)
    {
        var game = await StartBattle("OGN·285/298", battlefieldOwner);
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        var prompt = game.PromptFor("P1");
        Assert.Contains(CommandTypes.ChooseCards, prompt.EnabledActions());
        Assert.DoesNotContain(CommandTypes.ChooseCards, game.PromptFor("P2").EnabledActions());
        Assert.Equal("TRIGGER_CONFIRMATION", choice.ChoiceWindow);
        Assert.Equal(0, choice.RequiredCount);
        Assert.Equal(1, choice.MaxCount);
        Assert.Equal(["HOST"], choice.LegalObjectIds);
        Assert.Equal("HOME", Assert.Single(game.State.StackItems).SourceObjectId);

        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, move ? ["HOST"] : []));
        if (move)
        {
            Assert.True(game.State.CardObjects["HOST"].IsDefending);
            await game.Top();
            Assert.Contains("HOST", game.State.PlayerZones["P1"].Base);
            Assert.False(game.State.CardObjects["HOST"].IsDefending);
            await BattleLimitedTestSupport.PassFocus(game);
            Assert.Contains(game.Events(), e => e.Event.Kind == "BATTLE_CLOSED");
            Assert.DoesNotContain(game.Events(), e => e.Event.Kind is "DAMAGE_APPLIED" or "BATTLE_DAMAGE_ASSIGNMENT_OPENED");
            Assert.Equal("P2", game.State.BattlefieldStates["HOME"].ControllerId);
        }
        else
        {
            Assert.True(game.State.CardObjects["HOST"].IsDefending);
            Assert.Empty(game.State.StackItems);
            Assert.Contains(game.Events(), e => e.Event.Kind == "TRIGGER_NOT_CONFIRMED");
            await BattleLimitedTestSupport.PassFocus(game);
            Assert.DoesNotContain(game.Events(), e => e.Event.Kind == "UNIT_MOVED_TO_BASE");
            Assert.DoesNotContain(game.Events(), e => e.Event.Kind == "BATTLE_CLOSED");
        }
        AssertSingleRoleTrigger(game);
        await game.ColdCheckpoint();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RavenbloomRevealsDuringTheBattleDuel(bool revealSpell)
    {
        var game = await StartBattle("SFD·215/221", "P2", revealSpell);
        Assert.Null(game.State.PendingCardChoice);
        Assert.Equal("HOME", Assert.Single(game.State.StackItems).SourceObjectId);
        Assert.DoesNotContain(game.Events(), e => e.Event.Kind == "CARDS_REVEALED");
        await game.Top();
        var revealed = Assert.Single(game.Events(), e => e.Event.Kind == "CARDS_REVEALED");
        Assert.Equal("P1", revealed.Event.Payload["playerId"]);
        if (revealSpell)
        {
            Assert.Contains("P1-DRAW-1", game.State.PlayerZones["P1"].Hand);
            Assert.DoesNotContain(game.Events(), e => e.Event.Kind == "CARD_DRAWN" && Equals("P1", e.Event.Payload["playerId"]));
        }
        else
        {
            Assert.Equal("P1-DRAW-1", game.State.PlayerZones["P1"].MainDeck[^1]);
        }
        Assert.Equal("P2", game.State.FocusPlayerId);
        await BattleLimitedTestSupport.PassFocus(game);
        await BattleLimitedTestSupport.Declare(game);
        Assert.Single(game.Events(), e => e.Event.Kind == "CARDS_REVEALED");
        AssertSingleRoleTrigger(game);
        await game.ColdCheckpoint();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RavenbloomRestoresBothTheSeedlingLookAndTheDefensiveReveal(bool banishDuringLook)
    {
        var state = ZedLegendBanishTests.Legend(RadGearTestPosition.Create("SFD·215/221"));
        state = RadUnitEffectTestFixture.Place(state, "ALLY", "P1", "BATTLEFIELD", "BF");
        state = RadGearTestPosition.Put(state, "KARMA", "OGN·235/298", "P2", "BATTLEFIELD", "OTHER");
        state = RadGearTestPosition.Put(state, "TAKE", "OGN·203/298", "P1", "HAND");
        state = RadGearTestPosition.Put(state, "SEED", BeforeDeckRevealTests.Seedling, "P1", "BASE");
        var game = new Driver(DeckObservationPlayTests.WithNocturne(state, "P1-D0", "P1"));
        await game.Act("P1", new PlayCardCommand("TAKE", "OGN·203/298", ["KARMA"]));
        await game.Top();
        await game.Act("P1", new EndTurnCommand());
        await game.Act("P2", new MoveUnitCommand("ENEMY", "BASE", "BATTLEFIELD:BF", []));
        Assert.Equal("BF", Assert.Single(game.State.StackItems).SourceObjectId);
        await game.Top();
        var visible = CoreRuleEngine.VisibleRuleChoiceState(game.State, null);
        var look = visible.DeckObservationView!.BeforeReveal!;
        var parent = look.Parent;
        var field = parent.FieldContext!;
        Assert.True(CoreRuleEngine.ValidBeforeDeckRevealLook(visible, look));
        foreach (var invalid in new[] {
            parent with { EffectKind = TriggerKinds.BattlefieldConquerRevealRecycle },
            parent with { SourceObjectId = "OTHER" },
            parent with { FieldContext = field with { SourceGeneration = field.SourceGeneration + 1 } }
        })
            Assert.False(CoreRuleEngine.ValidBeforeDeckRevealLook(visible, look with { Parent = invalid }));

        if (!banishDuringLook)
        {
            await Answer("KEEP"); // 私看时不放逐，也不回收，学院随后公开展示同一张牌。
            await Answer("KEEP");
            Assert.True(game.State.PendingRuleChoice!.Request.Preview!.DeckObservationView!.Public);
        }
        await Answer("BANISH");
        var play = Assert.IsType<PendingEffectPlayState>(game.State.PendingEffectPlay);
        await game.Act("P1", new ChooseCardsCommand(play.ChoiceId, "EFFECT_PLAY", []));
        Assert.Contains("P1-D0", game.State.PlayerZones["P1"].Banished);
        Assert.Empty(game.State.TriggerQueue);
        if (!banishDuringLook)
        {
            Assert.Equal("P1-D1", game.State.PlayerZones["P1"].MainDeck[0]);
            Assert.Equal("LEGEND", Assert.Single(game.State.StackItems).SourceObjectId);
            await game.Top();
            await game.Replay();
            return;
        }
        Assert.Equal("P1-D1", game.State.PlayerZones["P1"].MainDeck[^1]);
        Assert.Equal(["LEGEND", "KARMA"], game.State.StackItems.Select(item => item.SourceObjectId));
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["ALLY"]));
        await game.Top();
        Assert.Equal(1, game.State.CardObjects["ALLY"].BoonCount);
        Assert.False(game.State.CardObjects["LEGEND"].IsEmpowered);
        await game.Top();
        Assert.True(game.State.CardObjects["LEGEND"].IsEmpowered);
        await game.Replay();

        async Task Answer(string answer)
        {
            var request = Assert.IsType<RuleChoiceContinuation>(game.State.PendingRuleChoice).Request;
            await game.Act("P1", new PayCostCommand(request.Id, CoreRuleEngine.RuleChoiceWindow, [answer]));
        }
    }

    [Fact]
    public async Task FortifiedPositionUsesTheDefenderWhoControlsAnOpponentsBattlefield()
    {
        var game = await StartBattle("OGN·279/298", "P2");
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Equal("P1", choice.PlayerId);
        Assert.Equal(1, choice.RequiredCount);
        Assert.Contains("HOST", choice.LegalObjectIds);
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["HOST"]));
        await game.Top();
        Assert.Contains(game.State.CardObjects["HOST"].UntilEndOfTurnEffects, effect => effect.StartsWith("COMBAT_KEYWORD:坚守2:", StringComparison.Ordinal));
        AssertSingleRoleTrigger(game);
        await game.ColdCheckpoint();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task IcevaleArcherCanPayAndDebuffBeforeBattleDamage(bool pay)
    {
        var game = await StartBattle("OGN·278/298", "P1", attackerCardNo: "UNL-065/219");
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Equal("P2", choice.PlayerId);
        Assert.Equal(0, choice.RequiredCount);
        Assert.Equal(["ATTACKER", "HOST"], choice.LegalObjectIds);
        await game.Act("P2", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["HOST"]));
        var payment = Assert.IsType<PendingPaymentState>(game.State.PendingPayment);
        Assert.Equal(1, payment.ManaCost);
        var before = game.State.CardObjects["HOST"].Power;
        var mana = game.State.RunePools["P2"].Mana;
        await game.Act("P2", new PayCostCommand(payment.PaymentId, payment.PaymentWindow, [pay ? "PAY" : "DECLINE"]));
        Assert.Equal(pay ? mana - 1 : mana, game.State.RunePools["P2"].Mana);
        Assert.Equal(before, game.State.CardObjects["HOST"].Power);
        Assert.Equal(pay ? 1 : 0, game.State.StackItems.Count);
        if (pay) await game.Top();
        Assert.Equal(pay ? before - 1 : before, game.State.CardObjects["HOST"].Power);
        Assert.DoesNotContain(game.Events(), e => e.Event.Kind == "BATTLE_DAMAGE_ASSIGNMENT_OPENED");
        await game.ColdCheckpoint();
        await Ven014And030EmpoweredCombatConsumerTests.FinishCombat(game);
        Assert.Contains("HOST", game.State.PlayerZones["P1"].Graveyard);
        Assert.Equal(pay, game.State.PlayerZones["P2"].Battlefields.Contains("ATTACKER"));
        Assert.Single(game.Events(), e => e.Event.Kind == "PAYMENT_WINDOW_OPENED");
        await game.ColdCheckpoint();
    }

    // The first game-log attacks and the attack after dhl took control use this
    // same base-to-battlefield command against a unit already there.
    private static async Task<Driver> StartBattle(string battlefieldCardNo, string battlefieldOwner, bool revealSpell = false,
        string attackerCardNo = "OGN·142/298")
    {
        var state = BattleLimitedTestSupport.Position("plain");
        state = LocalDestructionRecallTests.At(state, "HOME", battlefieldOwner, "BATTLEFIELD", "HOME");
        var cards = state.CardObjects.ToDictionary();
        cards["HOME"] = OfficialGarenConquestBattlefieldCountTests.Printed("HOME", battlefieldCardNo, battlefieldOwner) with { ControllerId = "P1" };
        cards["ATTACKER"] = OfficialGarenConquestBattlefieldCountTests.Printed("ATTACKER", attackerCardNo, "P2");
        if (revealSpell)
            cards["P1-DRAW-1"] = OfficialGarenConquestBattlefieldCountTests.Printed("P1-DRAW-1", "OGN·146/298", "P1");
        var game = new Driver(state with { CardObjects = cards }) { RecoverAfterEveryCommand = false };
        await game.PlayQuoted("P1", new PlayCardCommand("HOST", "OGN·210/298", [], Destination: "BATTLEFIELD:HOME"));
        await game.Act("P1", new EndTurnCommand());
        await game.TapRunes("P2", Enumerable.Range(1, 12).Select(i => "P2-FUND-" + i));
        await game.PlayQuoted("P2", new PlayCardCommand("ATTACKER", attackerCardNo, [], Destination: "BASE"));
        await game.PlayQuoted("P2", new PlayCardCommand("READY", "OGN·146/298", ["ATTACKER"]));
        await game.Top();
        await game.Act("P2", new MoveUnitCommand("ATTACKER", "BASE", "BATTLEFIELD:HOME", []));
        await game.ColdCheckpoint();
        Assert.Equal(battlefieldOwner, game.State.CardObjects["HOME"].OwnerId);
        Assert.Equal("P1", game.State.BattlefieldStates["HOME"].ControllerId);
        return game;
    }

    private static void AssertSingleRoleTrigger(Driver game)
    {
        var events = game.Events();
        var roles = Assert.Single(events, e => e.Event.Kind == "BATTLE_ROLES_ESTABLISHED");
        var trigger = Assert.Single(events, e => e.Event.Kind == "TRIGGER_QUEUED" && Equals("HOME", e.Event.Payload["sourceObjectId"]));
        Assert.Equal("BATTLE_ROLES_ESTABLISHED", trigger.Event.Payload["triggeredByEventKind"]);
        Assert.Equal("P1", trigger.Event.Payload["controllerId"]);
        Assert.True(roles.Sequence < trigger.Sequence);
    }
}
