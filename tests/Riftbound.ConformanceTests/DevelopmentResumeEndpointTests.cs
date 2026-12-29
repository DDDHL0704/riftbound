using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Riftbound.Api;
using Riftbound.Contracts;
using Riftbound.Engine;
using Riftbound.Persistence;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed class DevelopmentResumeEndpointTests
{
    private const string OwnerKey = "dhl-existing-login-key";
    private const string VisitorKey = "visitor-existing-login-key";
    private static readonly IHostEnvironment Development = new TestEnvironment();

    [Fact]
    public async Task RequestsRequireTheExistingPlayerKeyAndDoNotClaimNames()
    {
        var identity = new PlayerIdentityService(new InMemoryPlayerIdentityStore());
        var engine = new CoreRuleEngine();
        var registry = new InMemoryMatchSessionRegistry(engine, NoopMatchJournal.Instance);
        var store = new CandidateStore();
        using var services = new ServiceCollection().AddSingleton<IDevelopmentMatchStore>(store).BuildServiceProvider();

        CheckError(await DevelopmentMatchEndpoints.ListAsync("dhl", Request(OwnerKey), Development,
            ResumeConfiguration(), identity, services, registry, default), 401, ErrorCodes.AuthenticationRequired);
        Assert.Equal(PlayerIdentityStatus.Registered, (await identity.AuthenticateAsync("dhl", OwnerKey, default)).Status);
        await identity.AuthenticateAsync("visitor", VisitorKey, default);

        var impersonation = await DevelopmentMatchEndpoints.ResumeAsync("old-room", new("dhl"), Request(VisitorKey),
            Development, ResumeConfiguration(), identity, services, registry, engine, default);
        CheckError(impersonation, 401, ErrorCodes.AuthenticationRequired);
        Assert.Equal(0, store.Reads);

        var outsider = await DevelopmentMatchEndpoints.ResumeAsync("old-room", new("visitor"), Request(VisitorKey),
            Development, ResumeConfiguration(), identity, services, registry, engine, default);
        CheckError(outsider, 403, "NOT_A_PARTICIPANT");
        Assert.Equal(1, store.Reads);
    }

    [Fact]
    public async Task ListDistinguishesDirectRecoveryFromSnapshotResumeAndRecoveryFailure()
    {
        var identity = new PlayerIdentityService(new InMemoryPlayerIdentityStore());
        await identity.AuthenticateAsync("dhl", OwnerKey, default);
        var seats = new Dictionary<string, string> { ["dhl"] = "P1", ["zzy"] = "P2" };
        var state = new MatchState("CURRENT", 5, 1, "dhl", seats);
        var store = new CandidateStore(
            Candidate("current", true), Candidate("older-build", false), Candidate("broken-journal", true),
            Candidate("broken-snapshot", false) with { State = null, ResumeError = "SNAPSHOT_INCOMPATIBLE" });
        var registry = new InMemoryMatchSessionRegistry(new CoreRuleEngine(), NoopMatchJournal.Instance,
            new InconsistentRecoveryStore());
        await registry.CreateDevelopmentResumeAsync("current", state, default);
        using var services = new ServiceCollection().AddSingleton<IDevelopmentMatchStore>(store).BuildServiceProvider();

        var result = await DevelopmentMatchEndpoints.ListAsync("dhl", Request(OwnerKey), Development,
            ResumeConfiguration(), identity, services, registry, default);
        var listed = Assert.IsType<List<DevelopmentMatchListItem>>(Assert.IsAssignableFrom<IValueHttpResult>(result).Value);
        Assert.Collection(listed,
            current => Assert.True(current.CanRecoverDirectly),
            old => { Assert.False(old.CanRecoverDirectly); Assert.True(old.CanResume); },
            broken => { Assert.False(broken.CanRecoverDirectly); Assert.True(broken.CanResume); },
            broken => { Assert.False(broken.CanResume); Assert.Equal("SNAPSHOT_INCOMPATIBLE", broken.ResumeError); });

        DevelopmentMatchCandidate Candidate(string room, bool current) =>
            new(room, state.Status, DateTimeOffset.UnixEpoch, state with { RoomId = room },
                [new("dhl", "P1"), new("zzy", "P2")], null) { UsesCurrentRuleInputs = current };
    }

    [Fact]
    public async Task ResumeEndpointsStayHiddenOutsideDevelopmentWhenDisabled()
    {
        var identity = new PlayerIdentityService(new InMemoryPlayerIdentityStore());
        var registry = new InMemoryMatchSessionRegistry(new CoreRuleEngine(), NoopMatchJournal.Instance);
        using var services = new ServiceCollection().BuildServiceProvider();
        var production = new TestEnvironment { EnvironmentName = Environments.Production };
        var disabled = ResumeConfiguration(enabled: false);

        Assert.Equal(404, Assert.IsAssignableFrom<IStatusCodeHttpResult>(await DevelopmentMatchEndpoints.ListAsync(
            "alice", Request(OwnerKey), production, disabled, identity, services, registry, default)).StatusCode);
        Assert.Equal(404, Assert.IsAssignableFrom<IStatusCodeHttpResult>(await DevelopmentMatchEndpoints.ResumeAsync(
            "ROOM", new("alice"), Request(OwnerKey), production, disabled, identity, services, registry,
            new CoreRuleEngine(), default)).StatusCode);
        Assert.Equal(404, Assert.IsAssignableFrom<IStatusCodeHttpResult>(await DevelopmentMatchEndpoints.RemoveAsync(
            "ROOM", new("alice"), Request(OwnerKey), production, disabled, identity, services, registry,
            default)).StatusCode);
    }

    [Fact]
    public async Task RankedMatchesAreListedAsNonResumableAndResumeIsRejectedExplicitly()
    {
        var identity = new PlayerIdentityService(new InMemoryPlayerIdentityStore());
        await identity.AuthenticateAsync("dhl", OwnerKey, default);
        var state = new MatchState("RANKED-ROOM", 0, 1, "dhl",
            new Dictionary<string, string> { ["dhl"] = "P1", ["zzy"] = "P2" })
        {
            SessionOptions = MatchSessionOptions.ForRanked("dhl", "zzy")
        };
        var candidate = new DevelopmentMatchCandidate("RANKED-ROOM", MatchStatuses.InProgress,
            DateTimeOffset.UtcNow, state, [new("dhl", "P1"), new("zzy", "P2")], null);
        var store = new CandidateStore(candidate);
        var registry = new InMemoryMatchSessionRegistry(new CoreRuleEngine(), NoopMatchJournal.Instance);
        using var services = new ServiceCollection().AddSingleton<IDevelopmentMatchStore>(store).BuildServiceProvider();
        var configuration = ResumeConfiguration();

        var listResult = await DevelopmentMatchEndpoints.ListAsync("dhl", Request(OwnerKey), Development,
            configuration, identity, services, registry, default);
        var listed = Assert.Single(Assert.IsType<List<DevelopmentMatchListItem>>(
            Assert.IsAssignableFrom<IValueHttpResult>(listResult).Value));
        Assert.False(listed.CanResume);
        Assert.Equal("RANKED_ROOM", listed.ResumeError);

        var resume = await DevelopmentMatchEndpoints.ResumeAsync("RANKED-ROOM", new("dhl"), Request(OwnerKey),
            Development, configuration, identity, services, registry, new CoreRuleEngine(), default);
        CheckError(resume, 409, "RANKED_ROOM");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConcurrentParticipantsResumeTheSameSourceIntoOneSharedRoom(bool twoPlayerDraft)
    {
        var identity = new PlayerIdentityService(new InMemoryPlayerIdentityStore());
        await identity.AuthenticateAsync("alice", OwnerKey, default);
        await identity.AuthenticateAsync("bob", VisitorKey, default);
        var engine = new CoreRuleEngine();
        var registry = new InMemoryMatchSessionRegistry(engine, NoopMatchJournal.Instance);
        var options = twoPlayerDraft ? MatchSessionOptions.ForSealed("OGN", null, 3, true) with { AllowSpectators = false } : null;
        var (sourceSession, _) = await registry.CreatePlayerRoomAsync("resume-source", "alice", options, default);
        await sourceSession.EnsurePlayerAsync("bob", default);
        ResolutionResult seeded;
        if (twoPlayerDraft)
        {
            var actor = sourceSession.PromptFor("alice").Actionable ? "alice" : "bob";
            var prompt = sourceSession.PromptFor(actor);
            var raw = JsonSerializer.SerializeToElement(new { cmdType = CommandTypes.DraftPick, pickNumber = 1,
                copyId = Assert.Single(prompt.Candidates!).Sources![0].Id, promptId = prompt.PromptId, snapshotTick = prompt.SnapshotTick });
            seeded = await sourceSession.SubmitAsync(actor, "pick-1", GameCommandJsonMapper.Map(raw), raw, default);
        }
        else
            seeded = await sourceSession.SeedScenarioAsync("alice", "resume-seed", "basic-play",
                JsonSerializer.SerializeToElement(new { cmdType = "DEV_SEED_SCENARIO", scenarioId = "basic-play" }), default);
        Assert.True(seeded.Accepted, seeded.ErrorMessage);

        var source = new DevelopmentMatchCandidate("RESUME-SOURCE", seeded.State.Status, DateTimeOffset.UtcNow,
            seeded.State with { RoomId = "RESUME-SOURCE" },
            [new("alice", "P1"), new("bob", "P2")], null) { UsesCurrentRuleInputs = true };
        using var listing = new ServiceCollection().AddSingleton<IDevelopmentMatchStore>(new CandidateStore(source))
            .BuildServiceProvider();
        var list = await DevelopmentMatchEndpoints.ListAsync("alice", Request(OwnerKey), Development,
            ResumeConfiguration(), identity, listing, registry, default);
        var listed = Assert.Single(Assert.IsType<List<DevelopmentMatchListItem>>(Assert.IsAssignableFrom<IValueHttpResult>(list).Value));
        Assert.Equal(twoPlayerDraft, listed.TwoPlayerDraft);
        var store = new ConcurrentResumeStore(source);
        var cleanup = new DevelopmentMatchCleanup(store, registry, new PlayerConnections(),
            NullLogger<DevelopmentMatchCleanup>.Instance);
        using var services = new ServiceCollection()
            .AddSingleton<IDevelopmentMatchStore>(store)
            .AddSingleton(cleanup)
            .BuildServiceProvider();

        var first = DevelopmentMatchEndpoints.ResumeAsync("resume-source", new("alice"), Request(OwnerKey),
            Development, ResumeConfiguration(), identity, services, registry, engine, default);
        var second = DevelopmentMatchEndpoints.ResumeAsync("resume-source", new("bob"), Request(VisitorKey),
            Development, ResumeConfiguration(), identity, services, registry, engine, default);
        var responses = await Task.WhenAll(first, second);

        var resumed = responses.Select(response => Assert.IsType<ResumeDevelopmentMatchResponse>(
            Assert.IsAssignableFrom<IValueHttpResult>(response).Value)).ToArray();
        Assert.Equal(resumed[0].RoomId, resumed[1].RoomId);
        Assert.All(resumed, response => Assert.Equal(twoPlayerDraft, response.TwoPlayerDraft));
        Assert.All(resumed, response => Assert.Equal(sourceSession.AllowSpectators, response.AllowSpectators));
        if (twoPlayerDraft)
        {
            var room = Assert.IsType<MatchSession>(await registry.FindAsync(resumed[0].RoomId, default));
            Assert.True(room.SnapshotFor("alice").Draft is { PickNumber: 1, Confirmed: true });
            Assert.True(room.SnapshotFor("bob").Draft is { PickNumber: 1, OpponentConfirmed: true });
            Assert.Equal(MatchStateHasher.HashValue(sourceSession.SnapshotFor("alice").Draft),
                MatchStateHasher.HashValue(room.SnapshotFor("alice").Draft));
            Assert.Equal(8, room.DraftPackCount);
            Assert.False(room.AllowSpectators);
        }
        Assert.Equal(1, store.BaselineWrites);
        Assert.Equal(1, store.SourceRemovalAttempts);
        Assert.Equal("P1", resumed.Single(response => response.PlayerSession.PlayerId == "alice").PlayerSession.Seat);
        Assert.Equal("P2", resumed.Single(response => response.PlayerSession.PlayerId == "bob").PlayerSession.Seat);
        Assert.Equal(resumed[0].RoomId, await store.FindResumedRoomAsync("RESUME-SOURCE", default));
    }

    [Fact]
    public async Task ManualRemovalRejectsAnOfflineRankedRoomUsingStoredMode()
    {
        var identity = new PlayerIdentityService(new InMemoryPlayerIdentityStore());
        await identity.AuthenticateAsync("dhl", OwnerKey, default);
        var registry = new InMemoryMatchSessionRegistry(new CoreRuleEngine(), NoopMatchJournal.Instance);
        var candidate = new DevelopmentMatchCandidate("RANKED-ROOM", MatchStatuses.InProgress,
            DateTimeOffset.UtcNow, null, [new("dhl", "P1"), new("zzy", "P2")], null)
        {
            StoredMode = MatchModes.Ranked
        };
        var store = new CandidateStore(candidate);
        using var services = new ServiceCollection().AddSingleton<IDevelopmentMatchStore>(store).BuildServiceProvider();

        var result = await DevelopmentMatchEndpoints.RemoveAsync("ranked-room", new("dhl"), Request(OwnerKey),
            Development, ResumeConfiguration(), identity, services, registry, default);

        CheckError(result, 409, "RANKED_ROOM");
    }

    [Fact]
    public void ResumeCleanupRegistrationUsesTheSwitchAndKeepsTheTimerDevelopmentOnly()
    {
        Assert.True(MatchResumeConfiguration.IsEnabled(null, Development));
        Assert.False(MatchResumeConfiguration.IsEnabled(null, new TestEnvironment { EnvironmentName = Environments.Production }));

        var disabledServices = new ServiceCollection().AddSingleton<IDevelopmentMatchStore>(new CandidateStore());
        MatchResumeConfiguration.AddCleanupServices(disabledServices, enabled: false, development: false);
        Assert.DoesNotContain(disabledServices, descriptor => descriptor.ServiceType == typeof(DevelopmentMatchCleanup));

        var productionServices = new ServiceCollection().AddSingleton<IDevelopmentMatchStore>(new CandidateStore());
        MatchResumeConfiguration.AddCleanupServices(productionServices, enabled: true, development: false);
        Assert.Contains(productionServices, descriptor => descriptor.ServiceType == typeof(DevelopmentMatchCleanup));
        Assert.DoesNotContain(productionServices, descriptor => descriptor.ServiceType == typeof(IHostedService)
            && descriptor.ImplementationType == typeof(DevelopmentMatchCleanupService));

        var developmentServices = new ServiceCollection().AddSingleton<IDevelopmentMatchStore>(new CandidateStore());
        MatchResumeConfiguration.AddCleanupServices(developmentServices, enabled: true, development: true);
        Assert.Contains(developmentServices, descriptor => descriptor.ServiceType == typeof(DevelopmentMatchCleanup));
        Assert.Contains(developmentServices, descriptor => descriptor.ServiceType == typeof(IHostedService)
            && descriptor.ImplementationType == typeof(DevelopmentMatchCleanupService));
    }

    private static HttpRequest Request(string playerKey)
    {
        var request = new DefaultHttpContext().Request;
        request.Headers.Authorization = "Bearer " + playerKey;
        return request;
    }

    private static IConfiguration ResumeConfiguration(bool enabled = true) => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { ["Riftbound:MatchResume:Enabled"] = enabled.ToString() })
        .Build();

    private static void CheckError(IResult response, int status, string errorCode)
    {
        Assert.Equal(status, Assert.IsAssignableFrom<IStatusCodeHttpResult>(response).StatusCode);
        Assert.Equal(errorCode,
            Assert.IsType<DevelopmentMatchError>(Assert.IsAssignableFrom<IValueHttpResult>(response).Value).ErrorCode);
    }

    private sealed class CandidateStore(params DevelopmentMatchCandidate[] candidates) : IDevelopmentMatchStore
    {
        public int Reads { get; private set; }

        public ValueTask<IReadOnlyList<DevelopmentMatchCandidate>> ListUnfinishedForPlayerAsync(string playerId,
            CancellationToken cancellationToken) => ValueTask.FromResult<IReadOnlyList<DevelopmentMatchCandidate>>(candidates);

        public ValueTask<DevelopmentMatchCandidate?> FindUnfinishedAsync(string roomId, CancellationToken cancellationToken)
        {
            Reads++;
            return ValueTask.FromResult<DevelopmentMatchCandidate?>(candidates.FirstOrDefault(candidate =>
                candidate.RoomId == roomId) ?? new(roomId, MatchStatuses.InProgress,
                    DateTimeOffset.UnixEpoch, null, [new("dhl", "P1")], null));
        }

        public ValueTask<DevelopmentMatchCandidate?> FindRoomAsync(string roomId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public ValueTask<DevelopmentMatchCandidate?> FindRemovalCandidateAsync(string roomId,
            CancellationToken cancellationToken) => ValueTask.FromResult(
                candidates.FirstOrDefault(candidate => candidate.RoomId == roomId));

        public ValueTask<IReadOnlyList<DevelopmentMatchCandidate>> ListCleanupCandidatesAsync(DateTimeOffset emptyBefore,
            DateTimeOffset staleBefore, CancellationToken cancellationToken) => throw new NotSupportedException();

        public ValueTask<bool> DeleteUnfinishedAsync(string roomId, DateTimeOffset? expectedUpdatedAt,
            CancellationToken cancellationToken) => throw new NotSupportedException();

        public ValueTask CreateResumeBaselineAsync(MatchState state, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Rejected requests cannot create a baseline.");
    }

    private sealed class ConcurrentResumeStore(DevelopmentMatchCandidate source) : IDevelopmentMatchStore
    {
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> resumedRooms = new(StringComparer.Ordinal);
        private int baselineWrites;
        private int sourceRemovalAttempts;

        public int BaselineWrites => Volatile.Read(ref baselineWrites);
        public int SourceRemovalAttempts => Volatile.Read(ref sourceRemovalAttempts);

        public ValueTask<IReadOnlyList<DevelopmentMatchCandidate>> ListUnfinishedForPlayerAsync(string playerId,
            CancellationToken cancellationToken) => throw new NotSupportedException();

        public ValueTask<DevelopmentMatchCandidate?> FindUnfinishedAsync(string roomId,
            CancellationToken cancellationToken) => ValueTask.FromResult<DevelopmentMatchCandidate?>(
                roomId == source.RoomId ? source : null);

        public ValueTask<string?> FindResumedRoomAsync(string sourceRoomId, CancellationToken cancellationToken) =>
            ValueTask.FromResult(resumedRooms.GetValueOrDefault(sourceRoomId));

        public ValueTask<DevelopmentMatchCandidate?> FindRoomAsync(string roomId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public ValueTask<IReadOnlyList<AdminMatchState>> ListActiveRoomsAsync(CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public ValueTask<DevelopmentMatchCandidate?> FindRemovalCandidateAsync(string roomId,
            CancellationToken cancellationToken) => ValueTask.FromResult<DevelopmentMatchCandidate?>(source);

        public ValueTask<IReadOnlyList<DevelopmentMatchCandidate>> ListCleanupCandidatesAsync(
            DateTimeOffset emptyBefore, DateTimeOffset staleBefore, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public ValueTask<bool> DeleteUnfinishedAsync(string roomId, DateTimeOffset? expectedUpdatedAt,
            CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref sourceRemovalAttempts);
            return ValueTask.FromResult(false);
        }

        public ValueTask CreateResumeBaselineAsync(MatchState state, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Resume source room is required for the baseline.");

        public async ValueTask<MatchClockDto?> CreateResumeBaselineAsync(string sourceRoomId, MatchState state,
            CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref baselineWrites);
            await Task.Yield();
            resumedRooms.TryAdd(sourceRoomId, state.RoomId);
            return null;
        }
    }

    private sealed class InconsistentRecoveryStore : IMatchRecoveryStore
    {
        public ValueTask<MatchRecoveryFrame?> LoadAsync(string roomId, CancellationToken cancellationToken) =>
            throw new MatchSessionException(ErrorCodes.RecoveryInconsistent, "Broken test journal.");
    }

    private sealed class TestEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Development;
        public string ApplicationName { get; set; } = nameof(DevelopmentResumeEndpointTests);
        public string ContentRootPath { get; set; } = string.Empty;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
