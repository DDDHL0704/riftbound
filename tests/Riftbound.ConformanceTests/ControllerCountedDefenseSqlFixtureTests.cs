using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

public sealed class ControllerCountedDefenseSqlFixtureTests
{
    [Theory]
    [MemberData(nameof(CurrentTeemoCountedDamageTests.Counts), MemberType = typeof(CurrentTeemoCountedDamageTests))]
    public async Task ExactSqlFixtureConfirmsDefenseBeforeCountingAndAddsBothBonusesOnce(string printing, int count)
    {
        var initial = ControllerDamageBonusSqlAcceptance.CreateInitialState("SQL-CONTROLLER-DEFENSE", printing, count);
        var deck = initial.PlayerZones["P2"].MainDeck;
        var game = new Driver(initial);
        await game.Act("P1", new MoveUnitCommand("ATTACKER", "BASE", "BATTLEFIELD:FIELD"));
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Equal("P2", choice.PlayerId);
        Assert.Equal(1, choice.RequiredCount);
        Assert.Equal(new[] { "ATTACKER" }, choice.LegalObjectIds);
        Assert.Equal(deck, game.State.PlayerZones["P2"].MainDeck);
        Assert.DoesNotContain(game.Events(), e => e.Event.Kind is "MAIN_DECK_CARDS_REVEALED" or "DAMAGE_APPLIED" or "CARDS_RECYCLED");

        await game.Act("P2", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["ATTACKER"]));
        await game.Top();
        var reveal = Assert.Single(game.Events(), e => e.Event.Kind == "MAIN_DECK_CARDS_REVEALED");
        Assert.Equal(count, reveal.Event.Payload["damageAmount"]);
        var damage = game.Events().Where(e => e.Event.Kind == "DAMAGE_APPLIED").ToArray();
        if (count == 0) Assert.Empty(damage);
        else Assert.Equal(count + 2, Assert.Single(damage).Event.Payload["damage"]);
        Assert.Equal(count == 0 ? 0 : count + 2, game.State.CardObjects["ATTACKER"].Damage);
        Assert.Equal("LOWER", game.State.PlayerZones["P2"].MainDeck[0]);
        Assert.Equal(deck.Take(5).Order(), game.State.PlayerZones["P2"].MainDeck.Skip(1).Order());
        Assert.Equal(initial.RunePools, game.State.RunePools);
        await game.Replay();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FormerFaerieAttackerQueuesIndependentMovementBeforeDefense(bool twoDefenders)
    {
        var initial = ControllerDamageBonusSqlAcceptance.CreateInitialState("SQL-FORMER-ATTACKER", "OGN·121/298", 1);
        initial = initial with { CardObjects = new Dictionary<string, CardObjectState>(initial.CardObjects) {
            ["ATTACKER"] = initial.CardObjects["ATTACKER"] with { CardNo = "SFD·125/221" } } };
        if (twoDefenders)
            initial = RadGearTestPosition.Put(initial, "SECOND", "OGN·121/298", "P2", "BATTLEFIELD", "FIELD");
        var game = new Driver(initial);
        await game.Act("P1", new MoveUnitCommand("ATTACKER", "BASE", "BATTLEFIELD:FIELD"));
        var queued = game.Events().Where(e => e.Event.Kind == "TRIGGER_QUEUED").ToArray();
        // CN 323.7–13, 383.3, 466.2.c: the Faerie has no ally to bring. Finish its move before defense.
        var move = Assert.Single(queued, e => Equals(e.Event.Payload["sourceObjectId"], "ATTACKER"));
        var declined = Assert.Single(game.Events(), e => e.Event.Kind == "TRIGGER_NOT_CONFIRMED"
            && Equals(e.Event.Payload["sourceObjectId"], "ATTACKER"));
        var roles = Assert.Single(game.Events(), e => e.Event.Kind == "BATTLE_ROLES_ESTABLISHED");
        var defense = Assert.Single(queued, e => Equals(e.Event.Payload["sourceObjectId"], "DEFENDER"));
        Assert.True(move.Sequence < declined.Sequence && declined.Sequence < roles.Sequence && roles.Sequence < defense.Sequence);
        if (twoDefenders)
        {
            Assert.Equal(2, game.State.TriggerQueue.Count);
            Assert.Contains(game.State.TriggerQueue, trigger => trigger.SourceObjectId == "DEFENDER");
            Assert.Contains(game.State.TriggerQueue, trigger => trigger.SourceObjectId == "SECOND");
            Assert.True(ResolutionResult.HasOpenOrderTriggersWindow(game.State));
            Assert.Null(game.State.PendingCardChoice);
            Assert.DoesNotContain(CommandTypes.ChooseCards, game.PromptFor("P2").EnabledActions());
        }
        else
        {
            // With no other ally the Faerie cannot confirm a move. Defense can now choose, but nothing is revealed.
            Assert.False(ResolutionResult.HasOpenOrderTriggersWindow(game.State));
            Assert.Equal("DEFENDER", Assert.Single(game.State.StackItems).SourceObjectId);
            var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
            Assert.Equal("P2", choice.PlayerId);
            Assert.Equal("ATTACKER", Assert.Single(choice.LegalObjectIds));
        }
        Assert.Equal(initial.PlayerZones["P2"].MainDeck, game.State.PlayerZones["P2"].MainDeck);
        Assert.DoesNotContain(game.Events(), e => e.Event.Kind is "MAIN_DECK_CARDS_REVEALED" or "DAMAGE_APPLIED");
        await game.Replay();
    }
}
