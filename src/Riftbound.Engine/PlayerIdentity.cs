using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace Riftbound.Engine;

/// <summary>
/// Persists the secret-key hash claimed for each player handle so a returning player can
/// prove ownership of their name. Lightweight identity binding: a handle is owned by the
/// first key that claims it, and only that key authenticates afterwards.
/// </summary>
public interface IPlayerIdentityStore
{
    /// <summary>
    /// Atomically claims <paramref name="normalizedHandle"/> with <paramref name="keyHash"/> when it is
    /// unclaimed (returning <see cref="PlayerIdentityStatus.Registered"/>), verifies a matching key on a
    /// claimed handle (<see cref="PlayerIdentityStatus.Verified"/>), or rejects a different key
    /// (<see cref="PlayerIdentityStatus.HandleClaimed"/>).
    /// </summary>
    ValueTask<PlayerIdentityStatus> ClaimOrVerifyAsync(
        string normalizedHandle,
        string keyHash,
        CancellationToken cancellationToken);

    // An existing handle is always rejected, even when the key matches.
    ValueTask<PlayerIdentityStatus> RegisterAsync(
        string normalizedHandle,
        string keyHash,
        CancellationToken cancellationToken);

    // Checks an existing handle without claiming it.
    ValueTask<PlayerIdentityStatus> SignInAsync(
        string normalizedHandle,
        string keyHash,
        CancellationToken cancellationToken);

    ValueTask<bool> VerifyAsync(string normalizedHandle, string keyHash, CancellationToken cancellationToken);

    ValueTask<bool> IsRegisteredAsync(string normalizedHandle, CancellationToken cancellationToken);
}

public enum PlayerIdentityStatus
{
    Registered,
    Verified,
    HandleClaimed,
    InvalidHandle,
    WeakKey,
    UnknownHandle,
    WrongKey
}

public sealed record PlayerIdentityResult(bool Authenticated, PlayerIdentityStatus Status, string NormalizedHandle);

public sealed class InMemoryPlayerIdentityStore : IPlayerIdentityStore
{
    private sealed record Identity(string KeyHash, bool IsRegistered);
    private readonly ConcurrentDictionary<string, Identity> _identityByHandle = new(StringComparer.Ordinal);

    public ValueTask<PlayerIdentityStatus> ClaimOrVerifyAsync(
        string normalizedHandle,
        string keyHash,
        CancellationToken cancellationToken)
    {
        // Handles are write-once, so a failed add can safely check the winning key.
        if (_identityByHandle.TryAdd(normalizedHandle, new Identity(keyHash, false)))
        {
            return ValueTask.FromResult(PlayerIdentityStatus.Registered);
        }

        return ValueTask.FromResult(CheckKey(normalizedHandle, keyHash) == PlayerIdentityStatus.Verified
            ? PlayerIdentityStatus.Verified
            : PlayerIdentityStatus.HandleClaimed);
    }

    public ValueTask<PlayerIdentityStatus> RegisterAsync(
        string normalizedHandle, string keyHash, CancellationToken cancellationToken) =>
        ValueTask.FromResult(_identityByHandle.TryAdd(normalizedHandle, new Identity(keyHash, true))
            ? PlayerIdentityStatus.Registered
            : PlayerIdentityStatus.HandleClaimed);

    public ValueTask<PlayerIdentityStatus> SignInAsync(
        string normalizedHandle, string keyHash, CancellationToken cancellationToken) =>
        ValueTask.FromResult(IsRegistered(normalizedHandle)
            ? CheckKey(normalizedHandle, keyHash) : PlayerIdentityStatus.UnknownHandle);

    public ValueTask<bool> VerifyAsync(string normalizedHandle, string keyHash, CancellationToken cancellationToken) =>
        ValueTask.FromResult(CheckKey(normalizedHandle, keyHash) == PlayerIdentityStatus.Verified);

    public ValueTask<bool> IsRegisteredAsync(string normalizedHandle, CancellationToken cancellationToken) =>
        ValueTask.FromResult(IsRegistered(normalizedHandle));

    private bool IsRegistered(string handle) =>
        _identityByHandle.TryGetValue(handle, out var identity) && identity.IsRegistered;

    private PlayerIdentityStatus CheckKey(string handle, string keyHash)
    {
        if (!_identityByHandle.TryGetValue(handle, out var identity))
        {
            return PlayerIdentityStatus.UnknownHandle;
        }

        return string.Equals(identity.KeyHash, keyHash, StringComparison.Ordinal)
            ? PlayerIdentityStatus.Verified
            : PlayerIdentityStatus.WrongKey;
    }
}

public static class PlayerKeyHasher
{
    public static string Hash(string playerKey)
    {
        var normalized = playerKey.Trim();
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
        return $"sha256:{Convert.ToHexString(bytes).ToLowerInvariant()}";
    }
}

public sealed class PlayerIdentityService(IPlayerIdentityStore store)
{
    public ValueTask<bool> IsRegisteredAsync(string normalizedHandle, CancellationToken cancellationToken) =>
        store.IsRegisteredAsync(normalizedHandle, cancellationToken);
    public const int MinimumKeyLength = 16;

    public ValueTask<PlayerIdentityResult> AuthenticateAsync(
        string? handle, string? playerKey, CancellationToken cancellationToken) =>
        ValidateAndAuthenticateAsync(handle, playerKey, store.ClaimOrVerifyAsync, cancellationToken);

    public ValueTask<PlayerIdentityResult> RegisterAsync(
        string? handle, string? accountKey, CancellationToken cancellationToken) =>
        ValidateAndAuthenticateAsync(handle, accountKey, store.RegisterAsync, cancellationToken);

    public ValueTask<PlayerIdentityResult> SignInAsync(
        string? handle, string? accountKey, CancellationToken cancellationToken) =>
        ValidateAndAuthenticateAsync(handle, accountKey, store.SignInAsync, cancellationToken);

    private static async ValueTask<PlayerIdentityResult> ValidateAndAuthenticateAsync(
        string? handle,
        string? playerKey,
        Func<string, string, CancellationToken, ValueTask<PlayerIdentityStatus>> authenticate,
        CancellationToken cancellationToken)
    {
        var normalizedHandle = NormalizeHandle(handle);
        if (normalizedHandle.Length == 0)
        {
            return new PlayerIdentityResult(false, PlayerIdentityStatus.InvalidHandle, normalizedHandle);
        }

        var trimmedKey = (playerKey ?? string.Empty).Trim();
        if (trimmedKey.Length < MinimumKeyLength)
        {
            return new PlayerIdentityResult(false, PlayerIdentityStatus.WeakKey, normalizedHandle);
        }

        var status = await authenticate(normalizedHandle, PlayerKeyHasher.Hash(trimmedKey), cancellationToken)
            .ConfigureAwait(false);
        var authenticated = status is PlayerIdentityStatus.Registered or PlayerIdentityStatus.Verified;
        return new PlayerIdentityResult(authenticated, status, normalizedHandle);
    }

    public ValueTask<bool> VerifyAsync(string normalizedHandle, string? playerKey, CancellationToken cancellationToken)
    {
        var trimmedKey = playerKey?.Trim() ?? string.Empty;
        return trimmedKey.Length < MinimumKeyLength
            ? ValueTask.FromResult(false)
            : store.VerifyAsync(normalizedHandle, PlayerKeyHasher.Hash(trimmedKey), cancellationToken);
    }

    public static string NormalizeHandle(string? handle)
    {
        return (handle ?? string.Empty).Trim().ToLowerInvariant();
    }
}
