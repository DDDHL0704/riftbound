using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Riftbound.Engine;

namespace Riftbound.Persistence;

public sealed class FilePlayerIdentityStore : IPlayerIdentityStore
{
    private sealed record AccountEntry(string Handle, string KeyHash, DateTimeOffset RegisteredAt);

    private readonly string _path;
    private readonly object _gate = new();
    private readonly Dictionary<string, string> _keyHashByHandle = new(StringComparer.Ordinal);

    public FilePlayerIdentityStore(string path, ILogger<FilePlayerIdentityStore> logger)
    {
        _path = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);

        try
        {
            var lineNumber = 0;
            foreach (var line in File.ReadLines(_path))
            {
                lineNumber++;
                AccountEntry? entry = null;
                try
                {
                    entry = JsonSerializer.Deserialize<AccountEntry>(line, JsonSerializerOptions.Web);
                }
                catch (JsonException)
                {
                    // The line may contain key hashes. Log only its position.
                }

                if (entry is null || string.IsNullOrWhiteSpace(entry.Handle)
                    || string.IsNullOrWhiteSpace(entry.KeyHash) || entry.RegisteredAt == default
                    || !_keyHashByHandle.TryAdd(entry.Handle, entry.KeyHash))
                {
                    logger.LogWarning("Skipped invalid or duplicate account at line {LineNumber}", lineNumber);
                }
            }
        }
        catch (FileNotFoundException)
        {
            // A new store gets its file on the first successful claim.
        }
    }

    public ValueTask<PlayerIdentityStatus> ClaimOrVerifyAsync(
        string normalizedHandle, string keyHash, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            var status = CheckKey(normalizedHandle, keyHash);
            return ValueTask.FromResult(status switch
            {
                PlayerIdentityStatus.UnknownHandle => AppendAccount(normalizedHandle, keyHash, cancellationToken),
                PlayerIdentityStatus.Verified => PlayerIdentityStatus.Verified,
                _ => PlayerIdentityStatus.HandleClaimed
            });
        }
    }

    public ValueTask<PlayerIdentityStatus> RegisterAsync(
        string normalizedHandle, string keyHash, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return ValueTask.FromResult(_keyHashByHandle.ContainsKey(normalizedHandle)
                ? PlayerIdentityStatus.HandleClaimed
                : AppendAccount(normalizedHandle, keyHash, cancellationToken));
        }
    }

    public ValueTask<PlayerIdentityStatus> SignInAsync(
        string normalizedHandle, string keyHash, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return ValueTask.FromResult(CheckKey(normalizedHandle, keyHash));
        }
    }

    public async ValueTask<bool> VerifyAsync(string normalizedHandle, string keyHash, CancellationToken cancellationToken) =>
        await SignInAsync(normalizedHandle, keyHash, cancellationToken).ConfigureAwait(false)
        == PlayerIdentityStatus.Verified;

    private PlayerIdentityStatus CheckKey(string handle, string keyHash)
    {
        if (!_keyHashByHandle.TryGetValue(handle, out var stored))
        {
            return PlayerIdentityStatus.UnknownHandle;
        }

        return string.Equals(stored, keyHash, StringComparison.Ordinal)
            ? PlayerIdentityStatus.Verified
            : PlayerIdentityStatus.WrongKey;
    }

    private PlayerIdentityStatus AppendAccount(string handle, string keyHash, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var entry = JsonSerializer.Serialize(new AccountEntry(handle, keyHash, DateTimeOffset.UtcNow),
            JsonSerializerOptions.Web);

        // Append under the same lock as the handle check and publish only after the disk flush.
        using (var stream = new FileStream(_path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read, bufferSize: 1))
        {
            var originalLength = stream.Length;
            var separator = string.Empty;
            if (originalLength > 0)
            {
                // A truncated final line must not swallow the next account.
                stream.Seek(-1, SeekOrigin.End);
                if (stream.ReadByte() != '\n')
                {
                    separator = "\n";
                }
            }

            try
            {
                stream.Write(Encoding.UTF8.GetBytes(separator + entry + "\n"));
                stream.Flush(flushToDisk: true);
            }
            catch (IOException)
            {
                stream.SetLength(originalLength);
                stream.Flush(flushToDisk: true);
                throw;
            }
        }

        _keyHashByHandle.Add(handle, keyHash);
        return PlayerIdentityStatus.Registered;
    }
}
