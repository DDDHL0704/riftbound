using Microsoft.AspNetCore.SignalR;
using Riftbound.Contracts;
using Riftbound.Engine;

namespace Riftbound.Api.Hubs;

public sealed class SocialLobby(TimeProvider clock, ILogger<SocialLobby>? logger = null)
{
    internal const string AllAccounts = "accounts:authenticated";
    internal const string Lobby = "LOBBY";
    internal const string InMatch = "IN_MATCH";
    private const string Offline = "OFFLINE";
    private const string Matchmaking = "MATCHMAKING";
    private static readonly TimeSpan InviteLifetime = TimeSpan.FromSeconds(30);

    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly Dictionary<string, Account> accounts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PendingInvite> invites = new(StringComparer.Ordinal);

    // The lobby lock protects in-memory presence and invitations.
    internal async ValueTask<IDisposable> EnterAsync(CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken);
        return new LobbyLock(gate);
    }

    private sealed class LobbyLock(SemaphoreSlim gate) : IDisposable
    {
        public void Dispose() => gate.Release();
    }

    internal static string AccountGroup(string handle) => $"account:{Uri.EscapeDataString(handle)}";

    internal IReadOnlyList<PresenceDto> OnlinePlayers() =>
        accounts.OrderBy(entry => entry.Key, StringComparer.Ordinal)
            .Select(entry => new PresenceDto(entry.Key, entry.Value.Status)).ToArray();

    internal string Status(string handle) => accounts.TryGetValue(handle, out var account) ? account.Status : Offline;

    internal async Task ConnectAsync(string handle, string connection, IHubClients<IGameClient> clients)
    {
        if (!accounts.TryGetValue(handle, out var account))
            accounts.Add(handle, account = new Account());
        if (account.Rooms.TryAdd(connection, null))
            await RefreshAsync(handle, clients);
    }

    internal async Task DisconnectAsync(string handle, string connection, IHubClients<IGameClient> clients)
    {
        if (!accounts.TryGetValue(handle, out var account) || !account.Rooms.Remove(connection)) return;
        if (account.Rooms.Count > 0)
        {
            await RefreshAsync(handle, clients);
            return;
        }
        accounts.Remove(handle);
        await clients.Group(AllAccounts).Presence(new(handle, Offline));
        await EndInvitesAsync(handle, "OFFLINE", clients);
    }

    internal void SetRoom(string handle, string connection, IMatchSession? session)
    {
        if (!accounts.TryGetValue(handle, out var account) || !account.Rooms.ContainsKey(connection)) return;
        account.Rooms[connection] = session;
        if (session is not null)
        {
            account.AssignedRoom = null;
            account.Quick = account.Ranked = false;
        }
    }

    internal async Task MatchmakingAsync(MatchmakingQueueResult result, bool ranked, IHubClients<IGameClient> clients)
    {
        if (result.OpponentPlayerId is { } opponent)
        {
            AssignRoom(result.PlayerId, result.Room);
            AssignRoom(opponent, result.Room);
            await RefreshAsync(opponent, clients);
        }
        else if (accounts.TryGetValue(result.PlayerId, out var account))
        {
            if (ranked) account.Ranked = result.State == MatchmakingStates.Queued;
            else account.Quick = result.State == MatchmakingStates.Queued;
        }
        await RefreshAsync(result.PlayerId, clients);
    }

    internal void AssignRoom(string handle, IMatchSession? session)
    {
        if (!accounts.TryGetValue(handle, out var account)) return;
        account.AssignedRoom = session;
        account.Quick = account.Ranked = false;
    }

    internal async Task RefreshAsync(string handle, IHubClients<IGameClient> clients)
    {
        if (!accounts.TryGetValue(handle, out var account)) return;
        var status = account.Status;
        if (status == account.PublishedStatus) return;
        account.PublishedStatus = status;
        await clients.Group(AllAccounts).Presence(new(handle, status));
        if (status != Lobby) await EndInvitesAsync(handle, "CANCELLED", clients);
    }

    internal PendingInvite AddInvite(string from, string to, InviteOptionsDto options)
    {
        var invite = new PendingInvite(new(Guid.NewGuid().ToString("N"), from, options, clock.GetUtcNow() + InviteLifetime), to);
        invites.Add(invite.Message.InviteId, invite);
        logger?.LogInformation("Invite started {From} {To} {InviteId}", from, to, invite.Message.InviteId);
        return invite;
    }

    internal bool HasOutgoingInvite(string handle) => invites.Values.Any(invite => invite.Message.From == handle);

    internal PendingInvite? FindInvite(string? inviteId) => inviteId is null ? null : invites.GetValueOrDefault(inviteId);

    internal async Task ExpireInvitesAsync(IHubClients<IGameClient> clients)
    {
        var now = clock.GetUtcNow();
        foreach (var invite in invites.Values.Where(invite => !invite.Accepting && invite.Message.ExpiresAtUtc <= now).ToArray())
            await FinishInviteAsync(invite, "EXPIRED", clients);
    }

    private async Task EndInvitesAsync(string handle, string outcome, IHubClients<IGameClient> clients)
    {
        var now = clock.GetUtcNow();
        foreach (var invite in invites.Values.Where(invite => !invite.Accepting && (invite.Message.From == handle || invite.To == handle)).ToArray())
            await FinishInviteAsync(invite, invite.Message.ExpiresAtUtc <= now ? "EXPIRED" : outcome, clients);
    }

    internal async Task<InviteResultDto> FinishInviteAsync(PendingInvite invite, string outcome,
        IHubClients<IGameClient> clients, string? roomId = null)
    {
        invites.Remove(invite.Message.InviteId);
        logger?.LogInformation("Invite ended {From} {To} {InviteId} {Outcome} {RoomId}",
            invite.Message.From, invite.To, invite.Message.InviteId, outcome, roomId);
        var result = new InviteResultDto(invite.Message.InviteId, outcome, roomId);
        await clients.Groups([AccountGroup(invite.Message.From), AccountGroup(invite.To)]).InviteResult(result);
        return result;
    }

    internal sealed record PendingInvite(InviteDto Message, string To)
    {
        public bool Accepting { get; set; }
    }

    private sealed class Account
    {
        public Dictionary<string, IMatchSession?> Rooms { get; } = new(StringComparer.Ordinal);
        public IMatchSession? AssignedRoom { get; set; }
        public bool Quick { get; set; }
        public bool Ranked { get; set; }
        public string? PublishedStatus { get; set; }

        public string Status => AssignedRoom?.IsUnfinished == true || Rooms.Values.Any(room => room?.IsUnfinished == true)
            ? InMatch : Quick || Ranked ? Matchmaking : Lobby;
    }
}

internal sealed class InviteExpiryService(SocialLobby lobby, IHubContext<GameHub, IGameClient> hub, TimeProvider clock,
    ILogger<InviteExpiryService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(250), clock);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                using var entry = await lobby.EnterAsync(stoppingToken);
                await lobby.ExpireInvitesAsync(hub.Clients);
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(exception, "Invite expiry failed.");
            }
        }
    }
}
