using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class CrimsonConquestOpeningTests
{
    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 2)]
    public async Task ConquestHuntResolvesOncePerTriggerFromOpening(bool sameBattlefield, int expectedGains)
    {
        const string hunterCard = "UNL-094/219", treantCard = "UNL-029/219", fieldCard = "OGN·294/298";
        var game = await BattlefieldOpening.Start($"crimson-hunt-{sameBattlefield}", "OGN·276/298", fieldCard,
            p1Roles: ("OGN·249/298", "OGN·041/298"),
            p1MainCards: [hunterCard, hunterCard, hunterCard, treantCard, treantCard, treantCard]);
        var hunter = await PlayToBase(hunterCard, 2);
        var treant = await PlayToBase(treantCard, 4, needsRedPower: true);
        var field = game.Battlefield("P2", fieldCard);
        var before = game.State.PlayerExperience.GetValueOrDefault("P1");
        var prefix = game.Events.Count();
        await game.Act("P1", new MoveUnitCommand(hunter, "BASE", $"BATTLEFIELD:{field}",
            SourceObjectIds: sameBattlefield ? [hunter, treant] : [hunter]));
        while (game.State.FocusPlayerId is { } focus)
            await game.Act(focus, new PassFocusCommand());

        Assert.Equal("P1", game.State.BattlefieldStates[field].ControllerId);
        Assert.Equal(sameBattlefield ? field : null, game.State.ObjectLocations[treant].BattlefieldObjectId);
        Assert.Equal(before, game.State.PlayerExperience.GetValueOrDefault("P1"));
        var triggers = game.Events.Skip(prefix).Where(e => e.Kind == "TRIGGER_QUEUED"
            && Equals(e.Payload.GetValueOrDefault("sourceObjectId"), hunter)
            && Equals(e.Payload.GetValueOrDefault("triggeredByEventKind"), "BATTLEFIELD_CONQUERED")).ToArray();
        Assert.Equal(expectedGains, triggers.Length);
        Assert.Equal(expectedGains, triggers.Select(e => e.Payload["triggerId"]).Distinct().Count());
        await game.RestoreFromJournal();
        await ResolveConquest(game, treant);

        Assert.Equal(before + expectedGains, game.State.PlayerExperience["P1"]);
        Assert.Contains("GAINED_EXPERIENCE_THIS_TURN:P1", game.State.UntilEndOfTurnEffects);
        var gains = game.Events.Skip(prefix).Where(e => e.Kind == "EXPERIENCE_GAINED"
            && Equals(e.Payload.GetValueOrDefault("sourceObjectId"), hunter)).ToArray();
        Assert.Equal(expectedGains, gains.Length);
        Assert.All(gains, gain => Assert.Equal(1, gain.Payload["amount"]));
        await game.Replay();

        async Task<string> PlayToBase(string cardNo, int mana, bool needsRedPower = false)
        {
            for (var round = 0; round < 15; round++)
            {
                var zones = game.State.PlayerZones["P1"];
                var id = zones.Hand.FirstOrDefault(id => game.State.CardObjects[id].CardNo == cardNo);
                var runes = zones.Base.Select(id => game.State.CardObjects[id])
                    .Where(card => !card.IsExhausted && card.Tags.Contains(CardObjectTags.RuneCard)).ToArray();
                var powerRune = needsRedPower ? runes.FirstOrDefault(rune => rune.Tags.Contains("COLOR:red")) : null;
                if (id is not null && runes.Length >= mana + (needsRedPower ? 1 : 0)
                    && (!needsRedPower || powerRune is not null))
                {
                    var costs = runes.Where(rune => rune.ObjectId != powerRune?.ObjectId).Take(mana)
                        .Select(rune => $"TAP_RUNE:{rune.ObjectId}").ToList();
                    if (powerRune is not null) costs.Add($"RECYCLE_RUNE:{powerRune.ObjectId}");
                    var play = new PlayCardCommand(id, cardNo, [], Destination: "BASE", OptionalCosts: costs);
                    var quote = await game.Quote("P1", play);
                    Assert.True(quote.CanPay, quote.Message);
                    await game.Act("P1", play);
                    await game.PassResponses();
                    await game.Round();
                    return id;
                }
                await game.Round();
            }
            throw new InvalidOperationException($"Could not play {cardNo} from the opening.");
        }
    }

    [Theory]
    [InlineData("base", 1)]
    [InlineData("other-battlefield", 1)]
    [InlineData("same-battlefield", 2)]
    public async Task ConqueringMinefieldRepeatsItsSkillOnlyWithRedBramblebackHere(
        string location, int expectedCopies)
    {
        const string minefieldCard = "SFD·212/221", stairsCard = "OGN·276/298";
        var (game, treant, ally) = await OpenWithRedBrambleback($"minefield-{location}", minefieldCard);
        var minefield = game.Battlefield("P2", minefieldCard);
        var stairs = game.Battlefield("P1", stairsCard);
        if (location == "other-battlefield")
        {
            await game.MoveToUncontrolledBattlefield(treant, stairs);
            await ResolveConquest(game, treant);
        }

        var previous = game.State.PlayerZones["P1"];
        var priorEvents = game.Events.Count();
        var conqueror = location == "same-battlefield" ? treant : ally;
        await game.MoveToUncontrolledBattlefield(conqueror, minefield);
        Assert.Equal("P1", game.State.BattlefieldStates[minefield].ControllerId);
        Assert.Equal(location switch
        {
            "same-battlefield" => minefield,
            "other-battlefield" => stairs,
            _ => null
        }, game.State.ObjectLocations[treant].BattlefieldObjectId);
        Assert.Equal(previous.MainDeck, game.State.PlayerZones["P1"].MainDeck);
        if (location == "same-battlefield")
            await game.RestoreFromJournal();
        await ResolveConquest(game, treant);
        await game.Replay();

        var events = game.Events.Skip(priorEvents).ToArray();
        Assert.Single(events, e => e.Kind == "BATTLEFIELD_CONQUERED"
            && Equals(e.Payload.GetValueOrDefault("battlefieldId"), minefield));
        var queued = events.Where(e => e.Kind == "TRIGGER_QUEUED"
            && Equals(e.Payload.GetValueOrDefault("sourceObjectId"), minefield)
            && Equals(e.Payload.GetValueOrDefault("effectKind"), TriggerKinds.BattlefieldConquerMill)).ToArray();
        Assert.Equal(expectedCopies, queued.Length);
        Assert.Equal(expectedCopies, queued.Select(e => e.Payload["triggerId"]).Distinct().Count());
        Assert.Equal(expectedCopies, events.Count(e => e.Kind == "CARDS_MILLED"
            && Equals(e.Payload.GetValueOrDefault("sourceObjectId"), minefield)));
        Assert.Equal(previous.Graveyard.Concat(previous.MainDeck.Take(2 * expectedCopies)),
            game.State.PlayerZones["P1"].Graveyard);
    }

    [Fact]
    public async Task RepeatedZaunConquestRequiresTwoIndependentDiscards()
    {
        const string zaun = "OGN·298/298";
        var (game, treant, _) = await OpenWithRedBrambleback("zaun", zaun);
        var field = game.Battlefield("P2", zaun);
        var before = game.State.PlayerZones["P1"];
        var discards = before.Hand.Take(2).ToArray();
        Assert.Equal(2, discards.Length);
        var choiceIds = new List<string>();

        await game.MoveToUncontrolledBattlefield(treant, field);
        await ResolveConquest(game, treant, async choice =>
        {
            Assert.Equal(field, choice.SourceObjectId);
            Assert.Equal(1, choice.RequiredCount);
            Assert.Equal(1, choice.MaxCount);
            Assert.Contains(CommandTypes.ChooseHandCards, game.PromptFor("P1").EnabledActions());
            Assert.DoesNotContain(CommandTypes.ChooseHandCards, game.PromptFor("P2").EnabledActions());
            Assert.True(choiceIds.Count < discards.Length);
            var discarded = discards[choiceIds.Count];
            Assert.Contains(discarded, choice.LegalObjectIds);
            Assert.All(discards.Take(choiceIds.Count), id => Assert.DoesNotContain(id, choice.LegalObjectIds));
            choiceIds.Add(choice.ChoiceId);
            await game.RestoreFromJournal();
            await game.Act("P1", new ChooseHandCardsCommand(choice.ChoiceId, choice.ChoiceWindow, [discarded]));
        });

        Assert.Equal(2, choiceIds.Distinct().Count());
        var after = game.State.PlayerZones["P1"];
        Assert.Equal(before.Graveyard.Concat(discards), after.Graveyard);
        Assert.Equal(before.MainDeck.Skip(2), after.MainDeck);
        Assert.Equal(before.Hand.Skip(2).Concat(before.MainDeck.Take(2)), after.Hand);
        await game.Replay();
    }

    [Fact]
    public async Task RepeatedThunderSigilConquestOpensTwoRunePaymentChoices()
    {
        const string thunderSigil = "OGN·287/298";
        var (game, treant, _) = await OpenWithRedBrambleback("thunder-sigil", thunderSigil);
        var field = game.Battlefield("P2", thunderSigil);
        var runes = game.State.PlayerZones["P1"].Base
            .Where(id => game.State.CardObjects[id].Tags.Contains(CardObjectTags.RuneCard)).ToArray();
        Assert.True(runes.Length >= 2);
        var beforeDeck = game.State.PlayerZones["P1"].RuneDeck;
        var selected = runes.Take(2).ToArray();
        var paymentIds = new List<string>();

        await game.MoveToUncontrolledBattlefield(treant, field);
        await ResolveConquest(game, treant, chooseRule: async request =>
        {
            Assert.Equal("P1", request.PlayerId);
            Assert.Equal("RUNE_RECYCLE_SELECTION", request.Kind);
            Assert.True(paymentIds.Count < selected.Length);
            var playerPrompt = game.PromptFor("P1");
            var candidate = Assert.Single(playerPrompt.Candidates!,
                choice => choice.Action == CommandTypes.PayCost && choice.Enabled);
            var paymentChoices = Assert.Single(candidate.SelectionSteps!).Choices;
            Assert.Equal(runes.Except(selected.Take(paymentIds.Count)).Order(StringComparer.Ordinal),
                paymentChoices.Select(choice => Assert.Single(choice.ObjectIds)).Order(StringComparer.Ordinal));
            var option = Assert.Single(paymentChoices, choice => choice.ObjectIds.Contains(selected[paymentIds.Count]));
            var metadata = JsonSerializer.SerializeToElement(candidate.Metadata);
            var paymentId = metadata.GetProperty("paymentId").GetString()!;
            var paymentWindow = metadata.GetProperty("paymentWindow").GetString()!;
            Assert.Equal(request.Id, paymentId);
            Assert.Equal("RULE_REPLACEMENT", paymentWindow);
            Assert.DoesNotContain(CommandTypes.PayCost, game.PromptFor("P2").EnabledActions());
            paymentIds.Add(paymentId);
            await game.RestoreFromJournal();
            await game.Act("P1", new PayCostCommand(paymentId, paymentWindow, [option.Id]));
        });

        Assert.Equal(2, paymentIds.Distinct().Count());
        Assert.Equal(beforeDeck.Concat(selected), game.State.PlayerZones["P1"].RuneDeck);
        Assert.All(selected, id => Assert.DoesNotContain(id, game.State.PlayerZones["P1"].Base));
        Assert.Equal(selected, game.Events.Where(e => e.Kind == "CARDS_RECYCLED"
            && Equals(e.Payload.GetValueOrDefault("sourceObjectId"), field))
            .SelectMany(e => Assert.IsAssignableFrom<IReadOnlyList<string>>(e.Payload["cardIds"])));
        await game.Replay();
    }

    [Fact]
    public async Task RepeatedMountTargonConquestCreatesTwoEndStepRuneChoices()
    {
        const string targon = "OGN·289/298";
        var (game, treant, _) = await OpenWithRedBrambleback("targon", targon);
        var field = game.Battlefield("P2", targon);
        await game.MoveToUncontrolledBattlefield(treant, field);
        await ResolveConquest(game, treant);
        Assert.Equal(2, game.Events.Count(e => e.Kind == "RUNE_READY_SCHEDULED"
            && Equals(e.Payload.GetValueOrDefault("sourceObjectId"), field)));
        var runes = game.State.PlayerZones["P1"].Base
            .Where(id => game.State.CardObjects[id].Tags.Contains(CardObjectTags.RuneCard)).Take(4).ToArray();
        Assert.Equal(4, runes.Length);
        foreach (var rune in runes)
            await game.Act("P1", new TapRuneCommand(rune));

        await game.RestoreFromJournal();
        await game.Act("P1", new EndTurnCommand());
        var choiceIds = new List<string>();
        await ResolveConquest(game, treant, chooseCards: async choice =>
        {
            Assert.Equal(field, choice.SourceObjectId);
            Assert.Equal("END_STEP_RUNE_TARGETS", choice.ChoiceWindow);
            Assert.Equal(2, choice.MaxCount);
            Assert.True(choiceIds.Count < 2);
            var selected = runes.Skip(2 * choiceIds.Count).Take(2).ToArray();
            choiceIds.Add(choice.ChoiceId);
            await game.RestoreFromJournal();
            await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, selected));
        });

        Assert.Equal(2, choiceIds.Distinct().Count());
        Assert.All(runes, id => Assert.False(game.State.CardObjects[id].IsExhausted));
        Assert.Equal("P2", game.State.TurnPlayerId);
        await game.Replay();
    }

    private static async Task<(BattlefieldOpening Game, string Treant, string Ally)> OpenWithRedBrambleback(
        string scenario, string battlefield)
    {
        const string treantCard = "UNL-029/219";
        var game = await BattlefieldOpening.Start($"red-brambleback-{scenario}", "OGN·276/298", battlefield,
            p1Roles: ("OGN·249/298", "OGN·041/298"),
            p1MainCards: [treantCard, treantCard, treantCard]);
        var ally = await game.PlayUnitToBase();
        for (var round = 0; round < 15 && (TreantInHand() is null || ReadyRunes().Length < 6
            || !ReadyRunes().Any(rune => rune.Tags.Contains("COLOR:red"))); round++)
            await game.Round();

        var treant = Assert.IsType<string>(TreantInHand());
        var runes = ReadyRunes();
        var powerRune = runes.First(rune => rune.Tags.Contains("COLOR:red"));
        var taps = runes.Where(rune => rune.ObjectId != powerRune.ObjectId).Take(4)
            .Select(rune => $"TAP_RUNE:{rune.ObjectId}");
        var play = new PlayCardCommand(treant, treantCard, [], Destination: "BASE",
            OptionalCosts: [.. taps, $"RECYCLE_RUNE:{powerRune.ObjectId}"]);
        var quote = await game.Quote("P1", play);
        Assert.True(quote.CanPay, quote.Message);
        await game.Act("P1", play);
        await game.PassResponses();
        await game.Round();
        return (game, treant, ally);

        string? TreantInHand() => game.State.PlayerZones["P1"].Hand
            .FirstOrDefault(id => game.State.CardObjects[id].CardNo == treantCard);

        CardObjectState[] ReadyRunes() => game.State.PlayerZones["P1"].Base
            .Select(id => game.State.CardObjects[id])
            .Where(card => !card.IsExhausted && card.Tags.Contains(CardObjectTags.RuneCard)).ToArray();
    }

    private static async Task ResolveConquest(BattlefieldOpening game, string treant,
        Func<PendingHandChoiceState, Task>? chooseHand = null, Func<PendingCardChoiceState, Task>? chooseCards = null,
        Func<RuleChoiceRequest, Task>? chooseRule = null)
    {
        for (var step = 0; step < 20; step++)
        {
            if (game.State.PendingRuleChoice is { Request: var request })
            {
                Assert.NotNull(chooseRule);
                await chooseRule(request);
            }
            else if (game.State.PendingHandChoice is { } hand)
            {
                Assert.NotNull(chooseHand);
                await chooseHand(hand);
            }
            else if (game.State.PendingCardChoice is { } choice)
            {
                Assert.Equal("P1", choice.PlayerId);
                if (choice.SourceObjectId == treant)
                {
                    await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow,
                        [choice.LegalObjectIds[0]]));
                }
                else
                {
                    Assert.NotNull(chooseCards);
                    await chooseCards(choice);
                }
            }
            else if (game.State.PriorityPlayerId is { } player)
                await game.Act(player, new PassPriorityCommand());
            else if (game.State.TriggerQueue.Count != 0)
            {
                var order = Assert.Single(game.PromptFor("P1").Candidates!,
                    candidate => candidate.Enabled && candidate.Action == CommandTypes.OrderTriggers);
                var ids = JsonSerializer.SerializeToElement(order.Metadata).GetProperty("orderedTriggerIds")
                    .EnumerateArray().Select(id => id.GetString()!).ToArray();
                await game.Act("P1", new OrderTriggersCommand(OrderedTriggerIds: ids));
            }
            else
            {
                Assert.Empty(game.State.StackItems);
                return;
            }
        }
        throw new InvalidOperationException("The chain did not finish.");
    }
}
