using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

public sealed class EachPlayerKeepAndRecycleTests
{
    private const string Judgment = "OGN·244/298";
    private static MatchState Position(int count)
    {
        var state = RadGearTestPosition.Create();
        foreach (var player in new[] { "P1", "P2" })
        {
            state = RadUnitEffectTestFixture.Place(state, player == "P1" ? "ALLY" : "ENEMY", player, "GRAVEYARD");
            for (var index = 0; index < count; index++)
            {
                state = RadGearTestPosition.Put(state, player + "-U" + index, "OGN·219/298", player, "BASE");
                state = RadGearTestPosition.Put(state, player + "-G" + index, "OGN·212/298", player, "BASE");
                state = RadGearTestPosition.Put(state, player + "-R" + index, "VEN·R01", player, "BASE");
                state = RadGearTestPosition.Put(state, player + "-H" + index, "OGN·219/298", player, "HAND");
            }
            state = RadGearTestPosition.Put(state, player + "-RBOTTOM", "VEN·R01", player, "RUNE_DECK");
        }
        return RadGearTestPosition.Put(state, "UNIT", Judgment, "P1", "HAND");
    }

    private static Task Choose(Driver game, string selected)
    {
        var pending = game.State.PendingRuleChoice!;
        return game.Act(pending.Request.PlayerId, new PayCostCommand(pending.Request.Id, "RULE_REPLACEMENT", [selected]));
    }

    private static RuleChoiceOption FirstOwnOrDefault(RuleChoiceRequest request)
        => request.Options.FirstOrDefault(o => o.Id.StartsWith(request.PlayerId + "-", StringComparison.Ordinal))
            ?? request.Options[0];

    private static async Task KeepFirstTwo(Driver game, bool reverseRunes = false)
    {
        var choices = 0;
        while (game.State.PendingRuleChoice is { } pending)
        {
            Assert.True(choices++ < 80);
            var request = pending.Request;
            var other = request.PlayerId == "P1" ? "P2" : "P1";
            Assert.DoesNotContain(CommandTypes.PayCost, game.PromptFor(other).Actions);
            Assert.DoesNotContain(request.PlayerId + "-H", JsonSerializer.Serialize(new { Snapshot = ResolutionResult.BuildSnapshots(game.State)[other], Prompt = game.PromptFor(other) }));
            var selected = request.Kind == "RUNE_RECYCLE_ORDER" && reverseRunes
                ? request.Options[^1] : FirstOwnOrDefault(request);
            await Choose(game, selected.Id);
        }
    }

    [Fact]
    public async Task RuneInAPlayerNameDoesNotTurnTheOpeningBattlefieldOrAUnitIntoARune()
    {
        const string player = "rune-player";
        var game = await FullGameEndToEndTests.BattlefieldOpening.Start("rune-name", "OGN·297/298", "OGN·294/298", p2Id: player);
        var field = Assert.Single(game.State.PlayerZones[player].Battlefields);
        Assert.Null(game.State.BattlefieldStates[field].ControllerId);
        Assert.Contains(player, field, StringComparison.OrdinalIgnoreCase);
        Assert.False(CoreRuleEngine.IsFieldRuneObject(game.State, field));
        await game.Act("P1", new EndTurnCommand());
        Assert.Equal(3, game.State.PlayerZones[player].Base.Count(id => CoreRuleEngine.IsFieldRuneObject(game.State, id)));
        var unit = await game.PlayUnitToBase(player);
        Assert.Contains(player, unit, StringComparison.OrdinalIgnoreCase);
        Assert.False(CoreRuleEngine.IsFieldRuneObject(game.State, unit));
        await game.RestoreFromJournal();
        await game.Replay();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task IdenticalFirstQuestionKeepsTheSavedScopeForEquipment(bool legacy)
    {
        var state = Position(3);
        for (var i = 0; i < 3; i++)
            state = RadUnitEffectTestFixture.Place(state, "P2-U" + i, "P2", "GRAVEYARD");
        var game = new Driver(state);
        await game.Act("P1", new PlayCardCommand("UNIT", Judgment, []));
        await game.Top();
        var pending = game.State.PendingRuleChoice!;
        Assert.Equal(3, pending.Request.Options.Count);
        // 旧存档没有范围标记。双方的首问相同，等到装备才会分出范围。
        var saved = legacy ? game.State with { PendingRuleChoice = new(pending.Origin, pending.Intent,
            pending.Command, pending.Answers, pending.Request) } : game.State;
        var resumed = new Driver(Assert.IsType<MatchState>(ResumedMatchState.In("resume-judgment", saved)));
        await Choose(resumed, "P1-U0");
        await Choose(resumed, "P1-U1");
        var gear = resumed.State.PendingRuleChoice!.Request;
        Assert.Equal("KEEP_TWO_EQUIPMENT", gear.Kind);
        Assert.Equal(legacy ? 3 : 6, gear.Options.Count);
        await resumed.ColdCheckpoint();
        await KeepFirstTwo(resumed);
        await resumed.Replay();
    }

    [Fact]
    public async Task LegacyThirdCategoryResumesWithOnlyTheChoosersOwnRunes()
    {
        var game = new Driver(Position(3));
        await game.Act("P1", new PlayCardCommand("UNIT", Judgment, []));
        await game.Top();
        // 旧存档里的前四次选择只包含自己的候选，且没有公开结果字段。
        RuleChoiceRequest Own(RuleChoiceRequest request) => request with
        {
            Options = request.Options.Where(o => o.Id.StartsWith("P1-", StringComparison.Ordinal)).ToArray()
        };
        var answers = new List<RuleChoiceAnswer>();
        foreach (var id in new[] { "P1-U0", "P1-U1", "P1-G0", "P1-G1" })
        {
            var old = Own(game.State.PendingRuleChoice!.Request);
            answers.Add(new(MatchStateHasher.HashValue(old with { Preview = null }), id));
            await Choose(game, id);
        }
        var pending = game.State.PendingRuleChoice!;
        var saved = game.State with { PendingRuleChoice = new(pending.Origin, pending.Intent, pending.Command, answers, Own(pending.Request)) };
        Assert.True(CoreRuleEngine.ValidRuleChoice(saved));
        var resumed = new Driver(Assert.IsType<MatchState>(ResumedMatchState.In("old-judgment", saved)));
        Assert.Equal(3, resumed.State.PendingRuleChoice!.Request.Options.Count);
        Assert.False(resumed.SnapshotFor("P2").Timing.ContainsKey("publicRuleChoices"));
        await Choose(resumed, "P1-R0");
        await resumed.ColdCheckpoint();
        Assert.Equal(["P1-R1", "P1-R2"], resumed.State.PendingRuleChoice!.Request.Options.Select(o => o.Id));
        await KeepFirstTwo(resumed);
        Assert.Contains("P1-R2", resumed.State.PlayerZones["P1"].RuneDeck);
        await resumed.Replay();
    }

    [Fact]
    public async Task BothPlayersSeePublicChoicesAndCanKeepTheSameOpposingCards()
    {
        var game = new Driver(Position(3));
        await game.Act("P1", new PlayCardCommand("UNIT", Judgment, []));
        await game.Top();
        foreach (var player in new[] { "P1", "P2" })
        {
            foreach (var category in new[] { "U", "G", "R" })
            {
                var request = game.State.PendingRuleChoice!.Request;
                Assert.Equal(player, request.PlayerId);
                Assert.Equal(6, request.Options.Count);
                await Choose(game, "P2-" + category + "0");
                await Choose(game, player + "-" + category + "1");
                var selected = game.Events().Last(e => e.Event.Kind == "RULE_CHOICE_SELECTED").Event;
                Assert.Equal(player, selected.Payload["playerId"]);
                var id = player + "-" + category + "1";
                Assert.Equal(id, selected.Payload["objectId"]);
                Assert.Equal(CoreRuleEngine.DeckChoiceLabel(game.State, id), selected.Payload["cardName"]);
                var otherPlayer = player == "P1" ? "P2" : "P1";
                foreach (var viewer in new string?[] { null, otherPlayer })
                {
                    var frame = ResolutionResult.BuildViewingFrame(game.State, [selected], 1, game.State.Tick, selfPlayerId: viewer);
                    var shown = Assert.Single(frame.Events);
                    Assert.Equal(selected.Kind, shown.Kind);
                    Assert.Equal(selected.Description, shown.Description);
                    foreach (var field in new[] { "playerId", "kind", "objectId", "cardName" })
                        Assert.Equal(selected.Payload[field], shown.Payload[field]);
                    Assert.Equal(JsonSerializer.Serialize(game.SnapshotFor(otherPlayer).Timing["publicRuleChoices"]),
                        JsonSerializer.Serialize(frame.Snapshot!.Timing["publicRuleChoices"]));
                }
                foreach (var view in new[] { game.SnapshotFor(otherPlayer), ResolutionResult.BuildSpectatorSnapshot(game.State) })
                {
                    var choices = JsonSerializer.SerializeToElement(view.Timing["publicRuleChoices"]);
                    Assert.Equal("P2-" + category + "0", choices[choices.GetArrayLength() - 2].GetProperty("objectId").GetString());
                    Assert.Equal(id, choices[choices.GetArrayLength() - 1].GetProperty("objectId").GetString());
                }
                await game.ColdCheckpoint();
            }
            for (var i = 0; i < 2; i++)
            {
                var request = game.State.PendingRuleChoice!.Request;
                Assert.Equal("KEEP_TWO_HAND", request.Kind);
                Assert.Equal(player, request.PlayerId);
                var other = player == "P1" ? "P2" : "P1";
                Assert.All(request.Options, o => Assert.StartsWith(player + "-H", Assert.Single(o.ObjectIds!)));
                Assert.DoesNotContain(player + "-H", JsonSerializer.Serialize(new { View = game.SnapshotFor(other), Prompt = game.PromptFor(other) }));
                Assert.DoesNotContain(CommandTypes.PayCost, game.PromptFor(other).Actions);
                await Choose(game, request.Options[^1].Id);
            }
        }
        await KeepFirstTwo(game);
        Assert.Equal(12, game.Events().Count(e => e.Event.Kind == "RULE_CHOICE_SELECTED"));
        foreach (var category in new[] { "U", "G", "R" })
        {
            Assert.Contains("P1-" + category + "1", game.State.PlayerZones["P1"].Base);
            Assert.Contains("P2-" + category + "0", game.State.PlayerZones["P2"].Base);
            Assert.Contains("P2-" + category + "1", game.State.PlayerZones["P2"].Base);
            var zones = game.State.PlayerZones["P1"];
            Assert.Contains("P1-" + category + "0", category == "R" ? zones.RuneDeck : zones.MainDeck);
        }
        foreach (var p in new[] { "P1", "P2" })
            Assert.Equal([p + "-H1", p + "-H2"], game.State.PlayerZones[p].Hand);
        Assert.DoesNotContain("-H", JsonSerializer.Serialize(game.Events().Select(e => e.Event)));
        await game.Replay();
    }

    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)] [InlineData(4)]
    public async Task EachPlayerKeepsUpToTwoOfEveryCategoryAtResolutionAndRunesUseTheirOwnDeck(int count)
    {
        var initial = Position(count) with { RecycleShuffleVersion = MainDeckRecycleShuffleVersion.FisherYates };
        var game = new Driver(initial);
        await game.Act("P1", new PlayCardCommand("UNIT", Judgment, []));
        Assert.Null(game.State.PendingRuleChoice); await game.Top();
        if (count <= 1) Assert.Null(game.State.PendingRuleChoice);
        else
        {
            Assert.Equal("P1", game.State.PendingRuleChoice!.Request.PlayerId);
            Assert.Equal("KEEP_TWO_UNIT", game.State.PendingRuleChoice.Request.Kind);
            await Choose(game, "P1-U0");
            Assert.Equal(initial.PlayerZones["P1"].Base, game.State.PlayerZones["P1"].Base);
            Assert.Equal(initial.PlayerZones["P2"].Base, game.State.PlayerZones["P2"].Base);
            Assert.Equal(initial.PlayerZones["P1"].MainDeck, game.State.PlayerZones["P1"].MainDeck);
            await KeepFirstTwo(game, reverseRunes: true);
        }
        foreach (var player in new[] { "P1", "P2" })
        {
            var zones = game.State.PlayerZones[player];
            Assert.Equal(Enumerable.Range(0, Math.Min(count, 2)).Select(index => player + "-H" + index), zones.Hand);
            Assert.Equal(initial.PlayerZones[player].MainDeck, zones.MainDeck.Take(6));
            Assert.Equal(6 + Math.Max(0, count - 2) * 3, zones.MainDeck.Count);
            Assert.Equal(new[] { player + "-RBOTTOM" }.Concat(Enumerable.Range(2, Math.Max(0, count - 2))
                .Reverse().Select(index => player + "-R" + index)), zones.RuneDeck);
            for (var index = 0; index < count; index++)
                foreach (var kind in new[] { "U", "G", "R", "H" })
                {
                    var id = player + "-" + kind + index;
                    Assert.Equal(index < 2 ? 0 : 1, game.State.CardObjects[id].ObjectGeneration);
                    if (index >= 2) Assert.Contains(id, kind == "R" ? zones.RuneDeck : zones.MainDeck);
                }
        }
        Assert.Contains("ALLY", game.State.PlayerZones["P1"].Graveyard);
        Assert.Contains("ENEMY", game.State.PlayerZones["P2"].Graveyard);
        Assert.DoesNotContain(game.Events(), entry => entry.Event.Kind is "UNIT_DESTROYED" or "EQUIPMENT_DESTROYED" or "CARD_DISCARDED");
        Assert.DoesNotContain("-H", JsonSerializer.Serialize(game.Events().Select(entry => entry.Event)));
        await game.Replay();
    }

    [Fact]
    public async Task PredeclaredKeepTargetsAndAnotherPlayersResolutionDecisionsAreRejectedWithoutMutation()
    {
        var initial = Position(3);
        await RadGearTestPosition.Reject(initial, "P1", new PlayCardCommand("UNIT", Judgment, ["P1-U0"]));
        var game = new Driver(initial); await game.Act("P1", new PlayCardCommand("UNIT", Judgment, [])); await game.Top();
        var request = game.State.PendingRuleChoice!.Request;
        foreach (var (player, selected) in new[] { ("P2", "P1-U0"), ("P1", "P2-H0"), ("P1", "P1-G0"), ("P1", "UNIT") })
            await RadGearTestPosition.Reject(game.State, player, new PayCostCommand(request.Id, "RULE_REPLACEMENT", [selected]));
        await KeepFirstTwo(game); await game.Replay();
    }

    [Fact]
    public async Task ARealReactionChangesTheAvailablePermanentsBeforeTheirControllersChoose()
    {
        var state = RadGearTestPosition.Put(Position(3), "RESPONSE", "OGN·241/298", "P2", "HAND");
        var game = new Driver(state); await game.Act("P1", new PlayCardCommand("UNIT", Judgment, []));
        if (game.State.PriorityPlayerId != "P2") await game.Act(game.State.PriorityPlayerId!, new PassPriorityCommand());
        await game.Act("P2", new PlayCardCommand("RESPONSE", "OGN·241/298", []));
        Assert.Contains("RESPONSE", game.State.PlayerZones["P2"].Base);
        var enteredGeneration = game.State.CardObjects["RESPONSE"].ObjectGeneration;
        await game.Top();
        while (game.State.PendingRuleChoice?.Request.PlayerId == "P1")
            await Choose(game, game.State.PendingRuleChoice.Request.Options[0].Id);
        Assert.Equal("KEEP_TWO_UNIT", game.State.PendingRuleChoice!.Request.Kind);
        Assert.Contains(game.State.PendingRuleChoice.Request.Options, option => option.Id == "RESPONSE");
        await KeepFirstTwo(game);
        Assert.Contains("RESPONSE", game.State.PlayerZones["P2"].MainDeck);
        Assert.Equal(enteredGeneration + 1, game.State.CardObjects["RESPONSE"].ObjectGeneration);
        await game.Replay();
    }

    [Fact]
    public async Task BorrowedUnitsAndRunesGoToTheirOwnersDecksAndTheRuneOwnerOrdersTheCombinedBatch()
    {
        var state = Position(3); state = state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            ["P1-U2"] = state.CardObjects["P1-U2"] with { OwnerId = "P2" },
            ["P1-R2"] = state.CardObjects["P1-R2"] with { OwnerId = "P2", IsExhausted = true } } };
        var game = new Driver(state); await game.Act("P1", new PlayCardCommand("UNIT", Judgment, [])); await game.Top();
        await KeepFirstTwo(game, reverseRunes: true);
        Assert.DoesNotContain("P1-U2", game.State.PlayerZones["P1"].MainDeck);
        Assert.Contains("P1-U2", game.State.PlayerZones["P2"].MainDeck);
        Assert.Equal(new[] { "P1-RBOTTOM" }, game.State.PlayerZones["P1"].RuneDeck);
        Assert.Equal(new[] { "P2-RBOTTOM", "P2-R2", "P1-R2" }, game.State.PlayerZones["P2"].RuneDeck);
        Assert.Equal("P2", game.State.CardObjects["P1-U2"].ControllerId);
        Assert.False(game.State.CardObjects["P1-R2"].IsExhausted);
        await game.Replay();
    }

    [Fact]
    public async Task ARealCreatedMinionIsRecycledAndThenCeasesToExistWithoutBecomingADeckCard()
    {
        var state = RadGearTestPosition.Put(Position(3), "ZZ-FORGE", "OGN·212/298", "P1", "HAND");
        var game = new Driver(state); await game.Act("P1", new PlayCardCommand("ZZ-FORGE", "OGN·212/298", []));
        while (game.State.StackItems.Count > 0) await game.Top();
        var token = Assert.Single(game.State.CardObjects.Values, card => TokenObjectRules.IsToken(card));
        await game.Act("P1", new PlayCardCommand("UNIT", Judgment, [])); await game.Top(); await KeepFirstTwo(game);
        Assert.False(game.State.CardObjects.ContainsKey(token.ObjectId));
        Assert.DoesNotContain(token.ObjectId, game.State.PlayerZones.Values.SelectMany(zones => zones.MainDeck));
        Assert.Contains("ZZ-FORGE", game.State.PlayerZones["P1"].MainDeck);
        Assert.DoesNotContain(game.Events(), entry => entry.Event.Kind is "UNIT_DESTROYED" or "EQUIPMENT_DESTROYED");
        await game.Replay();
    }

    [Theory]
    [InlineData(1)] [InlineData(2)]
    public async Task ObserversRecycledInTheSameInstructionStillEarnIndependentSkillsWithPrivateSources(int count)
    {
        var state = Position(3);
        for (var i = 0; i < count; i++)
            state = RadGearTestPosition.Put(state, "ZZ-OBSERVER" + i, "OGN·235/298", "P1", "BASE");
        var game = new Driver(state); await game.Act("P1", new PlayCardCommand("UNIT", Judgment, [])); await game.Top();
        await KeepFirstTwo(game);
        for (var i = 0; i < count; i++) Assert.Contains("ZZ-OBSERVER" + i, game.State.PlayerZones["P1"].MainDeck);
        Assert.Equal(count, game.State.StackItems.Count + game.State.TriggerQueue.Count);
        foreach (var row in ResolutionResult.OrderTriggerViews(game.State, "P2"))
        {
            Assert.Equal("HIDDEN", row["sourceObjectId"]);
            Assert.DoesNotContain("ZZ-OBSERVER", JsonSerializer.Serialize(row));
        }
        var steps = 0;
        while (game.State.StackItems.Count > 0 || game.State.TriggerQueue.Count > 0)
        {
            Assert.True(steps++ < 12);
            Assert.DoesNotContain("ZZ-OBSERVER", JsonSerializer.Serialize(game.SnapshotFor("P2")));
            Assert.DoesNotContain("ZZ-OBSERVER", JsonSerializer.Serialize(game.PromptFor("P2")));
            Assert.DoesNotContain("ZZ-OBSERVER", JsonSerializer.Serialize(ResolutionResult.BuildSpectatorSnapshot(game.State)));
            if (ResolutionResult.HasOpenOrderTriggersWindow(game.State))
                await game.Act("P1", new OrderTriggersCommand(OrderedTriggerIds: game.State.TriggerQueue.Select(trigger => trigger.TriggerId).ToArray()));
            else if (game.State.PendingCardChoice is { } choice)
                await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["P1-U0"]));
            else
            {
                var item = game.State.StackItems[^1];
                Assert.Equal("RECYCLE_BOON", item.FieldContext!.Kind);
                Assert.Equal(3 + count, item.FieldContext.RecycledBoon!.CardCount);
                await game.Top();
            }
        }
        Assert.Contains(CardObjectTags.Boon, game.State.CardObjects["P1-U0"].Tags);
        Assert.Equal(1, game.State.CardObjects["P1-U0"].BoonCount);
        var history = game.Events().Select(e => e.Event).ToArray();
        foreach (var viewer in new[] { "P2", ProjectionViewers.Spectator })
            Assert.DoesNotContain("ZZ-OBSERVER", JsonSerializer.Serialize(GameEventObjectRefProjector.ProjectEvents(history, game.State, viewer)));
        await game.Replay();
    }

    [Fact]
    public async Task AKeptArmamentDetachesFromItsRecycledHostAndRecallsWithoutLeavingTheField()
    {
        var state = RadGearTestPosition.Put(Position(3), "P1-G0", "SFD·022/221", "P1", "BASE");
        state = RadUnitEffectTestFixture.Place(state, "P1-U1", "P1", "BATTLEFIELD", "BF");
        state = RadUnitEffectTestFixture.Place(state, "P1-U2", "P1", "BATTLEFIELD", "BF");
        var game = new Driver(state);
        await game.Act("P1", new AssembleEquipmentCommand("P1-G0", "P1-U2", ["ASSEMBLE_RED"])); await game.Top();
        Assert.Equal("P1-U2", game.State.CardObjects["P1-G0"].AttachedToObjectId);
        Assert.Equal("BF", game.State.ObjectLocations["P1-G0"].BattlefieldObjectId);
        var generation = game.State.CardObjects["P1-G0"].ObjectGeneration;
        await game.Act("P1", new PlayCardCommand("UNIT", Judgment, [])); await game.Top(); await KeepFirstTwo(game);
        Assert.Contains("P1-U2", game.State.PlayerZones["P1"].MainDeck);
        Assert.Contains("P1-G0", game.State.PlayerZones["P1"].Base);
        Assert.Null(game.State.CardObjects["P1-G0"].AttachedToObjectId);
        Assert.Equal(generation, game.State.CardObjects["P1-G0"].ObjectGeneration);
        Assert.Contains(game.Events(), entry => entry.Event.Kind == "EQUIPMENT_RECALLED_TO_BASE"
            && Equals(entry.Event.Payload.GetValueOrDefault("equipmentObjectId"), "P1-G0"));
        await game.Replay();
    }

    [Theory]
    [InlineData("unit")] [InlineData("equipment")] [InlineData("both")]
    public async Task ARealAnimatedEquipmentCanBeKeptInEitherOrBothOfItsCategories(string selectedAs)
    {
        var initial = RadGearTestPosition.Put(Position(3), "LEGEND", "RAD·145/167", "P1", "BASE");
        initial = initial with {
            PlayerZones = new Dictionary<string, PlayerZones>(initial.PlayerZones) {
                ["P1"] = initial.PlayerZones["P1"] with { Base = initial.PlayerZones["P1"].Base.Where(id => id != "LEGEND").ToArray(), LegendZone = ["LEGEND"] } },
            ObjectLocations = new Dictionary<string, ObjectLocationState>(initial.ObjectLocations) { ["LEGEND"] = new("P1", "LEGEND") } };
        var game = new Driver(OriannaEquipmentConsumerFixture.WithResources(initial));
        await OriannaEquipmentConsumerFixture.AnimateAtNextOwnMain(game, "P1-G2");
        var keptUnits = selectedAs == "equipment" ? new[] { "P1-U0", "P1-U1" } : ["P1-G2", "P1-U0"];
        var keptEquipment = selectedAs == "unit" ? new[] { "P1-G0", "P1-G1" } : ["P1-G0", "P1-G2"];
        await game.Act("P1", new PlayCardCommand("UNIT", Judgment, [])); await game.Top();
        var steps = 0;
        while (game.State.PendingRuleChoice is { } pending)
        {
            Assert.True(steps++ < 80);
            var wanted = pending.Request.PlayerId == "P1" ? pending.Request.Kind switch {
                "KEEP_TWO_UNIT" => keptUnits, "KEEP_TWO_EQUIPMENT" => keptEquipment, _ => null } : null;
            var option = wanted is null ? FirstOwnOrDefault(pending.Request)
                : pending.Request.Options.First(row => row.ObjectIds?.Any(wanted.Contains) == true);
            await Choose(game, option.Id);
        }
        foreach (var id in new[] { "P1-U0", "P1-U1", "P1-U2", "P1-G0", "P1-G1", "P1-G2" })
            Assert.Equal(keptUnits.Contains(id) || keptEquipment.Contains(id), game.State.PlayerZones["P1"].Base.Contains(id));
        Assert.NotNull(game.State.CardObjects["P1-G2"].LegendEquipmentUnit);
        Assert.Contains(CardObjectTags.UnitCard, game.State.CardObjects["P1-G2"].Tags);
        Assert.Contains(CardObjectTags.EquipmentCard, game.State.CardObjects["P1-G2"].Tags);
        await game.Replay();
    }
}
