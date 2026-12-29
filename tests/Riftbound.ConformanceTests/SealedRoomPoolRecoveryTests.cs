using System.Text.Json;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Riftbound.Persistence;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed class SealedRoomPoolRecoveryTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [Theory]
    [InlineData("single")]
    [InlineData("mixed")]
    [InlineData("draft")]
    public async Task VersionlessOpeningKeepsTheOriginalDealAcrossSeatsReplayAndNewRooms(string kind)
    {
        // Only the authoritative checkpoint after both seats from eb3e11e51, seed 424242.
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", $"sealed-v1-{kind}.json");
        var (state, error) = PostgresDevelopmentMatchStore.ReadSnapshot(await File.ReadAllTextAsync(path), validateForResume: true);
        Assert.Null(error);
        var saved = Assert.IsType<MatchState>(state);
        var source = new DevelopmentMatchCandidate(saved.RoomId, saved.Status, DateTimeOffset.UnixEpoch, saved,
            saved.Seats.Select(seat => new DevelopmentMatchPlayer(seat.Key, seat.Value)).ToArray(), error);
        var options = saved.SessionOptions!;
        Assert.Null(options.SealedConfigurationVersion);
        Assert.False(JsonSerializer.SerializeToElement(options, Json).TryGetProperty("sealedConfigurationVersion", out _));
        var requested = MatchSessionOptions.ForSealed(options.SealedSetCode, options.SealedPacks,
            options.SealedBestOf, saved.Draft is not null, options.DraftSets);
        Assert.Equal(2, requested.SealedConfigurationVersion);

        var engine = new CoreRuleEngine();
        var journal = new Journal();
        var players = new PlayerStore();
        var opening = MatchState.Create(saved.RoomId) with { Seed = saved.Seed, SessionOptions = options };
        var first = new MatchSession(opening, engine, journal, players);
        await first.EnsurePlayerAsync("alice", default);
        var cold = MatchSession.Restore(RoundTrip(Frame(journal.Entries)), engine, journal, players);
        Assert.True(cold.MatchesDraftRules(requested));
        await cold.EnsurePlayerAsync("bob", default);
        var frame = RoundTrip(Frame(journal.Entries));
        Assert.Empty(Validate(frame));
        Assert.Empty(await MatchActionLogReplayer.ValidateRecoveryFrameAsync(frame, engine, default));
        // The resume path renews the assembly identity. All other fields, including each foil and slot, must agree.
        var expected = Assert.IsType<MatchState>(ResumedMatchState.In(saved.RoomId, saved));
        Assert.Equal(MatchStateHasher.Hash(expected), MatchStateHasher.Hash(frame.AuthoritativeState!));
        cold = MatchSession.Restore(frame, engine, journal, players);

        var baseline = Assert.IsType<MatchState>(ResumedMatchState.In("RESUMED-V1", saved));
        var registry = new InMemoryMatchSessionRegistry(engine, NoopMatchJournal.Instance);
        var resumed = await registry.CreateDevelopmentResumeAsync(baseline.RoomId, baseline, default);
        foreach (var player in new[] { "alice", "bob" })
        {
            await resumed.EnsurePlayerAsync(player, default);
            Assert.Equal(MatchStateHasher.HashValue(cold.SnapshotFor(player)), MatchStateHasher.HashValue(resumed.SnapshotFor(player)));
        }

        if (saved.Draft is not null)
        {
            // A draft resumes with its original hands. Picks cannot be reused as ordinary sealed pools.
            Assert.False(source.HasReusableSealedPools());
            for (var i = 0; i < 104; i++)
            {
                var (player, raw) = TwoPlayerDraftSessionTests.NextPick(cold);
                var result = await cold.SubmitAsync(player, $"pick-{i}", GameCommandJsonMapper.Map(raw), raw, default);
                Assert.True(result.Accepted, result.ErrorMessage);
            }
            var completed = RoundTrip(Frame(journal.Entries));
            Assert.All(completed.AuthoritativeState!.PlayerSealedPools!.Values, pool => Assert.Equal(1, pool.ConfigurationVersion));
            Assert.Empty(Validate(completed));
            Assert.Empty(await MatchActionLogReplayer.ValidateRecoveryFrameAsync(completed, engine, default));
            return;
        }

        var reuse = MatchSessionOptions.ForSealed(options.SealedSetCode, options.SealedPacks,
            options.SealedBestOf, false, poolOverrides: source.ReusableSealedPools());
        Assert.Equal(1, reuse.SealedConfigurationVersion);
        var other = new Journal();
        var newRoom = new MatchSession("SAME-POOLS", engine, other, players, reuse);
        await newRoom.EnsurePlayerAsync("bob", default);
        await newRoom.EnsurePlayerAsync("alice", default);
        var reused = RoundTrip(Frame(other.Entries));
        Assert.Equal(MatchStateHasher.HashValue(saved.PlayerSealedPools),
            MatchStateHasher.HashValue(reused.AuthoritativeState!.PlayerSealedPools));
        Assert.Empty(Validate(reused));
        Assert.Empty(await MatchActionLogReplayer.ValidateRecoveryFrameAsync(reused, engine, default));
    }

    [Fact]
    public async Task UnsupportedOrMismatchedVersionsDoNotFallBackToTheCurrentDeal()
    {
        var journal = new Journal();
        await Session(journal).EnsurePlayerAsync("alice", default);
        var state = Assert.Single(journal.Entries).AuthoritativeState;
        var options = state.SessionOptions!;
        Assert.NotNull(SealedRoomPools.OptionError(options with { SealedConfigurationVersion = 99 }));
        Assert.NotEmpty(SealedRoomPools.Validate(state with
        {
            SessionOptions = options with { SealedConfigurationVersion = null }
        }));
    }

    [Theory]
    [InlineData(null, 1, false)]
    [InlineData(null, 1, true)]
    [InlineData("OGN", 1, false)]
    [InlineData("OGN", 1, true)]
    [InlineData("SFD", 3, false)]
    [InlineData("SFD", 3, true)]
    public async Task ColdReconnectAfterJsonObjectKeyReorderingPreservesSeatSnapshots(
        string? setCode, int bestOf, bool bobSeatsFirst)
    {
        var engine = new CoreRuleEngine();
        var journal = new Journal();
        var players = new PlayerStore();
        var options = setCode is null ? new MatchSessionOptions(false, OfficialDeckFormat.ChinaStandard20260724)
            : MatchSessionOptions.ForSealed(setCode, bestOf);
        var live = new MatchSession("reordered-seat-snapshots", engine, journal, players, options);
        var firstId = bobSeatsFirst ? "bob" : "alice";
        var secondId = bobSeatsFirst ? "alice" : "bob";
        var first = await live.EnsurePlayerAsync(firstId, default);
        live = MatchSession.Restore(RoundTripWithReorderedObjectKeys(Frame(journal.Entries)), engine, journal, players);
        await live.ReconnectPlayerAsync(firstId, first.ReconnectToken, default);
        var second = await live.EnsurePlayerAsync(secondId, default);

        var original = Frame(journal.Entries);
        var frame = RoundTripWithReorderedObjectKeys(original);
        // PostgreSQL JSONB may enumerate "bob" before "alice", independently of their seats.
        Assert.Equal(["bob", "alice"], frame.AuthoritativeState!.Seats.Keys);
        Assert.Equal(MatchStateHasher.Hash(original.AuthoritativeState!), MatchStateHasher.Hash(frame.AuthoritativeState));
        Assert.Empty(Validate(frame));
        Assert.Empty(await MatchActionLogReplayer.ValidateRecoveryFrameAsync(frame, engine, default));

        var cold = MatchSession.Restore(frame, engine, NoopMatchJournal.Instance, players);
        await cold.ReconnectPlayerAsync(secondId, second.ReconnectToken, default);
        Assert.Equal([firstId, secondId], ResolutionResult.BuildSnapshots(frame.AuthoritativeState).Keys);
        foreach (var player in new[] { firstId, secondId })
        {
            Assert.Equal(JsonSerializer.Serialize(live.SnapshotFor(player), Json),
                JsonSerializer.Serialize(cold.SnapshotFor(player), Json));
            Assert.Equal(JsonSerializer.Serialize(live.PromptFor(player), Json),
                JsonSerializer.Serialize(cold.PromptFor(player), Json));
            Assert.Equal([firstId, secondId], cold.SnapshotFor(player).Players.Keys);
        }
        Assert.Equal(JsonSerializer.Serialize(ResolutionResult.BuildSpectatorSnapshot(original.AuthoritativeState!), Json),
            JsonSerializer.Serialize(ResolutionResult.BuildSpectatorSnapshot(frame.AuthoritativeState), Json));
    }

    [Theory]
    [InlineData("OGN", 1)]
    [InlineData("SFD", 3)]
    public async Task RealSeatJournalReplaysPrivatePoolsFromTheOriginalEmptyRoom(string setCode, int bestOf)
    {
        var journal = new Journal();
        var players = new PlayerStore();
        var live = new MatchSession("sealed-private-pools", new CoreRuleEngine(), journal, players,
            MatchSessionOptions.ForSealed(setCode, bestOf));
        var alice = await live.EnsurePlayerAsync("alice", default);
        var first = journal.Entries[0].AuthoritativeState.PlayerSealedPools!["alice"];
        await live.EnsurePlayerAsync("bob", default);
        var frame = RoundTrip(Frame(journal.Entries));
        Assert.Empty(frame.ReplayInitialState!.Seats);
        Assert.Null(frame.ReplayInitialState.PlayerSealedPools);
        Assert.Equal(2, frame.Commands.Count);
        Assert.True(frame.IsConsistent, string.Join("; ", frame.ValidationErrors));
        Assert.Empty(await MatchActionLogReplayer.ValidateRecoveryFrameAsync(frame, new CoreRuleEngine(), default));
        var pools = frame.AuthoritativeState!.PlayerSealedPools!;
        Assert.Equal(JsonSerializer.Serialize(first, Json), JsonSerializer.Serialize(pools["alice"], Json));
        Assert.NotEqual(pools["alice"].Seed, pools["bob"].Seed);
        Assert.NotEqual(JsonSerializer.Serialize(pools["alice"].Packs, Json), JsonSerializer.Serialize(pools["bob"].Packs, Json));
        Assert.All(pools.Values, pool =>
        {
            Assert.Equal(6, pool.Packs.Count);
            Assert.Equal(78, pool.Pool.Values.Sum());
            Assert.Equal(2, pool.ConfigurationVersion);
            Assert.Equal(SealedSetCatalog.Sha256, pool.ConfigurationSha256);
        });
        var cold = MatchSession.Restore(frame, new CoreRuleEngine(), NoopMatchJournal.Instance, players);
        await cold.ReconnectPlayerAsync("alice", alice.ReconnectToken, default);
        Assert.Equal(JsonSerializer.Serialize(live.SnapshotFor("alice"), Json), JsonSerializer.Serialize(cold.SnapshotFor("alice"), Json));
        Assert.Equal(JsonSerializer.Serialize(live.SnapshotFor("bob"), Json), JsonSerializer.Serialize(cold.SnapshotFor("bob"), Json));
        var restored = await new InMemoryMatchSessionRegistry(new CoreRuleEngine(), NoopMatchJournal.Instance, new RecoveryStore(frame))
            .GetOrCreateAsync(frame.RoomId, MatchSessionOptions.Default, default);
        Assert.Equal(JsonSerializer.Serialize(live.SnapshotFor("alice"), Json), JsonSerializer.Serialize(restored.SnapshotFor("alice"), Json));
    }

    [Fact]
    public async Task ReusedPoolsAcceptTheOriginalDecksAndReplayAnIndependentlyShuffledOpening()
    {
        var engine = new CoreRuleEngine();
        var originalJournal = new Journal();
        var options = MatchSessionOptions.ForSealed("OGN");
        var original = Create("sealed-original", 424242, options, originalJournal);
        await original.EnsurePlayerAsync("alice", default);
        await original.EnsurePlayerAsync("bob", default);
        var pools = originalJournal.Entries[^1].AuthoritativeState.PlayerSealedPools!;
        var decks = new Dictionary<string, OfficialDecklist>(StringComparer.Ordinal);
        foreach (var (player, pool) in pools)
            decks[player] = await SealedSubmittedOpeningTests.Deck(pool, withLegend: false, withChampion: false);
        var originalOpening = await Open(original);

        var newJournal = new Journal();
        var players = new PlayerStore();
        var live = Create("sealed-reused", 434343, options with { SealedPoolOverridesByPlayer = pools }, newJournal, players);
        await live.EnsurePlayerAsync("bob", default);
        var alice = await live.EnsurePlayerAsync("alice", default);
        var newOpening = await Open(live);
        Assert.Contains(decks.Keys, player => !OpeningOrder(originalOpening, player).SequenceEqual(OpeningOrder(newOpening, player)));
        foreach (var player in decks.Keys)
            Assert.Equal(JsonSerializer.Serialize(original.SnapshotFor(player).SealedPool, Json),
                JsonSerializer.Serialize(live.SnapshotFor(player).SealedPool, Json));

        var frame = RoundTripWithReorderedObjectKeys(Frame(newJournal.Entries));
        Assert.Empty(Validate(frame));
        Assert.Empty(await MatchActionLogReplayer.ValidateRecoveryFrameAsync(frame, engine, default));
        var cold = MatchSession.Restore(frame, engine, NoopMatchJournal.Instance, players);
        await cold.ReconnectPlayerAsync("alice", alice.ReconnectToken, default);
        Assert.Null(ResolutionResult.BuildSpectatorSnapshot(frame.AuthoritativeState!).SealedPool);
        foreach (var player in decks.Keys)
            Assert.Equal(JsonSerializer.Serialize(live.SnapshotFor(player), Json), JsonSerializer.Serialize(cold.SnapshotFor(player), Json));

        MatchSession Create(string room, long seed, MatchSessionOptions configuration, Journal journal, IMatchPlayerStore? store = null) =>
            new(MatchState.Create(room) with { Seed = seed, SessionOptions = configuration }, engine, journal,
                store ?? NoopMatchPlayerStore.Instance);

        async Task<MatchState> Open(MatchSession session)
        {
            var chooser = session.SnapshotFor("alice").Series!.PlayOrderChooserPlayerId!;
            var order = new ChoosePlayOrderCommand(true);
            Assert.True((await session.SubmitAsync(chooser, "order", order, Raw(order), default)).Accepted);
            foreach (var (player, deck) in decks)
            {
                var submission = new SubmitDeckCommand(deck.LegendCardNo, deck.ChampionCardNo,
                    deck.MainDeck, deck.RuneDeck, deck.Battlefields);
                var submitted = await session.SubmitDeckAsync(player, "deck", submission, Raw(submission), default);
                Assert.True(submitted.Accepted, submitted.ErrorMessage);
            }
            var ready = new ReadyCommand();
            Assert.True((await session.ReadyAsync("alice", "ready", Raw(ready), default)).Accepted);
            var started = await session.ReadyAsync("bob", "ready", Raw(ready), default);
            Assert.True(started.Accepted, started.ErrorMessage);
            Assert.Equal(MatchPhases.Mulligan, started.State.Phase);
            return started.State;
        }

        static IEnumerable<string> OpeningOrder(MatchState state, string player)
        {
            var zones = state.PlayerZones[player];
            return zones.Hand.Concat(zones.MainDeck).Select(id => state.CardObjects[id].CardNo!);
        }

        static JsonElement Raw(GameCommand command) => JsonSerializer.SerializeToElement(command, command.GetType(), Json);
    }

    [Fact]
    public async Task MixedPackPoolsRetainOrderAndCardCountsAcrossColdRecoveryAndReplay()
    {
        var choices = new[] { new SealedPackChoiceDto("OGN", 3), new SealedPackChoiceDto("SFD", 3) };
        var options = MatchSessionOptions.ForSealed(choices);
        var journal = new Journal();
        var players = new PlayerStore();
        var live = new MatchSession("mixed-sealed-pools", new CoreRuleEngine(), journal, players, options);
        var alice = await live.EnsurePlayerAsync("alice", default);
        await live.EnsurePlayerAsync("bob", default);
        var frame = RoundTripWithReorderedObjectKeys(Frame(journal.Entries));

        Assert.True(frame.IsConsistent, string.Join("; ", frame.ValidationErrors));
        Assert.Empty(await MatchActionLogReplayer.ValidateRecoveryFrameAsync(frame, new CoreRuleEngine(), default));
        Assert.Equal(options, frame.ReplayInitialState!.SessionOptions);
        foreach (var pool in frame.AuthoritativeState!.PlayerSealedPools!.Values)
        {
            Assert.Equal(string.Empty, pool.SetCode);
            Assert.Equal(78, pool.Pool.Values.Sum());
            Assert.Equal(["OGN", "OGN", "OGN", "SFD", "SFD", "SFD"], pool.Packs.Select(pack => pack.SetCode));
            Assert.All(pool.Packs, pack => Assert.All(pack.Cards,
                card => Assert.StartsWith(pack.SetCode + "·", card.CardNo)));
            Assert.Equal(pool.Pool.OrderBy(entry => entry.Key), pool.Packs.SelectMany(pack => pack.PoolCardNos)
                .GroupBy(cardNo => cardNo, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal)
                .OrderBy(entry => entry.Key, StringComparer.Ordinal));
        }
        Assert.NotEqual(frame.AuthoritativeState.PlayerSealedPools["alice"].Seed,
            frame.AuthoritativeState.PlayerSealedPools["bob"].Seed);
        Assert.Equal(choices, live.SnapshotFor("alice").SealedPacks);
        Assert.Equal(string.Empty, live.SnapshotFor("alice").SealedPool!.SetCode);
        foreach (var player in new[] { "alice", "bob" })
        {
            var other = player == "alice" ? "bob" : "alice";
            var ownPool = live.SnapshotFor(player).SealedPool;
            Assert.Equal(JsonSerializer.Serialize(SealedRoomPools.ViewFor(frame.AuthoritativeState, player), Json),
                JsonSerializer.Serialize(ownPool, Json));
            Assert.NotEqual(JsonSerializer.Serialize(SealedRoomPools.ViewFor(frame.AuthoritativeState, other), Json),
                JsonSerializer.Serialize(ownPool, Json));
        }
        Assert.Null(ResolutionResult.BuildSpectatorSnapshot(frame.AuthoritativeState).SealedPool);

        var cold = MatchSession.Restore(frame, new CoreRuleEngine(), NoopMatchJournal.Instance, players);
        await cold.ReconnectPlayerAsync("alice", alice.ReconnectToken, default);
        foreach (var player in new[] { "alice", "bob" })
            Assert.Equal(JsonSerializer.Serialize(live.SnapshotFor(player), Json),
                JsonSerializer.Serialize(cold.SnapshotFor(player), Json));
    }

    [Fact]
    public async Task OpponentSpectatorEventsAndPromptsNeverContainPrivatePoolMetadata()
    {
        var journal = new Journal();
        var live = Session(journal);
        await live.EnsurePlayerAsync("alice", default);
        await live.EnsurePlayerAsync("bob", default);
        var state = journal.Entries[^1].AuthoritativeState;
        foreach (var player in state.Seats.Keys)
        {
            var own = live.SnapshotFor(player);
            Assert.Equal(MatchFormats.Sealed, own.Format);
            Assert.Equal("OGN", own.SetCode);
            Assert.Equal(1, own.BestOf);
            var pool = Assert.IsType<SealedPoolDto>(own.SealedPool);
            Assert.Equal(JsonSerializer.Serialize(SealedRoomPools.ViewFor(state, player), Json), JsonSerializer.Serialize(pool, Json));
            var publicPart = JsonSerializer.Serialize(own with { SealedPool = null }, Json);
            Assert.DoesNotContain("sealedPool", publicPart);
            Assert.DoesNotContain("playerSealedPools", publicPart);
            Assert.DoesNotContain("seed", publicPart, StringComparison.OrdinalIgnoreCase);
        }
        var spectator = ResolutionResult.BuildSpectatorSnapshot(state);
        Assert.Null(spectator.SealedPool);
        Assert.Null(SealedRoomPools.ViewFor(state, "unseated-player"));
        var eventsAndPrompts = JsonSerializer.Serialize(new { events = journal.Entries.SelectMany(entry => entry.Events),
            prompts = journal.Entries.SelectMany(entry => entry.Prompts.Values), spectator }, Json);
        foreach (var pool in state.PlayerSealedPools!.Values)
        {
            Assert.DoesNotContain(pool.Seed, eventsAndPrompts);
            Assert.DoesNotContain(pool.ConfigurationSha256, eventsAndPrompts);
            Assert.DoesNotContain(pool.GeneratorVersion, eventsAndPrompts);
        }
        Assert.DoesNotContain("sealedPool", eventsAndPrompts);
        Assert.DoesNotContain("cardNo", eventsAndPrompts);
        var replay = MatchReplayRedactor.BuildSpectatorFrame(journal.Entries[^1]);
        Assert.Null(replay.SpectatorSnapshot.SealedPool);
    }

    [Theory]
    [InlineData("seed")]
    [InlineData("configuration")]
    [InlineData("count")]
    [InlineData("missing-player")]
    [InlineData("missing-pack")]
    public async Task CorruptPrivatePoolsAreRejectedByRestoreAndReplay(string corruption)
    {
        var journal = new Journal();
        var live = Session(journal);
        await live.EnsurePlayerAsync("alice", default);
        var frame = RoundTrip(Frame(journal.Entries));
        var state = frame.AuthoritativeState!;
        var pools = state.PlayerSealedPools!.ToDictionary(entry => entry.Key, entry => entry.Value);
        var pool = pools["alice"];
        pools["alice"] = corruption switch
        {
            "seed" => pool with { Seed = "client-chosen-pool-seed" },
            "configuration" => pool with { ConfigurationSha256 = new string('0', 64) },
            "count" => pool with { Pool = pool.Pool.ToDictionary(entry => entry.Key, entry => entry.Value + 1) },
            "missing-pack" => pool with { Packs = [null!, .. pool.Packs.Skip(1)] },
            _ => pool
        };
        if (corruption == "missing-player") pools.Clear();
        frame = frame with { AuthoritativeState = state with { PlayerSealedPools = pools } };
        Assert.NotEmpty(Validate(frame));
        Assert.Throws<MatchSessionException>(() => MatchSession.Restore(frame, new CoreRuleEngine(), NoopMatchJournal.Instance));
        Assert.NotEmpty(await MatchActionLogReplayer.ValidateRecoveryFrameAsync(frame, new CoreRuleEngine(), default));
    }

    [Theory]
    [InlineData("unknown", 1)]
    [InlineData("OGN", 2)]
    [InlineData("", 1)]
    public void InvalidRoomOptionsCannotCreatePools(string setCode, int bestOf)
    {
        Assert.Throws<ArgumentException>(() => MatchSessionOptions.ForSealed(setCode, bestOf));
    }

    [Fact]
    public void NewlyEnabledSeriesCanCreateSealedRoomOptions()
    {
        foreach (var setCode in new[] { "UNL", "VEN", "RAD" })
            Assert.Equal(setCode, MatchSessionOptions.ForSealed(setCode, 1).SealedSetCode);
    }

    [Fact]
    public async Task FailedSeatCommitLeavesNoPlayerOrPoolAndRetryKeepsPrivateSeed()
    {
        var journal = new Journal { FailNext = true };
        var live = Session(journal);
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await live.EnsurePlayerAsync("alice", default));
        Assert.Empty(journal.Entries);
        Assert.Throws<MatchSessionException>(() => live.SnapshotFor("alice"));
        var player = await live.EnsurePlayerAsync("alice", default);
        var original = JsonSerializer.Serialize(live.SnapshotFor("alice").SealedPool, Json);
        await live.EnsurePlayerAsync("alice", default);
        Assert.Single(journal.Entries);
        Assert.Equal(original, JsonSerializer.Serialize(live.SnapshotFor("alice").SealedPool, Json));
        Assert.Equal(player, live.ReconnectPlayer("alice", player.ReconnectToken));
    }

    [Fact]
    public async Task ProjectionCollectionsCannotMutateAuthoritativePacks()
    {
        var journal = new Journal();
        var live = Session(journal);
        await live.EnsurePlayerAsync("alice", default);
        var state = journal.Entries[0].AuthoritativeState;
        var hash = MatchStateHasher.Hash(state);
        var view = live.SnapshotFor("alice").SealedPool!;
        ((SealedPackCardDto[])view.Packs[0].Cards)[0] = new("FORGED", "common", false);
        ((SealedPoolCardDto[])view.Pool)[0] = new("FORGED", 999);
        Assert.Equal(hash, MatchStateHasher.Hash(state));
        Assert.DoesNotContain(live.SnapshotFor("alice").SealedPool!.Pool, card => card.CardNo == "FORGED");
    }

    [Fact]
    public async Task RestoringOneSeatedPlayerThenJoiningTheSecondRetainsTheOriginalPool()
    {
        var journal = new Journal();
        var live = Session(journal);
        await live.EnsurePlayerAsync("alice", default);
        var frame = RoundTrip(Frame(journal.Entries));
        var original = JsonSerializer.Serialize(live.SnapshotFor("alice").SealedPool, Json);
        var cold = MatchSession.Restore(frame, new CoreRuleEngine(), journal);
        await cold.EnsurePlayerAsync("bob", default);
        Assert.Equal(original, JsonSerializer.Serialize(cold.SnapshotFor("alice").SealedPool, Json));
        var final = RoundTrip(Frame(journal.Entries));
        Assert.Empty(await MatchActionLogReplayer.ValidateRecoveryFrameAsync(final, new CoreRuleEngine(), default));
        Assert.Empty(Validate(final));
    }

    [Fact]
    public async Task RecoveryRejectsOpponentPoolSubstitutionAndAnySpectatorPool()
    {
        var journal = new Journal();
        var live = Session(journal);
        await live.EnsurePlayerAsync("alice", default);
        await live.EnsurePlayerAsync("bob", default);
        var frame = RoundTrip(Frame(journal.Entries));
        var views = frame.PlayerViews.ToDictionary(entry => entry.Key, entry => entry.Value);
        views["alice"] = views["alice"] with { Snapshot = views["alice"].Snapshot with { SealedPool = live.SnapshotFor("bob").SealedPool } };
        Assert.Contains(Validate(frame with { PlayerViews = views }), error => error.Contains("private sealed pool", StringComparison.Ordinal));
        var spectator = MatchReplayRedactor.BuildSpectatorFrame(journal.Entries[^1]);
        spectator = spectator with { SpectatorSnapshot = spectator.SpectatorSnapshot with { SealedPool = live.SnapshotFor("alice").SealedPool } };
        Assert.Contains(Validate(frame with { SpectatorReplayFrame = spectator }), error => error.Contains("private sealed pool", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SpectatorPoolRedactionDoesNotDependOnAnUnseatedPlaceholderName()
    {
        var journal = new Journal();
        var live = Session(journal);
        await live.EnsurePlayerAsync("__spectator__", default);
        Assert.NotNull(live.SnapshotFor("__spectator__").SealedPool);
        Assert.Null(ResolutionResult.BuildSpectatorSnapshot(journal.Entries[0].AuthoritativeState).SealedPool);
    }

    [Fact]
    public async Task DevelopmentScenarioCannotReplaceThePrivatePoolOrItsSeed()
    {
        var journal = new Journal();
        var live = Session(journal);
        await live.EnsurePlayerAsync("alice", default);
        var before = JsonSerializer.Serialize(live.SnapshotFor("alice"), Json);
        var error = await Assert.ThrowsAsync<MatchSessionException>(async () =>
            await live.SeedScenarioAsync("alice", "reset-pool", "combat", null, default));
        Assert.Equal(ErrorCodes.UnsupportedCommand, error.Code);
        Assert.Equal(before, JsonSerializer.Serialize(live.SnapshotFor("alice"), Json));
        Assert.Single(journal.Entries);
    }

    private static IReadOnlyList<string> Validate(MatchRecoveryFrame frame) =>
        MatchRecoveryValidator.Validate(frame.RoomId, frame.LastEventSequence, frame.Commands, frame.Events,
            frame.PlayerViews, frame.AuthoritativeState, frame.CurrentTick, frame.SpectatorReplayFrame);

    private static MatchSession Session(Journal journal, string setCode = "OGN", int bestOf = 1) =>
        new("sealed-private-pools", new CoreRuleEngine(), journal, NoopMatchPlayerStore.Instance,
            MatchSessionOptions.ForSealed(setCode, bestOf));

    private static MatchRecoveryFrame RoundTrip(MatchRecoveryFrame frame) =>
        JsonSerializer.Deserialize<MatchRecoveryFrame>(JsonSerializer.Serialize(frame, Json), Json)!;

    private static MatchRecoveryFrame RoundTripWithReorderedObjectKeys(MatchRecoveryFrame frame) => JsonbObjectOrder.Stored(frame, Json);

    private static MatchRecoveryFrame Frame(IReadOnlyList<MatchJournalEntry> entries)
    {
        var last = entries[^1];
        var commands = entries.Select(entry => new RecoveredCommand(entry.PlayerId, entry.ClientIntentId, entry.CommandType,
            entry.RawCommand, entry.StartedTick, entry.CompletedTick, entry.StartedEventSequence, entry.CompletedEventSequence,
            entry.Accepted, entry.ErrorMessage) { TypedCommand = entry.TypedCommand, ErrorCode = entry.ErrorCode }).ToArray();
        var events = entries.SelectMany(entry => entry.Events.Select((item, i) =>
            new RecoveredEvent(entry.StartedEventSequence + i + 1, entry.CompletedTick, i, item))).ToArray();
        var views = last.Snapshots.ToDictionary(pair => pair.Key, pair => new RecoveredPlayerView(pair.Key, last.CompletedTick,
            last.CompletedEventSequence, pair.Value, last.CompletedTick, last.CompletedEventSequence, last.Prompts[pair.Key]));
        var initial = MatchState.Create(last.RoomId) with { Seed = entries[0].OpeningSeed,
            SessionOptions = entries[0].AuthoritativeState.SessionOptions };
        return new(last.RoomId, last.CompletedTick, last.CompletedEventSequence, commands, events, views, [], last.AuthoritativeState, initial)
            { OpeningSeed = entries[0].OpeningSeed };
    }

    private sealed class Journal : IMatchJournal
    {
        public bool FailNext { get; set; }
        public List<MatchJournalEntry> Entries { get; } = [];
        public ValueTask RecordAsync(MatchJournalEntry entry, CancellationToken cancellationToken)
        {
            if (FailNext) { FailNext = false; throw new InvalidOperationException("seat commit failed"); }
            Entries.Add(entry);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class RecoveryStore(MatchRecoveryFrame frame) : IMatchRecoveryStore
    {
        public ValueTask<MatchRecoveryFrame?> LoadAsync(string roomId, CancellationToken cancellationToken) => ValueTask.FromResult<MatchRecoveryFrame?>(frame);
    }

    private sealed class PlayerStore : IMatchPlayerStore
    {
        private readonly Dictionary<(string Room, string Player), string> hashes = [];
        public ValueTask SavePlayerSessionAsync(string roomId, string playerId, string seat, string reconnectTokenHash,
            CancellationToken cancellationToken, long openingSeed = 0)
        { hashes[(roomId, playerId)] = reconnectTokenHash; return ValueTask.CompletedTask; }
        public async ValueTask CommitRoomSeatAsync(MatchJournalEntry entry, string reconnectTokenHash,
            IMatchJournal journal, CancellationToken cancellationToken)
        {
            await journal.RecordAsync(entry, cancellationToken);
            hashes[(entry.RoomId, entry.PlayerId)] = reconnectTokenHash;
        }
        public ValueTask<bool> HasReconnectTokenHashAsync(string roomId, string playerId, string reconnectTokenHash,
            CancellationToken cancellationToken) => ValueTask.FromResult(hashes.GetValueOrDefault((roomId, playerId)) == reconnectTokenHash);
    }
}
