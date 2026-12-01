using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class BattlefieldConquestOpeningTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task HallOfLegendsReadiesTheLegendOnlyAfterConfirmingAndRespondingFromOpening(bool pay)
    {
        const string cardNo = "SFD·210/221";
        var game = await BattlefieldOpening.Start($"hall-of-legends-{pay}", "OGN·294/298", cardNo,
            p1Roles: ("OGN·267/298", "OGN·162/298"));
        var field = game.Battlefield("P2", cardNo);
        var unit = await game.PlayUnitToBase();
        await game.Round();
        var legend = Assert.Single(game.State.PlayerZones["P1"].LegendZone);
        await game.Act("P1", new LegendActCommand(legend, LegendActionAbilityCatalog.MissFortuneLegendAbilityId, [unit], []));
        await game.PassResponses();
        Assert.True(game.State.CardObjects[legend].IsExhausted);
        var rune = game.State.PlayerZones["P1"].Base.First(id => game.State.CardObjects[id].Tags.Contains(CardObjectTags.RuneCard));
        await game.Act("P1", new TapRuneCommand(rune));
        Assert.Equal(1, game.State.RunePools["P1"].Mana);

        await game.MoveToUncontrolledBattlefield(unit, field);
        Assert.Equal("P1", game.State.BattlefieldStates[field].ControllerId);
        var payment = Assert.IsType<PendingPaymentState>(game.State.PendingPayment);
        var candidate = Assert.Single(game.PromptFor("P1").Candidates!, c => c.Action == CommandTypes.PayCost && c.Enabled);
        var choices = Assert.Single(candidate.SelectionSteps!).Choices;
        var selected = Assert.Single(choices, c => c.Id == (pay ? "SPEND_MANA:1" : "DECLINE"));
        await game.Act("P1", new PayCostCommand(payment.PaymentId, payment.PaymentWindow, [selected.Id]));

        Assert.Equal(pay ? 0 : 1, game.State.RunePools["P1"].Mana);
        Assert.True(game.State.CardObjects[legend].IsExhausted);
        Assert.DoesNotContain(game.LatestEvents, e => e.Kind == "LEGEND_READIED");
        if (pay)
        {
            var ability = Assert.Single(game.State.StackItems);
            Assert.Equal(TriggerKinds.BattlefieldConquerPayReadyLegend, ability.EffectKind);
            Assert.Equal(field, ability.SourceObjectId);
            Assert.Empty(ability.TargetObjectIds);
            await game.RestoreFromJournal();
            await game.Act(game.State.PriorityPlayerId!, new PassPriorityCommand());
            Assert.True(game.State.CardObjects[legend].IsExhausted);
            await game.Act(game.State.PriorityPlayerId!, new PassPriorityCommand());
            Assert.False(game.State.CardObjects[legend].IsExhausted);
            Assert.Contains(game.LatestEvents, e => e.Kind == "LEGEND_READIED"
                && Equals(e.Payload.GetValueOrDefault("sourceObjectId"), legend));
        }
        Assert.Empty(game.State.StackItems);
        await game.Replay();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ThunderSigilRecyclesTheRuneChosenAtResolutionFromOpening(bool leaveOneRune)
    {
        const string cardNo = "OGN·287/298";
        var game = await BattlefieldOpening.Start($"thunder-sigil-conquest-{leaveOneRune}", "OGN·294/298", cardNo);
        var field = game.Battlefield("P2", cardNo);
        var unit = await game.PlayUnitToBase();
        await game.Round();
        var runes = game.State.PlayerZones["P1"].Base
            .Where(id => game.State.CardObjects[id].Tags.Contains(CardObjectTags.RuneCard)).ToArray();
        Assert.True(runes.Length > 1);
        var selected = runes[^1];
        if (leaveOneRune)
        {
            foreach (var rune in runes.SkipLast(1))
                await game.Act("P1", new RecycleRuneCommand(rune));
            runes = [selected];
        }

        var before = game.State.PlayerZones["P1"];
        var poolBefore = game.State.RunePools["P1"];
        await game.MoveToUncontrolledBattlefield(unit, field);
        var baseAfterConquest = game.State.PlayerZones["P1"].Base;
        Assert.Equal("P1", game.State.BattlefieldStates[field].ControllerId);
        var ability = Assert.Single(game.State.StackItems);
        Assert.Equal(TriggerKinds.BattlefieldConquerRecycleRune, ability.EffectKind);
        Assert.Empty(ability.TargetObjectIds);
        Assert.Null(game.State.PendingRuleChoice);
        Assert.Equal(before.RuneDeck, game.State.PlayerZones["P1"].RuneDeck);

        await game.Act(game.State.PriorityPlayerId!, new PassPriorityCommand());
        Assert.Null(game.State.PendingRuleChoice);
        Assert.Equal(before.RuneDeck, game.State.PlayerZones["P1"].RuneDeck);
        await game.Act(game.State.PriorityPlayerId!, new PassPriorityCommand());
        if (!leaveOneRune)
        {
            Assert.Equal(before.RuneDeck, game.State.PlayerZones["P1"].RuneDeck);
            Assert.DoesNotContain(game.LatestEvents, e => e.Kind == "CARDS_RECYCLED");
            await game.RestoreFromJournal();

            Assert.DoesNotContain(CommandTypes.PayCost, game.PromptFor("P2").EnabledActions());
            var prompt = game.PromptFor("P1");
            var candidate = Assert.Single(prompt.Candidates!, c => c.Action == CommandTypes.PayCost && c.Enabled);
            var choices = Assert.Single(candidate.SelectionSteps!).Choices;
            Assert.Equal(runes.Order(StringComparer.Ordinal), choices.Select(c => Assert.Single(c.ObjectIds)).Order(StringComparer.Ordinal));
            var option = Assert.Single(choices, c => c.ObjectIds.Contains(selected));
            var metadata = JsonSerializer.SerializeToElement(candidate.Metadata);
            Assert.Equal("RULE_REPLACEMENT", metadata.GetProperty("paymentWindow").GetString());
            await game.Act("P1", new PayCostCommand(
                metadata.GetProperty("paymentId").GetString()!, "RULE_REPLACEMENT", [option.Id]));
        }

        Assert.Null(game.State.PendingRuleChoice);
        Assert.Null(game.State.PendingCardChoice);
        Assert.Equal(before.RuneDeck.Append(selected), game.State.PlayerZones["P1"].RuneDeck);
        Assert.Equal(baseAfterConquest.Where(id => id != selected), game.State.PlayerZones["P1"].Base);
        Assert.Equal(poolBefore, game.State.RunePools["P1"]);
        Assert.Equal("RUNE_DECK", game.State.ObjectLocations[selected].Zone);
        var recycled = Assert.Single(game.LatestEvents, e => e.Kind == "CARDS_RECYCLED");
        Assert.Equal([selected], Assert.IsAssignableFrom<IReadOnlyList<string>>(recycled.Payload["cardIds"]));
        await game.Replay();
    }

    [Fact]
    public async Task MinefieldMillsOnlyAfterBothPlayersRespond()
    {
        var (game, field, before) = await Conquer("SFD·212/221");
        var stack = Assert.Single(game.State.StackItems);
        Assert.Equal(TriggerKinds.BattlefieldConquerMill, stack.EffectKind);
        Assert.Equal(field, stack.SourceObjectId);

        await game.Act(game.State.PriorityPlayerId!, new PassPriorityCommand());
        Assert.Equal(before.MainDeck, game.State.PlayerZones["P1"].MainDeck);
        await game.Act(game.State.PriorityPlayerId!, new PassPriorityCommand());

        var after = game.State.PlayerZones["P1"];
        Assert.Equal(before.MainDeck.Skip(2), after.MainDeck);
        Assert.Equal(before.Graveyard.Concat(before.MainDeck.Take(2)), after.Graveyard);
        Assert.Equal(before.Hand, after.Hand);
        await game.Replay();
    }

    [Theory]
    [InlineData("OGN·298/298", true)]
    [InlineData("RAD·166/167", true)]
    [InlineData("RAD·166/167", false)]
    public async Task ConquestHandChoiceDiscardsBeforeDrawingOrChanneling(string cardNo, bool discard)
    {
        var (game, field, before) = await Conquer(cardNo);
        var draw = cardNo == "OGN·298/298";
        var stack = Assert.Single(game.State.StackItems);
        Assert.Equal(draw ? TriggerKinds.BattlefieldConquerDiscardDraw : TriggerKinds.BattlefieldConquerDiscardCallRune, stack.EffectKind);
        Assert.Equal(field, stack.SourceObjectId);
        Assert.Null(game.State.PendingHandChoice);
        await game.Act(game.State.PriorityPlayerId!, new PassPriorityCommand());
        Assert.Null(game.State.PendingHandChoice);
        await game.Act(game.State.PriorityPlayerId!, new PassPriorityCommand());

        var choice = Assert.IsType<PendingHandChoiceState>(game.State.PendingHandChoice);
        Assert.Equal(draw ? 1 : 0, choice.RequiredCount);
        Assert.Equal(1, choice.MaxCount);
        Assert.Equal(before.Hand, choice.LegalObjectIds);
        Assert.Equal(before.Hand, game.State.PlayerZones["P1"].Hand);
        var selected = choice.LegalObjectIds[0];
        await game.Act("P1", new ChooseHandCardsCommand(choice.ChoiceId, choice.ChoiceWindow, discard ? [selected] : []));

        var after = game.State.PlayerZones["P1"];
        Assert.Equal(discard ? before.Graveyard.Append(selected) : before.Graveyard, after.Graveyard);
        Assert.Equal(draw ? before.MainDeck.Skip(1) : before.MainDeck, after.MainDeck);
        Assert.Equal(draw ? before.Hand.Skip(1).Append(before.MainDeck[0]) : discard ? before.Hand.Skip(1) : before.Hand, after.Hand);
        if (!draw && discard)
        {
            Assert.Equal(before.RuneDeck.Skip(1), after.RuneDeck);
            Assert.Contains(before.RuneDeck[0], after.Base);
            Assert.True(game.State.CardObjects[before.RuneDeck[0]].IsExhausted);
        }
        else
        {
            Assert.Equal(before.RuneDeck, after.RuneDeck);
        }
        await game.Replay();
    }

    [Fact]
    public async Task CandlelitSanctumLooksPrivatelyAndRecyclesOnlyChosenCard()
    {
        var (game, field, before) = await Conquer("OGN·291/298");
        var stack = Assert.Single(game.State.StackItems);
        Assert.Equal(field, stack.SourceObjectId);
        Assert.Equal("CONQUEST_LOOK", stack.InsightContext?.Kind);
        Assert.Null(game.State.PendingCardChoice);
        await game.Act(game.State.PriorityPlayerId!, new PassPriorityCommand());
        Assert.Null(game.State.PendingCardChoice);
        await game.Act(game.State.PriorityPlayerId!, new PassPriorityCommand());

        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Equal("INSIGHT", choice.ChoiceWindow);
        Assert.Equal(before.MainDeck.Take(2), choice.LegalObjectIds);
        Assert.Equal(before.MainDeck, game.State.PlayerZones["P1"].MainDeck);
        var selected = choice.LegalObjectIds[0];
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, [selected]));

        Assert.Equal(before.MainDeck.Skip(1).Append(selected), game.State.PlayerZones["P1"].MainDeck);
        Assert.Equal(before.Hand, game.State.PlayerZones["P1"].Hand);
        var recycled = Assert.Single(game.LatestEvents, e => e.Kind == "CARDS_RECYCLED");
        Assert.False(recycled.Payload.ContainsKey("cardIds"));
        Assert.DoesNotContain(game.Events, e => e.Kind == "CARDS_REVEALED");
        await game.Replay();
    }

    [Fact]
    public async Task MountTargonReadiesSelectedRunesOnlyAtEndOfConquestTurn()
    {
        var (game, field, _) = await Conquer("OGN·289/298");
        var stack = Assert.Single(game.State.StackItems);
        Assert.Equal(field, stack.SourceObjectId);
        Assert.Equal("DELAYED_READY_RUNES", stack.EndAbility?.Kind);
        Assert.DoesNotContain(game.Events, e => e.Kind == "RUNE_READY_SCHEDULED");
        await game.PassResponses();
        Assert.Contains(game.Events, e => e.Kind == "RUNE_READY_SCHEDULED"
            && Equals(e.Payload.GetValueOrDefault("sourceObjectId"), field));

        var runes = game.State.PlayerZones["P1"].Base
            .Where(id => game.State.CardObjects[id].Tags.Contains(CardObjectTags.RuneCard))
            .Take(3).ToArray();
        Assert.Equal(3, runes.Length);
        foreach (var rune in runes)
            await game.Act("P1", new TapRuneCommand(rune));

        await game.Act("P1", new EndTurnCommand());
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Equal("END_STEP_RUNE_TARGETS", choice.ChoiceWindow);
        Assert.Equal(2, choice.MaxCount);
        foreach (var rune in runes)
            Assert.Contains(rune, choice.LegalObjectIds);
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, runes[..2]));
        Assert.All(runes, id => Assert.True(game.State.CardObjects[id].IsExhausted));
        await game.PassResponses();

        Assert.All(runes[..2], id => Assert.False(game.State.CardObjects[id].IsExhausted));
        Assert.True(game.State.CardObjects[runes[2]].IsExhausted);
        Assert.Equal("P2", game.State.TurnPlayerId);
        await game.Replay();
    }

    private static async Task<(BattlefieldOpening Game, string Field, PlayerZones Before)> Conquer(string cardNo)
    {
        var game = await BattlefieldOpening.Start($"battlefield-conquest-{cardNo}", "OGN·294/298", cardNo);
        var field = game.Battlefield("P2", cardNo);
        var unit = await game.PlayUnitToBase();
        await game.Round();
        var before = game.State.PlayerZones["P1"];

        await game.MoveToUncontrolledBattlefield(unit, field);
        Assert.Equal("P1", game.State.BattlefieldStates[field].ControllerId);
        Assert.Contains(game.LatestEvents, e => e.Kind == "BATTLEFIELD_CONQUERED"
            && Equals(e.Payload.GetValueOrDefault("battlefieldId"), field));
        var after = game.State.PlayerZones["P1"];
        Assert.Equal(before.MainDeck, after.MainDeck);
        Assert.Equal(before.Hand, after.Hand);
        Assert.Equal(before.RuneDeck, after.RuneDeck);
        return (game, field, before);
    }
}
