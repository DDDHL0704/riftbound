using System.Security.Cryptography;
using System.Text;
using Riftbound.Contracts;

namespace Riftbound.Engine;

// Stored separately from game state. Only the persistence adapter needs the encoded value.
public sealed class RoomPassword
{
    private readonly byte[] salt;
    private readonly byte[] digest;

    private RoomPassword(byte[] salt, byte[] digest) => (this.salt, this.digest) = (salt, digest);

    public static RoomPassword? Create(CreatePublicMatchOptionsDto? request)
    {
        var input = request?.ReadPassword();
        if (request?.Access is null or "public" && input is null) return null;
        if (request?.Access != "password" || request.Practice || !Valid(input))
            throw new ArgumentException("公开房请勿填写密码，密码房请设置 4～32 个字符的非空白密码，练习房不能设密。");

        var salt = RandomNumberGenerator.GetBytes(16);
        return new(salt, Derive(input!, salt));
    }

    private static bool Valid(string? input) => !string.IsNullOrWhiteSpace(input)
        && input.Length <= 64 && input.EnumerateRunes().Count() is >= 4 and <= 32;

    private static byte[] Derive(string input, byte[] salt) =>
        Rfc2898DeriveBytes.Pbkdf2(input, salt, 10_000, HashAlgorithmName.SHA256, 32);

    internal bool Matches(string input) =>
        Valid(input) && CryptographicOperations.FixedTimeEquals(digest, Derive(input, salt));

    internal bool SameLock(RoomPassword other) => ReferenceEquals(this, other)
        || (CryptographicOperations.FixedTimeEquals(salt, other.salt)
            && CryptographicOperations.FixedTimeEquals(digest, other.digest));

    public string EncodeForStorage() => $"v1:{Convert.ToBase64String(salt)}:{Convert.ToBase64String(digest)}";

    public static RoomPassword FromStorage(string encoded)
    {
        var salt = new byte[16];
        var digest = new byte[32];
        if (encoded.Split(':') is not ["v1", var first, var second]
            || !Convert.TryFromBase64String(first, salt, out var n) || n != salt.Length
            || !Convert.TryFromBase64String(second, digest, out n) || n != digest.Length)
            throw new MatchSessionException(ErrorCodes.RecoveryInconsistent, "房间锁暂时不可用。");
        return new(salt, digest);
    }
}

// Enough for a cold join check without reading history, generating player views or publishing a room.
public sealed class StoredRoomLock(RoomPassword password, string status, string[] players, string[]? poolOwners)
{
    internal RoomPassword Password => password;

    internal RoomPassword? ForNewSeat(string player)
    {
        if (players.Contains(player, StringComparer.Ordinal)) return null;
        MatchSession.RequireAvailableSeat(players.Length, status, poolOwners?.Contains(player, StringComparer.Ordinal) != false);
        return password;
    }
}

// Stays inside a single JoinRoom call. Neither the client nor spectator subscriptions receive this approval.
public sealed class RoomJoinApproval
{
    private readonly string room;
    private readonly string player;
    private RoomPassword? verified;

    internal RoomJoinApproval(string room, string player, RoomPassword verified) =>
        (this.room, this.player, this.verified) = (room, player, verified);

    internal bool Consume(string roomId, string playerId, RoomPassword current) =>
        roomId == room && playerId == player && Interlocked.Exchange(ref verified, null)?.SameLock(current) == true;
}

internal sealed class RoomPasswordChecks(TimeProvider clock)
{
    private readonly AccountOperations checks = new();
    private readonly Queue<(string Player, DateTimeOffset Time)> failures = new();
    private readonly Dictionary<string, int> counts = new(StringComparer.Ordinal);

    internal static MatchSessionException Required() => new(ErrorCodes.RoomPasswordRequired, "请输入房间密码。");

    internal async ValueTask VerifyAsync(RoomPassword password, string player, string? input, CancellationToken token)
    {
        if (string.IsNullOrEmpty(input)) throw Required();
        // Only checks for the same account serialize. No room, lobby or storage lock during PBKDF2.
        player = PlayerIdentityService.NormalizeHandle(player);
        using var check = await checks.BeginAsync(token, player).ConfigureAwait(false);
        lock (failures)
        {
            var cutoff = clock.GetUtcNow().AddSeconds(-60);
            while (failures.TryPeek(out var item) && item.Time <= cutoff)
            {
                failures.Dequeue();
                if (--counts[item.Player] == 0) counts.Remove(item.Player);
            }
            if (counts.GetValueOrDefault(player) >= 5)
                throw new MatchSessionException(ErrorCodes.RoomPasswordRateLimited, "密码错误次数过多，请稍后再试。");
        }

        if (password.Matches(input)) return;
        lock (failures)
        {
            failures.Enqueue((player, clock.GetUtcNow()));
            counts[player] = counts.GetValueOrDefault(player) + 1;
        }
        throw new MatchSessionException(ErrorCodes.RoomPasswordInvalid, "房间密码不正确，请重新输入。");
    }
}
