using System.Reflection;
using System.Text.Json;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed class MatchRewindTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly MatchSessionOptions Room = MatchSessionOptions.Default with { RewindAllowed = true };
    private static readonly string[] Players = ["alice", "bob"];

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReadyRejectedBeforeDeckSubmissionStaysRejectedAfterRecovery(bool rewind)
    {
        var engine = new CoreRuleEngine();
        var journal = new MatchClockTests.Journal();
        var options = Room with { RewindAllowed = rewind, AllowLegacyReadyWithoutDeck = false };
        var live = new MatchSession("EARLY-READY", engine, journal, NoopMatchPlayerStore.Instance, options);
        foreach (var player in Players) await live.EnsurePlayerAsync(player, default);
        var first = await live.ReadyAsync("alice", "early", null, default);
        Assert.False(first.Accepted);
        Assert.Equal(ErrorCodes.InvalidDeck, first.ErrorCode);

        var deck = PreconstructedDeckCatalog.Build(await OfficialCardCatalog.LoadDefaultAsync()).First().Decklist;
        var submit = new SubmitDeckCommand(deck.LegendCardNo, deck.ChampionCardNo, deck.MainDeck, deck.RuneDeck, deck.Battlefields);
        foreach (var player in Players) Accepted(await live.SubmitDeckAsync(player, "deck", submit, null, default));
        var count = journal.Entries.Count;
        var frame = MatchClockTests.Frame(journal, journal.Entries[^1].AuthoritativeState);
        var cold = await new InMemoryMatchSessionRegistry(engine, journal, new MatchClockTests.RecoveryStore(frame))
            .GetOrCreateAsync(live.RoomId, default);
        var retry = await cold.ReadyAsync("alice", "early", null, default);
        Assert.False(retry.Accepted);
        Assert.True(retry.IsDuplicate);
        Assert.Equal(first.ServerTick, retry.ServerTick);
        Assert.Equal((first.ErrorCode, first.ErrorMessage), (retry.ErrorCode, retry.ErrorMessage));
        Assert.Equal(count, journal.Entries.Count);
        Accepted(await cold.ReadyAsync("alice", "fresh", null, default));
        Accepted(await cold.ReadyAsync("bob", "fresh", null, default));
        Assert.Equal(MatchStatuses.InProgress, cold.Status);
    }

    [Fact]
    public async Task StopAtEveryWindowDoesNotAnswerOrRewindAnOutstandingRequest()
    {
        var engine = new CoreRuleEngine();
        var journal = new SealedSubmittedOpeningTests.Journal();
        var store = new PlayerStore();
        IMatchSession live = new MatchSession("rewind-stop", engine, journal, store, Room);
        var actor = (await OpenConstructed(live)).State.ActivePlayerId;
        var other = Other(actor);
        Accepted(await Send(live, actor, "first", new MulliganCommand([])));
        var step = live.SnapshotFor(actor).LastRewindTargetStep!.Value;
        var pending = await Request(live, other, "request", step);
        var prompt = live.PromptFor(actor);
        var history = await live.ReadEventHistoryAsync(actor, 0, 100, default);
        Accepted(await Send(live, actor, "z", new SetStopAtEveryWindowCommand(true)));
        Accepted(await Send(live, actor, "a", new SetStopAtEveryWindowCommand(false)));
        Assert.Equal(pending, live.SnapshotFor(actor).RewindRequest);
        Assert.Equal(prompt.PromptId, live.PromptFor(actor).PromptId);
        Assert.Equal(history.Batches.Count, (await live.ReadEventHistoryAsync(actor, 0, 100, default)).Batches.Count);
        live = await Recover(journal, store, engine);
        Assert.False(live.PromptFor(actor).StopAtEveryWindow);
        Assert.Equal(pending, live.SnapshotFor(actor).RewindRequest);
        Accepted(await Send(live, actor, "on", new SetStopAtEveryWindowCommand(true)));
        Accepted(await Send(live, actor, "agree", new AcceptRewindCommand(pending.RequestStep), prompt));
        live = await Recover(journal, store, engine);
        Assert.True(live.PromptFor(actor).StopAtEveryWindow);
        Assert.False(live.PromptFor(other).StopAtEveryWindow);
    }

    [Fact]
    public async Task RewindRestoresExactStateAndRepeatsRandomDrawsInMemory()
    {
        var session = new MatchSession("rewind-memory", new CoreRuleEngine(), NoopMatchJournal.Instance,
            NoopMatchPlayerStore.Instance, Room);
        var before = await OpenConstructed(session);
        var actor = before.State.ActivePlayerId;
        var opponent = Other(actor);
        var oldPrompt = session.PromptFor(actor);
        var mulligan = new MulliganCommand(before.State.PlayerZones[actor].Hand.Take(2).ToArray());
        var played = Accepted(await Send(session, actor, "original", mulligan, oldPrompt));
        Assert.NotEqual(before.State.RngCursor, played.State.RngCursor);
        var target = session.ReadRewindTargets(opponent).Targets[^1];
        Assert.Equal(actor, target.PlayerId);
        Assert.Equal("调整起手牌", target.Description);
        Assert.Equal(RewindTargetKinds.Action, target.Kind);
        var chosenName = OfficialCardSourceIdentityGroups.KnownDisplayName(before.State.CardObjects[mulligan.HandObjectIds[0]].CardNo);
        Assert.NotNull(chosenName);
        Assert.Contains($"「{chosenName}」", session.ReadRewindTargets(actor).Targets[^1].Description);
        Assert.Equal(target.Step, played.Snapshots[opponent].LastRewindTargetStep);

        var request = await Request(session, opponent, "request", target.Step);
        Assert.Equal(new[] { CommandTypes.AcceptRewind, CommandTypes.RejectRewind },
            session.PromptFor(actor).RewindCandidates!.Select(candidate => candidate.Action));
        Assert.Equal(new RewindCandidateDto(CommandTypes.CancelRewind, request.RequestStep),
            Assert.Single(session.PromptFor(opponent).RewindCandidates!));
        var byRequester = await Send(session, opponent, "wrong-seat", new AcceptRewindCommand(request.RequestStep));
        Assert.Equal(ErrorCodes.PhaseNotAllowed, byRequester.ErrorCode);
        Assert.Equal(request, session.SnapshotFor(actor).RewindRequest);

        var answerPrompt = session.PromptFor(actor);
        var rewound = Accepted(await Send(session, actor, "agree", new AcceptRewindCommand(request.RequestStep), answerPrompt));
        Assert.Same(before.State, rewound.State);
        Assert.Equal(MatchStateHasher.Hash(before.State), MatchStateHasher.Hash(rewound.State));
        Assert.True(rewound.ServerTick > played.ServerTick);
        var rewindTargets = session.ReadRewindTargets(opponent).Targets;
        var publicEvent = Assert.Single(rewound.Events);
        Assert.Equal("MATCH_REWOUND", publicEvent.Kind);
        Assert.Null(rewound.Snapshots[opponent].RewindRequest);
        Assert.NotEqual(oldPrompt.PromptId, rewound.Prompts[actor].PromptId);
        var fresh = session.PromptFor(actor);
        var stale = await Send(session, actor, "stale", mulligan, oldPrompt);
        Assert.Equal(ErrorCodes.PromptExpired, stale.ErrorCode);
        var repeat = Accepted(await Send(session, actor, "new-mulligan", mulligan, fresh));
        Assert.Equal(MatchStateHasher.Hash(played.State), MatchStateHasher.Hash(repeat.State));
        Assert.Equal(played.State.PlayerZones[actor].Hand, repeat.State.PlayerZones[actor].Hand);
        Assert.Equal(played.State.PlayerZones[actor].MainDeck, repeat.State.PlayerZones[actor].MainDeck);

        var projected = JsonSerializer.Serialize(new { Targets = rewindTargets,
            Prompt = rewound.Prompts[opponent], View = rewound.Snapshots[opponent], Event = publicEvent }, Json);
        foreach (var id in before.State.PlayerZones[actor].Hand
            .Concat(before.State.PlayerZones[actor].MainDeck).Concat(before.State.PlayerZones[actor].RuneDeck))
            Assert.DoesNotContain(id, projected);
        Assert.DoesNotContain("rngCursor", projected);
        Assert.DoesNotContain("\"seed\":", projected);

        var oldAgreement = Accepted(await Send(session, actor, "agree",
            new AcceptRewindCommand(request.RequestStep), answerPrompt));
        Assert.True(oldAgreement.IsDuplicate);
        Assert.Equal(rewound.ServerTick, oldAgreement.ServerTick);
        Assert.Equal(repeat.ServerTick, session.SnapshotFor(actor).Tick);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RetryRebuildsBothSeatViewsFromTheOriginalStep(bool rewind)
    {
        var session = new MatchSession("retry-views", new CoreRuleEngine(), NoopMatchJournal.Instance,
            NoopMatchPlayerStore.Instance, Room with { RewindAllowed = rewind }, TimeProvider.System);
        var actor = (await OpenConstructed(session)).State.ActivePlayerId;
        Accepted(await Send(session, actor, "stop", new SetStopAtEveryWindowCommand(true)));
        var keep = new MulliganCommand([]);
        var first = Accepted(await Send(session, actor, "keep", keep));
        Assert.Equal(first with { IsDuplicate = true }, await Send(session, actor, "keep", keep));
        Assert.True(first.Prompts[actor].StopAtEveryWindow);
        Assert.NotNull(first.Snapshots[actor].Clock);
        Accepted(await Send(session, actor, "resume", new SetStopAtEveryWindowCommand(false)));
        var next = Accepted(await Send(session, Other(actor), "other-keep", keep));

        var retry = Accepted(await Send(session, actor, "keep", keep));
        Assert.True(retry.IsDuplicate);
        Assert.Equal(first.ServerTick, retry.ServerTick);
        Assert.Equal(next.ServerTick, session.SnapshotFor(actor).Tick);
        Assert.Equal(first.Snapshots.Count, retry.Snapshots.Count);
        Assert.Equal(first.Prompts.Count, retry.Prompts.Count);
        Assert.NotSame(first.Snapshots[actor], retry.Snapshots[actor]);
        Assert.NotSame(first.Prompts[actor], retry.Prompts[actor]);
        Assert.Equal(MatchStateHasher.HashValue(first.Snapshots), MatchStateHasher.HashValue(retry.Snapshots));
        Assert.Equal(MatchStateHasher.HashValue(first.Prompts), MatchStateHasher.HashValue(retry.Prompts));
        Assert.Equal(MatchStateHasher.HashValue(first.EventMessages), MatchStateHasher.HashValue(retry.EventMessages));
    }

    [Fact]
    public async Task OrdinarySettlementReusesPromptsBeforeApplyingTheRewindProjection()
    {
        var session = new MatchSession("rewind-prompt-cache", new CoreRuleEngine(), NoopMatchJournal.Instance,
            NoopMatchPlayerStore.Instance, Room);
        var before = await OpenConstructed(session);
        var actor = before.State.ActivePlayerId;
        var opponent = Other(actor);
        var played = Accepted(await Send(session, actor, "cache-mulligan",
            new MulliganCommand(before.State.PlayerZones[actor].Hand.Take(2).ToArray()), session.PromptFor(actor)));

        Assert.Equal(
            MatchStateHasher.HashValue(played.Prompts),
            MatchStateHasher.HashValue(new Dictionary<string, ActionPromptDto>
            {
                [actor] = session.PromptFor(actor),
                [opponent] = session.PromptFor(opponent)
            }));

        var nextPrompt = session.PromptFor(opponent);
        var next = Accepted(await Send(session, opponent, "cache-mulligan-next",
            new MulliganCommand(played.State.PlayerZones[opponent].Hand.Take(2).ToArray()), nextPrompt));
        Assert.Equal(MatchStateHasher.HashValue(next.Prompts),
            MatchStateHasher.HashValue(new Dictionary<string, ActionPromptDto>
            {
                [actor] = session.PromptFor(actor),
                [opponent] = session.PromptFor(opponent)
            }));
    }

    [Fact]
    public async Task RefusalWithdrawalAndAcceptedGameplayClearOnlyThePendingRequest()
    {
        var session = new MatchSession("rewind-refusal", new CoreRuleEngine(), NoopMatchJournal.Instance,
            NoopMatchPlayerStore.Instance, Room);
        var before = await OpenConstructed(session);
        var actor = before.State.ActivePlayerId;
        var opponent = Other(actor);
        var target = Assert.Single(session.ReadRewindTargets(actor).Targets).Step;

        var first = await Request(session, actor, "first", target);
        var second = await Send(session, opponent, "second-pending", new RequestRewindCommand(target));
        Assert.False(second.Accepted);
        Assert.Equal(first, session.SnapshotFor(actor).RewindRequest);
        var refused = Accepted(await Send(session, opponent, "refuse", new RejectRewindCommand(first.RequestStep)));
        Assert.Same(before.State, refused.State);
        Assert.Equal("REWIND_REJECTED", Assert.Single(refused.Events).Kind);
        Assert.Null(session.SnapshotFor(actor).RewindRequest);

        var withdrawn = await Request(session, opponent, "will-withdraw", target);
        var cancelled = Accepted(await Send(session, opponent, "withdraw", new CancelRewindCommand(withdrawn.RequestStep)));
        Assert.Same(before.State, cancelled.State);
        Assert.Equal("REWIND_CANCELLED", Assert.Single(cancelled.Events).Kind);
        Assert.Equal(target, Assert.Single(session.ReadRewindTargets(actor).Targets).Step);
        foreach (var controlStep in new[] { first.RequestStep, first.RequestStep + 1, withdrawn.RequestStep, withdrawn.RequestStep + 1 })
        {
            var excluded = await Send(session, actor, $"excluded-{controlStep}", new RequestRewindCommand(controlStep));
            Assert.False(excluded.Accepted);
            Assert.Equal(ErrorCodes.InvalidTarget, excluded.ErrorCode);
        }

        var pending = await Request(session, opponent, "request-again", target);
        var failed = await Send(session, opponent, "wrong-mulligan", new MulliganCommand([]));
        Assert.False(failed.Accepted);
        Assert.Equal(pending, session.SnapshotFor(actor).RewindRequest);
        Accepted(await Send(session, actor, "mulligan", new MulliganCommand([])));
        Assert.Null(session.SnapshotFor(actor).RewindRequest);
        var expired = await Send(session, actor, "late-agreement", new AcceptRewindCommand(pending.RequestStep));
        Assert.Equal(ErrorCodes.InvalidTarget, expired.ErrorCode);
    }

    [Fact]
    public async Task RewindRestoresAnOpenChainAndProjectsAHiddenStandbyCard()
    {
        const string faceDown = "P1-FACEDOWN-OGN-TEEMO-PURPLE";
        const string cardNo = "OGN·197/298";
        var session = new MatchSession("rewind-standby", new CoreRuleEngine(), NoopMatchJournal.Instance,
            NoopMatchPlayerStore.Instance, Room);
        await session.EnsurePlayerAsync("P1", default);
        await session.EnsurePlayerAsync("P2", default);
        var hidden = Accepted(await session.SeedScenarioAsync("P1", "seed", "standby-reaction", null, default));
        var reveal = new RevealCardCommand(faceDown, cardNo, [], "STANDBY_REACTION", ["STANDBY_REVEAL_0"], "STACK");
        var revealed = Accepted(await Send(session, "P1", "reveal", reveal));
        Assert.Single(revealed.Events, item => item.Kind == "CARD_PLAYED");
        var revealTarget = session.ReadRewindTargets("P2").Targets[^1];
        var revealedName = OfficialCardSourceIdentityGroups.KnownDisplayName(cardNo);
        Assert.NotNull(revealedName);
        Assert.Equal($"翻开待命牌「{revealedName}」", revealTarget.Description);
        var revealStep = revealTarget.Step;
        var open = Accepted(await Send(session, "P1", "pass-p1", new PassPriorityCommand()));
        Assert.NotEmpty(open.State.StackItems);
        Accepted(await Send(session, "P2", "pass-p2", new PassPriorityCommand()));
        var resolveStep = session.SnapshotFor("P1").LastRewindTargetStep!.Value;

        var chainRequest = await Request(session, "P1", "request-chain", resolveStep);
        var restored = Accepted(await Send(session, "P2", "accept-chain", new AcceptRewindCommand(chainRequest.RequestStep)));
        Assert.Equal(MatchStateHasher.Hash(open.State), MatchStateHasher.Hash(restored.State));
        Assert.Contains(CommandTypes.PassPriority, restored.Prompts["P2"].Actions);

        var hideRequest = await Request(session, "P2", "request-hidden", revealStep);
        var again = Accepted(await Send(session, "P1", "accept-hidden", new AcceptRewindCommand(hideRequest.RequestStep)));
        Assert.Equal(MatchStateHasher.Hash(hidden.State), MatchStateHasher.Hash(again.State));
        Assert.True(again.State.CardObjects[faceDown].IsFaceDown);
        var projected = JsonSerializer.Serialize(new { View = again.Snapshots["P2"], Prompt = again.Prompts["P2"], again.Events }, Json);
        Assert.DoesNotContain(faceDown, projected);
        Assert.DoesNotContain(JsonSerializer.Serialize(cardNo, Json), projected);
        var finished = Accepted(await Send(session, "P1", "finish-hidden", new SurrenderCommand()));
        var summary = Assert.Single(finished.Snapshots["P2"].GameSummaries!);
        Assert.Equal(0, summary.Players["P1"].CardsPlayed);
        Assert.Equal(1, summary.Players["P2"].CardsPlayed);
    }

    [Fact]
    public async Task RewindRestoresTheExactPaymentWindowAndLetsThePlayerPayAgain()
    {
        var session = new MatchSession("rewind-payment", new CoreRuleEngine(), NoopMatchJournal.Instance,
            NoopMatchPlayerStore.Instance, Room);
        await session.EnsurePlayerAsync("P1", default);
        await session.EnsurePlayerAsync("P2", default);
        Accepted(await session.SeedScenarioAsync("P1", "seed", "typed-power-payment", null, default));
        var result = Accepted(await Send(session, "P1", "play",
            new PlayCardCommand("P1-SPELL-BULLET-TIME", "OGN·268/298", [SelectedBattlefieldFixture.Field])));
        for (var pass = 0; pass < 2; pass++)
            result = Accepted(await Send(session, result.State.PriorityPlayerId!, $"pass-{pass}", new PassPriorityCommand()));
        var originalPrompt = session.PromptFor("P1");
        var candidate = Assert.Single(originalPrompt.Candidates!, item => item.Action == CommandTypes.PayCost);
        var payment = new PayCostCommand(Assert.IsType<string>(candidate.Metadata!["paymentId"]),
            Assert.IsType<string>(candidate.Metadata["paymentWindow"]), ["SPEND_POWER:red:2"]);
        var paid = Accepted(await Send(session, "P1", "pay", payment, originalPrompt));
        var target = session.SnapshotFor("P2").LastRewindTargetStep!.Value;
        var request = await Request(session, "P2", "request", target);
        var restored = Accepted(await Send(session, "P1", "accept", new AcceptRewindCommand(request.RequestStep)));
        Assert.Equal(MatchStateHasher.Hash(result.State), MatchStateHasher.Hash(restored.State));
        Assert.NotEqual(originalPrompt.PromptId, restored.Prompts["P1"].PromptId);
        var again = Accepted(await Send(session, "P1", "pay-again", payment, restored.Prompts["P1"]));
        Assert.Equal(MatchStateHasher.Hash(paid.State), MatchStateHasher.Hash(again.State));
    }

    [Fact]
    public async Task QuickMatchAndFinishedRoomsRejectRewind()
    {
        var registry = new InMemoryMatchSessionRegistry(new CoreRuleEngine(), NoopMatchJournal.Instance);
        var queue = new InMemoryMatchmakingQueue(registry, () => "RB-QUICK");
        await queue.EnqueueAsync("alice", "alice-connection", default);
        var matched = await queue.EnqueueAsync("bob", "bob-connection", default);
        var quick = await registry.GetOrCreatePlayerRoomAsync(matched.RoomId!, default);
        Accepted(await quick.ReadyAsync("alice", "ready", null, default));
        Accepted(await quick.ReadyAsync("bob", "ready", null, default));
        Assert.False(quick.SnapshotFor("alice").RewindAllowed);
        Assert.Empty(quick.ReadRewindTargets("alice").Targets);
        Assert.Equal(ErrorCodes.PhaseNotAllowed,
            (await Send(quick, "alice", "quick-rewind", new RequestRewindCommand(1))).ErrorCode);

        var manual = await registry.GetOrCreatePlayerRoomAsync("RB-MANUAL", default);
        await manual.EnsurePlayerAsync("alice", default);
        await manual.EnsurePlayerAsync("bob", default);
        Accepted(await manual.ReadyAsync("alice", "ready", null, default));
        Accepted(await manual.ReadyAsync("bob", "ready", null, default));
        Assert.True(manual.SnapshotFor("alice").RewindAllowed);
        var target = Assert.Single(manual.ReadRewindTargets("alice").Targets);
        var pending = await Request(manual, "alice", "request-finish", target.Step);
        var finished = Accepted(await Send(manual, "alice", "surrender", new SurrenderCommand()));
        Assert.NotNull(finished.State.WinnerPlayerId);
        Assert.Null(manual.SnapshotFor("alice").RewindRequest);
        Assert.Equal(ErrorCodes.MatchFinished,
            (await Send(manual, "bob", "late", new AcceptRewindCommand(pending.RequestStep))).ErrorCode);
        Assert.Equal(ErrorCodes.MatchFinished,
            (await Send(manual, "alice", "finished", new RequestRewindCommand(target.Step))).ErrorCode);
    }

    [Fact]
    public async Task RecoveryRestoresPendingRequestsAndBothBranchesWithoutRewritingTheJournal()
    {
        var engine = new CoreRuleEngine();
        var journal = new SealedSubmittedOpeningTests.Journal();
        var store = new PlayerStore();
        IMatchSession live = new MatchSession("rewind-recovery", engine, journal, store, Room);
        var before = await OpenConstructed(live);
        var actor = before.State.ActivePlayerId;
        var opponent = Other(actor);
        var beforeMulligan = new MulliganCommand(before.State.PlayerZones[actor].Hand.Take(2).ToArray());
        var played = Accepted(await Send(live, actor, "first-branch", beforeMulligan));
        var target = live.ReadRewindTargets(actor).Targets[^1];
        var request = await Request(live, opponent, "request", target.Step);
        var token = await live.EnsurePlayerAsync(actor, default);
        live = await Recover(journal, store, engine);
        Assert.Equal(request, live.SnapshotFor(actor).RewindRequest);
        Assert.Equal(token.PlayerId, (await live.ReconnectPlayerAsync(actor, token.ReconnectToken, default)).PlayerId);

        var original = journal.Entries.ToArray();
        var agreement = new AcceptRewindCommand(request.RequestStep);
        journal.FailNext = true;
        await Assert.ThrowsAsync<IOException>(() => Send(live, actor, "agree", agreement));
        Assert.Equal(request, live.SnapshotFor(actor).RewindRequest);
        Assert.Equal(original.Length, journal.Entries.Count);
        var rewound = Accepted(await Send(live, actor, "agree", agreement));
        var rewoundHistory = await live.ReadEventHistoryAsync(actor, 0, 100, default);
        var rewindMarker = rewoundHistory.Batches[^1];
        Assert.Equal("MATCH_REWOUND", Assert.Single(Assert.IsAssignableFrom<IReadOnlyList<GameEvent>>(rewindMarker.Payload)).Kind);
        Assert.DoesNotContain(target.Step, ActiveHistorySteps(rewoundHistory));
        Assert.Equal(MatchStateHasher.Hash(before.State), MatchStateHasher.Hash(rewound.State));
        Assert.Equal(original, journal.Entries.Take(original.Length));
        var visibleTargets = live.ReadRewindTargets(actor).Targets;
        Assert.Equal(3, visibleTargets.Count);
        Assert.DoesNotContain(visibleTargets, item => item.Step == request.RequestStep);
        var undo = visibleTargets[^1];
        Assert.Equal(RewindTargetKinds.UndoRewind, undo.Kind);
        Assert.Equal($"撤销回到第 {target.TurnNumber} 回合的回退", undo.Description);

        var restored = await Recover(journal, store, engine);
        foreach (var player in Players)
        {
            Assert.Equal(live.ReadRewindTargets(player).Targets, restored.ReadRewindTargets(player).Targets);
            Assert.Equal(MatchStateHasher.HashValue(live.SnapshotFor(player)),
                MatchStateHasher.HashValue(restored.SnapshotFor(player)));
            Assert.Equal(MatchStateHasher.HashValue(live.PromptFor(player)),
                MatchStateHasher.HashValue(restored.PromptFor(player)));
        }
        Assert.Equal(JsonSerializer.Serialize(rewoundHistory, Json),
            JsonSerializer.Serialize(await restored.ReadEventHistoryAsync(actor, 0, 100, default), Json));
        live = restored;
        Assert.Equal(visibleTargets.Count, live.SnapshotFor(actor).RewindTargetCount);
        Assert.Equal(undo.Step, live.SnapshotFor(actor).LastRewindTargetStep);
        var retry = Accepted(await Send(live, actor, "agree", agreement));
        Assert.True(retry.IsDuplicate);
        Assert.Equal(rewound.ServerTick, retry.ServerTick);
        Assert.Equal(MatchStateHasher.Hash(rewound.State), MatchStateHasher.Hash(retry.State));
        Assert.Equal("MATCH_REWOUND", Assert.Single(retry.Events).Kind);
        var alternative = Accepted(await Send(live, actor, "alternative", new MulliganCommand([])));
        Assert.NotEqual(MatchStateHasher.Hash(played.State), MatchStateHasher.Hash(alternative.State));
        live = await Recover(journal, store, engine);

        var revisit = await Request(live, opponent, "revisit", undo.Step);
        var returned = Accepted(await Send(live, actor, "return", new AcceptRewindCommand(revisit.RequestStep)));
        Assert.Equal(MatchStateHasher.Hash(played.State), MatchStateHasher.Hash(returned.State));
        var returnedHistory = await live.ReadEventHistoryAsync(actor, 0, 100, default);
        var activeSteps = ActiveHistorySteps(returnedHistory);
        Assert.Contains(target.Step, activeSteps);
        Assert.DoesNotContain(undo.Step, activeSteps);
        Assert.DoesNotContain(alternative.EventMessages[0].EventPosition!.Step, activeSteps);
        var cold = await Recover(journal, store, engine);
        Assert.Equal(JsonSerializer.Serialize(returnedHistory, Json),
            JsonSerializer.Serialize(await cold.ReadEventHistoryAsync(actor, 0, 100, default), Json));

        static IReadOnlyList<long> ActiveHistorySteps(EventHistoryPageDto history)
        {
            var byStep = history.Batches.Select(batch => batch.EventPosition!).ToDictionary(batch => batch.Step);
            var steps = new List<long>();
            for (var step = history.HeadStep; step != 0; step = byStep[step].PreviousStep)
                steps.Add(step);
            return steps;
        }
    }

    [Fact]
    public void StackTargetProjectionMarksDepartedTargetsAndHidesTheirReturnToHand()
    {
        var starfallState = new MatchState("target-validity", 1, 3, "P1",
            new Dictionary<string, string> { ["P1"] = "P1", ["P2"] = "P2" },
            status: MatchStatuses.InProgress,
            phase: MatchPhases.Main,
            timingState: TimingStates.SpellDuelOpen,
            playerZones: new Dictionary<string, PlayerZones>
            {
                ["P1"] = PlayerZones.Empty,
                ["P2"] = PlayerZones.Empty with { Battlefields = ["TARGET", "OTHER"] }
            },
            cardObjects: new Dictionary<string, CardObjectState>
            {
                ["SPELL"] = new("SPELL", cardNo: "OGN·029/298", ownerId: "P1", controllerId: "P1", tags: [CardObjectTags.SpellCard]),
                ["TARGET"] = new("TARGET", cardNo: "SFD·125/221", ownerId: "P2", controllerId: "P2", tags: [CardObjectTags.UnitCard]),
                ["OTHER"] = new("OTHER", cardNo: "SFD·125/221", ownerId: "P2", controllerId: "P2", tags: [CardObjectTags.UnitCard])
            },
            stackItems:
            [
                new StackItemState("STARFALL", "P1", "SPELL", "STARFALL_DAMAGE_3_TWICE", "OGN·029/298",
                    ["TARGET", "OTHER"], targetGenerations: new Dictionary<string, long>
                    {
                        ["TARGET"] = 0,
                        ["OTHER"] = 0
                    })
            ]);

        var originalView = StackView(ResolutionResult.BuildSnapshots(starfallState)["P1"]);
        Assert.Equal(["TARGET", "OTHER"], Assert.IsAssignableFrom<IReadOnlyList<string>>(originalView["targetObjectIds"]));
        Assert.Equal(new bool?[] { true, true }, Assert.IsAssignableFrom<IReadOnlyList<bool?>>(originalView["targetValidity"]));

        var returnedZones = starfallState.PlayerZones.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        returnedZones["P2"] = returnedZones["P2"] with
        {
            Battlefields = ["OTHER"],
            Hand = ["TARGET"]
        };
        var returnedCards = starfallState.CardObjects.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        returnedCards["TARGET"] = returnedCards["TARGET"] with { ObjectGeneration = 1 };
        var afterReturn = starfallState with { PlayerZones = returnedZones, CardObjects = returnedCards };

        var returnedView = StackView(ResolutionResult.BuildSnapshots(afterReturn)["P2"]);
        Assert.Equal(["TARGET", "OTHER"], Assert.IsAssignableFrom<IReadOnlyList<string>>(returnedView["targetObjectIds"]));
        Assert.Equal(new bool?[] { false, true }, Assert.IsAssignableFrom<IReadOnlyList<bool?>>(returnedView["targetValidity"]));
        var hiddenReturnedView = StackView(ResolutionResult.BuildSnapshots(afterReturn)["P1"]);
        Assert.Equal(["HIDDEN", "OTHER"], Assert.IsAssignableFrom<IReadOnlyList<string>>(hiddenReturnedView["targetObjectIds"]));
        Assert.Equal(new bool?[] { null, true }, Assert.IsAssignableFrom<IReadOnlyList<bool?>>(hiddenReturnedView["targetValidity"]));

        static IReadOnlyDictionary<string, object?> StackView(SnapshotDto snapshot)
            => Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(Assert.Single(snapshot.Stack));
    }

    [Fact]
    public async Task PreviouslyAcceptedRequestForAControlStepStillReplays()
    {
        var engine = new CoreRuleEngine();
        var journal = new SealedSubmittedOpeningTests.Journal();
        var store = new PlayerStore();
        var session = new MatchSession("rewind-legacy", engine, journal, store, Room);
        var before = await OpenConstructed(session);
        var actor = before.State.ActivePlayerId;
        var opponent = Other(actor);
        var target = Assert.Single(session.ReadRewindTargets(actor).Targets);
        var first = await Request(session, actor, "request", target.Step);
        Accepted(await Send(session, opponent, "reject", new RejectRewindCommand(first.RequestStep)));

        // Reproduce a request that was valid before control steps were removed from the menu.
        var legacy = Accepted(await session.SubmitAsync(actor, "legacy-request",
            new RequestRewindCommand(first.RequestStep), null, default, replayAcceptedCommand: true));
        var pending = Assert.IsType<RewindRequestDto>(legacy.Snapshots[opponent].RewindRequest);
        var recovered = await Recover(journal, store, engine);
        Assert.Equal(pending, recovered.SnapshotFor(opponent).RewindRequest);
        Assert.Equal(target, Assert.Single(recovered.ReadRewindTargets(opponent).Targets));
        var result = Accepted(await Send(recovered, opponent, "accept-legacy", new AcceptRewindCommand(pending.RequestStep)));
        Assert.Equal(MatchStateHasher.Hash(before.State), MatchStateHasher.Hash(result.State));
        await Recover(journal, store, engine);
    }

    [Fact]
    public async Task TargetDescriptionsShowPublicPlayAndHideInsightAndStandbyChoicesFromOpponent()
    {
        const string playCard = "UNL-063/219";
        var initial = OfficialInsightAndSpellLockTests.Position(playCard) with { SessionOptions = Room };
        var game = new MatchSession(initial, new CoreRuleEngine(), NoopMatchJournal.Instance);
        var play = Accepted(await Send(game, "P1", "play", OfficialInsightAndSpellLockTests.Play(playCard)));
        var publicName = OfficialCardSourceIdentityGroups.KnownDisplayName(playCard);
        Assert.NotNull(publicName);
        Assert.All(play.Snapshots.Keys, player => Assert.Equal($"打出「{publicName}」", game.ReadRewindTargets(player).Targets[^1].Description));

        var pass = Accepted(await Send(game, play.State.PriorityPlayerId!, "pass", new PassPriorityCommand()));
        var open = Accepted(await Send(game, pass.State.PriorityPlayerId!, "resolve", new PassPriorityCommand()));
        var choice = Assert.IsType<PendingCardChoiceState>(open.State.PendingCardChoice);
        var chosenId = Assert.Single(choice.LegalObjectIds);
        var privateName = OfficialCardSourceIdentityGroups.KnownDisplayName(open.State.CardObjects[chosenId].CardNo);
        Assert.NotNull(privateName);
        Accepted(await Send(game, "P1", "insight",
            new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, [chosenId])));
        Assert.Equal($"洞察回收「{privateName}」", game.ReadRewindTargets("P1").Targets[^1].Description);
        Assert.Equal("完成选牌", game.ReadRewindTargets("P2").Targets[^1].Description);

        const string standbyCard = "OGN·057/298";
        var standby = new MatchSession(StandbySourceRulesTests.Position(standbyCard) with { SessionOptions = Room },
            new CoreRuleEngine(), NoopMatchJournal.Instance);
        Accepted(await Send(standby, "P1", "hide", new HideCardCommand("SHADOW", standbyCard, "BATTLEFIELD:F", ["STANDBY_A"])));
        var hiddenName = OfficialCardSourceIdentityGroups.KnownDisplayName(standbyCard);
        Assert.NotNull(hiddenName);
        Assert.Equal($"设置待命牌「{hiddenName}」", standby.ReadRewindTargets("P1").Targets[^1].Description);
        Assert.Equal("设置待命牌", standby.ReadRewindTargets("P2").Targets[^1].Description);
    }

    [Fact]
    public async Task MovementAndActivationDescribeTheirPublicSources()
    {
        var moveState = OfficialInsightSourceTests.Diana() with { SessionOptions = Room };
        var moveGame = new MatchSession(moveState, new CoreRuleEngine(), NoopMatchJournal.Instance);
        var move = Accepted(await Send(moveGame, "P1", "move",
            new MoveUnitCommand("UNIT", Destination: "BATTLEFIELD:HILL", SourceObjectIds: ["UNIT"])));
        var unit = OfficialCardSourceIdentityGroups.KnownDisplayName(moveState.CardObjects["UNIT"].CardNo);
        var field = OfficialCardSourceIdentityGroups.KnownDisplayName(moveState.CardObjects["HILL"].CardNo);
        Assert.NotNull(unit);
        Assert.NotNull(field);
        Assert.All(move.Snapshots.Keys, player => Assert.Equal($"移动「{unit}」到「{field}」", moveGame.ReadRewindTargets(player).Targets[^1].Description));

        const string card = P4ActivatedAbilityCatalog.BlackMarketCardNo;
        var abilityGame = new MatchSession(RadGearTestPosition.Create(card) with { SessionOptions = Room },
            new CoreRuleEngine(), NoopMatchJournal.Instance);
        var activation = Accepted(await Send(abilityGame, "P1", "activate",
            new ActivateAbilityCommand("BF", P4ActivatedAbilityCatalog.BlackMarketAbilityId, [])));
        var source = OfficialCardSourceIdentityGroups.KnownDisplayName(card);
        Assert.NotNull(source);
        Assert.All(activation.Snapshots.Keys, player => Assert.Equal($"发动「{source}」的能力", abilityGame.ReadRewindTargets(player).Targets[^1].Description));
    }

    [Fact]
    public async Task BatchedRuneActionsDescribeThePublicCount()
    {
        var game = new MatchSession(RuneBatchTests.Position() with { SessionOptions = Room },
            new CoreRuleEngine(), NoopMatchJournal.Instance);
        var tap = Accepted(await Send(game, "P1", "tap", new TapRuneCommand("RED", ["RED", "BLUE"])));
        Assert.All(tap.Snapshots.Keys, player => Assert.Equal("横置 2 枚符文", Assert.Single(game.ReadRewindTargets(player).Targets).Description));
    }

    [Fact]
    public async Task BestOfThreeCannotTargetStepsFromAnEarlierGame()
    {
        var run = new SealedSubmittedOpeningTests.Run(bestOf: 3, rewindAllowed: true);
        await run.Join("alice");
        await run.Join("bob");
        await run.Choose();
        await SealedSubmittedOpeningTests.OpenCurrentGame(run, 3);
        var old = Assert.Single(run.Live.ReadRewindTargets("alice").Targets);
        Assert.Equal(1, old.GameNumber);
        var ask = new RequestRewindCommand(old.Step);
        var first = Accepted(await Send(run.Live, "alice", "game-one", ask));
        var request = first.Snapshots["alice"].RewindRequest!;
        Accepted(await Send(run.Live, "alice", "cancel-one", new CancelRewindCommand(request.RequestStep)));
        Accepted(await Send(run.Live, "alice", "end-one", new SurrenderCommand(), run.Live.PromptFor("alice")));
        Assert.Null(typeof(MatchSession).GetField("promptFreshnessCache", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(run.Live));
        Assert.Equal(ErrorCodes.MatchNotStarted,
            (await Send(run.Live, "alice", "between-games", new RequestRewindCommand(old.Step))).ErrorCode);
        await run.Choose();
        await SealedSubmittedOpeningTests.OpenCurrentGame(run, 3);
        var read = run.Live.ReadRewindTargets("alice");
        var current = Assert.Single(read.Targets);
        Assert.Equal(2, current.GameNumber);
        Assert.Equal(2, read.GameNumber);
        Assert.Equal(1, run.Live.SnapshotFor("alice").RewindTargetCount);
        Assert.Equal(current.Step, run.Live.SnapshotFor("alice").LastRewindTargetStep);
        var before = run.Journal.Entries[^2].AuthoritativeState;
        Assert.Equal(ErrorCodes.InvalidTarget,
            (await Send(run.Live, "alice", "cross-game", new RequestRewindCommand(old.Step))).ErrorCode);
        var pending = await Request(run.Live, "alice", "current-game", current.Step);
        var rewound = Accepted(await Send(run.Live, "bob", "agree-current", new AcceptRewindCommand(pending.RequestStep)));
        Assert.Equal(MatchStateHasher.Hash(before), MatchStateHasher.Hash(rewound.State));
        Assert.Equal(2, rewound.Snapshots["alice"].Series!.GameNumber);
        await run.Cold();
        var retry = Accepted(await Send(run.Live, "alice", "game-one", ask));
        Assert.True(retry.IsDuplicate);
        Assert.Equal(MatchStateHasher.HashValue(first.Snapshots), MatchStateHasher.HashValue(retry.Snapshots));
        Assert.Equal(MatchStateHasher.HashValue(first.Prompts), MatchStateHasher.HashValue(retry.Prompts));
    }

    [Fact]
    public async Task SpectatorFeedSharesProjectionAndReplacesBacklogWithoutWaitingForAReader()
    {
        var session = new MatchSession("live", new CoreRuleEngine(), NoopMatchJournal.Instance,
            NoopMatchPlayerStore.Instance, Room);
        var opening = await OpenConstructed(session);
        using var fast = session.CreateSpectatorFeed();
        using var slow = session.CreateSpectatorFeed();
        fast.Capture();
        slow.Capture();
        var player = opening.State.ActivePlayerId;
        Accepted(await Send(session, player, "keep", new MulliganCommand([])));
        var step = session.SnapshotFor(player).LastRewindTargetStep!.Value;
        Assert.True(fast.Updates.TryRead(out var first));
        Assert.False(first.Frame.IsValueCreated);
        Assert.True(slow.Updates.TryPeek(out var shared));
        Assert.Same(first.Frame, shared.Frame);
        Assert.Same(first.Frame.Value, shared.Frame.Value);

        // Let four more commits pass without draining the second reader.
        for (var i = 0; i < 2; i++)
        {
            var pending = await Request(session, player, "request-" + i, step);
            Accepted(await Send(session, player, "cancel-" + i, new CancelRewindCommand(pending.RequestStep)));
            Assert.True(fast.Updates.TryRead(out var requested));
            Assert.True(fast.Updates.TryRead(out var cancelled));
            Assert.False(requested.Reset || cancelled.Reset);
        }
        Assert.True(slow.Updates.TryRead(out var latest));
        Assert.True(latest.Reset);
        Assert.Equal(5, latest.Seq);
        Assert.Equal(session.SnapshotFor(player).Tick, latest.Frame.Value.Snapshot!.Tick);
        Assert.False(slow.Updates.TryRead(out _));
        slow.Dispose();
        var request = await Request(session, player, "next", step);
        Assert.True(slow.Updates.Completion.IsCompleted);
        var current = fast.Capture();
        Assert.Equal(6, current.Seq);
        Assert.Empty(current.Frame.Value.Events);
        Assert.False(fast.Updates.TryRead(out _));
        Accepted(await Send(session, player, "drop", new CancelRewindCommand(request.RequestStep)));
        Assert.True(fast.Updates.TryRead(out var final));
        Assert.Equal(7, final.Seq);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RewindRestoresTheSelectedTurnsDrawsAndChampionPlay(bool beforePlay)
    {
        var journal = new SealedSubmittedOpeningTests.Journal();
        var players = new PlayerStore();
        var engine = new CoreRuleEngine();
        IMatchSession room = new MatchSession("rewind-turn-history", engine, journal, players, Room);
        var actor = (await OpenConstructed(room, "lillia-lowcurve")).State.ActivePlayerId;
        var other = Other(actor);
        async Task<ResolutionResult> Act(string player, string id, GameCommand command)
            => Accepted(await Send(room, player, id, command, room.PromptFor(player)));

        await Act(actor, "keep", new MulliganCommand([]));
        await Act(other, "keep", new MulliganCommand([]));
        await Act(actor, "end-first", new EndTurnCommand());
        var opening = (await Act(other, "end-other", new EndTurnCommand())).State;
        var id = Assert.Single(opening.PlayerZones[actor].ChampionZone);
        var costs = opening.PlayerZones[actor].Base.Where(i => opening.CardObjects[i].Tags.Contains(CardObjectTags.RuneCard)
            && !opening.CardObjects[i].IsExhausted).Take(3).Select(i => $"TAP_RUNE:{i}").ToArray();
        var play = new PlayCardCommand(id, "UNL-082/219", [], Destination: "BASE", OptionalCosts: costs);
        var played = await Act(actor, "champion", play);
        Assert.Equal(id, Assert.Single(played.State.CardPlays.Resolved).Source.ObjectId);
        var ended = await Act(actor, "end", new EndTurnCommand());
        Assert.Empty(ended.State.CardPlays.Resolved);
        Assert.Equal(1, ended.State.DrawLedger.Counts[other]);

        var target = (beforePlay ? played : ended).Snapshots[actor].LastRewindTargetStep!.Value;
        var request = await Request(room, other, "request", target);
        room = await Recover(journal, players, engine);
        var restored = (await Act(actor, "yes", new AcceptRewindCommand(request.RequestStep))).State;
        Assert.Equal(opening.TurnNumber, restored.TurnNumber);
        Assert.Equal(1, restored.DrawLedger.Counts[actor]);
        Assert.Equal(0, restored.DrawLedger.Counts.GetValueOrDefault(other));
        Assert.Equal(beforePlay ? 0 : 1, restored.CardPlays.Finalized.Count);
        Assert.Equal(beforePlay ? 0 : 1, restored.CardPlays.Resolved.Count);
        room = await Recover(journal, players, engine);
        var resumed = beforePlay ? (await Act(actor, "play-again", play)).State : restored;
        Assert.Equal(id, Assert.Single(resumed.CardPlays.Resolved).Source.ObjectId);
        var next = await Act(actor, "end-again", new EndTurnCommand());
        Assert.Empty(next.State.CardPlays.Finalized);
        Assert.Empty(next.State.CardPlays.Resolved);
        Assert.Equal(1, next.State.DrawLedger.Counts[other]);
        await Recover(journal, players, engine);
    }

    private static async Task<ResolutionResult> OpenConstructed(IMatchSession session, string? deckId = null)
    {
        var catalog = await OfficialCardCatalog.LoadDefaultAsync();
        var decks = PreconstructedDeckCatalog.Build(catalog);
        var deck = (deckId is null ? decks.First() : decks.Single(d => d.Id == deckId)).Decklist;
        foreach (var player in Players)
        {
            await session.EnsurePlayerAsync(player, default);
            Accepted(await session.SubmitDeckAsync(player, "deck",
                new SubmitDeckCommand(deck.LegendCardNo, deck.ChampionCardNo, deck.MainDeck, deck.RuneDeck, deck.Battlefields),
                null, default));
        }
        Accepted(await session.ReadyAsync("alice", "ready", null, default));
        return Accepted(await session.ReadyAsync("bob", "ready", null, default));
    }

    private static string Other(string player) => Players.Single(id => id != player);

    private static ResolutionResult Accepted(ResolutionResult result)
    {
        Assert.True(result.Accepted, result.ErrorMessage);
        return result;
    }

    private static async Task<RewindRequestDto> Request(IMatchSession match, string actor, string id, long step)
        => Accepted(await Send(match, actor, id, new RequestRewindCommand(step), match.PromptFor(actor)))
            .Snapshots[actor].RewindRequest!;

    private static async Task<ResolutionResult> Send(IMatchSession match, string actor, string id, GameCommand command,
        ActionPromptDto? prompt = null)
    {
        JsonElement? raw = null;
        if (prompt is not null)
        {
            var node = JsonSerializer.SerializeToNode(command, command.GetType(), Json)!.AsObject();
            node["promptId"] = prompt.PromptId;
            node["snapshotTick"] = prompt.SnapshotTick;
            raw = JsonSerializer.SerializeToElement(node, Json);
        }
        return await match.SubmitAsync(actor, id, command, raw, default);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AssemblyCancellationSurvivesAWithdrawnOrRejectedRewind(bool opponentAnswers)
    {
        var initial = RadGearTestPosition.Put(RadGearTestPosition.Create(), "BLADE", "SFD·178/221", "P1", "BASE");
        initial = RadGearTestPosition.Put(initial, "RUNE", "UNL-R01", "P1", "BASE");
        initial = RadGearTestPosition.Put(initial, "MORDE", "RAD·020/167", "P1", "BASE") with { SessionOptions = Room };
        var journal = new SealedSubmittedOpeningTests.Journal();
        var engine = new CoreRuleEngine();
        var players = new PlayerStore();
        IMatchSession room = new MatchSession(initial, engine, journal, players);
        async Task<ResolutionResult> Step(string player, string id, GameCommand command)
        {
            var result = Accepted(await Send(room, player, id, command, room.PromptFor(player)));
            room = await Recover(journal, players, engine, initial);
            var count = journal.Entries.Count;
            var duplicate = Accepted(await room.SubmitAsync(player, id, command, journal.Entries.Last().RawCommand, default));
            Assert.Equal(count, journal.Entries.Count);
            Assert.Equal(MatchStateHasher.Hash(result.State), MatchStateHasher.Hash(duplicate.State));
            return result;
        }

        async Task RewindTap(string phase)
        {
            await Step("P1", phase + "-tap", new TapRuneCommand("RUNE"));
            await Step("P1", phase + "-request", new RequestRewindCommand(room.SnapshotFor("P1").LastRewindTargetStep!.Value));
            var accepted = await Step("P2", phase + "-accept",
                new AcceptRewindCommand(room.SnapshotFor("P2").RewindRequest!.RequestStep));
            Assert.Equal(MatchStateHasher.Hash(initial with { Tick = accepted.State.Tick }), MatchStateHasher.Hash(accepted.State));
        }

        if (opponentAnswers) await RewindTap("before");
        var waiting = await Step("P1", "assemble", new AssembleEquipmentCommand("BLADE", "ALLY",
            ["ASSEMBLE_YELLOW", "DESTROY_FRIENDLY_UNIT:MORDE"]));
        var choice = Assert.IsType<RuleChoiceContinuation>(waiting.State.PendingRuleChoice).Request;
        await Step("P1", "request", new RequestRewindCommand(room.SnapshotFor("P1").LastRewindTargetStep!.Value));
        var request = room.SnapshotFor("P1").RewindRequest!.RequestStep;
        if (opponentAnswers) await Step("P2", "reject", new RejectRewindCommand(request));
        else await Step("P1", "cancel", new CancelRewindCommand(request));
        var done = await Step("P1", "sacrifice", new PayCostCommand(choice.Id, "RULE_REPLACEMENT", ["SACRIFICE_RECALL:MORDE:ALLY"]));
        Assert.Equal("ASSEMBLY_CANCELLED", Assert.Single(done.Events).Kind);
        Assert.Null(done.State.PendingRuleChoice);
        Assert.Equal(MatchStateHasher.Hash(initial with { Tick = done.State.Tick }), MatchStateHasher.Hash(done.State));
        if (opponentAnswers) await RewindTap("after");
    }

    private static async Task<IMatchSession> Recover(SealedSubmittedOpeningTests.Journal journal,
        PlayerStore players, IRuleEngine engine, MatchState? position = null)
    {
        var last = journal.Entries.Last(entry => entry.CommandType != CommandTypes.SetStopAtEveryWindow);
        var entries = journal.Entries;
        var commands = entries.Select(entry => new RecoveredCommand(entry.PlayerId, entry.ClientIntentId,
            entry.CommandType, entry.RawCommand, entry.StartedTick, entry.CompletedTick, entry.StartedEventSequence,
            entry.CompletedEventSequence, entry.Accepted, entry.ErrorMessage)
            { TypedCommand = entry.TypedCommand, ErrorCode = entry.ErrorCode }).ToArray();
        var events = entries.SelectMany(entry => entry.Events.Select((item, index) => new RecoveredEvent(
            entry.StartedEventSequence + index + 1, entry.CompletedTick, index, item))).ToArray();
        var views = last.Snapshots.ToDictionary(pair => pair.Key, pair => new RecoveredPlayerView(pair.Key,
            last.CompletedTick, last.CompletedEventSequence, pair.Value, last.CompletedTick, last.CompletedEventSequence,
            last.Prompts[pair.Key]));
        var initial = position ?? (MatchState.Create(last.RoomId) with { Seed = last.OpeningSeed, SessionOptions = Room });
        var payload = JsonSerializer.Serialize(new MatchRecoveryFrame(last.RoomId, last.CompletedTick,
            last.CompletedEventSequence, commands, events, views, [], last.AuthoritativeState, initial,
            MatchReplayRedactor.BuildSpectatorFrame(last.RoomId, last.CompletedTick, last.CompletedEventSequence,
                events.Select(record => record.Event).ToArray(), last.AuthoritativeState)) { OpeningSeed = last.OpeningSeed }, Json);
        var frame = JsonSerializer.Deserialize<MatchRecoveryFrame>(payload, Json)!;
        var replay = await MatchActionLogReplayer.VerifyFinalStateAsync(frame.ReplayInitialState!, frame.Commands,
            frame.AuthoritativeState!, engine, default, frame.Events);
        Assert.True(replay.IsMatch, string.Join("\n", replay.Errors));
        if (position is not null)
        {
            Assert.Empty(MatchRecoveryValidator.Validate(frame.RoomId, frame.LastEventSequence, frame.Commands, frame.Events,
                frame.PlayerViews, frame.AuthoritativeState, frame.CurrentTick));
            return MatchSession.Restore(frame, engine, journal, players);
        }
        return await new InMemoryMatchSessionRegistry(engine, journal, new RecoveryStore(frame), players)
            .GetOrCreateAsync(last.RoomId, default);
    }

    private sealed class RecoveryStore(MatchRecoveryFrame frame) : IMatchRecoveryStore
    {
        public ValueTask<MatchRecoveryFrame?> LoadAsync(string roomId, CancellationToken cancellationToken)
            => ValueTask.FromResult<MatchRecoveryFrame?>(frame);
    }

    private sealed class PlayerStore : IMatchPlayerStore
    {
        private readonly Dictionary<(string Room, string Player), string> hashes = [];
        public ValueTask SavePlayerSessionAsync(string roomId, string playerId, string seat, string reconnectTokenHash,
            CancellationToken cancellationToken, long openingSeed = 0)
        {
            hashes[(roomId, playerId)] = reconnectTokenHash;
            return ValueTask.CompletedTask;
        }
        public async ValueTask CommitRoomSeatAsync(MatchJournalEntry entry, string reconnectTokenHash, IMatchJournal journal,
            CancellationToken cancellationToken)
        {
            await journal.RecordAsync(entry, cancellationToken);
            await SavePlayerSessionAsync(entry.RoomId, entry.PlayerId, entry.AuthoritativeState.Seats[entry.PlayerId],
                reconnectTokenHash, cancellationToken);
        }
        public ValueTask<bool> HasReconnectTokenHashAsync(string roomId, string playerId, string reconnectTokenHash,
            CancellationToken cancellationToken)
            => ValueTask.FromResult(hashes.GetValueOrDefault((roomId, playerId)) == reconnectTokenHash);
    }
}
