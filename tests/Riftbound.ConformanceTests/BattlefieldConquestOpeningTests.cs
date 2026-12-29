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
    [InlineData("RAD·166/167", "征服：弃一张手牌，召出一枚休眠符文", "请选择 1 张手牌弃置，随后召出一枚休眠符文。")]
    [InlineData("OGN·298/298", "征服：弃一张牌，然后抽一张牌", "请选择 1 张手牌弃置，随后抽 1 张牌。")]
    public async Task ConquestDiscardLabelAndPromptDescribeTheFollowUp(string cardNo, string label, string message)
    {
        var (game, field, _) = await Conquer(cardNo);
        if (game.State.PendingCardChoice is { } confirmation)
            await game.Act("P1", new ChooseCardsCommand(confirmation.ChoiceId, confirmation.ChoiceWindow, [field]));

        var item = Assert.IsType<Dictionary<string, object?>>(Assert.Single(game.SnapshotFor("P1").Stack));
        Assert.Equal(label, item["abilityLabel"]);
        await game.Act(game.State.PriorityPlayerId!, new PassPriorityCommand());
        await game.Act(game.State.PriorityPlayerId!, new PassPriorityCommand());
        Assert.Equal(message, game.PromptFor("P1").View!.Message);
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
        if (!draw)
        {
            var confirmation = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
            await game.Act("P1", new ChooseCardsCommand(confirmation.ChoiceId, confirmation.ChoiceWindow, discard ? [field] : []));
            if (!discard)
            {
                Assert.Empty(game.State.StackItems);
                Assert.Equal(before.Hand, game.State.PlayerZones["P1"].Hand);
                Assert.Equal(before.RuneDeck, game.State.PlayerZones["P1"].RuneDeck);
                await game.Replay();
                return;
            }
        }
        Assert.Null(game.State.PendingHandChoice);
        await game.Act(game.State.PriorityPlayerId!, new PassPriorityCommand());
        Assert.Null(game.State.PendingHandChoice);
        await game.Act(game.State.PriorityPlayerId!, new PassPriorityCommand());

        var choice = Assert.IsType<PendingHandChoiceState>(game.State.PendingHandChoice);
        Assert.Equal(1, choice.RequiredCount);
        Assert.Equal(1, choice.MaxCount);
        Assert.Equal(before.Hand, choice.LegalObjectIds);
        Assert.Equal(before.Hand, game.State.PlayerZones["P1"].Hand);
        var selected = choice.LegalObjectIds[0];
        await game.Act("P1", new ChooseHandCardsCommand(choice.ChoiceId, choice.ChoiceWindow, [selected]));

        var after = game.State.PlayerZones["P1"];
        Assert.Equal(before.Graveyard.Append(selected), after.Graveyard);
        Assert.Equal(draw ? before.MainDeck.Skip(1) : before.MainDeck, after.MainDeck);
        Assert.Equal(draw ? before.Hand.Skip(1).Append(before.MainDeck[0]) : before.Hand.Skip(1), after.Hand);
        if (!draw)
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

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(-1)]
    public async Task ImperialShrineConfirmationOffersBothLocalUnitsAndThenPlayersCanRespond(int returnedIndex)
    {
        const string shrine = "SFD·207/221";
        const string otherField = "OGN·294/298";
        var game = await BattlefieldOpening.Start($"imperial-shrine-{returnedIndex}", otherField, shrine);
        var field = game.Battlefield("P2", shrine);
        var other = game.Battlefield("P1", otherField);
        var remoteUnit = await game.PlayUnitToBase();
        await game.Round();
        await game.MoveToUncontrolledBattlefield(remoteUnit, other);
        var first = await game.PlayUnitToBase();
        await game.Round();
        var second = await game.PlayUnitToBase();
        await game.Round();
        var rune = game.State.PlayerZones["P1"].Base.First(id => game.State.CardObjects[id].Tags.Contains(CardObjectTags.RuneCard));
        await game.Act("P1", new TapRuneCommand(rune));
        await game.Act("P1", new MoveUnitCommand(first, "BASE", $"BATTLEFIELD:{field}", SourceObjectIds: [first, second]));
        await AdvanceToTokenConquest(game, field, TriggerKinds.BattlefieldConquerPayReturnUnitCreateSandSoldier);

        var payment = Assert.IsType<PendingPaymentState>(game.State.PendingPayment);
        var prompt = game.PromptFor("P1");
        var step = Assert.Single(Assert.Single(prompt.Candidates!, c => c.Action == CommandTypes.PayCost && c.Enabled).SelectionSteps!);
        Assert.Equal(new[] { "DECLINE", $"RETURN_UNIT:{first}", $"RETURN_UNIT:{second}" }.Order(),
            step.Choices.Select(choice => choice.Id).Order());
        Assert.DoesNotContain(remoteUnit, step.Choices.SelectMany(choice => choice.ObjectIds ?? []));
        Assert.DoesNotContain(CommandTypes.PayCost, game.PromptFor("P2").EnabledActions());
        await game.RestoreFromJournal();

        var mana = game.State.RunePools["P1"].Mana;
        var conquest = Assert.Single(game.State.BattlefieldResolutions, r => r.Kind == "CONQUERED" && r.BattlefieldObjectId == field);
        var source = Assert.IsType<string>(conquest.SourceObjectId);
        Assert.Contains(source, new[] { first, second });
        var selected = returnedIndex == 0 ? source : source == first ? second : first;
        await game.Act("P1", new PayCostCommand(payment.PaymentId, payment.PaymentWindow,
            [returnedIndex < 0 ? "DECLINE" : $"RETURN_UNIT:{selected}"]));
        Assert.DoesNotContain(game.Events, e => e.Kind == "UNIT_TOKEN_CREATED");
        if (returnedIndex < 0)
        {
            Assert.Equal(mana, game.State.RunePools["P1"].Mana);
            Assert.All(new[] { first, second }, id => Assert.Equal(field, game.State.ObjectLocations[id].BattlefieldObjectId));
        }
        else
        {
            Assert.Contains(selected, game.State.PlayerZones["P1"].Hand);
            var events = GameEventObjectRefProjector.ProjectEvents(game.LatestEvents, game.State, "P2");
            var paid = Assert.Single(events, e => e.Kind == "COST_PAID");
            Assert.Contains("RETURN_UNIT:HIDDEN", JsonSerializer.Serialize(paid.Payload["paymentChoiceIds"]));
            Assert.DoesNotContain(selected, JsonSerializer.Serialize(paid.Payload["legalPaymentChoiceIds"]));
            var history = game.Events.ToArray();
            var spectator = MatchReplayRedactor.BuildSpectatorFrame(game.State.RoomId, game.State.Tick, history.Length, history, game.State);
            Assert.Contains(source, conquest.ParticipantObjectIds);
            foreach (var view in new[] { game.SnapshotFor("P2"), spectator.SpectatorSnapshot })
                AssertConquestView(view, conquest, selected);
            var original = Assert.Single(history, e => e.Kind == "PAYMENT_WINDOW_OPENED"
                && Equals(e.Payload.GetValueOrDefault("paymentId"), payment.PaymentId));
            Assert.Contains("RETURN_UNIT:" + selected, JsonSerializer.Serialize(original.Payload["paymentChoices"]));
            var stored = JsonbObjectOrder.Stored(history, JsonSerializerOptions.Web);
            foreach (var replay in new[] { GameEventObjectRefProjector.ProjectEvents(stored, game.State, "P2"), spectator.Events })
            {
                var opened = Assert.Single(replay, e => e.Kind == "PAYMENT_WINDOW_OPENED"
                    && e.Payload.GetValueOrDefault("paymentId")?.ToString() == payment.PaymentId);
                var choices = JsonSerializer.Serialize(opened.Payload["paymentChoices"]);
                Assert.Contains("RETURN_UNIT:HIDDEN", choices);
                Assert.Contains("RETURN_UNIT:" + (selected == first ? second : first), choices);
                Assert.DoesNotContain(selected, JsonSerializer.Serialize(opened));
            }
            Assert.Equal(mana - 1, game.State.RunePools["P1"].Mana);
            await game.RestoreFromJournal();
            await game.Act(game.State.PriorityPlayerId!, new PassPriorityCommand());
            Assert.DoesNotContain(game.Events, e => e.Kind == "UNIT_TOKEN_CREATED");
            await game.PassResponses();
            var token = Assert.Single(game.State.CardObjects.Values, c => c.TokenFactoryCardNo == "SFD·T02");
            Assert.Equal(field, game.State.ObjectLocations[token.ObjectId].BattlefieldObjectId);
            Assert.True(token.IsExhausted);
        }
        Assert.Equal(other, game.State.ObjectLocations[remoteUnit].BattlefieldObjectId);
        await game.Replay();
    }

    [Fact]
    public async Task DefeatedDefenderDrawnBackByLastBreathIsPrivateInConquestHistory()
    {
        // With an empty deck the defender's death draw recycles and draws the defender itself.
        var initial = RadUnitEffectTestFixture.Place(DeathAndDuelLifecycleTests.State(), "DRAW", "P2", "HAND");
        var game = new VenBasicFlowSpellTests.Driver(initial);
        await game.Act("P1", new MoveUnitCommand("A", "BASE", "BATTLEFIELD:BF", []));
        await game.Act("P1", new PassFocusCommand());
        await game.Act("P2", new PassFocusCommand());
        await game.Act("P1", new DeclareBattleCommand("BF", ["A"], ["D"], ["COMBAT_ASSIGNMENT"]));
        for (var side = 0; side < 2 && game.State.Seats.Keys.Select(game.PromptFor).FirstOrDefault(
            p => p.EnabledActions().Contains(CommandTypes.AssignCombatDamage)) is { } assignment; side++)
            await game.Act(assignment.PlayerId, new AssignCombatDamageCommand(game.State.BattleState.BattleId!,
                "BF", CombatTestDriver.Assignments(assignment)));

        Assert.Contains("D", game.State.PlayerZones["P2"].Graveyard);
        Assert.Equal("D", Assert.Single(game.State.StackItems).SourceObjectId);
        await game.Top();
        Assert.Contains("D", game.State.PlayerZones["P2"].Hand);
        Assert.Equal("BF", game.State.ObjectLocations["A"].BattlefieldObjectId);
        var conquest = Assert.Single(game.State.BattlefieldResolutions, r => r.Kind == "CONQUERED");
        Assert.Equal("A", conquest.SourceObjectId);
        Assert.Contains("A", conquest.ParticipantObjectIds);
        Assert.Contains("D", conquest.ParticipantObjectIds);
        await game.ColdCheckpoint();
        AssertConquestView(game.SnapshotFor("P1"), conquest, "D");
        AssertConquestView(game.SnapshotFor("P2"), conquest, null);
        var spectator = MatchReplayRedactor.BuildSpectatorFrame(game.State.RoomId, game.State.Tick, 0, [], game.State);
        AssertConquestView(spectator.SpectatorSnapshot, conquest, "D");
        await game.Replay();
    }

    private static void AssertConquestView(SnapshotDto view, BattlefieldResolutionState conquest, string? hidden)
    {
        var row = Assert.Single(JsonSerializer.SerializeToElement(view.Timing["battlefieldResolutions"]).EnumerateArray(),
            r => r.GetProperty("resolutionId").GetString() == conquest.ResolutionId);
        Assert.Equal(conquest.SourceObjectId == hidden ? "HIDDEN" : conquest.SourceObjectId, row.GetProperty("sourceObjectId").GetString());
        Assert.Equal(conquest.ParticipantObjectIds.Select(id => id == hidden ? "HIDDEN" : id),
            row.GetProperty("participantObjectIds").EnumerateArray().Select(id => id.GetString()!));
    }

    [Theory]
    [InlineData("BASE")]
    [InlineData("OTHER")]
    [InlineData("HUNTING_GROUNDS")]
    public async Task HuntingGroundsOffersOrdinaryTokenLocationsAfterResponses(string location)
    {
        const string huntingGrounds = "UNL-217/219";
        const string otherField = "OGN·294/298";
        var game = await BattlefieldOpening.Start($"hunting-grounds-{location}", otherField, huntingGrounds);
        var field = game.Battlefield("P2", huntingGrounds);
        var other = game.Battlefield("P1", otherField);
        var remote = await game.PlayUnitToBase();
        await game.Act("P1", new EndTurnCommand());
        var defender = await game.PlayUnitToBase("P2");
        await game.Act("P2", new EndTurnCommand());

        await game.MoveToUncontrolledBattlefield(remote, other);
        var attackers = new List<string> { await game.PlayUnitToBase() };
        await game.Act("P1", new EndTurnCommand());
        await game.MoveToUncontrolledBattlefield(defender, field, "P2");
        await game.Act("P2", new EndTurnCommand());
        for (var turn = 0; turn < 4; turn++)
        {
            attackers.Add(await game.PlayUnitToBase());
            await game.Round();
            if (attackers.Sum(id => game.State.CardObjects[id].Power) >= game.State.CardObjects[defender].Power + 3)
                break;
        }
        Assert.True(attackers.Sum(id => game.State.CardObjects[id].Power) >= game.State.CardObjects[defender].Power + 3);
        await game.Act("P1", new MoveUnitCommand(attackers[0], "BASE", $"BATTLEFIELD:{field}", SourceObjectIds: attackers));
        await AdvanceToTokenConquest(game, field, TriggerKinds.BattlefieldConquerOverkillCreateWarhawk);
        var conquest = Assert.Single(game.Events, e => e.Kind == "BATTLEFIELD_CONQUERED"
            && Equals(e.Payload.GetValueOrDefault("battlefieldId"), field) && Equals(e.Payload.GetValueOrDefault("playerId"), "P1"));
        Assert.True(Assert.IsType<int>(conquest.Payload["assignedOverkillDamageToEnemyUnits"]) >= 3);
        Assert.Equal(TriggerKinds.BattlefieldConquerOverkillCreateWarhawk, game.State.StackItems[^1].EffectKind);
        for (var response = 0; response < 2; response++)
        {
            Assert.DoesNotContain(game.Events, e => e.Kind == "UNIT_TOKEN_CREATED");
            await game.Act(Assert.IsType<string>(game.State.PriorityPlayerId), new PassPriorityCommand());
        }
        var placement = Assert.IsType<RuleChoiceContinuation>(game.State.PendingRuleChoice);
        var prompt = game.PromptFor("P1");
        var stepChoices = Assert.Single(Assert.Single(prompt.Candidates!, c => c.Action == CommandTypes.PayCost && c.Enabled).SelectionSteps!);
        Assert.Equal(new[] { "BASE", $"BATTLEFIELD:{field}", $"BATTLEFIELD:{other}" }.Order(), stepChoices.Choices.Select(c => c.Id).Order());
        Assert.DoesNotContain(CommandTypes.PayCost, game.PromptFor("P2").EnabledActions());
        await game.RestoreFromJournal();
        var selected = location == "BASE" ? null : location == "OTHER" ? other : field;
        await game.Act("P1", new PayCostCommand(placement.Request.Id, "RULE_REPLACEMENT",
            [selected is null ? "BASE" : $"BATTLEFIELD:{selected}"]));
        var warhawk = Assert.Single(game.State.CardObjects.Values, c => c.TokenFactoryCardNo == "UNL·T02");
        Assert.Equal(new ObjectLocationState("P1", selected is null ? "BASE" : "BATTLEFIELD", selected),
            game.State.ObjectLocations[warhawk.ObjectId]);
        Assert.Contains(CardObjectTags.Spellshield, warhawk.Tags);
        await game.Replay();
    }

    private static async Task AdvanceToTokenConquest(BattlefieldOpening game, string field, string effect)
    {
        for (var step = 0; step < 20; step++)
        {
            if (game.State.StackItems.Any(item => item.EffectKind == effect)) return;
            var prompts = game.State.Seats.Keys.Select(game.PromptFor).ToArray();
            if (prompts.FirstOrDefault(p => p.EnabledActions().Contains(CommandTypes.OrderTriggers)) is { } ordering)
            {
                var candidate = Assert.Single(ordering.Candidates!, c => c.Action == CommandTypes.OrderTriggers && c.Enabled);
                var metadata = JsonSerializer.SerializeToElement(candidate.Metadata);
                var ids = metadata.GetProperty("orderedTriggerIds").EnumerateArray().Select(id => id.GetString()!).ToArray();
                // The prompt orders skills by resolution, with the top of the chain first.
                var ordered = ids.OrderByDescending(id => game.State.TriggerQueue.Any(t => t.TriggerId == id && t.EffectKind == effect)).ToArray();
                await game.Act(ordering.PlayerId, new OrderTriggersCommand(OrderedTriggerIds: ordered));
            }
            else if (prompts.FirstOrDefault(p => p.EnabledActions().Contains(CommandTypes.AssignCombatDamage)) is { } assignment)
                await game.Act(assignment.PlayerId, new AssignCombatDamageCommand(game.State.BattleState.BattleId!, field,
                    CombatTestDriver.Assignments(assignment)));
            else if (game.State.PriorityPlayerId is { } priority)
                await game.Act(priority, new PassPriorityCommand());
            else if (game.State.FocusPlayerId is { } focus)
                await game.Act(focus, new PassFocusCommand());
            else
            {
                var declaration = Assert.Single(prompts, p => p.EnabledActions().Contains(CommandTypes.DeclareBattle));
                var battle = game.State.BattleState;
                await game.Act(declaration.PlayerId, new DeclareBattleCommand(field,
                    battle.AttackerObjectIds, battle.DefenderObjectIds, ["COMBAT_ASSIGNMENT"]));
            }
        }
        throw new InvalidOperationException($"The conquest of {field} did not reach {effect}.");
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
