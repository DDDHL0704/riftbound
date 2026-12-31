using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed class AgileEquipmentDirectPlayAttachTests
{
    // CN 185.2.d, 448.1, 818.1.c.2, 819.1.d: attaching to a token does not move its host.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AStunnedSoldierThatCannotMoveCanHostTheSwordByAgileOrAssembly(bool assemble)
    {
        const string sand = "SFD·031/221", sword = "SFD·022/221";
        var state = RadGearTestPosition.Put(RadGearTestPosition.Create(), "ENEMY", "UNL-150/219", "P2", "BATTLEFIELD", "OTHER");
        state = RadGearTestPosition.Put(state, "MAKE", sand, "P1", "HAND");
        if (assemble)
        {
            state = RadGearTestPosition.Put(state, "RETURN", "OGN·104/298", "P1", "HAND");
            state = RadGearTestPosition.Put(state, "RUNE", "UNL-R03", "P1", "RUNE_DECK");
        }
        var game = new VenBasicFlowSpellTests.Driver(RadGearTestPosition.Put(state, "SWORD", sword, "P1", "HAND"));
        await game.Act("P1", new PlayCardCommand("MAKE", sand, []));
        await game.Top();
        await game.PlaceTokensInBase();
        await game.Top(); // Vex stuns the actual token.
        var soldier = Assert.Single(game.State.CardObjects.Values, c => c.Tags.Contains(CardObjectTags.SandSoldier));
        Assert.Contains("STUNNED", soldier.UntilEndOfTurnEffects);
        Assert.False(MovementRestrictionRules.CanMove(soldier, "P1"));

        await game.Act("P1", new PlayCardCommand("SWORD", sword, []));
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        var choose = Assert.Single(game.PromptFor("P1").Candidates!, c => c.Enabled && c.Action == CommandTypes.ChooseCards);
        var hosts = Assert.Single(choose.SelectionSteps!).Choices.Select(c => c.Id).ToArray();
        Assert.Contains(soldier.ObjectId, hosts);
        Assert.DoesNotContain("ENEMY", hosts);
        ChooseCardsCommand Attach(string host) => new(choice.ChoiceId, choice.ChoiceWindow, [host]);
        await RadGearTestPosition.Reject(game.State, "P1", Attach("ENEMY"));
        await game.Act("P1", Attach(assemble ? "ALLY" : soldier.ObjectId));
        await game.Top();

        if (assemble)
        {
            Assert.Equal("ALLY", game.State.CardObjects["SWORD"].AttachedToObjectId);
            // CN 435.1.e, 436.1.c: the sword's printed assembly is inactive until it detaches.
            Assert.DoesNotContain(CommandTypes.AssembleEquipment, game.PromptFor("P1").EnabledActions());
            await game.PlayQuoted("P1", new("RETURN", "OGN·104/298", ["ALLY"]));
            await game.Top();
            Assert.Contains("ALLY", game.State.PlayerZones["P1"].Hand);
            Assert.Null(game.State.CardObjects["SWORD"].AttachedToObjectId);
            var prompt = Assert.Single(game.PromptFor("P1").Candidates!, c => c.Enabled && c.Action == CommandTypes.AssembleEquipment);
            var rows = Assert.IsAssignableFrom<IEnumerable<IReadOnlyDictionary<string, object?>>>(prompt.Metadata!["sourceRequirements"]);
            var row = Assert.Single(rows, r => Equals(r["sourceObjectId"], "SWORD"));
            var targets = Assert.IsAssignableFrom<IEnumerable<ActionPromptChoiceDto>>(row["targetChoices"]);
            Assert.Contains(targets, c => c.Id == soldier.ObjectId);
            Assert.DoesNotContain(targets, c => c.Id == "ENEMY");
            AssembleEquipmentCommand Equip(string host) => new("SWORD", host, ["ASSEMBLE_RED"]);
            await RadGearTestPosition.Reject(game.State, "P1", Equip("ENEMY"));
            await game.Act("P1", Equip(soldier.ObjectId));
            await game.Top();
        }

        Assert.Equal(soldier.ObjectId, game.State.CardObjects["SWORD"].AttachedToObjectId);
        Assert.False(MovementRestrictionRules.CanMove(game.State.CardObjects[soldier.ObjectId], "P1"));
        await game.ColdCheckpoint();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OpponentOrderingPrefectsConfirmsOnlyTheHostChosenWhenPlayingTheEquipment(bool preselect)
    {
        const string sword = "SFD·022/221";
        var state = RadGearTestPosition.Put(RadGearTestPosition.Create(), "SWORD", sword, "P1", "HAND");
        foreach (var id in new[] { "FIRST", "SECOND" })
            state = RadGearTestPosition.Put(state, id, "VEN·102", "P2", "BASE");
        var game = new VenBasicFlowSpellTests.Driver(state);
        await game.Act("P1", new PlayCardCommand("SWORD", sword, preselect ? ["ALLY"] : []));
        var skill = Assert.Single(game.State.StackItems);
        Assert.True(skill.PermanentPlayTargetsPending);
        var order = game.State.TriggerQueue.Reverse().Select(t => t.TriggerId).ToArray();
        Assert.Equal(2, order.Length);
        await game.ColdCheckpoint();
        await game.Act("P2", new OrderTriggersCommand(OrderedTriggerIds: order));
        if (!preselect)
        {
            var target = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
            Assert.Equal("P1", target.PlayerId);
            Assert.Equal(skill.StackItemId, target.ResolvingStackItemId);
            await game.Act("P1", new ChooseCardsCommand(target.ChoiceId, target.ChoiceWindow, ["ALLY"]));
        }
        var confirmed = Assert.Single(game.State.StackItems, i => i.StackItemId == skill.StackItemId);
        Assert.False(confirmed.PermanentPlayTargetsPending);
        Assert.Equal(["ALLY"], confirmed.TargetObjectIds);
        Assert.Equal(state.CardObjects["ALLY"].ObjectGeneration, confirmed.TargetGenerations!["ALLY"]);
        var frame = game.Frame();
        var confirmation = Assert.Single(frame.Events, e => e.Event.Kind == "TRIGGER_CONFIRMED");
        Assert.Equal(preselect ? "P2" : "P1", Assert.Single(frame.Commands, c => c.CompletedTick == confirmation.Tick).PlayerId);
        await game.ColdCheckpoint();
        for (var i = 0; i < 2; ++i)
        {
            var cost = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
            Assert.Equal("P2", cost.PlayerId);
            Assert.Equal("TRIGGER_COST_CONFIRMATION", cost.ChoiceWindow);
            await game.Act("P2", new ChooseCardsCommand(cost.ChoiceId, cost.ChoiceWindow, []));
        }
        await game.Top();
        Assert.Equal("ALLY", game.State.CardObjects["SWORD"].AttachedToObjectId);
        Assert.Empty(game.State.StackItems);
        await game.Replay();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnsweringAnEarlierTriggerCostCanConfirmTheOtherPlayersPreselectedHost(bool pay)
    {
        var state = RadGearTestPosition.Put(RadGearTestPosition.Create(), "DRAW", "OGN·144/298", "P1", "HAND");
        state = RadGearTestPosition.Put(state, "PREFECT", "VEN·102", "P1", "BASE");
        state = RadGearTestPosition.Put(state, "CREW", "OGN·091/298", "P2", "BASE");
        state = RadGearTestPosition.Put(state, "SWORD", "SFD·022/221", "P2", "HAND");
        state = state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            ["CREW"] = state.CardObjects["CREW"] with { IsExhausted = true } } };
        var game = new VenBasicFlowSpellTests.Driver(state);
        await game.Act("P1", new PlayCardCommand("DRAW", "OGN·144/298", []));
        await game.Act("P1", new PassPriorityCommand());
        await game.Act("P2", new PlayCardCommand("SWORD", "SFD·022/221", ["ENEMY"]));
        // The turn player's Prefect confirms first, but resolves after both opposing skills.
        var order = new[] { "SWORD", "CREW", "PREFECT" }
            .Select(id => Assert.Single(game.State.TriggerQueue, t => t.SourceObjectId == id).TriggerId).ToArray();
        await game.Act("P2", new OrderTriggersCommand(OrderedTriggerIds: order));
        var cost = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Equal("PREFECT", cost.SourceObjectId);
        Assert.True(Assert.Single(game.State.StackItems, i => i.SourceObjectId == "SWORD").PermanentPlayTargetsPending);
        await game.Act("P1", new ChooseCardsCommand(cost.ChoiceId, cost.ChoiceWindow, pay ? ["PREFECT"] : []));
        var sword = Assert.Single(game.State.StackItems, i => i.SourceObjectId == "SWORD");
        Assert.False(sword.PermanentPlayTargetsPending);
        Assert.Equal(["ENEMY"], sword.TargetObjectIds);
        Assert.Equal(pay, game.State.PlayerZones["P1"].Banished.Contains("PREFECT"));
        await game.ColdCheckpoint();
        await game.Top();
        Assert.Equal("ENEMY", game.State.CardObjects["SWORD"].AttachedToObjectId);
        await game.Top();
        Assert.False(game.State.CardObjects["CREW"].IsExhausted);
        if (pay) await game.Top();
        Assert.Equal(pay, game.State.PlayerZones["P2"].Banished.Contains("SWORD"));
        await game.Top();
        Assert.Empty(game.State.StackItems);
        await game.Replay();
    }

    [Theory]
    [InlineData("SFD·022/221", "P1-EQUIPMENT-LONG-SWORD", 2)]
    [InlineData("SFD·056/221", "P1-EQUIPMENT-STERAKS", 3)]
    [InlineData("SFD·064/221", "P1-EQUIPMENT-CLOTH-ARMOR", 1)]
    [InlineData("SFD·186/221", "P1-EQUIPMENT-SPINNING-AXE", 2)]
    public async Task AgileEquipmentDirectPlayAttachesToControlledUnit(
        string cardNo,
        string sourceObjectId,
        int manaCost)
    {
        var engine = new CoreRuleEngine();
        var state = BuildAgileEquipmentState(cardNo, sourceObjectId, manaCost);

        var played = await PlayAgileEquipmentAsync(engine, state, cardNo, sourceObjectId, "P1-BASE-UNIT");

        Assert.True(played.Accepted, played.ErrorMessage);
        Assert.Equal(1, played.State.Tick);
        Assert.Equal(new RunePool(3 - manaCost, 0), played.State.RunePools["P1"]);
        Assert.Empty(played.State.PlayerZones["P1"].Hand);
        var stackItem = Assert.Single(played.State.StackItems);
        Assert.True(stackItem.SourceConfirmed);
        Assert.Contains(sourceObjectId, played.State.PlayerZones["P1"].Base);
        Assert.Equal(Array.Empty<string>(), played.State.ObjectLocations
            .Where(entry => string.Equals(entry.Value.Zone, "STACK", StringComparison.Ordinal))
            .Select(entry => entry.Key)
            .ToArray());
        Assert.Equal(["P1-BASE-UNIT"], stackItem.TargetObjectIds);

        var p1Pass = await engine.ResolveAsync(
            played.State,
            new PlayerIntent("intent-agile-equipment-p1-pass", "P1", CommandTypes.PassPriority),
            new PassPriorityCommand(),
            CancellationToken.None);
        var p2Pass = await engine.ResolveAsync(
            p1Pass.State,
            new PlayerIntent("intent-agile-equipment-p2-pass", "P2", CommandTypes.PassPriority),
            new PassPriorityCommand(),
            CancellationToken.None);

        Assert.True(p1Pass.Accepted, p1Pass.ErrorMessage);
        Assert.True(p2Pass.Accepted, p2Pass.ErrorMessage);
        Assert.Empty(p2Pass.State.StackItems);
        Assert.Contains(sourceObjectId, p2Pass.State.PlayerZones["P1"].Base);
        Assert.Equal("P1-BASE-UNIT", p2Pass.State.CardObjects[sourceObjectId].AttachedToObjectId);
        Assert.Contains(CardObjectTags.EquipmentCard, p2Pass.State.CardObjects[sourceObjectId].Tags);
        Assert.Contains("灵便", p2Pass.State.CardObjects[sourceObjectId].Tags);
        Assert.Equal("P1", p2Pass.State.ObjectLocations[sourceObjectId].PlayerId);
        Assert.Equal("BASE", p2Pass.State.ObjectLocations[sourceObjectId].Zone);

        var attachedEvent = Assert.Single(
            p2Pass.Events,
            gameEvent => string.Equals(gameEvent.Kind, "EQUIPMENT_ATTACHED", StringComparison.Ordinal));
        Assert.Equal(sourceObjectId, attachedEvent.Payload["equipmentObjectId"]);
        Assert.Equal("P1-BASE-UNIT", attachedEvent.Payload["unitObjectId"]);
        Assert.Equal("P1-BASE-UNIT", attachedEvent.Payload["attachedToObjectId"]);
        Assert.Equal(cardNo, attachedEvent.Payload["equipmentCardNo"]);
        Assert.Equal("AGILE_DIRECT_PLAY_ATTACH", attachedEvent.Payload["reason"]);
    }

    // CN 310.4, 347.1.b, 359.2.d, 819.1.d. The gear enters immediately,
    // but the attach trigger must stay in the duel through both passes.
    [Fact]
    public async Task AgilePlayKeepsTheDuelClosedUntilAttachmentResolves()
    {
        const string armor = "SFD·064/221";
        var state = RadGearTestPosition.Put(RadGearTestPosition.Create(), "ENEMY", "OGN·219/298", "P2", "BATTLEFIELD", "OTHER");
        var game = new VenBasicFlowSpellTests.Driver(RadGearTestPosition.Put(state, "ARMOR", armor, "P2", "HAND"));
        await game.Act("P1", new MoveUnitCommand("ALLY", "BASE", "BATTLEFIELD:OTHER", []));
        Assert.Equal("P1", game.State.FocusPlayerId);
        await game.Act("P1", new PassFocusCommand());
        Assert.Equal("P2", game.State.FocusPlayerId);

        await game.Act("P2", new PlayCardCommand("ARMOR", armor, []));
        Assert.Equal(TimingStates.SpellDuelClosed, game.State.TimingState);
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        await game.Act("P2", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["ENEMY"]));
        Assert.Equal(TimingStates.SpellDuelClosed, game.State.TimingState);
        Assert.Equal("P2", game.State.PriorityPlayerId);
        await game.Act("P2", new PassPriorityCommand());
        Assert.Equal(TimingStates.SpellDuelClosed, game.State.TimingState);
        Assert.Equal("P1", game.State.PriorityPlayerId);
        Assert.Null(game.State.CardObjects["ARMOR"].AttachedToObjectId);
        await game.ColdCheckpoint();

        await game.Act("P1", new PassPriorityCommand());
        Assert.Equal("ENEMY", game.State.CardObjects["ARMOR"].AttachedToObjectId);
        Assert.Equal(TimingStates.SpellDuelOpen, game.State.TimingState);
        Assert.Equal("P1", game.State.FocusPlayerId);
        await game.Replay();
    }

    [Fact]
    public async Task AgileEquipmentEntersBeforeItsUndeclaredAttachmentTargetIsChosen()
    {
        const string source = "P1-EQUIPMENT-LONG-SWORD";
        var engine = new CoreRuleEngine();
        var state = BuildAgileEquipmentState("SFD·022/221", source, 2);
        var played = await engine.ResolveAsync(state, new("agile-without-target", "P1", CommandTypes.PlayCard),
            new PlayCardCommand(source, "SFD·022/221", []), default);
        Assert.True(played.Accepted, played.ErrorMessage);
        Assert.Contains(source, played.State.PlayerZones["P1"].Base);
        Assert.Equal(new RunePool(1, 0), played.State.RunePools["P1"]);
        Assert.Null(played.State.CardObjects[source].AttachedToObjectId);
        var choice = Assert.IsType<PendingCardChoiceState>(played.State.PendingCardChoice);
        Assert.Equal("TRIGGER_CONFIRMATION", choice.ChoiceWindow);
        var chosen = await engine.ResolveAsync(played.State, new("choose-agile-host", "P1", CommandTypes.ChooseCards),
            new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["P1-BASE-UNIT"]), default);
        Assert.True(chosen.Accepted, chosen.ErrorMessage);
        var first = await engine.ResolveAsync(chosen.State, new("agile-pass-1", "P1", CommandTypes.PassPriority), new PassPriorityCommand(), default);
        var second = await engine.ResolveAsync(first.State, new("agile-pass-2", "P2", CommandTypes.PassPriority), new PassPriorityCommand(), default);
        Assert.True(second.Accepted, second.ErrorMessage);
        Assert.Equal("P1-BASE-UNIT", second.State.CardObjects[source].AttachedToObjectId);
        Assert.Equal(played.State.RunePools["P1"], second.State.RunePools["P1"]);
    }

    [Fact]
    public async Task AgileEquipmentCanEnterWithoutAnyControlledUnitAndOnlyItsSkillIsDiscarded()
    {
        const string source = "P1-EQUIPMENT-LONG-SWORD";
        var state = BuildAgileEquipmentState("SFD·022/221", source, 2);
        foreach (var unit in new[] { "P1-BASE-UNIT", "P1-BATTLEFIELD-UNIT" })
            state = RadUnitEffectTestFixture.Place(state, unit, "P1", "GRAVEYARD");
        var played = await new CoreRuleEngine().ResolveAsync(state, new("agile-without-host", "P1", CommandTypes.PlayCard),
            new PlayCardCommand(source, "SFD·022/221", []), default);
        Assert.True(played.Accepted, played.ErrorMessage);
        Assert.Contains(source, played.State.PlayerZones["P1"].Base);
        Assert.Equal(new RunePool(1, 0), played.State.RunePools["P1"]);
        Assert.Null(played.State.CardObjects[source].AttachedToObjectId);
        Assert.Null(played.State.PendingCardChoice); Assert.Empty(played.State.StackItems);
        Assert.Contains(played.Events, e => e.Kind == "TRIGGER_NOT_CONFIRMED");
        Assert.DoesNotContain(played.Events, e => e.Kind is "EQUIPMENT_ATTACHED" or "STACK_ITEM_COUNTERED");
    }

    [Fact]
    public async Task AgileEquipmentPromptDefersItsControlledUnitTargetUntilAfterEntry()
    {
        var state = BuildAgileEquipmentState("SFD·022/221", "P1-EQUIPMENT-LONG-SWORD", 2);

        var prompt = ResolutionResult.BuildPrompts(state)["P1"];
        var playCandidate = Assert.Single(
            prompt.Candidates ?? [],
            candidate => string.Equals(candidate.Action, "PLAY_CARD", StringComparison.Ordinal));
        Assert.Contains(playCandidate.Sources ?? [], choice => string.Equals(choice.Id, "P1-EQUIPMENT-LONG-SWORD", StringComparison.Ordinal));
        Assert.Empty(playCandidate.Targets ?? []);

        var metadata = Assert.IsType<Dictionary<string, object?>>(playCandidate.Metadata);
        var sourceRequirements = Assert.IsAssignableFrom<IEnumerable<IReadOnlyDictionary<string, object?>>>(metadata["sourceRequirements"]);
        var requirement = Assert.Single(
            sourceRequirements,
            entry => string.Equals(entry["sourceObjectId"] as string, "P1-EQUIPMENT-LONG-SWORD", StringComparison.Ordinal));
        Assert.Equal(0, Assert.IsType<int>(requirement["minTargetCount"]));
        Assert.Equal(0, Assert.IsType<int>(requirement["maxTargetCount"]));
        Assert.Equal(CardTargetScopes.FriendlyUnit, Assert.IsType<string>(requirement["targetScope"]));
        Assert.Equal("友方单位", Assert.IsType<string>(requirement["targetScopeLabel"]));
        var choicesByIndex = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(requirement["targetChoicesByIndex"]);
        Assert.Empty(choicesByIndex);

        var played = await new CoreRuleEngine().ResolveAsync(state,
            new("agile-prompt-after-entry", "P1", CommandTypes.PlayCard),
            new PlayCardCommand("P1-EQUIPMENT-LONG-SWORD", "SFD·022/221", []), default);
        Assert.True(played.Accepted, played.ErrorMessage);
        Assert.Contains("P1-EQUIPMENT-LONG-SWORD", played.State.PlayerZones["P1"].Base);
        var choice = Assert.IsType<PendingCardChoiceState>(played.State.PendingCardChoice);
        Assert.Equal("TRIGGER_CONFIRMATION", choice.ChoiceWindow);
        Assert.Equal(1, choice.RequiredCount); Assert.Equal(1, choice.MaxCount);
        Assert.Equal(["P1-BASE-UNIT", "P1-BATTLEFIELD-UNIT"], choice.LegalObjectIds);
        Assert.Contains(CommandTypes.ChooseCards, played.Prompts["P1"].Actions);
    }

    [Theory]
    [InlineData("P2-BASE-UNIT")]
    [InlineData("P1-EQUIPMENT-TARGET")]
    [InlineData("P1-SPELL-TARGET")]
    [InlineData("P1-RUNE-TARGET")]
    [InlineData("P1-FACE-DOWN-UNIT")]
    [InlineData("P1-STALE-UNIT")]
    [InlineData("P1-NONCONTROLLED-UNIT")]
    public async Task AgileEquipmentDirectPlayRejectsInvalidTargetsWithoutMutation(string targetObjectId)
    {
        var state = BuildAgileEquipmentState("SFD·022/221", "P1-EQUIPMENT-LONG-SWORD", 2);
        var targetObjectIds = string.IsNullOrWhiteSpace(targetObjectId) ? Array.Empty<string>() : [targetObjectId];

        var result = await new CoreRuleEngine().ResolveAsync(
            state,
            new PlayerIntent("intent-agile-equipment-invalid", "P1", CommandTypes.PlayCard),
            new PlayCardCommand(
                "P1-EQUIPMENT-LONG-SWORD",
                "SFD·022/221",
                targetObjectIds),
            CancellationToken.None);

        Assert.False(result.Accepted);
        Assert.Equal(ErrorCodes.InvalidTarget, result.ErrorCode);
        Assert.Empty(result.Events);
        Assert.Equal(0, result.State.Tick);
        Assert.Equal(state.RunePools["P1"], result.State.RunePools["P1"]);
        Assert.Equal(["P1-EQUIPMENT-LONG-SWORD"], result.State.PlayerZones["P1"].Hand);
        Assert.DoesNotContain("P1-EQUIPMENT-LONG-SWORD", result.State.PlayerZones["P1"].Base);
        Assert.Null(result.State.CardObjects["P1-EQUIPMENT-LONG-SWORD"].AttachedToObjectId);
        Assert.Empty(result.State.StackItems);
        Assert.DoesNotContain(result.Events, gameEvent =>
            string.Equals(gameEvent.Kind, "COST_PAID", StringComparison.Ordinal)
            || string.Equals(gameEvent.Kind, "STACK_ITEM_ADDED", StringComparison.Ordinal)
            || string.Equals(gameEvent.Kind, "EQUIPMENT_ATTACHED", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AgileEquipmentDirectPlayStalePromptReplayUsesRejectedCacheWithoutMutation()
    {
        var journal = new RecordingMatchJournal();
        var state = BuildAgileEquipmentState("SFD·022/221", "P1-EQUIPMENT-LONG-SWORD", 2);
        var session = new MatchSession(state, new CoreRuleEngine(), journal);
        session.EnsurePlayer("P1");
        session.EnsurePlayer("P2");
        var command = new PlayCardCommand(
            "P1-EQUIPMENT-LONG-SWORD",
            "SFD·022/221",
            ["P1-BASE-UNIT"]);

        var prompt = session.PromptFor("P1");
        Assert.True(prompt.Actionable);
        Assert.Equal(PromptTypes.MainAction, prompt.View?.Type);
        Assert.Contains(CommandTypes.PlayCard, prompt.Actions);
        var playCandidate = Assert.Single(
            prompt.Candidates ?? [],
            candidate => string.Equals(candidate.Action, CommandTypes.PlayCard, StringComparison.Ordinal));
        Assert.True(playCandidate.Enabled);
        Assert.Contains(playCandidate.Sources ?? [], source => string.Equals(source.Id, "P1-EQUIPMENT-LONG-SWORD", StringComparison.Ordinal));
        Assert.Empty(playCandidate.Targets ?? []);
        var staleRawCommand = PromptScopedPlayCardRawCommand(command, prompt);
        var reorderedStaleRawCommand = ReorderedPromptScopedPlayCardRawCommand(command, prompt);
        var changedStaleRawCommand = PromptScopedPlayCardRawCommandWithClientNote(command, prompt, "changed-payload");
        const string acceptedClientIntentId = "intent-agile-equipment-before-stale-prompt-replay";
        const string staleClientIntentId = "intent-agile-equipment-stale-prompt-replay";
        Assert.NotEqual(staleRawCommand.GetRawText(), reorderedStaleRawCommand.GetRawText());
        Assert.Equal(MatchStateHasher.HashValue(staleRawCommand), MatchStateHasher.HashValue(reorderedStaleRawCommand));
        AssertPromptScopedPlayCardRawCommand(reorderedStaleRawCommand, command, prompt);
        Assert.False(reorderedStaleRawCommand.TryGetProperty("clientNote", out _));

        var accepted = await session.SubmitAsync(
            "P1",
            acceptedClientIntentId,
            command,
            staleRawCommand,
            CancellationToken.None);

        Assert.True(accepted.Accepted, accepted.ErrorMessage);
        Assert.Null(accepted.ErrorCode);
        Assert.Equal(["CARD_PLAYED", "COST_PAID", "PERMANENT_CONFIRMED", "EQUIPMENT_PLAYED_TO_BASE", "TRIGGER_QUEUED", "TRIGGER_CONFIRMED"], accepted.Events.Select(gameEvent => gameEvent.Kind).ToArray());
        var acceptedStackItem = AssertAgileEquipmentStackPriorityState(accepted);
        var acceptedStateHash = MatchStateHasher.Hash(accepted.State);
        var acceptedPromptsHash = MatchStateHasher.HashValue(accepted.Prompts);
        var acceptedSnapshotsHash = MatchStateHasher.HashValue(accepted.Snapshots);
        var p1PromptAfterAccepted = MatchStateHasher.HashValue(session.PromptFor("P1"));
        var p2PromptAfterAccepted = MatchStateHasher.HashValue(session.PromptFor("P2"));
        var p1SnapshotAfterAccepted = MatchStateHasher.HashValue(session.SnapshotFor("P1"));
        var p2SnapshotAfterAccepted = MatchStateHasher.HashValue(session.SnapshotFor("P2"));

        var acceptedJournalEntry = Assert.Single(journal.Entries);
        Assert.Equal(state.RoomId, acceptedJournalEntry.RoomId);
        Assert.Equal("P1", acceptedJournalEntry.PlayerId);
        Assert.Equal(acceptedClientIntentId, acceptedJournalEntry.ClientIntentId);
        Assert.Equal(CommandTypes.PlayCard, acceptedJournalEntry.CommandType);
        Assert.True(acceptedJournalEntry.Accepted);
        Assert.Null(acceptedJournalEntry.ErrorMessage);
        Assert.True(acceptedJournalEntry.RawCommand.HasValue);
        Assert.Equal(MatchStateHasher.HashValue(staleRawCommand), MatchStateHasher.HashValue(acceptedJournalEntry.RawCommand.Value));
        AssertPromptScopedPlayCardRawCommand(acceptedJournalEntry.RawCommand.Value, command, prompt);
        Assert.Equal(acceptedStateHash, MatchStateHasher.Hash(acceptedJournalEntry.AuthoritativeState));
        Assert.Equal(acceptedPromptsHash, MatchStateHasher.HashValue(acceptedJournalEntry.Prompts));
        Assert.Equal(acceptedSnapshotsHash, MatchStateHasher.HashValue(acceptedJournalEntry.Snapshots));

        var replay = await session.SubmitAsync(
            "P1",
            staleClientIntentId,
            command,
            staleRawCommand,
            CancellationToken.None);

        Assert.False(replay.Accepted);
        Assert.Equal(ErrorCodes.PromptExpired, replay.ErrorCode);
        Assert.Empty(replay.Events);
        Assert.Equal(acceptedStateHash, MatchStateHasher.Hash(replay.State));
        Assert.Equal(accepted.State.Tick, replay.State.Tick);
        Assert.Equal(acceptedPromptsHash, MatchStateHasher.HashValue(replay.Prompts));
        Assert.Equal(acceptedSnapshotsHash, MatchStateHasher.HashValue(replay.Snapshots));
        AssertAgileEquipmentStackPriorityState(replay, acceptedStackItem);
        Assert.Equal(p1PromptAfterAccepted, MatchStateHasher.HashValue(session.PromptFor("P1")));
        Assert.Equal(p2PromptAfterAccepted, MatchStateHasher.HashValue(session.PromptFor("P2")));
        Assert.Equal(p1SnapshotAfterAccepted, MatchStateHasher.HashValue(session.SnapshotFor("P1")));
        Assert.Equal(p2SnapshotAfterAccepted, MatchStateHasher.HashValue(session.SnapshotFor("P2")));

        Assert.Equal(2, journal.Entries.Count);
        var rejectedJournalEntry = journal.Entries[1];
        Assert.Equal(state.RoomId, rejectedJournalEntry.RoomId);
        Assert.Equal("P1", rejectedJournalEntry.PlayerId);
        Assert.Equal(staleClientIntentId, rejectedJournalEntry.ClientIntentId);
        Assert.Equal(CommandTypes.PlayCard, rejectedJournalEntry.CommandType);
        Assert.False(rejectedJournalEntry.Accepted);
        Assert.Equal(replay.ErrorMessage, rejectedJournalEntry.ErrorMessage);
        Assert.Empty(rejectedJournalEntry.Events);
        Assert.Equal(acceptedStateHash, MatchStateHasher.Hash(rejectedJournalEntry.AuthoritativeState));
        Assert.Equal(acceptedPromptsHash, MatchStateHasher.HashValue(rejectedJournalEntry.Prompts));
        Assert.Equal(acceptedSnapshotsHash, MatchStateHasher.HashValue(rejectedJournalEntry.Snapshots));
        Assert.True(rejectedJournalEntry.RawCommand.HasValue);
        Assert.Equal(MatchStateHasher.HashValue(staleRawCommand), MatchStateHasher.HashValue(rejectedJournalEntry.RawCommand.Value));
        AssertPromptScopedPlayCardRawCommand(rejectedJournalEntry.RawCommand.Value, command, prompt);
        Assert.False(rejectedJournalEntry.RawCommand.Value.TryGetProperty("clientNote", out _));
        var journalHashAfterReplay = MatchStateHasher.HashValue(journal.Entries);

        var reorderedReplay = await session.SubmitAsync(
            "P1",
            staleClientIntentId,
            command,
            reorderedStaleRawCommand,
            CancellationToken.None);

        Assert.False(reorderedReplay.Accepted);
        Assert.Equal(ErrorCodes.PromptExpired, reorderedReplay.ErrorCode);
        Assert.Equal(replay.ErrorMessage, reorderedReplay.ErrorMessage);
        Assert.Empty(reorderedReplay.Events);
        Assert.Equal(acceptedStateHash, MatchStateHasher.Hash(reorderedReplay.State));
        Assert.Equal(replay.State.Tick, reorderedReplay.State.Tick);
        Assert.Equal(acceptedPromptsHash, MatchStateHasher.HashValue(reorderedReplay.Prompts));
        Assert.Equal(acceptedSnapshotsHash, MatchStateHasher.HashValue(reorderedReplay.Snapshots));
        AssertAgileEquipmentStackPriorityState(reorderedReplay, acceptedStackItem);
        Assert.Equal(p1PromptAfterAccepted, MatchStateHasher.HashValue(session.PromptFor("P1")));
        Assert.Equal(p2PromptAfterAccepted, MatchStateHasher.HashValue(session.PromptFor("P2")));
        Assert.Equal(p1SnapshotAfterAccepted, MatchStateHasher.HashValue(session.SnapshotFor("P1")));
        Assert.Equal(p2SnapshotAfterAccepted, MatchStateHasher.HashValue(session.SnapshotFor("P2")));
        Assert.Equal(2, journal.Entries.Count);
        Assert.Equal(journalHashAfterReplay, MatchStateHasher.HashValue(journal.Entries));

        var duplicateReplay = await session.SubmitAsync(
            "P1",
            staleClientIntentId,
            command,
            staleRawCommand,
            CancellationToken.None);

        Assert.False(duplicateReplay.Accepted);
        Assert.Equal(ErrorCodes.PromptExpired, duplicateReplay.ErrorCode);
        Assert.Equal(replay.ErrorMessage, duplicateReplay.ErrorMessage);
        Assert.Empty(duplicateReplay.Events);
        Assert.Equal(acceptedStateHash, MatchStateHasher.Hash(duplicateReplay.State));
        Assert.Equal(replay.State.Tick, duplicateReplay.State.Tick);
        Assert.Equal(acceptedPromptsHash, MatchStateHasher.HashValue(duplicateReplay.Prompts));
        Assert.Equal(acceptedSnapshotsHash, MatchStateHasher.HashValue(duplicateReplay.Snapshots));
        AssertAgileEquipmentStackPriorityState(duplicateReplay, acceptedStackItem);
        Assert.Equal(p1PromptAfterAccepted, MatchStateHasher.HashValue(session.PromptFor("P1")));
        Assert.Equal(p2PromptAfterAccepted, MatchStateHasher.HashValue(session.PromptFor("P2")));
        Assert.Equal(p1SnapshotAfterAccepted, MatchStateHasher.HashValue(session.SnapshotFor("P1")));
        Assert.Equal(p2SnapshotAfterAccepted, MatchStateHasher.HashValue(session.SnapshotFor("P2")));
        Assert.Equal(2, journal.Entries.Count);
        Assert.Equal(journalHashAfterReplay, MatchStateHasher.HashValue(journal.Entries));

        var conflict = await session.SubmitAsync(
            "P1",
            staleClientIntentId,
            command,
            changedStaleRawCommand,
            CancellationToken.None);

        Assert.False(conflict.Accepted);
        Assert.Equal(ErrorCodes.ClientIntentConflict, conflict.ErrorCode);
        Assert.Empty(conflict.Events);
        Assert.Equal(acceptedStateHash, MatchStateHasher.Hash(conflict.State));
        Assert.Equal(replay.State.Tick, conflict.State.Tick);
        Assert.Equal(acceptedPromptsHash, MatchStateHasher.HashValue(conflict.Prompts));
        Assert.Equal(acceptedSnapshotsHash, MatchStateHasher.HashValue(conflict.Snapshots));
        AssertAgileEquipmentStackPriorityState(conflict, acceptedStackItem);
        Assert.Equal(p1PromptAfterAccepted, MatchStateHasher.HashValue(session.PromptFor("P1")));
        Assert.Equal(p2PromptAfterAccepted, MatchStateHasher.HashValue(session.PromptFor("P2")));
        Assert.Equal(p1SnapshotAfterAccepted, MatchStateHasher.HashValue(session.SnapshotFor("P1")));
        Assert.Equal(p2SnapshotAfterAccepted, MatchStateHasher.HashValue(session.SnapshotFor("P2")));
        Assert.Equal(2, journal.Entries.Count);
        Assert.Equal(journalHashAfterReplay, MatchStateHasher.HashValue(journal.Entries));
        Assert.DoesNotContain(journal.Entries, entry =>
            entry.RawCommand is { } entryRaw
            && entryRaw.TryGetProperty("clientNote", out var clientNote)
            && string.Equals(clientNote.GetString(), "changed-payload", StringComparison.Ordinal));
    }

    private static async Task<ResolutionResult> PlayAgileEquipmentAsync(
        CoreRuleEngine engine,
        MatchState state,
        string cardNo,
        string sourceObjectId,
        string targetObjectId)
    {
        return await engine.ResolveAsync(
            state,
            new PlayerIntent("intent-agile-equipment-play", "P1", CommandTypes.PlayCard),
            new PlayCardCommand(sourceObjectId, cardNo, [targetObjectId]),
            CancellationToken.None);
    }

    private static string AssertAgileEquipmentStackPriorityState(
        ResolutionResult result,
        string? expectedStackItem = null)
    {
        return PermanentConfirmationAssert.Entry(result, "P1-EQUIPMENT-LONG-SWORD", true, expectedStackItem);
    }

    private static JsonElement PromptScopedPlayCardRawCommand(
        PlayCardCommand command,
        ActionPromptDto prompt)
    {
        return JsonSerializer.SerializeToElement(new
        {
            cmdType = CommandTypes.PlayCard,
            sourceObjectId = command.SourceObjectId,
            cardNo = command.CardNo,
            targetObjectIds = command.TargetObjectIds,
            optionalCosts = command.OptionalCosts ?? Array.Empty<string>(),
            promptId = prompt.PromptId,
            snapshotTick = prompt.SnapshotTick
        });
    }

    private static JsonElement ReorderedPromptScopedPlayCardRawCommand(
        PlayCardCommand command,
        ActionPromptDto prompt)
    {
        return JsonSerializer.SerializeToElement(new
        {
            snapshotTick = prompt.SnapshotTick,
            targetObjectIds = command.TargetObjectIds,
            promptId = prompt.PromptId,
            cardNo = command.CardNo,
            optionalCosts = command.OptionalCosts ?? Array.Empty<string>(),
            cmdType = CommandTypes.PlayCard,
            sourceObjectId = command.SourceObjectId
        });
    }

    private static JsonElement PromptScopedPlayCardRawCommandWithClientNote(
        PlayCardCommand command,
        ActionPromptDto prompt,
        string clientNote)
    {
        return JsonSerializer.SerializeToElement(new
        {
            cmdType = CommandTypes.PlayCard,
            sourceObjectId = command.SourceObjectId,
            cardNo = command.CardNo,
            targetObjectIds = command.TargetObjectIds,
            optionalCosts = command.OptionalCosts ?? Array.Empty<string>(),
            promptId = prompt.PromptId,
            snapshotTick = prompt.SnapshotTick,
            clientNote
        });
    }

    private static void AssertPromptScopedPlayCardRawCommand(
        JsonElement rawCommand,
        PlayCardCommand command,
        ActionPromptDto prompt)
    {
        Assert.Equal(CommandTypes.PlayCard, rawCommand.GetProperty("cmdType").GetString());
        Assert.Equal(command.SourceObjectId, rawCommand.GetProperty("sourceObjectId").GetString());
        Assert.Equal(command.CardNo, rawCommand.GetProperty("cardNo").GetString());
        Assert.Equal(
            command.TargetObjectIds,
            rawCommand.GetProperty("targetObjectIds")
                .EnumerateArray()
                .Select(target => target.GetString()!)
                .ToArray());
        Assert.Equal(
            command.OptionalCosts ?? Array.Empty<string>(),
            rawCommand.GetProperty("optionalCosts")
                .EnumerateArray()
                .Select(choice => choice.GetString()!)
                .ToArray());
        Assert.Equal(prompt.PromptId, rawCommand.GetProperty("promptId").GetString());
        Assert.True(prompt.SnapshotTick.HasValue);
        Assert.Equal(prompt.SnapshotTick.Value, rawCommand.GetProperty("snapshotTick").GetInt64());
    }

    private static MatchState BuildAgileEquipmentState(
        string cardNo,
        string sourceObjectId,
        int manaCost)
    {
        return new MatchState(
            roomId: "agile-equipment-direct-play-test",
            tick: 0,
            turnNumber: 1,
            activePlayerId: "P1",
            seats: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["P1"] = "connection-1",
                ["P2"] = "connection-2"
            },
            status: MatchStatuses.InProgress,
            readyPlayerIds: ["P1", "P2"],
            turnPlayerId: "P1",
            phase: MatchPhases.Main,
            timingState: TimingStates.NeutralOpen,
            runePools: new Dictionary<string, RunePool>(StringComparer.Ordinal)
            {
                ["P1"] = new(3, PrintedCostFixture.Power(cardNo)),
                ["P2"] = RunePool.Empty
            },
            playerZones: new Dictionary<string, PlayerZones>(StringComparer.Ordinal)
            {
                ["P1"] = PlayerZones.Empty with
                {
                    Hand = [sourceObjectId],
                    Base =
                    [
                        "P1-BASE-UNIT",
                        "P1-EQUIPMENT-TARGET",
                        "P1-SPELL-TARGET",
                        "P1-RUNE-TARGET",
                        "P1-FACE-DOWN-UNIT",
                        "P1-NONCONTROLLED-UNIT"
                    ],
                    Battlefields = ["P1-BATTLEFIELD-UNIT"]
                },
                ["P2"] = PlayerZones.Empty with
                {
                    Base = ["P2-BASE-UNIT"]
                }
            },
            cardObjects: new Dictionary<string, CardObjectState>(StringComparer.Ordinal)
            {
                [sourceObjectId] = Equipment(sourceObjectId, cardNo, manaCost),
                ["P1-BASE-UNIT"] = Unit("P1-BASE-UNIT", "P1", "P1"),
                ["P1-BATTLEFIELD-UNIT"] = Unit("P1-BATTLEFIELD-UNIT", "P1", "P1"),
                ["P2-BASE-UNIT"] = Unit("P2-BASE-UNIT", "P2", "P2"),
                ["P1-NONCONTROLLED-UNIT"] = Unit("P1-NONCONTROLLED-UNIT", "P1", "P2"),
                ["P1-STALE-UNIT"] = Unit("P1-STALE-UNIT", "P1", "P1"),
                ["P1-FACE-DOWN-UNIT"] = Unit("P1-FACE-DOWN-UNIT", "P1", "P1", isFaceDown: true),
                ["P1-EQUIPMENT-TARGET"] = NonUnit("P1-EQUIPMENT-TARGET", "SFD·139/221", CardObjectTags.EquipmentCard),
                ["P1-SPELL-TARGET"] = NonUnit("P1-SPELL-TARGET", "SFD·006/221", CardObjectTags.SpellCard),
                ["P1-RUNE-TARGET"] = NonUnit("P1-RUNE-TARGET", "FND·001/298", CardObjectTags.RuneCard)
            });
    }

    private static CardObjectState Equipment(string objectId, string cardNo, int manaCost)
    {
        return new CardObjectState(
            objectId,
            cardNo: cardNo,
            manaCost: manaCost,
            tags: [CardObjectTags.EquipmentCard],
            ownerId: "P1",
            controllerId: "P1");
    }

    private static CardObjectState Unit(
        string objectId,
        string ownerId,
        string controllerId,
        bool isFaceDown = false)
    {
        return new CardObjectState(
            objectId,
            cardNo: isFaceDown ? null : "SFD·125/221",
            power: 3,
            isFaceDown: isFaceDown,
            tags: [CardObjectTags.UnitCard],
            ownerId: ownerId,
            controllerId: controllerId);
    }

    private static CardObjectState NonUnit(string objectId, string cardNo, string tag)
    {
        return new CardObjectState(
            objectId,
            cardNo: cardNo,
            tags: [tag],
            ownerId: "P1",
            controllerId: "P1");
    }

    private sealed class RecordingMatchJournal : IMatchJournal
    {
        public List<MatchJournalEntry> Entries { get; } = [];

        public ValueTask RecordAsync(MatchJournalEntry entry, CancellationToken cancellationToken)
        {
            Entries.Add(entry);
            return ValueTask.CompletedTask;
        }
    }
}
