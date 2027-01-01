using System.Text.Json;
using Riftbound.Api.Hubs;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

public sealed class RadConditionalBattlefieldReturnUnitTests
{
    private const string Stranger = "RAD·107/167";

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task SubmittedMatchOffersSeparateBattlefieldAndEnemyStepsForBothPlayPaths(bool standby, bool contestHome)
    {
        const string homeCard = "OGN·297/298", awayCard = "OGN·276/298";
        var game = await BattlefieldOpening.Start($"malicious-stranger-opening-{standby}", homeCard, awayCard,
            p1Roles: ("UNL-201/219", "UNL-119/219"), p1MainCards: [Stranger, Stranger, Stranger],
            catalog: await OfficialCardCatalog.LoadRuntimeAsync());
        var home = game.Battlefield("P1", homeCard);
        var away = game.Battlefield("P2", awayCard);
        for (var round = 0; round < 33 && HandSource() is null; round++)
            await game.Round();
        var source = Assert.IsType<string>(HandSource());

        var anchor = await game.PlayUnitToBase();
        await game.Act("P1", new EndTurnCommand());
        var enemy = await game.PlayUnitToBase("P2");
        await game.Act("P2", new EndTurnCommand());
        await Conquer(anchor, home, "P1");
        if (standby)
        {
            var recycle = Candidate("P1", CommandTypes.RecycleRune);
            await game.Act("P1", new RecycleRuneCommand(recycle.Sources![0].Id));
            var hide = Candidate("P1", CommandTypes.HideCard);
            Assert.Contains(hide.Sources!, option => option.Id == source);
            await game.Act("P1", new HideCardCommand(source, Stranger, Assert.Single(hide.Destinations!).Id,
                [Assert.Single(hide.OptionalCosts!, option => option.Id == "STANDBY_A").Id]));
            Assert.True(game.State.CardObjects[source].IsFaceDown);
            Assert.DoesNotContain(game.LatestEvents, item => item.Kind is "CARD_PLAYED" or "TRIGGER_QUEUED");
            var hidden = Assert.Single(game.LatestEvents, item => item.Kind == "CARD_HIDDEN");
            var published = JsonSerializer.Serialize(GameEventObjectRefProjector.ProjectEvents([hidden], game.State));
            Assert.DoesNotContain(source, published);
            Assert.DoesNotContain(Stranger, published);
            Assert.DoesNotContain(source, JsonSerializer.Serialize(game.PromptFor("P2")));
            Assert.DoesNotContain(source, JsonSerializer.Serialize(game.SnapshotFor("P2")));
        }
        await game.Act("P1", new EndTurnCommand());
        var enemyField = contestHome ? home : away;
        if (standby)
        {
            await game.Act("P2", new MoveUnitCommand(enemy, "BASE", $"BATTLEFIELD:{enemyField}"));
            await game.PassResponses();
            Assert.Equal("P2", game.State.FocusPlayerId);
            await game.Act("P2", new PassFocusCommand());
            Assert.Equal("P1", game.State.FocusPlayerId);
        }
        else
        {
            await Conquer(enemy, away, "P2");
            await game.Act("P2", new EndTurnCommand());
        }

        Assert.Contains(Candidate("P1", CommandTypes.PlayCard).Sources!, option => option.Id == source);
        var play = new PlayCardCommand(source, Stranger, [], Destination: standby ? $"BATTLEFIELD:{home}" : "BASE",
            OptionalCosts: standby ? [] : Candidate("P1", CommandTypes.TapRune).Sources!.Take(2)
                .Select(option => $"TAP_RUNE:{option.Id}").ToArray());
        var quote = await game.Quote("P1", play);
        Assert.True(quote.IsValid && quote.CanPay, quote.Message);
        await game.Act("P1", play, verifyColdRetry: true);
        Assert.Equal(standby ? home : null, game.State.ObjectLocations[source].BattlefieldObjectId);
        Assert.DoesNotContain(CommandTypes.ChooseCards, game.PromptFor("P2").EnabledActions());
        var choose = Candidate("P1", CommandTypes.ChooseCards);
        var steps = choose.SelectionSteps!;
        var fieldStep = steps[0];
        Assert.True(fieldStep.Required);
        Assert.Equal("选择一处战场", fieldStep.Label);
        string[] fields = standby ? [home] : [home, away];
        Assert.Equal(fields.Order(), fieldStep.Choices.Select(option => option.Id).Order());
        var enemyOffered = !standby || contestHome;
        Assert.Equal(enemyOffered ? 2 : 1, steps.Count);
        if (enemyOffered)
        {
            Assert.False(steps[1].Required);
            Assert.Equal("选择该处的敌方单位", steps[1].Label);
            Assert.Equal(enemy, Assert.Single(steps[1].Choices).Id);
        }
        var metadata = JsonSerializer.SerializeToElement(choose.Metadata);
        ChooseCardsCommand Select(params string[] targets) => new(metadata.GetProperty("choiceId").GetString()!,
            metadata.GetProperty("choiceWindow").GetString()!, targets);
        if (standby)
        {
            await Reject(game.State, Select(away));
            if (!contestHome) await Reject(game.State, Select(away, enemy));
        }
        await game.Act("P1", enemyOffered ? Select(enemyField, enemy) : Select(home), verifyColdRetry: true);
        await game.PassResponses();
        Assert.Equal(enemyField, game.State.ObjectLocations[enemy].BattlefieldObjectId);
        Assert.DoesNotContain(game.LatestEvents, item => item.Kind == "UNIT_RETURNED_TO_HAND");
        await game.Replay();

        async Task Conquer(string unit, string field, string player)
        {
            await game.Act(player, new MoveUnitCommand(unit, "BASE", $"BATTLEFIELD:{field}"));
            await game.PassResponses();
            while (game.State.FocusPlayerId is { } focused)
                await game.Act(focused, new PassFocusCommand());
            await game.PassResponses();
            Assert.Equal(player, game.State.BattlefieldStates[field].ControllerId);
        }

        string? HandSource() => game.State.PlayerZones["P1"].Hand.FirstOrDefault(id => game.State.CardObjects[id].CardNo == Stranger);
        ActionPromptCandidateDto Candidate(string player, string action) => Assert.Single(game.PromptFor(player).Candidates!,
            option => option.Enabled && option.Action == action);
    }

    private static MatchState Position(int count, bool ward = false)
    {
        var state = VenUnitEntryBasicTests.Position(Stranger);
        var cards = state.CardObjects.ToDictionary(); var zones = state.PlayerZones.ToDictionary(); var locations = state.ObjectLocations.ToDictionary();
        zones["P2"] = zones["P2"] with { Base = [], Battlefields = ["OTHER", "ENEMY"] };
        locations["ENEMY"] = new("P2", "BATTLEFIELD", "BF");
        cards["BF"] = cards["BF"] with { ControllerId = "P2" };
        if (ward) cards["ENEMY"] = cards["ENEMY"] with { Tags = [..cards["ENEMY"].Tags, "法盾"] };
        for (var index = 1; index < count; index++)
        {
            var id = "OTHER-ENEMY-" + index;
            cards[id] = OfficialGarenConquestBattlefieldCountTests.Printed(id, "OGN·219/298", "P2");
            locations[id] = new("P2", "BATTLEFIELD", "BF");
            zones["P2"] = zones["P2"] with { Battlefields = [..zones["P2"].Battlefields, id] };
        }
        return state with { CardObjects = cards, PlayerZones = zones, ObjectLocations = locations };
    }
    private static async Task Choose(Driver game, params string[] targets)
    {
        var choice = game.State.PendingCardChoice!;
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, targets));
    }
    private static async Task Reject(MatchState state, GameCommand command)
    {
        var result = await new CoreRuleEngine().ResolveAsync(state, new("invalid-stranger", "P1", command.CmdType), command, default);
        Assert.False(result.Accepted); Assert.Empty(result.Events); Assert.Equal(MatchStateHasher.Hash(state), MatchStateHasher.Hash(result.State));
    }

    [Theory]
    [InlineData("BF", "ENEMY", "AWAY")]
    [InlineData("OTHER", "AWAY", "ENEMY")]
    public async Task TheSecondStepOffersEnemiesAtTheChosenBattlefieldOnly(string field, string offered, string excluded)
    {
        var game = new Driver(RadGearTestPosition.Put(Position(1), "AWAY", "OGN·219/298", "P2", "BATTLEFIELD", "OTHER"));
        await game.Act("P1", new PlayCardCommand("UNIT", Stranger, []));
        var choose = Assert.Single(game.PromptFor("P1").Candidates!, c => c.Action == CommandTypes.ChooseCards);
        var second = JsonSerializer.SerializeToElement(choose.SelectionSteps, JsonSerializerOptions.Web)[1];
        Assert.Equal(offered, Assert.Single(second.GetProperty("choiceIdsByPreviousChoiceId").GetProperty(field).EnumerateArray()).GetString());
        var choice = game.State.PendingCardChoice!;
        await Reject(game.State, new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, [field, excluded]));
        await Choose(game, field, offered);
        await game.Top();
        await game.ColdCheckpoint();
    }

    [Theory]
    [InlineData(3, false, false)] [InlineData(4, false, true)] [InlineData(5, false, true)]
    [InlineData(4, true, false)]
    public async Task SelectedBattlefieldCountsAllUnitsAndReturningAnEnemyIsOptional(int count, bool decline, bool returned)
    {
        var game = new Driver(Position(count)); await game.Act("P1", new PlayCardCommand("UNIT", Stranger, []));
        Assert.Contains("UNIT", game.State.PlayerZones["P1"].Base);
        Assert.Equal("TRIGGER_CONFIRMATION", game.State.PendingCardChoice!.ChoiceWindow);
        Assert.Contains("ENEMY", game.State.PendingCardChoice.LegalObjectIds);
        await Choose(game, decline ? ["BF"] : ["BF", "ENEMY"]); await game.Top();
        Assert.Equal(returned, game.State.PlayerZones["P2"].Hand.Contains("ENEMY"));
        Assert.Empty(game.State.StackItems); await game.Replay();
    }

    [Fact]
    public async Task AnEmpoweredGangplankIsStrengthenedInsteadOfReturned()
    {
        var state = Position(4);
        var game = new Driver(state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            ["ENEMY"] = OfficialGarenConquestBattlefieldCountTests.Printed("ENEMY", "VEN·086", "P2") with { IsEmpowered = true } } });
        await game.Act("P1", new PlayCardCommand("UNIT", Stranger, [])); await Choose(game, "BF", "ENEMY"); await game.Top();
        Assert.Equal("BF", game.State.ObjectLocations["ENEMY"].BattlefieldObjectId);
        Assert.Equal(9, CurrentPowerTargetTests.DisplayPower(game.State, "ENEMY")); await game.Replay();
    }

    [Theory]
    [InlineData("UNIT", true)] [InlineData("OTHER-ENEMY-1", false)]
    public async Task ResponsesRecheckTheThresholdWhileTheSkillSurvivesSourceDeparture(string returned, bool bounces)
    {
        var player = returned == "UNIT" ? "P1" : "P2";
        var game = new Driver(AttackDamageDistributionTests.Spell(Position(4), "RETURN", "OGN·104/298", player));
        await game.Act("P1", new PlayCardCommand("UNIT", Stranger, ["BF", "ENEMY"]));
        if (player == "P2") await game.Act("P1", new PassPriorityCommand());
        await game.Act(player, new PlayCardCommand("RETURN", "OGN·104/298", [returned])); await game.Top(); await game.Top();
        Assert.Equal(bounces, game.State.PlayerZones["P2"].Hand.Contains("ENEMY")); await game.Replay();
    }

    [Theory]
    [InlineData(true)] [InlineData(false)]
    public async Task WardIsConfirmedAfterEntryBeforeTheResponseWindow(bool pay)
    {
        var game = new Driver(Position(4, ward: true)); await game.Act("P1", new PlayCardCommand("UNIT", Stranger, []));
        await Choose(game, "BF", "ENEMY"); var payment = game.State.PendingPayment!;
        Assert.Equal("TRIGGER_TARGET_COST", payment.PaymentWindow); var power = game.State.RunePools["P1"].Power;
        await game.Act("P1", new PayCostCommand(payment.PaymentId, payment.PaymentWindow, [pay ? "PAY" : "DECLINE"]));
        if (pay) await game.Top();
        Assert.Equal(pay, game.State.PlayerZones["P2"].Hand.Contains("ENEMY"));
        Assert.Equal(power - (pay ? 1 : 0), game.State.RunePools["P1"].Power);
        Assert.Contains("UNIT", game.State.PlayerZones["P1"].Base); await game.Replay();
    }

    [Theory]
    [InlineData("missing")] [InlineData("same")] [InlineData("other-field")] [InlineData("friendly")]
    [InlineData("equipment")] [InlineData("deck")] [InlineData("reverse")]
    public async Task InvalidTargetCombinationsLeaveThePostEntryChoiceUsable(string branch)
    {
        var game = new Driver(Position(4)); await game.Act("P1", new PlayCardCommand("UNIT", Stranger, []));
        var c = game.State.PendingCardChoice!;
        string[] targets = branch switch { "missing" => [], "same" => ["BF", "BF"], "other-field" => ["OTHER", "ENEMY"],
            "friendly" => ["BF", "ALLY"], "equipment" => ["BF", "GEAR"], "deck" => ["BF", "P2-DRAW-1"], _ => ["ENEMY", "BF"] };
        await Reject(game.State, new ChooseCardsCommand(c.ChoiceId, c.ChoiceWindow, targets));
        await Choose(game, "BF", "ENEMY"); await game.Top(); Assert.Contains("ENEMY", game.State.PlayerZones["P2"].Hand);
    }

    [Fact]
    public async Task OfficialIdentityAndPrintedCostsArePreserved()
    {
        var card = Assert.Single((await OfficialCardCatalog.LoadRuntimeAsync()).Cards, c => c.CardNo == Stranger);
        Assert.Equal(39609, card.Id); Assert.Equal(2, card.Energy); Assert.Null(card.ReturnEnergy); Assert.Equal(2, card.Power);
        Assert.Contains("不少于四名单位", card.CardEffect);
    }

    [Fact]
    public async Task RecoveryRejectsATargetWhoseCapturedGenerationWasForged()
    {
        var game = new Driver(Position(4)); await game.Act("P1", new PlayCardCommand("UNIT", Stranger, ["BF", "ENEMY"]));
        var item = Assert.Single(game.State.StackItems);
        Assert.NotEmpty(OfficialInsightAndSpellLockTests.Errors(game.State with { StackItems = [item with {
            TargetGenerations = new Dictionary<string, long>(item.TargetGenerations!) { ["ENEMY"] = item.TargetGenerations!["ENEMY"] + 1 } }] }));
    }
}
