using System.Text.Json;
using Riftbound.Contracts;
using static Page;

sealed partial class Walk
{
    private async Task WaitUntil(DateTimeOffset time)
    {
        var delay = time - DateTimeOffset.UtcNow;
        if (delay > TimeSpan.Zero) await Task.Delay(delay, ct);
    }

    private async Task ExpirePreparation(Page[] pair, bool ladder, string scenario)
    {
        var before = await Ledger();
        // On withdrawal the opponent never joins the room group but must still hear about closure.
        var room = await Pair(pair, ladder, joinBoth: scenario != "withdraw");
        Log($"expire unstarted room {room} {scenario}");
        await using var created = db.CreateCommand("select created_at from matches where match_id = @room");
        created.Parameters.AddWithValue("room", room);
        var deadline = new DateTimeOffset((DateTime)(await created.ExecuteScalarAsync(ct))!)
            .AddSeconds(TestApi.ReadySeconds);
        await Until(() => pair[0].Latest?.MatchmakingReadyDeadlineUtc == deadline);

        async Task ChangeReadiness(object command, int count)
        {
            await Act(pair[0], room, command);
            await Until(() => pair[0].Latest?.Timing["readyPlayerIds"] is JsonElement ids
                && ids.GetArrayLength() == count);
            Check(pair[0].Latest!.MatchmakingReadyDeadlineUtc == deadline, "readiness moved deadline");
        }

        if (scenario != "cold") await ChangeReadiness(new ReadyCommand(), 1);
        if (scenario == "switch")
        {
            await SwitchDevice(pair[0], room);
            Check((await pair[0].Read(room)).MatchmakingReadyDeadlineUtc == deadline, "device moved deadline");
        }
        if (scenario == "withdraw") await ChangeReadiness(new UnreadyCommand(), 0);
        if (scenario is "cold" or "late")
        {
            // Make a reset at restart distinguishable from the original deadline. In the cold
            // case neither seat re-enters, so only the startup scan can discover this room.
            await WaitUntil(deadline.AddSeconds(6 - TestApi.ReadySeconds));
            await Restart();
            if (scenario == "late")
            {
                foreach (var page in pair) await page.Join(room);
                Check((await pair[1].Read(room)).MatchmakingReadyDeadlineUtc == deadline, "restart moved deadline");
            }
        }

        Check(pair.All(p => p.Closed != room), "closed before deadline");
        await WaitUntil(deadline);
        if (scenario == "late")
        {
            // Either the scan or the command can get the lock first.
            var receipt = await pair[1].Call<CommandReceiptDto>("Ready", room, pair[1].Name, $"late-{step}");
            Check(!receipt.Accepted, "late ready started play");
        }
        await Until(() => pair.All(p => p.Closed == room));
        Check(pair.All(p => p.Closure is { ReasonCode: "MATCHMAKING_READY_TIMEOUT" } message
            && message.Reason.Contains("准备") && message.Reason.Contains("重新匹配")), "missing explanation");
        await using var closed = db.CreateCommand("""
            select reason from development_removed_rooms r join matches m on m.match_id = r.room_id
            where r.room_id = @room and m.status = 'FINISHED'
            """);
        closed.Parameters.AddWithValue("room", room);
        Check(await closed.ExecuteScalarAsync(ct) is "MATCHMAKING_READY_TIMEOUT", "missing close record");
        Check(before == await Ledger(), "preparation timeout changed the ledger");
        await Presence("LOBBY");
        await EmptyLobby();
        // The next Pair starts on the same pages without LeaveRoom or cancelling a queue.
    }
}
