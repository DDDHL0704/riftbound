using System.Security.Cryptography;
using System.Text;
using Riftbound.Contracts;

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
    ValueTask<IReadOnlyDictionary<string, string>> GetDisplayNamesAsync(string[] handles, CancellationToken cancellationToken);
    ValueTask<PlayerIdentityStatus> SetDisplayNameAsync(string handle, string keyHash, string displayName, CancellationToken cancellationToken);
    ValueTask<IReadOnlyDictionary<string, PlayerPrivacyDto>> ReadPrivacyAsync(string[] handles, CancellationToken cancellationToken);
    ValueTask<PlayerPrivacyDto?> UpdatePrivacyAsync(string handle, PlayerPrivacyUpdateDto update, CancellationToken cancellationToken);
    ValueTask<PlayerIdentityStatus> ResetKeyAsync(string handle, string keyHash, CancellationToken cancellationToken);
    ValueTask<PlayerIdentityStatus> ChangeKeyAsync(string handle, string oldHash, string newHash, CancellationToken cancellationToken);
    ValueTask<PlayerIdentityStatus> RenameAsync(string handle, string newHandle, CancellationToken cancellationToken);
    ValueTask<PlayerIdentityStatus> SetBannedAsync(string handle, bool banned, string? reason, CancellationToken cancellationToken,
        DateTimeOffset? untilUtc = null, string? actor = null);
    ValueTask<IReadOnlyList<PlayerIdentityRecord>> ListAsync(string[] onlineHandles, CancellationToken cancellationToken);
    ValueTask<PlayerIdentityRecord?> FindAsync(string handle, CancellationToken cancellationToken);
}

public sealed record PlayerIdentityRecord(string Handle, DateTimeOffset RegisteredAtUtc, bool Banned, string? BanReason,
    string KeySaltHandle, DateTimeOffset? BanUntilUtc = null, string? BanSetBy = null);

public enum PlayerIdentityStatus
{
    Registered,
    Verified,
    HandleClaimed,
    InvalidHandle,
    WeakKey,
    UnknownHandle,
    WrongKey,
    Banned,
    PlayerInMatch
}

public sealed record PlayerIdentityResult(bool Authenticated, PlayerIdentityStatus Status, string NormalizedHandle);

public sealed class InMemoryPlayerIdentityStore(TimeProvider? timeProvider = null) : IPlayerIdentityStore
{
    private readonly TimeProvider clock = timeProvider ?? TimeProvider.System;
    private sealed record Entry(string KeyHash, bool IsRegistered, PlayerIdentityRecord Account)
    {
        public string? DisplayName { get; init; }
        public PlayerPrivacyDto Privacy { get; init; } = new();
    }
    private readonly Dictionary<string, Entry> entries = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> displayNameOwners = new(StringComparer.Ordinal);
    private readonly object gate = new();

    public ValueTask<PlayerIdentityStatus> ClaimOrVerifyAsync(string handle, string keyHash, CancellationToken cancellationToken)
    {
        lock (gate)
        {
            if (TryRegister(handle, keyHash, isRegistered: false))
                return ValueTask.FromResult(PlayerIdentityStatus.Registered);
            var status = CheckKey(handle, keyHash);
            return ValueTask.FromResult(status is PlayerIdentityStatus.Verified or PlayerIdentityStatus.Banned
                ? status : PlayerIdentityStatus.HandleClaimed);
        }
    }

    public ValueTask<PlayerIdentityStatus> RegisterAsync(string handle, string keyHash, CancellationToken cancellationToken)
    {
        lock (gate)
            return ValueTask.FromResult(TryRegister(handle, keyHash, isRegistered: true)
                ? PlayerIdentityStatus.Registered : PlayerIdentityStatus.HandleClaimed);
    }

    public ValueTask<PlayerIdentityStatus> SignInAsync(string handle, string keyHash, CancellationToken cancellationToken)
    {
        lock (gate) return ValueTask.FromResult(entries.GetValueOrDefault(handle)?.IsRegistered == true
            ? CheckKey(handle, keyHash) : PlayerIdentityStatus.UnknownHandle);
    }

    public ValueTask<bool> VerifyAsync(string handle, string keyHash, CancellationToken cancellationToken)
    {
        lock (gate) return ValueTask.FromResult(CheckKey(handle, keyHash) == PlayerIdentityStatus.Verified);
    }

    public ValueTask<bool> IsRegisteredAsync(string handle, CancellationToken cancellationToken)
    {
        lock (gate) return ValueTask.FromResult(entries.GetValueOrDefault(handle)?.IsRegistered == true);
    }

    public ValueTask<IReadOnlyDictionary<string, string>> GetDisplayNamesAsync(string[] handles, CancellationToken cancellationToken)
    {
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        lock (gate)
            foreach (var handle in handles)
                if (entries.GetValueOrDefault(handle)?.DisplayName is { } name)
                    names[handle] = name;
        return ValueTask.FromResult<IReadOnlyDictionary<string, string>>(names);
    }

    public ValueTask<PlayerIdentityStatus> SetDisplayNameAsync(string handle, string keyHash, string displayName,
        CancellationToken cancellationToken)
    {
        lock (gate)
        {
            if (CheckKey(handle, keyHash) != PlayerIdentityStatus.Verified || !entries[handle].IsRegistered)
                return ValueTask.FromResult(PlayerIdentityStatus.WrongKey);
            var key = PlayerIdentityService.NormalizeHandle(displayName);
            if (NameTaken(key, handle))
                return ValueTask.FromResult(PlayerIdentityStatus.HandleClaimed);

            var entry = entries[handle];
            if (entry.DisplayName is { } previous)
                displayNameOwners.Remove(PlayerIdentityService.NormalizeHandle(previous));
            displayNameOwners[key] = handle;
            entries[handle] = entry with { DisplayName = displayName };
            return ValueTask.FromResult(PlayerIdentityStatus.Verified);
        }
    }

    private bool NameTaken(string key, string owner) =>
        (key != owner && entries.ContainsKey(key))
        || (displayNameOwners.TryGetValue(key, out var other) && other != owner);

    public ValueTask<IReadOnlyDictionary<string, PlayerPrivacyDto>> ReadPrivacyAsync(string[] handles, CancellationToken cancellationToken)
    {
        var result = new Dictionary<string, PlayerPrivacyDto>(StringComparer.Ordinal);
        lock (gate)
        {
            foreach (var handle in handles)
                if (entries.TryGetValue(handle, out var entry) && entry.IsRegistered)
                    result[handle] = entry.Privacy;
        }
        return ValueTask.FromResult<IReadOnlyDictionary<string, PlayerPrivacyDto>>(result);
    }

    public ValueTask<PlayerPrivacyDto?> UpdatePrivacyAsync(string handle, PlayerPrivacyUpdateDto update, CancellationToken cancellationToken)
    {
        lock (gate)
        {
            if (!entries.TryGetValue(handle, out var entry) || !entry.IsRegistered)
                return ValueTask.FromResult<PlayerPrivacyDto?>(null);
            var privacy = new PlayerPrivacyDto(update.FriendsMaySpectate ?? entry.Privacy.FriendsMaySpectate,
                update.InvitesFrom ?? entry.Privacy.InvitesFrom, update.ShowInOnlineList ?? entry.Privacy.ShowInOnlineList);
            entries[handle] = entry with { Privacy = privacy };
            return ValueTask.FromResult<PlayerPrivacyDto?>(privacy);
        }
    }

    public ValueTask<PlayerIdentityStatus> ResetKeyAsync(string handle, string keyHash, CancellationToken cancellationToken)
    {
        lock (gate)
        {
            if (!entries.TryGetValue(handle, out var entry))
                return ValueTask.FromResult(PlayerIdentityStatus.UnknownHandle);
            entries[handle] = entry with { KeyHash = keyHash };
            return ValueTask.FromResult(PlayerIdentityStatus.Verified);
        }
    }

    public ValueTask<PlayerIdentityStatus> ChangeKeyAsync(string handle, string oldHash, string newHash, CancellationToken cancellationToken)
    {
        lock (gate)
        {
            if (CheckKey(handle, oldHash) != PlayerIdentityStatus.Verified)
                return ValueTask.FromResult(PlayerIdentityStatus.WrongKey);
            return ResetKeyAsync(handle, newHash, cancellationToken);
        }
    }

    public ValueTask<PlayerIdentityStatus> RenameAsync(string handle, string newHandle, CancellationToken cancellationToken)
    {
        lock (gate)
        {
            if (!entries.TryGetValue(handle, out var entry))
                return ValueTask.FromResult(PlayerIdentityStatus.UnknownHandle);
            if (handle == newHandle)
                return ValueTask.FromResult(PlayerIdentityStatus.Verified);
            if (NameTaken(newHandle, handle))
                return ValueTask.FromResult(PlayerIdentityStatus.HandleClaimed);
            if (entry.DisplayName is { } name)
                displayNameOwners[PlayerIdentityService.NormalizeHandle(name)] = newHandle;
            entries.Remove(handle);
            entries.Add(newHandle, entry with { Account = entry.Account with { Handle = newHandle } });
            return ValueTask.FromResult(PlayerIdentityStatus.Verified);
        }
    }

    public ValueTask<PlayerIdentityStatus> SetBannedAsync(string handle, bool banned, string? reason,
        CancellationToken cancellationToken, DateTimeOffset? untilUtc = null, string? actor = null)
    {
        lock (gate)
        {
            if (!entries.TryGetValue(handle, out var entry))
                return ValueTask.FromResult(PlayerIdentityStatus.UnknownHandle);
            entries[handle] = entry with { Account = entry.Account with
            {
                Banned = banned,
                BanReason = banned ? reason : null,
                BanUntilUtc = banned ? untilUtc : null,
                BanSetBy = banned ? actor : null
            } };
            return ValueTask.FromResult(PlayerIdentityStatus.Verified);
        }
    }

    public ValueTask<IReadOnlyList<PlayerIdentityRecord>> ListAsync(string[] onlineHandles, CancellationToken cancellationToken)
    {
        var online = onlineHandles.ToHashSet(StringComparer.Ordinal);
        var now = clock.GetUtcNow();
        lock (gate)
            return ValueTask.FromResult<IReadOnlyList<PlayerIdentityRecord>>(entries.Values.Where(entry => entry.IsRegistered)
                .Select(entry => EffectiveBan(entry.Account, now))
                .OrderByDescending(account => online.Contains(account.Handle))
                .ThenBy(account => account.Handle, StringComparer.Ordinal).ToArray());
    }

    public ValueTask<PlayerIdentityRecord?> FindAsync(string handle, CancellationToken cancellationToken)
    {
        lock (gate) return ValueTask.FromResult(entries.GetValueOrDefault(handle)?.Account is { } account
            ? EffectiveBan(account, clock.GetUtcNow()) : null);
    }

    private bool TryRegister(string handle, string keyHash, bool isRegistered) =>
        !displayNameOwners.ContainsKey(handle) && entries.TryAdd(handle,
            new Entry(keyHash, isRegistered, new PlayerIdentityRecord(handle, DateTimeOffset.UtcNow, false, null, handle)));

    private PlayerIdentityStatus CheckKey(string handle, string keyHash)
    {
        if (!entries.TryGetValue(handle, out var entry)) return PlayerIdentityStatus.UnknownHandle;
        if (PlayerIdentityService.IsBanActive(entry.Account, clock.GetUtcNow()))
            return PlayerIdentityStatus.Banned;
        return entry.KeyHash == keyHash ? PlayerIdentityStatus.Verified : PlayerIdentityStatus.WrongKey;
    }

    private static PlayerIdentityRecord EffectiveBan(PlayerIdentityRecord account, DateTimeOffset now) =>
        account.Banned && !PlayerIdentityService.IsBanActive(account, now)
            ? account with { Banned = false, BanReason = null, BanUntilUtc = null }
            : account;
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
    public const int MinimumKeyLength = 16;
    public const int MaximumHandleLength = 24;

    // Handles become parts of the engine's own markers and ids, which these characters separate.
    public static bool IsAllowedNewHandle(string normalizedHandle) =>
        normalizedHandle.Length is > 0 and <= MaximumHandleLength
        && !normalizedHandle.Any(character => char.IsControl(character) || ":|#,/".Contains(character));

    public ValueTask<bool> IsRegisteredAsync(string normalizedHandle, CancellationToken cancellationToken) =>
        store.IsRegisteredAsync(normalizedHandle, cancellationToken);

    public async ValueTask<PlayerPrivacyDto?> GetPrivacyAsync(string handle, CancellationToken cancellationToken) =>
        (await store.ReadPrivacyAsync([handle], cancellationToken)).GetValueOrDefault(handle);

    public ValueTask<PlayerPrivacyDto?> UpdatePrivacyAsync(string handle, PlayerPrivacyUpdateDto update, CancellationToken cancellationToken) =>
        store.UpdatePrivacyAsync(handle, update, cancellationToken);

    public ValueTask<PlayerIdentityResult> AuthenticateAsync(
        string? handle, string? playerKey, CancellationToken cancellationToken) =>
        // Somebody who already has another kind of name keeps it.
        ValidateAndAuthenticateAsync(handle, playerKey, async (name, keyHash, token) =>
            IsAllowedNewHandle(name) || await store.FindAsync(name, token) is not null
                ? await store.ClaimOrVerifyAsync(name, keyHash, token) : PlayerIdentityStatus.InvalidHandle, cancellationToken);

    public ValueTask<PlayerIdentityResult> RegisterAsync(
        string? handle, string? accountKey, CancellationToken cancellationToken) =>
        ValidateAndAuthenticateAsync(handle, accountKey, (name, keyHash, token) => IsAllowedNewHandle(name)
            ? store.RegisterAsync(name, keyHash, token) : ValueTask.FromResult(PlayerIdentityStatus.InvalidHandle), cancellationToken);

    public ValueTask<PlayerIdentityResult> SignInAsync(
        string? handle, string? accountKey, CancellationToken cancellationToken) =>
        ValidateAndAuthenticateAsync(handle, accountKey, store.SignInAsync, cancellationToken);

    public async ValueTask<PlayerIdentityStatus> ChangeKeyAsync(string handle, string? oldKey, string? newKey,
        CancellationToken cancellationToken)
    {
        if (!HasValidKey(oldKey)) return PlayerIdentityStatus.WrongKey;
        if (!HasValidKey(newKey))
            return await store.VerifyAsync(handle, PlayerKeyHasher.Hash(oldKey!), cancellationToken)
                ? PlayerIdentityStatus.WeakKey : PlayerIdentityStatus.WrongKey;
        return await store.ChangeKeyAsync(handle, PlayerKeyHasher.Hash(oldKey!), PlayerKeyHasher.Hash(newKey!), cancellationToken);
    }

    public static bool HasValidKey(string? key) => key?.Trim().Length >= MinimumKeyLength;

    public static bool IsBanActive(PlayerIdentityRecord account, DateTimeOffset now) =>
        IsBanActive(account.Banned, account.BanUntilUtc, now);

    public static bool IsBanActive(bool banned, DateTimeOffset? untilUtc, DateTimeOffset now) =>
        banned && (untilUtc is null || untilUtc > now);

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
