using Microsoft.Extensions.Logging.Abstractions;
using Riftbound.Engine;
using Riftbound.Persistence;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed class FilePlayerIdentityStoreTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("riftbound-accounts-");
    private const string AccountKey = "registered-account-key-1234";
    private const string LegacyKey = "legacy-claim-key-5678";

    private string AccountsPath => Path.Combine(_directory.FullName, "nested", "accounts.jsonl");

    [Fact]
    public async Task ReloadPreservesRegisteredAndLegacyAccountsAndSkipsBadLines()
    {
        var service = new PlayerIdentityService(OpenStore());
        Assert.Equal(PlayerIdentityStatus.Registered, (await service.RegisterAsync("玩家", AccountKey, default)).Status);
        Assert.Equal(PlayerIdentityStatus.Registered, (await service.AuthenticateAsync("Bot", LegacyKey, default)).Status);
        await File.AppendAllTextAsync(AccountsPath, "{\"handle\":\"bad-incomplete\",");

        var reloaded = new PlayerIdentityService(OpenStore());
        Assert.Equal(PlayerIdentityStatus.Verified, (await reloaded.SignInAsync(" 玩家 ", AccountKey, default)).Status);
        Assert.Equal(PlayerIdentityStatus.Verified, (await reloaded.AuthenticateAsync("Bot", LegacyKey, default)).Status);
        Assert.Equal(PlayerIdentityStatus.WrongKey, (await reloaded.SignInAsync("玩家", LegacyKey, default)).Status);
        Assert.Equal(PlayerIdentityStatus.UnknownHandle, (await reloaded.SignInAsync("bad-incomplete", AccountKey, default)).Status);
        Assert.Equal(PlayerIdentityStatus.Registered, (await reloaded.RegisterAsync("bad-incomplete", AccountKey, default)).Status);

        var afterAppend = new PlayerIdentityService(OpenStore());
        Assert.True(await afterAppend.VerifyAsync("bad-incomplete", AccountKey, default));
        var contents = await File.ReadAllTextAsync(AccountsPath);
        Assert.DoesNotContain(AccountKey, contents, StringComparison.Ordinal);
        Assert.DoesNotContain(LegacyKey, contents, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConcurrentRegisterKeepsOnlyTheWinningKey(bool fileBacked)
    {
        IPlayerIdentityStore store = fileBacked ? OpenStore() : new InMemoryPlayerIdentityStore();
        var service = new PlayerIdentityService(store);
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        async Task<PlayerIdentityResult> RegisterWhenReleased(string key)
        {
            await start.Task;
            return await service.RegisterAsync("Player", key, default);
        }

        var first = RegisterWhenReleased(AccountKey);
        var second = RegisterWhenReleased(LegacyKey);
        start.SetResult();
        var results = await Task.WhenAll(first, second);

        var winner = Assert.Single(results, result => result.Authenticated);
        Assert.Equal(PlayerIdentityStatus.Registered, winner.Status);
        Assert.Equal(PlayerIdentityStatus.HandleClaimed, Assert.Single(results, result => !result.Authenticated).Status);

        var verifier = fileBacked ? new PlayerIdentityService(OpenStore()) : service;
        var winningKey = results[0].Authenticated ? AccountKey : LegacyKey;
        var losingKey = results[0].Authenticated ? LegacyKey : AccountKey;
        Assert.True(await verifier.VerifyAsync("player", winningKey, default));
        Assert.False(await verifier.VerifyAsync("player", losingKey, default));
    }

    private FilePlayerIdentityStore OpenStore() => new(AccountsPath, NullLogger<FilePlayerIdentityStore>.Instance);

    public void Dispose() => _directory.Delete(recursive: true);
}
