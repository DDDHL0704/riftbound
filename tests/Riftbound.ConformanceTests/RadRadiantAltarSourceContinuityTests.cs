using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;
using static Riftbound.ConformanceTests.RadGearTestPosition;

namespace Riftbound.ConformanceTests;

public sealed class RadRadiantAltarSourceContinuityTests
{
    [Fact]
    public async Task ActualDestructionPreservesTheConfirmedBuffDrawAndDormantRuneCall()
    {
        // The printed equipment is fixture setup; conversion, payment,
        // confirmation, destruction and both earned skills use real commands.
        var state = Put(Put(Create(), "ALTAR", "RAD·046/167", "P1", "BASE"),
            "DESTROY", "SFD·163/221", "P1", "HAND");
        var game = new Driver(WithOrianna(state));
        await OriannaEquipmentConsumerFixture.AnimateAtNextOwnMain(game, "ALTAR");
        var mana = game.State.RunePools["P1"].Mana;
        var power = game.State.RunePools["P1"].TotalPower;
        var deck = game.State.PlayerZones["P1"].MainDeck.Count;
        var runes = game.State.PlayerZones["P1"].RuneDeck.ToArray();
        Assert.NotEmpty(runes);
        // 发条魔灵让装备的战力等于法力费用，断魂一扼按这个当前战力加成。
        var sourcePower = CoreRuleEngine.ResolveCurrentFieldUnitPower(game.State, game.State.CardObjects["ALTAR"]);
        Assert.Equal(8, sourcePower);
        var allyPower = game.State.CardObjects["ALLY"].Power;
        await game.Act("P1", new ActivateAbilityCommand("ALTAR", "RAD_046_EXHAUST_DRAW_CALL_RUNE", []));
        Assert.True(game.State.CardObjects["ALTAR"].IsExhausted);
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["ALLY"]));
        var buff = Assert.Single(game.State.StackItems, item => item.UnitEvent is not null);
        var activation = Assert.Single(game.State.StackItems, item => item.SimpleActivation is not null);
        Assert.Equal("BECAME_EXHAUSTED", buff.UnitEvent!.Timing);
        if (game.State.PriorityPlayerId != "P1")
            await game.Act(game.State.PriorityPlayerId!, new PassPriorityCommand());
        await game.Act("P1", new PlayCardCommand("DESTROY", "SFD·163/221", ["ALTAR", "ALLY"]));
        await game.Top();

        Assert.Contains("ALTAR", game.State.PlayerZones["P1"].Graveyard);
        Assert.True(game.State.CardObjects["ALTAR"].ObjectGeneration > buff.UnitEvent.SourceGeneration);
        Assert.Equal(allyPower + sourcePower, game.State.CardObjects["ALLY"].Power);
        Assert.Equal(deck - 1, game.State.PlayerZones["P1"].MainDeck.Count);
        Assert.Equal(runes, game.State.PlayerZones["P1"].RuneDeck);
        Assert.Equal(MatchStateHasher.HashValue(buff), MatchStateHasher.HashValue(Assert.Single(game.State.StackItems, item => item.StackItemId == buff.StackItemId)));
        Assert.Equal(MatchStateHasher.HashValue(activation), MatchStateHasher.HashValue(Assert.Single(game.State.StackItems, item => item.StackItemId == activation.StackItemId)));
        Assert.Empty(OfficialInsightAndSpellLockTests.Errors(game.State));
        Assert.NotEmpty(OfficialInsightAndSpellLockTests.Errors(game.State with {
            StackItems = game.State.StackItems.Select(item => item.StackItemId == activation.StackItemId
                ? item with { SimpleActivation = item.SimpleActivation! with { AcquiredTick = game.State.Tick + 1 } }
                : item).ToArray() }));
        await game.Top();
        Assert.Equal(allyPower + sourcePower + 3, game.State.CardObjects["ALLY"].Power);
        Assert.Equal(deck - 1, game.State.PlayerZones["P1"].MainDeck.Count);
        Assert.Equal(runes, game.State.PlayerZones["P1"].RuneDeck);
        await game.Top();
        Assert.Equal(deck - 2, game.State.PlayerZones["P1"].MainDeck.Count);
        Assert.Equal(runes.Skip(1), game.State.PlayerZones["P1"].RuneDeck);
        Assert.Contains(runes[0], game.State.PlayerZones["P1"].Base);
        Assert.True(game.State.CardObjects[runes[0]].IsExhausted);
        Assert.Equal(mana - 2, game.State.RunePools["P1"].Mana);
        Assert.Equal(power, game.State.RunePools["P1"].TotalPower);
        Assert.Empty(game.State.StackItems); Assert.Empty(game.State.TriggerQueue);
        Assert.Null(game.State.PendingCardChoice); Assert.Null(game.State.PendingPayment);
        await game.Replay();
    }

    [Theory]
    [InlineData("P1")] [InlineData("P2")]
    public async Task ActualRecallPreservesBothConfirmedSkillsWithoutNamingTheRecalledSource(string owner)
    {
        // The public equipment/control boundary is setup. Animation, confirmation,
        // recall and both skills retain the complete original command history.
        var initial = Put(Create(), "ALTAR", "RAD·046/167", owner, "BASE");
        initial = RadUnitEffectTestFixture.Place(initial, "ALTAR", "P1", "BASE");
        initial = Put(initial, "RECALL", "OGN·104/298", "P1", "HAND");
        foreach (var player in new[] { "P1", "P2" })
            for (var i = 0; i < 6; i++)
                initial = Put(initial, $"ALTAR-RUNE-{player}-{i}", "UNL-R03", player, "RUNE_DECK");
        initial = WithOrianna(initial);
        var setup = new Driver(initial);
        await OriannaEquipmentConsumerFixture.AnimateAtNextOwnMain(setup, "ALTAR");
        var power = setup.State.CardObjects["ALLY"].Power;
        var deck = setup.State.PlayerZones["P1"].MainDeck.Count;
        var opponentDeck = setup.State.PlayerZones["P2"].MainDeck.ToArray();
        var runeDecks = setup.State.PlayerZones.ToDictionary(p => p.Key, p => p.Value.RuneDeck.ToArray());
        Assert.All(runeDecks.Values, runes => Assert.NotEmpty(runes));
        var pools = setup.State.RunePools.ToDictionary(p => p.Key, p => p.Value);
        await setup.Act("P1", new ActivateAbilityCommand("ALTAR", "RAD_046_EXHAUST_DRAW_CALL_RUNE", []));
        var choice = Assert.IsType<PendingCardChoiceState>(setup.State.PendingCardChoice);
        await setup.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["ALLY"]));
        var buff = Assert.Single(setup.State.StackItems, item => item.UnitEvent is not null);
        var activation = Assert.Single(setup.State.StackItems, item => item.SimpleActivation is not null);
        Assert.Equal("P1", buff.ControllerId); Assert.Equal("P1", activation.ControllerId);
        if (setup.State.PriorityPlayerId != "P1")
            await setup.Act(setup.State.PriorityPlayerId!, new PassPriorityCommand());
        await setup.Act("P1", new PlayCardCommand("RECALL", "OGN·104/298", ["ALTAR"]));
        await setup.Top();
        Assert.Contains("ALTAR", setup.State.PlayerZones[owner].Hand);
        Assert.True(setup.State.CardObjects["ALTAR"].ObjectGeneration > buff.UnitEvent!.SourceGeneration);
        Assert.Null(setup.State.CardObjects["ALTAR"].LegendEquipmentUnit);
        Assert.Equal(MatchStateHasher.HashValue(buff), MatchStateHasher.HashValue(Assert.Single(setup.State.StackItems, item => item.StackItemId == buff.StackItemId)));
        Assert.Equal(MatchStateHasher.HashValue(activation), MatchStateHasher.HashValue(Assert.Single(setup.State.StackItems, item => item.StackItemId == activation.StackItemId)));
        Assert.Equal(power, setup.State.CardObjects["ALLY"].Power);
        Assert.Equal(deck, setup.State.PlayerZones["P1"].MainDeck.Count);
        foreach (var player in new[] { "P1", "P2" })
            Assert.Equal(runeDecks[player].Skip(player == owner ? 1 : 0), setup.State.PlayerZones[player].RuneDeck);
        var recalledRune = runeDecks[owner][0];
        Assert.Contains(recalledRune, setup.State.PlayerZones[owner].Base);
        Assert.True(setup.State.CardObjects[recalledRune].IsExhausted);

        var game = setup;
        await game.Top();
        Assert.Equal(power + 3, game.State.CardObjects["ALLY"].Power);
        Assert.Equal(deck, game.State.PlayerZones["P1"].MainDeck.Count);
        await game.Top();
        Assert.Equal(deck - 1, game.State.PlayerZones["P1"].MainDeck.Count);
        Assert.Equal(opponentDeck, game.State.PlayerZones["P2"].MainDeck);
        foreach (var player in new[] { "P1", "P2" })
        {
            var called = (player == owner ? 1 : 0) + (player == "P1" ? 1 : 0);
            Assert.Equal(runeDecks[player].Skip(called), game.State.PlayerZones[player].RuneDeck);
            foreach (var id in runeDecks[player].Take(called))
            {
                Assert.Contains(id, game.State.PlayerZones[player].Base);
                Assert.True(game.State.CardObjects[id].IsExhausted);
            }
            Assert.Equal(pools[player].Mana - (player == "P1" ? 1 : 0), game.State.RunePools[player].Mana);
            Assert.Equal(pools[player].TotalPower, game.State.RunePools[player].TotalPower);
        }
        Assert.Empty(game.State.StackItems); Assert.Empty(game.State.TriggerQueue);
        Assert.Null(game.State.PendingCardChoice); Assert.Null(game.State.PendingPayment);
        await game.Replay();
    }

    [Fact]
    public async Task ActualPaidReplayCreatesANewSourceAndItsSkillsDoNotReuseThePreviousActivation()
    {
        // CN 124 / 124.1: the actual hand-to-field play is a new incarnation.
        // Its printed eight mana and one green are supplied by physical runes.
        var initial = Put(Put(Create(), "ALTAR", "RAD·046/167", "P1", "BASE"),
            "RECALL", "OGN·104/298", "P1", "HAND");
        var extraMana = new[] { "REPLAY-MANA-0", "REPLAY-MANA-1" };
        foreach (var id in extraMana) initial = Put(initial, id, "UNL-R03", "P1", "BASE");
        initial = Put(initial, "REPLAY-GREEN", "UNL-R02", "P1", "BASE");
        for (var i = 0; i < 6; i++)
            initial = Put(initial, "REPLAY-RUNE-" + i, "UNL-R03", "P1", "RUNE_DECK");
        initial = WithOrianna(initial);
        var setup = new Driver(initial);
        await OriannaEquipmentConsumerFixture.AnimateAtNextOwnMain(setup, "ALTAR");
        var power = setup.State.CardObjects["ALLY"].Power;
        var deck = setup.State.PlayerZones["P1"].MainDeck.Count;
        var runes = setup.State.PlayerZones["P1"].RuneDeck.ToArray();
        await setup.Act("P1", new ActivateAbilityCommand("ALTAR", "RAD_046_EXHAUST_DRAW_CALL_RUNE", []));
        var choice = Assert.IsType<PendingCardChoiceState>(setup.State.PendingCardChoice);
        await setup.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["ALLY"]));
        var oldBuff = Assert.Single(setup.State.StackItems, item => item.UnitEvent is not null);
        var oldActivation = Assert.Single(setup.State.StackItems, item => item.SimpleActivation is not null);
        if (setup.State.PriorityPlayerId != "P1")
            await setup.Act(setup.State.PriorityPlayerId!, new PassPriorityCommand());
        await setup.Act("P1", new PlayCardCommand("RECALL", "OGN·104/298", ["ALTAR"]));
        await setup.Top();
        Assert.Contains("ALTAR", setup.State.PlayerZones["P1"].Hand);
        var handGeneration = setup.State.CardObjects["ALTAR"].ObjectGeneration;
        Assert.True(handGeneration > oldBuff.UnitEvent!.SourceGeneration);
        var game = setup;
        await game.Top(); await game.Top();
        Assert.Equal(power + 3, game.State.CardObjects["ALLY"].Power);
        Assert.Equal(deck - 1, game.State.PlayerZones["P1"].MainDeck.Count);
        Assert.Equal(runes.Skip(2), game.State.PlayerZones["P1"].RuneDeck);
        var oldModifier = Assert.Single(game.State.CardObjects["ALLY"].UntilEndOfTurnPowerModifiers);
        Assert.Contains(oldBuff.StackItemId, oldModifier.EffectId);

        var mana = game.State.RunePools["P1"].Mana;
        var green = game.State.RunePools["P1"].PowerByTrait.GetValueOrDefault(RuneTrait.Green);
        var totalPower = game.State.RunePools["P1"].TotalPower;
        await game.Act("P1", new TapRuneCommand(extraMana[0], extraMana));
        Assert.Equal(mana + 2, game.State.RunePools["P1"].Mana);
        Assert.All(extraMana, id => Assert.True(game.State.CardObjects[id].IsExhausted));
        await game.Act("P1", new RecycleRuneCommand("REPLAY-GREEN"));
        Assert.Contains("REPLAY-GREEN", game.State.PlayerZones["P1"].RuneDeck);
        Assert.Equal(green + 1, game.State.RunePools["P1"].PowerByTrait.GetValueOrDefault(RuneTrait.Green));
        Assert.Equal(totalPower + 1, game.State.RunePools["P1"].TotalPower);
        var beforePlay = game.State.RunePools["P1"];
        await game.Act("P1", new PlayCardCommand("ALTAR", "RAD·046/167", []));
        var replayed = game.State.CardObjects["ALTAR"];
        Assert.Contains("ALTAR", game.State.PlayerZones["P1"].Base);
        Assert.True(replayed.ObjectGeneration > handGeneration);
        Assert.Contains(CardObjectTags.EquipmentCard, replayed.Tags);
        Assert.DoesNotContain(CardObjectTags.UnitCard, replayed.Tags);
        Assert.Null(replayed.LegendEquipmentUnit); Assert.False(replayed.IsExhausted);
        Assert.Equal(beforePlay.Mana - 8, game.State.RunePools["P1"].Mana);
        Assert.Equal(beforePlay.TotalPower - 1, game.State.RunePools["P1"].TotalPower);
        Assert.Equal(beforePlay.PowerByTrait.GetValueOrDefault(RuneTrait.Green) - 1,
            game.State.RunePools["P1"].PowerByTrait.GetValueOrDefault(RuneTrait.Green));
        Assert.Equal(oldModifier, Assert.Single(game.State.CardObjects["ALLY"].UntilEndOfTurnPowerModifiers));
        Assert.Equal(power + 3, game.State.CardObjects["ALLY"].Power);
        Assert.Empty(game.State.StackItems); Assert.Empty(game.State.TriggerQueue);

        var runeDeck = game.State.PlayerZones["P1"].RuneDeck.ToArray();
        await game.Act("P1", new ActivateAbilityCommand("ALTAR", "RAD_046_EXHAUST_DRAW_CALL_RUNE", []));
        choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.DoesNotContain("ALTAR", choice.LegalObjectIds);
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["ALLY"]));
        var newBuff = Assert.Single(game.State.StackItems, item => item.UnitEvent is not null);
        var newActivation = Assert.Single(game.State.StackItems, item => item.SimpleActivation is not null);
        Assert.NotEqual(oldBuff.StackItemId, newBuff.StackItemId);
        Assert.NotEqual(oldActivation.StackItemId, newActivation.StackItemId);
        Assert.Equal(replayed.ObjectGeneration, newBuff.UnitEvent!.SourceGeneration);
        Assert.Equal(replayed.ObjectGeneration, newActivation.SimpleActivation!.Source.Generation);
        Assert.True(newBuff.UnitEvent.CapturedTick > oldBuff.UnitEvent.CapturedTick);
        Assert.True(newActivation.SimpleActivation.AcquiredTick > oldActivation.SimpleActivation!.AcquiredTick);
        await game.Top();
        Assert.Equal(power + 6, game.State.CardObjects["ALLY"].Power);
        Assert.Equal(deck - 1, game.State.PlayerZones["P1"].MainDeck.Count);
        Assert.Equal(runeDeck, game.State.PlayerZones["P1"].RuneDeck);
        var modifiers = game.State.CardObjects["ALLY"].UntilEndOfTurnPowerModifiers;
        Assert.Equal(2, modifiers.Count); Assert.Contains(oldModifier, modifiers);
        Assert.Contains(newBuff.StackItemId, Assert.Single(modifiers, item => item.EffectId != oldModifier.EffectId).EffectId);
        await game.Top();
        Assert.Equal(deck - 2, game.State.PlayerZones["P1"].MainDeck.Count);
        Assert.Equal(runeDeck.Skip(1), game.State.PlayerZones["P1"].RuneDeck);
        Assert.Contains(runeDeck[0], game.State.PlayerZones["P1"].Base);
        Assert.True(game.State.CardObjects[runeDeck[0]].IsExhausted);
        Assert.Equal(beforePlay.Mana - 8, game.State.RunePools["P1"].Mana);
        Assert.Equal(beforePlay.TotalPower - 1, game.State.RunePools["P1"].TotalPower);
        Assert.Empty(game.State.StackItems); Assert.Empty(game.State.TriggerQueue);
        Assert.Null(game.State.PendingCardChoice); Assert.Null(game.State.PendingPayment);
        await game.Replay();
    }

    private static MatchState WithOrianna(MatchState state)
        => OriannaEquipmentConsumerFixture.WithResources(state with {
            CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
                ["LEGEND"] = OfficialGarenConquestBattlefieldCountTests.Printed("LEGEND", "RAD·145/167", "P1") },
            ObjectLocations = new Dictionary<string, ObjectLocationState>(state.ObjectLocations) { ["LEGEND"] = new("P1", "LEGEND") },
            PlayerZones = new Dictionary<string, PlayerZones>(state.PlayerZones) {
                ["P1"] = state.PlayerZones["P1"] with { LegendZone = ["LEGEND"] } } });
}
