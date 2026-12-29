using System.Data.Common;
using Riftbound.Contracts;
using Riftbound.Engine;

namespace Riftbound.Api.Hubs;

public sealed partial class GameHub
{
    public Task<TournamentListDto?> ListTournaments(string? status, Guid? cursor) =>
        RunTournamentAsync<TournamentListDto>(async (_, token) => await tournamentHub!.ListAsync(status, cursor, token));

    public Task<TournamentDetailDto?> GetTournament(Guid tournamentId) =>
        RunTournamentAsync<TournamentDetailDto>(async (handle, token) =>
            await tournamentHub!.GetAsync(tournamentId, handle, token, SpectatorEntries(handle)));

    public Task<TournamentSummaryDto?> CreateTournament(TournamentCreateRequest request) =>
        EditTournamentAsync((handle, token) =>
        {
            ArgumentNullException.ThrowIfNull(request);
            if (!Enum.TryParse<TournamentFormat>(request.Format, true, out var format)
                || !Enum.TryParse<TournamentGameFormat>(request.GameFormat, true, out var gameFormat))
                throw new TournamentException(TournamentError.InvalidInput, "比赛赛制或对局格式无效。");
            if (gameFormat == TournamentGameFormat.Sealed)
                throw new TournamentException(TournamentError.InvalidInput, "现开赛事尚未开放。");
            return tournamentService!.CreateAsync(handle, new(request.Title, format, gameFormat, request.Capacity,
                AllowSpectators: request.AllowSpectators), token);
        });

    public Task<TournamentSummaryDto?> RegisterTournament(Guid tournamentId, string? deckId) =>
        EditTournamentAsync((handle, token) => tournamentService!.RegisterAsync(tournamentId, handle, deckId, token));

    public Task<TournamentSummaryDto?> StartTournament(Guid tournamentId) =>
        RunTournamentAsync(async (handle, token) => TournamentHubService.Summary(
            await tournamentHub!.StartAsync(tournamentId, handle, () => AccountHandle == handle, token)));

    public Task<TournamentSummaryDto?> CancelTournament(Guid tournamentId) =>
        RunTournamentAsync(async (handle, token) => TournamentHubService.Summary(
            await tournamentHub!.CancelAsync(tournamentId, handle, () => AccountHandle == handle, token)));

    public Task<TournamentSummaryDto?> WithdrawTournament(Guid tournamentId) =>
        RunTournamentAsync(async (handle, token) => TournamentHubService.Summary(
            await tournamentHub!.WithdrawAsync(tournamentId, handle, () => AccountHandle == handle, token)));

    public Task<PlayerSessionDto?> JoinTournamentMatch(TournamentMatchTargetRequest target) =>
        RunTournamentAsync(async (handle, token) =>
        {
            ArgumentNullException.ThrowIfNull(target);
            var room = await tournamentHub!.ResolveTargetAsync(target, handle, token);
            (IMatchSession Session, PlayerSessionDto Seat, TournamentRoom Room)? prepared = null;
            TournamentState? arrived = null;
            await using var sends = new ClientSends(logger);
            var joined = await SwitchRoomAsync(room.RoomId, handle, async () =>
            {
                if (prepared is not { } claimed) return false;
                using var entry = playerConnections?.BeginRoomEntry(room.RoomId);
                if (!await JoinRoomGroupsAsync(room.RoomId, handle)) return false;
                try
                {
                    if (!await ApplyRoomEntryAsync(handle, claimed.Session))
                    {
                        await RemoveRoomGroups();
                        return false;
                    }
                    arrived = await tournamentHub.RecordArrivalAsync(target.TournamentId, claimed.Room, claimed.Seat.Seat == "P1");
                }
                catch
                {
                    playerConnections?.LeaveRoom(Context.ConnectionId, room.RoomId);
                    using (await EnterSocialLobbyAsync(CancellationToken.None))
                        socialLobby?.SetRoom(handle, Context.ConnectionId, null);
                    await RemoveRoomGroups();
                    throw;
                }
                sends.Start(() => Clients.Caller.Joined(new WsServerMessage(MessageType.JOIN, room.RoomId, handle, 0, claimed.Seat)));
                SendRoomJoinedViews(claimed.Session, room.RoomId, handle, sends);
                return true;
            }, async () =>
            {
                if (AccountHandle != handle)
                    throw new MatchSessionException(ErrorCodes.AccountRequired, "需要注册账号。");
                prepared = await tournamentHub.ClaimAsync(target, room.RoomId, handle, token);
            });
            if (!joined || prepared is not { } destination) return null;
            if (arrived is not null) await tournamentHub.PublishUpdatedAsync(arrived);
            return destination.Seat;
        });

    private Task<TournamentSummaryDto?> EditTournamentAsync(Func<string, CancellationToken, ValueTask<TournamentState>> edit) =>
        RunTournamentAsync(async (handle, token) =>
        {
            if (tournamentService is null)
                throw new MatchSessionException(ErrorCodes.UnsupportedCommand, "赛事服务暂不可用。");
            TournamentState state;
            using (await PlayerOperations.BeginAsync(token, handle))
            {
                if (AccountHandle != handle)
                    throw new MatchSessionException(ErrorCodes.AccountRequired, "需要注册账号。");
                state = await edit(handle, token);
            }
            await tournamentHub!.PublishUpdatedAsync(state);
            return TournamentHubService.Summary(state);
        });

    private const string TournamentRecoveryMessage = "赛事房间无法恢复，请返回比赛详情查看处理结果。";

    private async Task<T?> RunTournamentAsync<T>(Func<string, CancellationToken, Task<T?>> action) where T : class
    {
        if (AccountHandle is not { } handle)
        {
            await SendClientError(string.Empty, string.Empty, ErrorCodes.AccountRequired, "需要注册账号。");
            return null;
        }
        if (tournamentHub is null)
        {
            await SendClientError(string.Empty, handle, ErrorCodes.UnsupportedCommand, "赛事服务暂不可用。");
            return null;
        }
        try { return await action(handle, Context.ConnectionAborted); }
        catch (Exception exception) when (exception is TournamentException or MatchSessionException or ArgumentException or DbException)
        {
            if (exception is MatchSessionException { Code: ErrorCodes.RecoveryInconsistent })
            {
                await SendClientError(string.Empty, handle, ErrorCodes.TournamentRecoveryInconsistent, TournamentRecoveryMessage);
                return null;
            }
            if (exception is DbException)
                logger?.LogWarning(exception, "Could not process a tournament request for {Handle}", handle);
            await SendClientError(string.Empty, handle, ErrorCodeFor(exception),
                exception is DbException ? "赛事服务暂不可用。" : exception.Message);
            return null;
        }
    }
}
