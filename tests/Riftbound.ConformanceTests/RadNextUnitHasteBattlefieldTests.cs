using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

public sealed class RadNextUnitHasteBattlefieldTests
{
    private const string GrantPrefix = "NEXT_UNIT_PLAY_GRANT:";
    private const string Unit = "OGN·096/298";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ConquestGrantsHasteOnlyAfterResponsesAndConsumesItEvenWhenDeclined(bool pay)
    {
        var game = new Driver(Position());
        await Conquer(game);
        Assert.NotNull(Assert.Single(game.State.StackItems).NextUnitPlayGrant);
        Assert.DoesNotContain(game.State.UntilEndOfTurnEffects, m => m.StartsWith(GrantPrefix));
        await game.Top();
        Assert.Single(game.State.UntilEndOfTurnEffects, m => m.StartsWith(GrantPrefix));
        var command = new PlayCardCommand("FIRST", Unit, [], OptionalCosts: pay ? [HasteOptionalCostNames.HasteReady] : []);
        var before = game.State.RunePools["P1"];
        var quote = new CoreRuleEngine().PreviewPlayCard(game.State, "P1", PlayCostPreviewTests.Request(game.State, command));
        Assert.True(quote.CanPay, quote.Message);
        Assert.Equal(pay ? 3 : 2, quote.Cost!.Mana);
        await game.Act("P1", command);
        Assert.Equal(!pay, game.State.CardObjects["FIRST"].IsExhausted);
        Assert.Equal(before.Mana - (pay ? 3 : 2), game.State.RunePools["P1"].Mana);
        Assert.Equal(before.PowerByTrait.GetValueOrDefault(RuneTrait.Blue) - (pay ? 1 : 0), game.State.RunePools["P1"].PowerByTrait.GetValueOrDefault(RuneTrait.Blue));
        Assert.DoesNotContain(game.State.UntilEndOfTurnEffects, m => m.StartsWith(GrantPrefix));
        await Reject(game.State, new("SECOND", Unit, [], OptionalCosts: [HasteOptionalCostNames.HasteReady]));
        await game.Act("P1", new PlayCardCommand("SECOND", Unit, []));
        Assert.True(game.State.CardObjects["SECOND"].IsExhausted);
        await game.Replay();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GrantedHasteAndCubFeeSurviveRecoveryAfterHelpArrives(bool targetAtEntry)
    {
        const string help = "SFD·111/221", cub = "SFD·067/221";
        var game = new Driver(Put(Put(Position(), "HELP", help), "CUB", cub));
        await Conquer(game);
        await game.Top();
        await game.PlayQuoted("P1", new("HELP", help, []));
        await game.Top();
        var power = game.State.CardObjects["UNIT"].Power;
        await game.PlayQuoted("P1", new("CUB", cub, targetAtEntry ? ["UNIT"] : [], Destination: "BATTLEFIELD:BF",
            OptionalCosts: [HasteOptionalCostNames.HasteReady, "SPEND_POWER:blue:1"]));
        Assert.False(game.State.CardObjects["CUB"].IsExhausted);
        Assert.DoesNotContain(game.State.UntilEndOfTurnEffects, m => m.StartsWith(GrantPrefix));
        Assert.True(Assert.Single(game.State.StackItems).PlayedFromHand);
        await game.ColdCheckpoint();
        if (!targetAtEntry)
        {
            var target = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
            await game.Act("P1", new ChooseCardsCommand(target.ChoiceId, target.ChoiceWindow, ["UNIT"]));
        }
        Assert.NotNull(game.State.PriorityPlayerId);
        await game.ColdCheckpoint();
        await game.Top();
        Assert.Equal(power - 2, game.State.CardObjects["UNIT"].Power);
        await game.Replay();
    }

    [Fact]
    public async Task InvalidPaymentDoesNotConsumeTheNextUnitGrant()
    {
        var state = Position() with { RunePools = new Dictionary<string, RunePool> {
            ["P1"] = new(30, 0, new Dictionary<string, int> { [RuneTrait.Red] = 2 }), ["P2"] = new(30, 30) } };
        var game = new Driver(state);
        await Conquer(game); await game.Top();
        await Reject(game.State, new("FIRST", Unit, [], OptionalCosts: [HasteOptionalCostNames.HasteReady]));
        Assert.Single(game.State.UntilEndOfTurnEffects, m => m.StartsWith(GrantPrefix));
        await game.Act("P1", new PlayCardCommand("FIRST", Unit, []));
        Assert.DoesNotContain(game.State.UntilEndOfTurnEffects, m => m.StartsWith(GrantPrefix));
        await game.Replay();
    }

    [Fact]
    public async Task EquipmentAndSpellsPreserveTheGrantUntilAUnitIsPlayed()
    {
        var game = new Driver(Put(Put(Position(), "GEAR", "SFD·022/221"), "SPELL", "OGN·048/298"));
        await Conquer(game); await game.Top();
        await game.Act("P1", new PlayCardCommand("GEAR", "SFD·022/221", ["UNIT"]));
        while (game.State.StackItems.Count > 0) await game.Top();
        Assert.Single(game.State.UntilEndOfTurnEffects, m => m.StartsWith(GrantPrefix));
        await game.Act("P1", new PlayCardCommand("SPELL", "OGN·048/298", [])); await game.Top();
        Assert.Single(game.State.UntilEndOfTurnEffects, m => m.StartsWith(GrantPrefix));
        await game.Act("P1", new PlayCardCommand("FIRST", Unit, [], OptionalCosts: [HasteOptionalCostNames.HasteReady]));
        Assert.False(game.State.CardObjects["FIRST"].IsExhausted);
        await game.Replay();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AUnitTokenCanUseTheGrantAndDecliningStillConsumesIt(bool pay)
    {
        var game = new Driver(Put(Position(), "TOKENS", "SFD·031/221"));
        await Conquer(game); await game.Top();
        await game.Act("P1", new PlayCardCommand("TOKENS", "SFD·031/221", [])); await game.Top();
        var request = game.State.PendingRuleChoice!.Request;
        Assert.Equal("TOKEN_HASTE_PAYMENT", request.Kind);
        await game.Act("P1", new PayCostCommand(request.Id, "RULE_REPLACEMENT", [pay ? "PAY:ANY" : "DECLINE"]));
        await game.PlaceTokensInBase();
        var token = Assert.Single(game.State.CardObjects.Values, c => c.Tags.Contains(CardObjectTags.SandSoldier));
        Assert.Equal(!pay, token.IsExhausted);
        Assert.DoesNotContain(game.State.UntilEndOfTurnEffects, m => m.StartsWith(GrantPrefix));
        await Reject(game.State, new("FIRST", Unit, [], OptionalCosts: [HasteOptionalCostNames.HasteReady]));
        await game.Replay();
    }

    [Fact]
    public async Task LegacyTokenCreationLeavesTheHasteGrantForTheNextActualUnitPlay()
    {
        const string sandcraft = "SFD·031/221";
        using var creation = LegacyTokenCreationTests.CreateFromSpell(sandcraft, P6TokenFactoryCatalog.SandSoldierTokenCardNo);
        var game = new Driver(Put(Position(), "TOKENS", sandcraft));
        await Conquer(game);
        await game.Top();
        var grant = Assert.Single(game.State.UntilEndOfTurnEffects, m => m.StartsWith(GrantPrefix));
        await game.Act("P1", new PlayCardCommand("TOKENS", sandcraft, []));
        await game.Top();
        Assert.Null(game.State.PendingRuleChoice);
        Assert.True(Assert.Single(game.State.CardObjects.Values, c => c.Tags.Contains(CardObjectTags.SandSoldier)).IsExhausted);
        Assert.Contains(grant, game.State.UntilEndOfTurnEffects);
        await game.ColdCheckpoint();
        await game.Act("P1", new PlayCardCommand("FIRST", Unit, [], OptionalCosts: [HasteOptionalCostNames.HasteReady]));
        Assert.False(game.State.CardObjects["FIRST"].IsExhausted);
        Assert.DoesNotContain(grant, game.State.UntilEndOfTurnEffects);
        await game.Replay();
    }

    [Fact]
    public async Task TheUnconsumedGrantExpiresAtTurnEnd()
    {
        var game = new Driver(Position());
        await Conquer(game); await game.Top();
        Assert.Single(game.State.UntilEndOfTurnEffects, m => m.StartsWith(GrantPrefix));
        await game.Act("P1", new EndTurnCommand());
        Assert.DoesNotContain(game.State.UntilEndOfTurnEffects, m => m.StartsWith(GrantPrefix));
        await game.Replay();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OnlyTheFirstTokenInAReplacementBatchGetsTheOptionalHasteCost(bool pay)
    {
        var state = Put(Put(Put(Position(), "TOKENS", "SFD·031/221"), "OTHER", "OGN·275/298"), "ZILEAN", "UNL-086/219");
        state = RadUnitEffectTestFixture.Place(state, "OTHER", "P1", "BATTLEFIELD", "OTHER");
        state = RadUnitEffectTestFixture.Place(state, "ZILEAN", "P1", "BATTLEFIELD", "OTHER");
        var game = new Driver(state);
        await Conquer(game); await game.Top();
        await game.Act("P1", new PlayCardCommand("TOKENS", "SFD·031/221", [])); await game.Top();
        var replacement = game.State.PendingCardChoice!;
        Assert.Equal("TOKEN_ENTRY_REPLACEMENT", replacement.ChoiceWindow);
        await game.Act("P1", new ChooseCardsCommand(replacement.ChoiceId, replacement.ChoiceWindow, ["ZILEAN"]));
        var request = game.State.PendingRuleChoice!.Request;
        Assert.Equal("TOKEN_HASTE_PAYMENT", request.Kind);
        await game.Act("P1", new PayCostCommand(request.Id, "RULE_REPLACEMENT", [pay ? "PAY:ANY" : "DECLINE"]));
        await game.PlaceTokensInBase();
        Assert.Null(game.State.PendingRuleChoice);
        var tokens = game.State.CardObjects.Values.Where(c => c.Tags.Contains(CardObjectTags.SandSoldier)).ToArray();
        Assert.Equal(2, tokens.Length);
        Assert.Equal(pay ? 1 : 0, tokens.Count(t => !t.IsExhausted));
        Assert.DoesNotContain(game.State.UntilEndOfTurnEffects, m => m.StartsWith(GrantPrefix));
        await game.Replay();
    }

    [Fact]
    public async Task TheSecondPlayersConquestRewardsThatPlayerDespiteTheFieldsOwner()
    {
        var state = Position() with { TurnPlayerId = "P2", ActivePlayerId = "P2" };
        state = RadUnitEffectTestFixture.Place(state, "UNIT", "P2", "BASE");
        state = state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            ["FIRST"] = OfficialGarenConquestBattlefieldCountTests.Printed("FIRST", Unit, "P2"),
            ["BF"] = state.CardObjects["BF"] with { OwnerId = "P1" } } };
        state = RadUnitEffectTestFixture.Place(state, "FIRST", "P2", "HAND");
        var game = new Driver(state);
        await Conquer(game, "P2");
        Assert.Equal("P2", Assert.Single(game.State.StackItems).NextUnitPlayGrant!.ControllerId);
        await game.Top();
        await game.Act("P2", new PlayCardCommand("FIRST", Unit, [], OptionalCosts: [HasteOptionalCostNames.HasteReady]));
        Assert.False(game.State.CardObjects["FIRST"].IsExhausted);
        Assert.DoesNotContain(game.State.UntilEndOfTurnEffects, m => m.StartsWith(GrantPrefix));
        await game.Replay();
    }

    [Fact]
    public async Task WinningAContestedBattleGrantsTheNextUnitHasteAfterItsSkillResolves()
    {
        var state = Position();
        state = state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            ["DEFENDER"] = OfficialGarenConquestBattlefieldCountTests.Printed("DEFENDER", "OGN·175/298", "P2") } };
        state = RadUnitEffectTestFixture.Place(state, "DEFENDER", "P2", "BATTLEFIELD", "BF");
        var game = new Driver(state);
        await Conquer(game);
        await game.Act("P1", new DeclareBattleCommand("BF", ["UNIT"], ["DEFENDER"], ["COMBAT_ASSIGNMENT"]));
        for (var i = 0; i < 12 && !game.State.UntilEndOfTurnEffects.Any(m => m.StartsWith(GrantPrefix)); i++)
        {
            Assert.NotNull(game.State.PriorityPlayerId);
            await game.Act(game.State.PriorityPlayerId!, new PassPriorityCommand());
        }
        Assert.Contains(game.Events(), e => e.Event.Kind == "BATTLE_CLOSED");
        Assert.Single(game.State.UntilEndOfTurnEffects, m => m.StartsWith(GrantPrefix));
        await game.Act("P1", new PlayCardCommand("FIRST", Unit, [], OptionalCosts: [HasteOptionalCostNames.HasteReady]));
        Assert.False(game.State.CardObjects["FIRST"].IsExhausted);
        await game.Replay();
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("player")]
    [InlineData("field")]
    [InlineData("generation")]
    public async Task RecoveryRejectsForgedConquestGrantBindings(string boundary)
    {
        var game = new Driver(Position());
        await Conquer(game);
        var item = Assert.Single(game.State.StackItems);
        var context = item.NextUnitPlayGrant!;
        var forged = boundary switch {
            "missing" => null,
            "player" => context with { ControllerId = "P2" },
            "field" => context with { Source = context.Source with { ObjectId = "UNIT" } },
            _ => context with { Source = context.Source with { Generation = context.Source.Generation + 1 } } };
        Assert.Contains(OfficialInsightAndSpellLockTests.Errors(game.State with { StackItems = [item with { NextUnitPlayGrant = forged }] }),
            e => e.Contains("next unit play grant", StringComparison.Ordinal));
        await game.Replay();
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("other-player")]
    [InlineData("spent")]
    public async Task RecoveryRejectsGrantsThatDifferFromAcceptedConquestAndPlayHistory(string boundary)
    {
        var game = new Driver(Position());
        await Conquer(game); await game.Top();
        var marker = Assert.Single(game.State.UntilEndOfTurnEffects, m => m.StartsWith(GrantPrefix));
        if (boundary == "spent")
            await game.Act("P1", new PlayCardCommand("FIRST", Unit, []));
        var commands = game.Commands();
        IReadOnlyList<string> Errors(MatchState state) => MatchRecoveryValidator.Validate(state.RoomId,
            commands[^1].CompletedEventSequence, commands, game.Events(), new Dictionary<string, RecoveredPlayerView>(), state, state.Tick);
        Assert.Empty(Errors(game.State));
        var grant = System.Text.Json.JsonSerializer.Deserialize<NextUnitPlayGrant>(marker[GrantPrefix.Length..])!;
        var forged = GrantPrefix + System.Text.Json.JsonSerializer.Serialize(grant with { ControllerId = "P2" });
        var effects = game.State.UntilEndOfTurnEffects.Where(m => !m.StartsWith(GrantPrefix)).ToList();
        if (boundary != "missing") effects.Add(boundary == "spent" ? marker : forged);
        Assert.Contains(Errors(game.State with { UntilEndOfTurnEffects = effects }),
            e => e.Contains("next unit play grant history", StringComparison.Ordinal));
        await game.Replay();
    }

    [Theory]
    [InlineData("player")]
    [InlineData("tick")]
    public async Task RecoveryRejectsCapturedGrantsWithoutTheirAcceptedConquest(string boundary)
    {
        var game = new Driver(Position());
        await Conquer(game);
        var item = Assert.Single(game.State.StackItems);
        var grant = item.NextUnitPlayGrant!;
        var forged = boundary == "player" ? grant with { ControllerId = "P2" }
            : grant with { ConquestTick = grant.ConquestTick - 1 };
        var changed = game.State with { StackItems = [item with { ControllerId = forged.ControllerId, NextUnitPlayGrant = forged }] };
        var commands = game.Commands();
        Assert.Contains(MatchRecoveryValidator.Validate(changed.RoomId, commands[^1].CompletedEventSequence,
                commands, game.Events(), new Dictionary<string, RecoveredPlayerView>(), changed, changed.Tick),
            e => e.Contains("next unit play grant history has no accepted conquest", StringComparison.Ordinal));
        await game.Replay();
    }

    private static async Task Reject(MatchState state, PlayCardCommand command)
    {
        var result = await new CoreRuleEngine().ResolveAsync(state, new("bad-haste", "P1", command.CmdType), command, default);
        Assert.False(result.Accepted);
        Assert.Empty(result.Events);
        Assert.Equal(MatchStateHasher.Hash(state), MatchStateHasher.Hash(result.State));
    }

    [Theory]
    [InlineData("source")]
    [InlineData("source-id")]
    [InlineData("controller")]
    public void RecoveryRejectsAGrantMarkerWithoutRequiredBindings(string missing)
    {
        var state = Position() with { Tick = 1 };
        var grant = new NextUnitPlayGrant(state.TurnNumber, "P1", new("BF", state.CardObjects["BF"].ObjectGeneration),
            "RAD·162/167", 1, "HASTE");
        var valid = GrantPrefix + System.Text.Json.JsonSerializer.Serialize(grant);
        Assert.DoesNotContain(OfficialInsightAndSpellLockTests.Errors(state with { UntilEndOfTurnEffects = [valid] }),
            e => e.Contains("invalid next unit play grant", StringComparison.Ordinal));
        grant = missing switch {
            "source" => grant with { Source = null! },
            "source-id" => grant with { Source = grant.Source with { ObjectId = null! } },
            _ => grant with { ControllerId = null! } };
        var marker = GrantPrefix + System.Text.Json.JsonSerializer.Serialize(grant);
        Assert.Contains(OfficialInsightAndSpellLockTests.Errors(state with { UntilEndOfTurnEffects = [marker] }),
            e => e.Contains("invalid next unit play grant", StringComparison.Ordinal));
    }

    private static async Task Conquer(Driver game, string player = "P1")
    {
        await game.Act(player, new MoveUnitCommand("UNIT", "BASE", "BATTLEFIELD:BF", []));
        await game.Act(player, new PassFocusCommand());
        await game.Act(player == "P1" ? "P2" : "P1", new PassFocusCommand());
    }

    private static MatchState Position()
    {
        var state = ConquestLifecycleRegressionTests.State("RAD·162/167", 0);
        state = state with { RunePools = new Dictionary<string, RunePool> {
            ["P1"] = new(30, 30, new Dictionary<string, int> { [RuneTrait.Blue] = 2 }), ["P2"] = new(30, 30) },
            CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
                ["UNIT"] = OfficialGarenConquestBattlefieldCountTests.Printed("UNIT", "OGN·219/298", "P1") } };
        return Put(Put(state, "FIRST", Unit), "SECOND", Unit);
    }

    private static MatchState Put(MatchState state, string id, string no)
    {
        state = state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            [id] = OfficialGarenConquestBattlefieldCountTests.Printed(id, no, "P1") } };
        return RadUnitEffectTestFixture.Place(state, id, "P1", "HAND");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DiscardReplacementOffersTheNextUnitsHasteBeforeEntry(bool pay)
    {
        var state = Put(Put(Position(), "REWIND", "OGN·201/298"), "CHOMPERS", "OGN·006/298");
        state = RadGearTestPosition.Put(state, "DRAW4", "OGN·219/298", "P1", "MAIN_DECK");
        state = TriggerPowerRecyclePaymentTests.Pool(state, new(12, 2, new Dictionary<string, int> { [RuneTrait.Red] = 2 }));
        var game = new Driver(state);
        await Conquer(game);
        await game.Top();
        await game.PlayQuoted("P1", new("REWIND", "OGN·201/298", []));
        await game.Top();
        await Choose("PAY_RED");
        var position = Assert.IsType<RuleChoiceContinuation>(game.State.PendingRuleChoice);
        Assert.Contains(position.Request.Options, option => option.Id == "BASE");
        var afterDraw = Assert.IsType<MatchState>(position.Request.Preview);
        Assert.Equal(4, afterDraw.PlayerZones["P1"].Hand.Count);
        Assert.Contains("REWIND", afterDraw.PlayerZones["P1"].Graveyard);
        var slot = Assert.Single(afterDraw.StackItems, item => item.SourceObjectId == "CHOMPERS");
        Assert.NotNull(slot.DeckPlayPendingCard);
        Assert.Equal("STACK", afterDraw.ObjectLocations["CHOMPERS"].Zone);
        Assert.Contains(CommandTypes.PayCost, game.PromptFor("P1").EnabledActions());
        await game.ColdCheckpoint();
        await game.PlaceTokensInBase();
        await game.ColdCheckpoint();
        var haste = Assert.IsType<RuleChoiceContinuation>(game.State.PendingRuleChoice);
        Assert.Contains(haste.Request.Options, option => option.Id == "PAY:TRAIT:" + RuneTrait.Red);
        Assert.DoesNotContain("嚼火者", CanonicalJson.Serialize(game.PromptFor("P2")));
        Assert.Contains("CHOMPERS", CanonicalJson.Serialize(game.SnapshotFor("P2").Stack));
        Assert.DoesNotContain("DRAW4", CanonicalJson.Serialize(game.SnapshotFor("P2")));
        var option = pay ? "PAY:TRAIT:" + RuneTrait.Red : "DECLINE";
        var resumed = new Driver(Assert.IsType<MatchState>(ResumedMatchState.In("RESUME-HASTE", game.State)));
        await resumed.Act("P1", new PayCostCommand(resumed.State.PendingRuleChoice!.Request.Id, "RULE_REPLACEMENT", [option]));
        Assert.Equal(!pay, resumed.State.CardObjects["CHOMPERS"].IsExhausted);
        await resumed.ColdCheckpoint();
        await Choose(option);
        Assert.Contains("CHOMPERS", game.State.PlayerZones["P1"].Base);
        Assert.Equal(!pay, game.State.CardObjects["CHOMPERS"].IsExhausted);
        Assert.DoesNotContain(game.State.UntilEndOfTurnEffects, marker => marker.StartsWith(GrantPrefix));
        var history = game.Events().Select(e => e.Event).Where(e => Equals(e.Payload.GetValueOrDefault("sourceObjectId"), "CHOMPERS")
            && e.Kind is "CARD_PLAYED" or "COST_PAID").ToArray();
        Assert.Equal("COST_PAID", history[0].Kind);
        Assert.Equal(true, history[0].Payload["replacement"]);
        Assert.Equal(9, history[0].Payload["remainingMana"]);
        Assert.Equal("CARD_PLAYED", history[1].Kind);
        if (pay)
        {
            Assert.Equal("UNIT_HASTE_PAYMENT", history[2].Payload["reason"]);
            Assert.Equal(8, history[2].Payload["remainingMana"]);
        }
        Assert.Equal(pay ? 8 : 9, game.State.RunePools["P1"].Mana);
        Assert.Equal(pay ? 0 : 1, game.State.RunePools["P1"].PowerByTrait.GetValueOrDefault(RuneTrait.Red));
        await game.Replay();

        Task Choose(string id) => game.Act("P1", new PayCostCommand(game.State.PendingRuleChoice!.Request.Id, "RULE_REPLACEMENT", [id]));
    }

    [Theory]
    [InlineData(false, "PAY:MANA_ONLY", 0)]
    [InlineData(true, "PAY:FREE", 1)]
    public async Task DiscardHasteCanReduceThePowerInsteadOfTheMana(bool secondReducer, string payment, int remainingMana)
    {
        var state = Put(Put(Position(), "REWIND", "OGN·201/298"), "CHOMPERS", "OGN·006/298");
        state = RadGearTestPosition.Put(state, "EZREAL", "VEN·SP5", "P1", "BASE");
        if (secondReducer) state = RadGearTestPosition.Put(state, "EZREAL2", "SFD·149/221", "P1", "BASE");
        state = TriggerPowerRecyclePaymentTests.Pool(state, new(4, 1, new Dictionary<string, int> { [RuneTrait.Red] = 1 }));
        var game = new Driver(state);
        await Conquer(game);
        await game.Top();
        await game.PlayQuoted("P1", new("REWIND", "OGN·201/298", []));
        await game.Top();
        await Choose("PAY_RED");
        await game.PlaceTokensInBase();
        await game.ColdCheckpoint();
        var options = game.State.PendingRuleChoice!.Request.Options;
        Assert.Equal(secondReducer, options.Any(o => o.Id == "PAY:FREE"));
        var choice = Assert.Single(options, o => o.Id == payment);
        await Choose(choice.Id);
        Assert.False(game.State.CardObjects["CHOMPERS"].IsExhausted);
        Assert.Equal(remainingMana, game.State.RunePools["P1"].Mana);
        Assert.Equal(0, game.State.RunePools["P1"].TotalStoredPower);
        await game.Replay();

        Task Choose(string id) => game.Act("P1", new PayCostCommand(game.State.PendingRuleChoice!.Request.Id, "RULE_REPLACEMENT", [id]));
    }

    [Fact]
    public async Task WarGatheringHasteCanSpendPowerForPlayingUnits()
    {
        var state = Put(Position(), "WAR", "RAD·007/167");
        state = RadGearTestPosition.Put(state, "OTHER", "OGN·296/298", "P2", "BATTLEFIELD", "OTHER");
        state = RadGearTestPosition.Put(state, "ENEMY", "OGN·219/298", "P2", "BATTLEFIELD", "OTHER");
        state = TriggerPowerRecyclePaymentTests.Pool(state, new(4, 1, unitOrEquipmentPlayOnlyPower: 1));
        var game = new Driver(state);
        await Conquer(game);
        await game.Top();
        await game.PlayQuoted("P1", new("WAR", "RAD·007/167", ["OTHER"]));
        await game.Top();
        await game.ColdCheckpoint();
        var request = game.State.PendingRuleChoice!.Request;
        Assert.Contains(request.Options, option => option.Id == "PAY:ANY");
        await game.Act("P1", new PayCostCommand(request.Id, "RULE_REPLACEMENT", ["PAY:ANY"]));
        Assert.Equal(0, game.State.RunePools["P1"].UnitOrEquipmentPlayOnlyPower);
        var minions = game.State.PlayerZones["P1"].Battlefields.Where(id => game.State.ObjectLocations[id].BattlefieldObjectId == "OTHER").ToArray();
        Assert.Equal(3, minions.Length);
        Assert.Single(minions, id => !game.State.CardObjects[id].IsExhausted);
        await game.Replay();
    }
}
