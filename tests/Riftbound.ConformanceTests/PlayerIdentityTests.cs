using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed class PlayerIdentityTests
{
    [Fact]
    public async Task RegisterCreatesAccountAndRejectsAnySecondRegistration()
    {
        var service = new PlayerIdentityService(new InMemoryPlayerIdentityStore());
        const string originalKey = "original-account-key-1234";
        const string otherKey = "different-account-key-5678";

        Assert.Equal(new PlayerIdentityResult(true, PlayerIdentityStatus.Registered, "符文玩家"),
            await service.RegisterAsync("  符文玩家  ", originalKey, default));
        Assert.Equal(new PlayerIdentityResult(false, PlayerIdentityStatus.HandleClaimed, "符文玩家"),
            await service.RegisterAsync("符文玩家", originalKey, default));
        Assert.Equal(new PlayerIdentityResult(false, PlayerIdentityStatus.HandleClaimed, "符文玩家"),
            await service.RegisterAsync("符文玩家", otherKey, default));
        Assert.True(await service.VerifyAsync("符文玩家", originalKey, default));
        Assert.False(await service.VerifyAsync("符文玩家", otherKey, default));
    }

    [Theory]
    [InlineData(" ", "valid-account-key-1234", PlayerIdentityStatus.InvalidHandle)]
    [InlineData("Alice", " short ", PlayerIdentityStatus.WeakKey)]
    public async Task RegisterAndSignInUseExistingIdentityValidation(
        string handle, string key, PlayerIdentityStatus expectedStatus)
    {
        var service = new PlayerIdentityService(new InMemoryPlayerIdentityStore());

        var registration = await service.RegisterAsync(handle, key, default);
        var signIn = await service.SignInAsync(handle, key, default);

        Assert.Equal(new PlayerIdentityResult(false, expectedStatus, PlayerIdentityService.NormalizeHandle(handle)),
            registration);
        Assert.Equal(registration, signIn);
    }

    [Fact]
    public async Task SignInVerifiesExistingAccountsWithoutClaimingUnknownHandles()
    {
        var service = new PlayerIdentityService(new InMemoryPlayerIdentityStore());
        const string key = "alice-account-key-1234";
        const string wrongKey = "different-account-key-5678";

        Assert.Equal(new PlayerIdentityResult(false, PlayerIdentityStatus.UnknownHandle, "alice"),
            await service.SignInAsync("  ALICE ", wrongKey, default));
        Assert.True((await service.RegisterAsync("Alice", key, default)).Authenticated);
        Assert.Equal(new PlayerIdentityResult(true, PlayerIdentityStatus.Verified, "alice"),
            await service.SignInAsync("  ALICE ", key, default));
        Assert.Equal(new PlayerIdentityResult(false, PlayerIdentityStatus.WrongKey, "alice"),
            await service.SignInAsync("Alice", wrongKey, default));
    }

    [Fact]
    public async Task ConcurrentRegisterKeepsOnlyTheWinningKey()
    {
        var service = new PlayerIdentityService(new InMemoryPlayerIdentityStore());
        const string firstKey = "first-account-key-1234";
        const string secondKey = "second-account-key-5678";
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        async Task<PlayerIdentityResult> RegisterWhenReleased(string key)
        {
            await start.Task;
            return await service.RegisterAsync("Player", key, default);
        }

        var first = RegisterWhenReleased(firstKey);
        var second = RegisterWhenReleased(secondKey);
        start.SetResult();
        var results = await Task.WhenAll(first, second);

        Assert.Equal(PlayerIdentityStatus.Registered, Assert.Single(results, result => result.Authenticated).Status);
        Assert.Equal(PlayerIdentityStatus.HandleClaimed, Assert.Single(results, result => !result.Authenticated).Status);
        Assert.True(await service.VerifyAsync("player", results[0].Authenticated ? firstKey : secondKey, default));
        Assert.False(await service.VerifyAsync("player", results[0].Authenticated ? secondKey : firstKey, default));
    }

    [Fact]
    public async Task FirstClaimRegistersHandleAndAuthenticates()
    {
        var service = new PlayerIdentityService(new InMemoryPlayerIdentityStore());

        var result = await service.AuthenticateAsync("Alice", "alice-secret-key-1234", CancellationToken.None);

        Assert.True(result.Authenticated);
        Assert.Equal(PlayerIdentityStatus.Registered, result.Status);
        Assert.False(await service.IsRegisteredAsync("alice", default));
    }

    [Fact]
    public async Task ExplicitAccountRegistrationIsDistinguishedFromPracticeIdentity()
    {
        var store = new InMemoryPlayerIdentityStore();
        var service = new PlayerIdentityService(store);
        await service.AuthenticateAsync("computer", "computer-practice-key-1234", default);
        await service.RegisterAsync("alice", "alice-account-key-1234", default);
        Assert.False(await service.IsRegisteredAsync("computer", default));
        Assert.False((await service.SignInAsync("computer", "computer-practice-key-1234", default)).Authenticated);
        Assert.True(await service.VerifyAsync("computer", "computer-practice-key-1234", default));
        Assert.True(await service.IsRegisteredAsync("alice", default));
    }

    [Fact]
    public async Task ReturningWithSameKeyVerifies()
    {
        var service = new PlayerIdentityService(new InMemoryPlayerIdentityStore());
        await service.AuthenticateAsync("Alice", "alice-secret-key-1234", CancellationToken.None);

        var result = await service.AuthenticateAsync("Alice", "alice-secret-key-1234", CancellationToken.None);

        Assert.True(result.Authenticated);
        Assert.Equal(PlayerIdentityStatus.Verified, result.Status);
    }

    [Fact]
    public async Task DifferentKeyForClaimedHandleIsRejected()
    {
        var service = new PlayerIdentityService(new InMemoryPlayerIdentityStore());
        await service.AuthenticateAsync("Alice", "alice-secret-key-1234", CancellationToken.None);

        var result = await service.AuthenticateAsync("Alice", "an-imposter-key-9999", CancellationToken.None);

        Assert.False(result.Authenticated);
        Assert.Equal(PlayerIdentityStatus.HandleClaimed, result.Status);
    }

    [Fact]
    public async Task HandleClaimIsCaseAndWhitespaceInsensitive()
    {
        var service = new PlayerIdentityService(new InMemoryPlayerIdentityStore());
        await service.AuthenticateAsync("Alice", "alice-secret-key-1234", CancellationToken.None);

        var result = await service.AuthenticateAsync("  alice ", "alice-secret-key-1234", CancellationToken.None);

        Assert.True(result.Authenticated);
        Assert.Equal(PlayerIdentityStatus.Verified, result.Status);
    }

    [Fact]
    public async Task EmptyHandleIsRejected()
    {
        var service = new PlayerIdentityService(new InMemoryPlayerIdentityStore());

        var result = await service.AuthenticateAsync("   ", "alice-secret-key-1234", CancellationToken.None);

        Assert.False(result.Authenticated);
        Assert.Equal(PlayerIdentityStatus.InvalidHandle, result.Status);
    }

    [Theory]
    [InlineData("ann:1")] [InlineData("ann|1")] [InlineData("ann#1")] [InlineData("ann,1")] [InlineData("ann/1")]
    [InlineData("ann\u00071")] [InlineData("abcdefghijklmnopqrstuvwxy")]
    public async Task ANewNameWithASeparatorOrTooManyCharactersIsRefusedButAnExistingOneStillSignsIn(string handle)
    {
        const string key = "separator-account-key-1234";
        var store = new InMemoryPlayerIdentityStore();
        var service = new PlayerIdentityService(store);
        var refused = new PlayerIdentityResult(false, PlayerIdentityStatus.InvalidHandle, handle);
        Assert.Equal(refused, await service.RegisterAsync(handle, key, default));
        Assert.Equal(refused, await service.AuthenticateAsync(handle, key, default));
        Assert.Null(await store.FindAsync(handle, default));

        Assert.Equal(PlayerIdentityStatus.Registered, await store.RegisterAsync(handle, PlayerKeyHasher.Hash(key), default));
        var known = new PlayerIdentityResult(true, PlayerIdentityStatus.Verified, handle);
        Assert.Equal(known, await service.SignInAsync(handle, key, default));
        Assert.Equal(known, await service.AuthenticateAsync(handle, key, default));
    }

    [Theory]
    [InlineData("符文玩家")] [InlineData("alice_01-x")] [InlineData("ai_4f9k2z")] [InlineData("abcdefghijklmnopqrstuvwx")]
    public async Task OrdinaryNamesCanStillBeRegisteredAndClaimed(string handle)
    {
        const string key = "ordinary-account-key-1234";
        var registered = new PlayerIdentityResult(true, PlayerIdentityStatus.Registered, handle);
        Assert.Equal(registered, await new PlayerIdentityService(new InMemoryPlayerIdentityStore()).RegisterAsync(handle, key, default));
        Assert.Equal(registered, await new PlayerIdentityService(new InMemoryPlayerIdentityStore()).AuthenticateAsync(handle, key, default));
    }

    [Fact]
    public async Task ShortKeyIsRejectedAsWeak()
    {
        var service = new PlayerIdentityService(new InMemoryPlayerIdentityStore());

        var result = await service.AuthenticateAsync("Alice", "short", CancellationToken.None);

        Assert.False(result.Authenticated);
        Assert.Equal(PlayerIdentityStatus.WeakKey, result.Status);
    }

    [Fact]
    public void PlayerKeyHasherIsDeterministicAndDoesNotReturnPlaintext()
    {
        const string key = "alice-secret-key-1234";

        var hash = PlayerKeyHasher.Hash(key);

        Assert.Equal(hash, PlayerKeyHasher.Hash($" {key} "));
        Assert.StartsWith("sha256:", hash);
        Assert.DoesNotContain(key, hash, StringComparison.Ordinal);
    }
}
