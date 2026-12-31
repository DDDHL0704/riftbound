using Riftbound.Contracts;
using static Page;

sealed partial class Walk
{
    private async Task FourTables(Page[] rankedSeats)
    {
        Page[][] seats = [rankedSeats, [pages[3], pages[4]], [pages[5], pages[6]], [pages[7], pages[8]]];
        Page[] viewers = [observer, pages[9], pages[10], pages[11]];
        Check((await seats[1][0].Call<FriendReceiptDto>("RequestFriend", viewers[1].Name)).Accepted
            && (await viewers[1].Call<FriendReceiptDto>("RespondFriend", seats[1][0].Name, true)).Accepted, "quick friend");
        var initial = await Ledger();
        Log($"API RSS before batches {api.WorkingSetMiB()} MiB");
        for (var batch = 1; batch <= 5; batch++)
        {
            foreach (var page in pages) page.Events.Clear();
            var password = Guid.NewGuid().ToString("N");
            var rooms = new string[4];
            var watches = new string[4];
            for (var i = 0; i < 4; i++)
            {
                var pair = seats[i];
                var bestOf = i == 3 ? 3 : 1;
                string room;
                if (i < 2) room = await Pair(pair, i == 0);
                else
                {
                    room = (await pair[0].Call<CreatePublicMatchResultDto>("CreatePublicMatchWithOptions", pair[0].Name,
                        new { bestOf, access = i == 2 ? "password" : "public", password = i == 2 ? password : null })).Match.RoomId;
                    await pair[1].Join(room, i == 2 ? password : null);
                }
                rooms[i] = room;
                await Prepare(pair, room, i switch { 0 => "disconnect", 1 => "quick", _ => "password" }, bestOf, 1, null);
                var watch = await viewers[i].Call<SpectatorResultDto<SpectatorFrameDto>>("JoinSpectator", room,
                    new { password = i == 2 ? password : null });
                Check(watch.Data?.RoomId == room && watch.Data.Frame.Snapshot!.Table.Players.All(p => p.Zones.Hand.Count == 0),
                    "spectator admission: " + watch.Error?.Code);
                watches[i] = watch.Data!.WatchId;
            }
            var live = await observer.Call<AdminResultDto<AdminMatchDto[]>>("AdminListMatches");
            Check(live.Value?.Select(m => m.RoomId).ToHashSet().SetEquals(rooms) == true, "active room list");
            for (int i = 0; i < 4; i++)
            {
                await Mulligan(seats[i], rooms[i]);
                await Until(() => viewers[i].Events.Any(e => e.Kind == "frame"));
            }
            Log($"batch={batch} four tables, four watchers RSS {api.WorkingSetMiB()} MiB");
            for (int i = 0; i < 4; i++)
            {
                Check((await observer.Call<PasswordChangeResult>("AdminEndMatch", rooms[i])).Accepted, "close table");
                await Until(() => seats[i].All(p => p.Closed == rooms[i]) && viewers[i].Revoked == watches[i]);
                foreach (var p in seats[i]) await p.Send("LeaveRoom");
            }
            await EmptyLobby();
            Check((await observer.Call<AdminResultDto<AdminMatchDto[]>>("AdminListMatches")).Value?.Length == 0,
                "table left behind");
            for (int i = 0; i < 4; i++)
            {
                foreach (var player in seats[i])
                    Check(player.Events.All(e => e.Room == rooms[i] && e.Watch is null)
                        && player.Events.Count(e => e.Kind == "closed") == 1, "wrong or duplicate seat push");
                Check(viewers[i].Events.All(e => e.Room == rooms[i] && e.Watch == watches[i])
                    && viewers[i].Events.Count(e => e.Kind == "ended") == 1, "wrong or duplicate spectator push");
            }
            Check(initial == await Ledger(), "admin closure settled matches");
            Log($"batch={batch} zero rooms RSS {api.WorkingSetMiB()} MiB");
        }
        await Task.Delay(TimeSpan.FromSeconds(20), ct);
        Log($"API RSS after 20s idle {api.WorkingSetMiB()} MiB");
        await Task.Delay(TimeSpan.FromSeconds(40), ct);
        Log($"API RSS after 60s idle {api.WorkingSetMiB()} MiB");
    }
}
