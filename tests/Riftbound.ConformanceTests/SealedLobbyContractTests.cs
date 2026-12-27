using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Riftbound.Api;
using Riftbound.Api.Hubs;
using Riftbound.Contracts;
using Riftbound.Engine;
using Riftbound.Persistence;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed partial class GameHubJoinTests
{
    public static IEnumerable<object[]> InvalidMixedPackOptions()
    {
        yield return [new CreatePublicMatchOptionsDto("sealed", null, 1, [new("XYZ", 6)]), "卡包组合中有尚未开放现开赛的系列。"];
        yield return [new CreatePublicMatchOptionsDto("sealed", null, 1, [new("OGN", 3), new("OGN", 3)]), "自定义卡包组合中的系列不能重复。"];
        yield return [new CreatePublicMatchOptionsDto("sealed", null, 1, [new("OGN", 5)]), "自定义卡包组合的总包数必须为 6 至 12 包。"];
        yield return [new CreatePublicMatchOptionsDto("sealed", null, 1, [new("OGN", 13)]), "自定义卡包组合的总包数必须为 6 至 12 包。"];
        yield return [new CreatePublicMatchOptionsDto("sealed", null, 1, [new("OGN", 0), new("SFD", 6)]), "每个系列的卡包数量必须至少为 1。"];
        yield return [new CreatePublicMatchOptionsDto("sealed", "OGN", 1, [new("OGN", 6)]), "请选择自定义卡包组合或单一系列。"];
    }

    [Theory]
    [MemberData(nameof(InvalidMixedPackOptions))]
    public async Task InvalidMixedPackChoicesAreRejectedBeforeRoomCreationOrDirectoryPublication(
        CreatePublicMatchOptionsDto options, string expectedMessage)
    {
        var error = Assert.Throws<ArgumentException>(() => PublicMatchCreation.Normalize(options));
        Assert.Equal(expectedMessage, error.Message);
        var directory = new InMemoryPublicMatchDirectory();
        var directoryError = await Assert.ThrowsAsync<ArgumentException>(async () =>
            await directory.CreateAsync("mixed-invalid", "alice", options, default));
        Assert.Equal(expectedMessage, directoryError.Message);
        Assert.Empty(await directory.ListOpenAsync(default));

        var registry = new InMemoryMatchSessionRegistry(new PlaceholderRuleEngine(), NoopMatchJournal.Instance);
        var identity = new PlayerIdentityService(new InMemoryPlayerIdentityStore());
        var clients = new RecordingHubClients();
        var groups = new RecordingGroupManager();
        var hub = CreateHub(clients, groups, "mixed-invalid", registry,
            playerIdentity: identity, publicMatches: directory);
        await hub.Authenticate("Alice", "alice-mixed-invalid-key");
        Assert.Null(await hub.CreatePublicMatchWithOptions("Alice", options));
        Assert.Empty(await directory.ListOpenAsync(default));
        Assert.Empty(groups.Added);
        Assert.Empty(clients.CallerClient.Snapshots);
        var clientError = Assert.IsType<ErrorDto>(Assert.Single(clients.CallerClient.Errors).Payload);
        Assert.Equal(ErrorCodes.InvalidPayload, clientError.Code);
        Assert.Equal(expectedMessage, clientError.Message);
    }

    [Theory]
    [InlineData(6)]
    [InlineData(12)]
    public void MixedPackChoicesAcceptTheInclusivePackCountBounds(int count)
    {
        var normalized = PublicMatchCreation.Normalize(new(MatchFormats.Sealed, null, 1, [new("OGN", count)]));
        Assert.Equal(count, normalized.Packs!.Sum(choice => choice.Count));
        Assert.Null(normalized.SetCode);
    }

    [Fact]
    public async Task SealedLobbyOptionsDefaultToConstructedWithoutChangingTheOriginalRoomFlow()
    {
        var registry = new InMemoryMatchSessionRegistry(new PlaceholderRuleEngine(), NoopMatchJournal.Instance);
        var directory = new InMemoryPublicMatchDirectory();
        var identity = new PlayerIdentityService(new InMemoryPlayerIdentityStore());
        var clients = new RecordingHubClients();
        var hub = CreateHub(clients, new RecordingGroupManager(), "options-connection", registry,
            playerIdentity: identity, publicMatches: directory);
        await hub.Authenticate("Alice", "alice-options-private-key");

        var created = await hub.CreatePublicMatchWithOptions("Alice", new CreatePublicMatchOptionsDto());

        Assert.NotNull(created);
        Assert.Equal(MatchFormats.Constructed, created.Match.Format);
        Assert.Null(created.Match.SetCode);
        Assert.Equal(1, created.Match.BestOf);
        Assert.Single(await directory.ListOpenAsync(default));
        Assert.Single(clients.CallerClient.Snapshots);
    }

    private const string InvalidRoomOptionsMessage =
        "建房参数无效：构筑赛不接受现开系列或卡包组合，现开赛须指定已开放系列或卡包组合。";

    [Theory]
    [InlineData("sealed", "unknown", 1, "该系列尚未开放现开赛。")]
    [InlineData("sealed", null, 3, InvalidRoomOptionsMessage)]
    [InlineData("sealed", "OGN", 2, "现开比赛只支持单局制或三局两胜。")]
    [InlineData("constructed", null, 2, "构筑比赛只支持单局制或三局两胜。")]
    [InlineData("invalid", null, 1, InvalidRoomOptionsMessage)]
    public async Task SealedLobbyUnavailableModesRejectBeforeCreatingOrPublishingARoom(
        string format, string? setCode, int bestOf, string expectedMessage)
    {
        var registry = new InMemoryMatchSessionRegistry(new PlaceholderRuleEngine(), NoopMatchJournal.Instance);
        var directory = new InMemoryPublicMatchDirectory();
        var identity = new PlayerIdentityService(new InMemoryPlayerIdentityStore());
        var clients = new RecordingHubClients();
        var groups = new RecordingGroupManager();
        var hub = CreateHub(clients, groups, "options-connection", registry,
            playerIdentity: identity, publicMatches: directory);
        await hub.Authenticate("Alice", "alice-options-private-key");

        var created = await hub.CreatePublicMatchWithOptions("Alice", new(format, setCode, bestOf));

        Assert.Null(created);
        Assert.Empty(await directory.ListOpenAsync(default));
        Assert.Empty(groups.Added);
        Assert.Empty(clients.CallerClient.Snapshots);
        var error = Assert.IsType<ErrorDto>(Assert.Single(clients.CallerClient.Errors).Payload);
        Assert.Equal(ErrorCodes.InvalidPayload, error.Code);
        Assert.Equal(expectedMessage, error.Message);
    }

    [Theory]
    [InlineData((OfficialDeckFormat)(-1), null, "房间的卡组格式无效。")]
    [InlineData(OfficialDeckFormat.Sealed, null, "现开房间必须校验卡组并隐藏提交内容。")]
    [InlineData(OfficialDeckFormat.ChinaStandard20260724, "unknown", "未知的开局规则。")]
    [InlineData(OfficialDeckFormat.ChinaStandard20260724, OpeningRules.S5CityMode1, "城市挑战赛测试开局只支持提交正式卡组的构筑房间。")]
    public async Task MatchmakingRoomRejectionSendsOnlyTheChineseReason(
        OfficialDeckFormat deckFormat, string? openingRule, string expectedMessage)
    {
        var options = new MatchSessionOptions(DeckFormat: deckFormat) { OpeningRule = openingRule };
        var registry = new InMemoryMatchSessionRegistry(new PlaceholderRuleEngine(), NoopMatchJournal.Instance,
            NoopMatchRecoveryStore.Instance, NoopMatchPlayerStore.Instance, options);
        var queue = new InMemoryMatchmakingQueue(registry, () => "RB-MATCH1");
        Assert.Equal(MatchmakingStates.Queued, (await queue.EnqueueAsync("alice", "alice-connection", default)).State);
        var identity = new PlayerIdentityService(new InMemoryPlayerIdentityStore());
        var clients = new RecordingHubClients();
        var hub = CreateHub(clients, new RecordingGroupManager(), "room-rejection", registry,
            playerIdentity: identity, matchmakingQueue: queue);
        Assert.True((await hub.Authenticate("Bob", "bob-room-rejection-key")).Authenticated);

        var result = await hub.EnqueueMatchmaking("Bob", await QueueDeckAsync());

        Assert.Equal(MatchmakingStates.Rejected, result.State);
        Assert.Equal(ErrorCodes.UnsupportedCommand, result.ErrorCode);
        Assert.Equal(expectedMessage, result.Message);
        var error = Assert.IsType<ErrorDto>(Assert.Single(clients.CallerClient.Errors).Payload);
        Assert.Equal(ErrorCodes.UnsupportedCommand, error.Code);
        Assert.Equal(expectedMessage, error.Message);
        Assert.DoesNotContain("(Parameter", error.Message, StringComparison.Ordinal);
        Assert.Null(await registry.FindAsync("RB-MATCH1", default));
    }

    [Theory]
    [InlineData("OGN", 1)]
    [InlineData("SFD", 3)]
    [InlineData("UNL", 1)]
    [InlineData("VEN", 3)]
    [InlineData("RAD", 1)]
    public async Task SealedLobbyCreatesListsAndSeatsRealPrivatePoolsAndEnablesTheDesignatedOrderChoice(string setCode, int bestOf)
    {
        var registry = new InMemoryMatchSessionRegistry(new CoreRuleEngine(), NoopMatchJournal.Instance);
        var directory = new InMemoryPublicMatchDirectory();
        var identity = new PlayerIdentityService(new InMemoryPlayerIdentityStore());
        var aliceClients = new RecordingHubClients();
        var alice = CreateHub(aliceClients, new RecordingGroupManager(), "sealed-alice", registry,
            playerIdentity: identity, publicMatches: directory);
        await alice.Authenticate("Alice", "alice-sealed-private-key");
        var created = await alice.CreatePublicMatchWithOptions("Alice", new("sealed", setCode, bestOf));
        Assert.NotNull(created);
        var listed = Assert.Single(await directory.ListOpenAsync(default));
        Assert.Equal(created.Match, listed);
        Assert.Equal(MatchFormats.Sealed, listed.Format);
        Assert.Equal(setCode, listed.SetCode);
        Assert.Equal(bestOf, listed.BestOf);
        var own = Assert.IsType<SnapshotDto>(Assert.Single(aliceClients.CallerClient.Snapshots).Payload);
        Assert.Equal(setCode, own.SealedPool!.SetCode);
        Assert.Equal(6, own.SealedPool.Packs.Count);
        Assert.Equal(78, own.SealedPool.Pool.Sum(card => card.Count));
        Assert.All(own.SealedPool.Packs, pack => Assert.Equal(setCode, pack.SetCode));
        Assert.Null(own.Series);

        var bobClients = new RecordingHubClients();
        var bob = CreateHub(bobClients, new RecordingGroupManager(), "sealed-bob", registry,
            playerIdentity: identity, publicMatches: directory);
        await bob.Authenticate("Bob", "bob-sealed-private-key");
        var preview = Assert.IsType<RoomPreviewDto>(await bob.PreviewRoom(created.Match.RoomId));
        Assert.Equal((created.Match.RoomId, "sealed", 1, setCode, bestOf),
            (preview.RoomId, preview.RoomType, preview.OpenSeats, preview.SetCode, preview.BestOf));
        Assert.Empty(bobClients.CallerClient.Snapshots);
        Assert.Single(await directory.ListOpenAsync(default));
        await bob.JoinRoom(created.Match.RoomId, "Bob");
        Assert.Empty(await directory.ListOpenAsync(default));
        var session = Assert.IsAssignableFrom<IMatchSession>(await registry.FindAsync(created.Match.RoomId, default));
        own = session.SnapshotFor("bob");
        Assert.Equal(MatchFormats.Sealed, own.Format);
        Assert.Equal(setCode, own.SetCode);
        Assert.Equal(bestOf, own.BestOf);
        Assert.Equal(6, own.SealedPool!.Packs.Count);
        Assert.Equal(78, own.SealedPool.Pool.Sum(card => card.Count));
        Assert.All(own.SealedPool.Packs, pack => Assert.Equal(setCode, pack.SetCode));
        var chooser = own.Series!.PlayOrderChooserPlayerId!;
        var chooserHub = chooser == "alice" ? alice : bob;
        var receipt = await chooserHub.SubmitIntent(created.Match.RoomId, chooser, "public-choose", System.Text.Json.JsonSerializer.SerializeToElement(
            new { cmdType = CommandTypes.ChoosePlayOrder, goFirst = true }));
        Assert.True(receipt.Accepted, receipt.Message);
        Assert.Equal(MatchSeriesPhases.SubmittingDecks, session.SnapshotFor("alice").Series!.Phase);
        Assert.Empty(aliceClients.CallerClient.Errors);
        Assert.Empty(bobClients.CallerClient.Errors);
    }

    [Fact]
    public async Task MixedPackLobbyListsTheOrderedCompositionAndKeepsEachPoolPrivate()
    {
        var choices = new[] { new SealedPackChoiceDto("OGN", 3), new SealedPackChoiceDto("SFD", 3) };
        var registry = new InMemoryMatchSessionRegistry(new CoreRuleEngine(), NoopMatchJournal.Instance);
        var directory = new InMemoryPublicMatchDirectory();
        var identity = new PlayerIdentityService(new InMemoryPlayerIdentityStore());
        var aliceClients = new RecordingHubClients();
        var alice = CreateHub(aliceClients, new RecordingGroupManager(), "mixed-alice", registry,
            playerIdentity: identity, publicMatches: directory);
        await alice.Authenticate("Alice", "alice-mixed-private-key");

        var created = await alice.CreatePublicMatchWithOptions("Alice", new(MatchFormats.Sealed, null, 1, choices));

        Assert.NotNull(created);
        Assert.Null(created.Match.SetCode);
        Assert.Equal(choices, created.Match.SealedPacks);
        Assert.Equal(created.Match, Assert.Single(await directory.ListOpenAsync(default)));
        var aliceSession = Assert.IsType<SnapshotDto>(Assert.Single(aliceClients.CallerClient.Snapshots).Payload);
        Assert.Contains("\"sealedPacks\"", JsonSerializer.Serialize(aliceSession, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        Assert.Null(aliceSession.SetCode);
        Assert.Equal(choices, aliceSession.SealedPacks);
        Assert.Equal(string.Empty, aliceSession.SealedPool!.SetCode);
        Assert.Equal(["OGN", "OGN", "OGN", "SFD", "SFD", "SFD"],
            aliceSession.SealedPool.Packs.Select(pack => pack.SetCode));

        var bobClients = new RecordingHubClients();
        var bob = CreateHub(bobClients, new RecordingGroupManager(), "mixed-bob", registry,
            playerIdentity: identity, publicMatches: directory);
        await bob.Authenticate("Bob", "bob-mixed-private-key");
        await bob.JoinRoom(created.Match.RoomId, "Bob");
        var session = Assert.IsAssignableFrom<IMatchSession>(await registry.FindAsync(created.Match.RoomId, default));
        var bobSnapshot = session.SnapshotFor("bob");
        Assert.Equal(["OGN", "OGN", "OGN", "SFD", "SFD", "SFD"],
            bobSnapshot.SealedPool!.Packs.Select(pack => pack.SetCode));
        Assert.NotEqual(JsonSerializer.Serialize(session.SnapshotFor("alice").SealedPool),
            JsonSerializer.Serialize(bobSnapshot.SealedPool));
        Assert.NotEqual(JsonSerializer.Serialize(session.SnapshotFor("alice").SealedPool),
            JsonSerializer.Serialize(bobSnapshot.SealedPool));
        Assert.Empty(await directory.ListOpenAsync(default));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DevelopmentRoomCanReuseAnOriginalParticipantsPoolsWithoutReusingTheOpeningSeed(bool locked)
    {
        var engine = new CoreRuleEngine();
        var sourceJournal = new CapturingJournal();
        var sourceSession = new MatchSession("SEALED-SOURCE", engine, sourceJournal, NoopMatchPlayerStore.Instance,
            MatchSessionOptions.ForSealed("OGN"));
        await sourceSession.EnsurePlayerAsync("alice", default);
        await sourceSession.EnsurePlayerAsync("bob", default);
        var sourceState = sourceJournal.Entries[^1].AuthoritativeState;
        var source = new DevelopmentMatchCandidate("SEALED-SOURCE", MatchStatuses.InProgress, DateTimeOffset.UtcNow,
            sourceState, [new("alice", "P1"), new("bob", "P2")], null);
        var store = new FakeDevelopmentMatchStore(source);
        var newRoomJournal = new CapturingJournal();
        var registry = new InMemoryMatchSessionRegistry(engine, newRoomJournal);
        var directory = new InMemoryPublicMatchDirectory();
        var identity = new PlayerIdentityService(new InMemoryPlayerIdentityStore());
        var aliceClients = new RecordingHubClients();
        var alice = CreateHub(aliceClients, new RecordingGroupManager(), "reuse-alice", registry,
            hostEnvironment: new TestHostEnvironment("Development"), playerIdentity: identity,
            publicMatches: directory, developmentMatchStore: store);
        await alice.Authenticate("Alice", "alice-reuse-pools-key");

        var password = locked ? Guid.NewGuid().ToString("N") : null;
        var created = await alice.CreatePublicMatchWithOptions("Alice", new CreatePublicMatchOptionsDto(
            Format: MatchFormats.Sealed, SetCode: "OGN", ReuseSealedPoolsFromRoomId: "sealed-source", AllowSpectators: false,
            Access: locked ? "password" : "public") { Password = password });

        Assert.NotNull(created);
        Assert.False(created.Match.AllowSpectators);
        var aliceSnapshot = Assert.IsType<SnapshotDto>(Assert.Single(aliceClients.CallerClient.Snapshots).Payload);
        Assert.Equal(JsonSerializer.Serialize(sourceSession.SnapshotFor("alice").SealedPool),
            JsonSerializer.Serialize(aliceSnapshot.SealedPool));
        Assert.NotEqual(sourceJournal.Entries[0].OpeningSeed, newRoomJournal.Entries[0].OpeningSeed);
        var activity = new LobbyActivity(registry, directory, new InMemoryMatchmakingQueue(registry),
            new RankedMatchmakingQueue(registry, new InMemoryMatchResultStore(), TimeProvider.System),
            new InMemoryTournamentStore(), TimeProvider.System);
        var outsider = Assert.Single((await activity.ListRoomsAsync(new(), "mallory", default)).Matches);
        Assert.Equal("reserved", outsider.SeatPolicy);
        Assert.False(outsider.CanJoin);
        Assert.False(outsider.RequiresJoinPassword);
        Assert.DoesNotContain("bob", JsonSerializer.Serialize(outsider));
        Assert.Empty(await directory.ListOpenAsync(default));
        var previousPlayer = Assert.Single((await activity.ListRoomsAsync(new(), "bob", default)).Matches);
        Assert.True(previousPlayer.CanJoin);
        Assert.Equal(locked, previousPlayer.RequiresJoinPassword);

        var intruderClients = new RecordingHubClients();
        var intruder = CreateHub(intruderClients, new RecordingGroupManager(), "reuse-other", registry,
            authenticatedHandle: "mallory");
        await intruder.JoinRoomWithOptions(created.Match.RoomId, "mallory", new() { Password = password });
        Assert.Equal(ErrorCodes.SealedPoolReuseNotAllowed,
            Assert.IsType<ErrorDto>(Assert.Single(intruderClients.CallerClient.Errors).Payload).Code);
        Assert.Empty(intruderClients.CallerClient.Snapshots);
        Assert.Single(newRoomJournal.Entries);

        var bob = CreateHub(new RecordingHubClients(), new RecordingGroupManager(), "reuse-bob", registry,
            hostEnvironment: new TestHostEnvironment("Development"), playerIdentity: identity,
            publicMatches: directory, developmentMatchStore: store);
        await bob.Authenticate("Bob", "bob-reuse-pools-key");
        await bob.JoinRoom(created.Match.RoomId, "Bob");
        if (locked)
        {
            Assert.Single(newRoomJournal.Entries);
            await bob.JoinRoomWithOptions(created.Match.RoomId, "Bob", new() { Password = password });
        }
        var newSession = Assert.IsAssignableFrom<IMatchSession>(await registry.FindAsync(created.Match.RoomId, default));
        Assert.False(newSession.AllowSpectators);
        Assert.Equal(JsonSerializer.Serialize(sourceSession.SnapshotFor("bob").SealedPool),
            JsonSerializer.Serialize(newSession.SnapshotFor("bob").SealedPool));
        Assert.Empty(SealedRoomPools.Validate(newRoomJournal.Entries[^1].AuthoritativeState));
    }

    // The room was played as alice and bob. An account may have a new name since, even the other seat's old one.
    [Theory]
    [InlineData("carol", "bob", true)]
    [InlineData("carol", "bob", false)]
    [InlineData("bob", "carol", true)]
    [InlineData("bob", "carol", false)]
    public async Task ARenamedPlayerAndTheirOpponentReuseTheirOwnPools(string first, string second, bool firstCreates)
    {
        var sourceJournal = new CapturingJournal();
        var played = new MatchSession("SEALED-SOURCE", new CoreRuleEngine(), sourceJournal, NoopMatchPlayerStore.Instance,
            MatchSessionOptions.ForSealed("OGN"));
        await played.EnsurePlayerAsync("alice", default);
        await played.EnsurePlayerAsync("bob", default);
        var state = sourceJournal.Entries[^1].AuthoritativeState;
        var before = MatchStateHasher.Hash(state);
        var store = new FakeDevelopmentMatchStore(new DevelopmentMatchCandidate("SEALED-SOURCE", state.Status,
            DateTimeOffset.UtcNow, state, [new(first, "P1"), new(second, "P2")], null));
        var journal = new CapturingJournal();
        var registry = new InMemoryMatchSessionRegistry(new CoreRuleEngine(), journal);
        var directory = new InMemoryPublicMatchDirectory();
        var options = new CreatePublicMatchOptionsDto(Format: MatchFormats.Sealed, SetCode: "OGN",
            ReuseSealedPoolsFromRoomId: "sealed-source");
        GameHub Hub(string player, RecordingHubClients clients) => CreateHub(clients, new RecordingGroupManager(),
            "renamed-" + player, registry, hostEnvironment: new TestHostEnvironment("Development"),
            publicMatches: directory, developmentMatchStore: store, authenticatedHandle: player);

        // Whoever holds the old name now never sat there.
        var strangers = new RecordingHubClients();
        Assert.Null(await Hub("alice", strangers).CreatePublicMatchWithOptions("alice", options));
        Assert.Equal(ErrorCodes.SealedPoolReuseNotAllowed,
            Assert.IsType<ErrorDto>(Assert.Single(strangers.CallerClient.Errors).Payload).Code);

        var (creator, guest) = firstCreates ? (first, second) : (second, first);
        var created = await Hub(creator, new RecordingHubClients()).CreatePublicMatchWithOptions(creator, options);
        Assert.NotNull(created);
        await Hub(guest, new RecordingHubClients()).JoinRoom(created.Match.RoomId, guest);

        var room = Assert.IsAssignableFrom<IMatchSession>(await registry.FindAsync(created.Match.RoomId, default));
        foreach (var (now, then) in new[] { (first, "alice"), (second, "bob") })
            Assert.Equal(JsonSerializer.Serialize(played.SnapshotFor(then).SealedPool),
                JsonSerializer.Serialize(room.SnapshotFor(now).SealedPool));
        Assert.Empty(SealedRoomPools.Validate(journal.Entries[^1].AuthoritativeState));
        Assert.Equal(before, MatchStateHasher.Hash(state));
    }

    [Fact]
    public async Task SealedPoolReuseIsDevelopmentOnlyAndRejectsNonparticipants()
    {
        var source = await CreateSourceAsync();
        var store = new FakeDevelopmentMatchStore(source);
        var registry = new InMemoryMatchSessionRegistry(new CoreRuleEngine(), NoopMatchJournal.Instance);
        var directory = new InMemoryPublicMatchDirectory();
        var identity = new PlayerIdentityService(new InMemoryPlayerIdentityStore());

        var intruderClients = new RecordingHubClients();
        var intruder = CreateHub(intruderClients, new RecordingGroupManager(), "reuse-intruder", registry,
            hostEnvironment: new TestHostEnvironment("Development"), playerIdentity: identity,
            publicMatches: directory, developmentMatchStore: store);
        await intruder.Authenticate("Mallory", "mallory-reuse-pools-key");
        Assert.Null(await intruder.CreatePublicMatchWithOptions("Mallory", new CreatePublicMatchOptionsDto(
            Format: MatchFormats.Sealed, SetCode: "OGN", ReuseSealedPoolsFromRoomId: "sealed-source")));
        var forbidden = Assert.IsType<ErrorDto>(Assert.Single(intruderClients.CallerClient.Errors).Payload);
        Assert.Equal(ErrorCodes.SealedPoolReuseNotAllowed, forbidden.Code);
        Assert.Empty(await directory.ListOpenAsync(default));

        var productionClients = new RecordingHubClients();
        var production = CreateHub(productionClients, new RecordingGroupManager(), "reuse-production", registry,
            hostEnvironment: new TestHostEnvironment("Production"), playerIdentity: identity,
            configuration: new Microsoft.Extensions.Configuration.ConfigurationBuilder().AddInMemoryCollection(
                new Dictionary<string, string?> { ["Riftbound:MatchResume:Enabled"] = "false" }).Build(),
            publicMatches: directory, developmentMatchStore: store);
        await production.Authenticate("Alice", "alice-prod-reuse-key");
        Assert.Null(await production.CreatePublicMatchWithOptions("Alice", new CreatePublicMatchOptionsDto(
            Format: MatchFormats.Sealed, SetCode: "OGN", ReuseSealedPoolsFromRoomId: "sealed-source")));
        var disabled = Assert.IsType<ErrorDto>(Assert.Single(productionClients.CallerClient.Errors).Payload);
        Assert.Equal(ErrorCodes.MatchResumeDisabled, disabled.Code);
        Assert.Empty(await directory.ListOpenAsync(default));

        var enabledClients = new RecordingHubClients();
        var enabled = CreateHub(enabledClients, new RecordingGroupManager(), "reuse-production-enabled", registry,
            hostEnvironment: new TestHostEnvironment("Production"), configuration:
                new Microsoft.Extensions.Configuration.ConfigurationBuilder().AddInMemoryCollection(
                    new Dictionary<string, string?> { ["Riftbound:MatchResume:Enabled"] = "true" }).Build(),
            publicMatches: directory, developmentMatchStore: store, authenticatedHandle: "alice");
        var enabledRoom = await enabled.CreatePublicMatchWithOptions("Alice", new CreatePublicMatchOptionsDto(
            Format: MatchFormats.Sealed, SetCode: "OGN", ReuseSealedPoolsFromRoomId: "sealed-source"));
        Assert.NotNull(enabledRoom);
        Assert.Empty(await directory.ListOpenAsync(default));
        Assert.Empty(await enabled.ListPublicMatches());

        static async Task<DevelopmentMatchCandidate> CreateSourceAsync()
        {
            var journal = new CapturingJournal();
            var session = new MatchSession("SEALED-SOURCE", new CoreRuleEngine(), journal,
                NoopMatchPlayerStore.Instance, MatchSessionOptions.ForSealed("OGN"));
            await session.EnsurePlayerAsync("alice", default);
            await session.EnsurePlayerAsync("bob", default);
            var state = journal.Entries[^1].AuthoritativeState;
            return new DevelopmentMatchCandidate("SEALED-SOURCE", state.Status, DateTimeOffset.UtcNow,
                state, [new("alice", "P1"), new("bob", "P2")], null);
        }
    }

    [Fact]
    public async Task DuplicatePrivateSealedDeckSubmissionReturnsItsOriginalTickWithoutPublishingOldViews()
    {
        const string room = "sealed-deck-retry";
        var engine = new CoreRuleEngine();
        var journal = new CapturingJournal();
        var registry = new InMemoryMatchSessionRegistry(engine, journal);
        var session = await registry.GetOrCreateAsync(room, MatchSessionOptions.ForSealed("OGN") with { RewindAllowed = true }, default);
        await session.EnsurePlayerAsync("alice", default);
        await session.EnsurePlayerAsync("bob", default);
        var chooser = session.SnapshotFor("alice").Series!.PlayOrderChooserPlayerId!;
        Assert.True((await session.SubmitAsync(chooser, "order", new ChoosePlayOrderCommand(true), null, default)).Accepted);
        var pool = journal.Entries[^1].AuthoritativeState.PlayerSealedPools!["alice"];
        var deck = await SealedSubmittedOpeningTests.Deck(pool, withLegend: false, withChampion: false);
        var raw = SubmitDeckJson(deck);
        var original = await CreateHub(new RecordingHubClients(), new RecordingGroupManager(), "deck-original", registry,
            authenticatedHandle: "alice").SubmitIntent(room, "alice", "deck", raw);
        Assert.True(original.Accepted, original.Message);
        Assert.True((await session.ReadyAsync("alice", "ready", null, default)).Accepted);
        // One player readying changes the private view at the same tick.
        var current = session.SnapshotFor("alice");
        Assert.Equal(original.ServerTick, current.Tick);
        Assert.Contains("alice", Assert.IsAssignableFrom<IEnumerable<string>>(current.Timing["readyPlayerIds"]));
        var originalCount = journal.Entries.Count;

        var duplicateClients = new RecordingHubClients();
        var duplicate = await CreateHub(duplicateClients, new RecordingGroupManager(), "deck-retry", registry,
            authenticatedHandle: "alice").SubmitIntent(room, "alice", "deck", raw);

        Assert.True(duplicate.Accepted, duplicate.Message);
        Assert.Equal(original.ServerTick, duplicate.ServerTick);
        Assert.Empty(duplicateClients.GroupClient.EventMessages);
        Assert.Empty(duplicateClients.GroupClient.Snapshots);
        Assert.Empty(duplicateClients.GroupClient.Prompts);
        Assert.Equal(MatchStateHasher.HashValue(current), MatchStateHasher.HashValue(session.SnapshotFor("alice")));
        Assert.Equal(originalCount, journal.Entries.Count);
    }

    private sealed class CapturingJournal : IMatchJournal
    {
        public List<MatchJournalEntry> Entries { get; } = [];

        public ValueTask RecordAsync(MatchJournalEntry entry, CancellationToken cancellationToken)
        {
            Entries.Add(entry);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class FakeDevelopmentMatchStore(DevelopmentMatchCandidate source) : IDevelopmentMatchStore
    {
        public ValueTask<DevelopmentMatchCandidate?> FindRoomAsync(string roomId, CancellationToken cancellationToken) =>
            ValueTask.FromResult<DevelopmentMatchCandidate?>(roomId == source.RoomId ? source : null);

        public ValueTask<DevelopmentMatchCandidate?> FindUnfinishedAsync(string roomId, CancellationToken cancellationToken) =>
            FindRoomAsync(roomId, cancellationToken);

        public ValueTask<IReadOnlyList<DevelopmentMatchCandidate>> ListUnfinishedForPlayerAsync(string playerId,
            CancellationToken cancellationToken) => ValueTask.FromResult<IReadOnlyList<DevelopmentMatchCandidate>>([source]);

        public ValueTask<DevelopmentMatchCandidate?> FindRemovalCandidateAsync(string roomId,
            CancellationToken cancellationToken) => throw new NotSupportedException();

        public ValueTask<IReadOnlyList<DevelopmentMatchCandidate>> ListCleanupCandidatesAsync(DateTimeOffset emptyBefore,
            DateTimeOffset staleBefore, CancellationToken cancellationToken) => throw new NotSupportedException();

        public ValueTask<bool> DeleteUnfinishedAsync(string roomId, DateTimeOffset? expectedUpdatedAt,
            CancellationToken cancellationToken) => throw new NotSupportedException();

        public ValueTask CreateResumeBaselineAsync(MatchState state, CancellationToken cancellationToken) =>
            ValueTask.FromException(new NotSupportedException());
    }
}
