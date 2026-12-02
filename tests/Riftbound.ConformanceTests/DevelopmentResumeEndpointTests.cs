using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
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

        CheckError(await DevelopmentMatchEndpoints.ListAsync("dhl", Request(OwnerKey), Development, identity, services,
            registry, default), 401, ErrorCodes.AuthenticationRequired);
        Assert.Equal(PlayerIdentityStatus.Registered, (await identity.AuthenticateAsync("dhl", OwnerKey, default)).Status);
        await identity.AuthenticateAsync("visitor", VisitorKey, default);

        var impersonation = await DevelopmentMatchEndpoints.ResumeAsync("old-room", new("dhl"), Request(VisitorKey),
            Development, identity, services, registry, engine, default);
        CheckError(impersonation, 401, ErrorCodes.AuthenticationRequired);
        Assert.Equal(0, store.Reads);

        var outsider = await DevelopmentMatchEndpoints.ResumeAsync("old-room", new("visitor"), Request(VisitorKey),
            Development, identity, services, registry, engine, default);
        CheckError(outsider, 403, "NOT_A_PARTICIPANT");
        Assert.Equal(1, store.Reads);
    }

    [Fact]
    public async Task ListDistinguishesDirectRecoveryFromSnapshotResumeAndRecoveryFailure()
    {
        var identity = new PlayerIdentityService(new InMemoryPlayerIdentityStore());
        await identity.AuthenticateAsync("dhl", OwnerKey, default);
        var seats = new Dictionary<string, string> { ["dhl"] = "P1", ["zzy"] = "P2" };
        var state = new MatchState("current", 5, 1, "dhl", seats);
        var store = new CandidateStore(
            Candidate("current", true), Candidate("older-build", false), Candidate("broken-journal", true),
            Candidate("broken-snapshot", false) with { State = null, ResumeError = "SNAPSHOT_INCOMPATIBLE" });
        var registry = new InMemoryMatchSessionRegistry(new CoreRuleEngine(), NoopMatchJournal.Instance,
            new InconsistentRecoveryStore());
        await registry.CreateDevelopmentResumeAsync("current", state, default);
        using var services = new ServiceCollection().AddSingleton<IDevelopmentMatchStore>(store).BuildServiceProvider();

        var result = await DevelopmentMatchEndpoints.ListAsync("dhl", Request(OwnerKey), Development, identity, services,
            registry, default);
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

    private static HttpRequest Request(string playerKey)
    {
        var request = new DefaultHttpContext().Request;
        request.Headers.Authorization = "Bearer " + playerKey;
        return request;
    }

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
            return ValueTask.FromResult<DevelopmentMatchCandidate?>(new(roomId, MatchStatuses.InProgress,
                DateTimeOffset.UnixEpoch, null, [new("dhl", "P1")], null));
        }

        public ValueTask<DevelopmentMatchCandidate?> FindRoomAsync(string roomId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public ValueTask<DevelopmentMatchCandidate?> FindRemovalCandidateAsync(string roomId,
            CancellationToken cancellationToken) => throw new NotSupportedException();

        public ValueTask<IReadOnlyList<DevelopmentMatchCandidate>> ListCleanupCandidatesAsync(DateTimeOffset emptyBefore,
            DateTimeOffset staleBefore, CancellationToken cancellationToken) => throw new NotSupportedException();

        public ValueTask<bool> DeleteUnfinishedAsync(string roomId, DateTimeOffset? expectedUpdatedAt,
            CancellationToken cancellationToken) => throw new NotSupportedException();

        public ValueTask CreateResumeBaselineAsync(MatchState state, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Rejected requests cannot create a baseline.");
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
