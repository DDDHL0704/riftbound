using Riftbound.Contracts;
using Riftbound.Engine;
using static Page;

sealed partial class Walk
{
    private sealed record DueTable(Guid Id, string Room, Page Absent, Page Present, DateTimeOffset Due, bool Live, bool CanWatch);

    private async Task Claim(Page seat, Guid id, string room)
    {
        var target = (await seat.Call<TournamentDetailDto>("GetTournament", id)).MyMatch!;
        Check(target.RoomId == room && await seat.Call<PlayerSessionDto>("JoinTournamentMatch",
            new TournamentMatchTargetRequest(id, target.Round, target.Table, target.Attempt, target.RoomId)) is not null,
            "claim tournament seat");
    }

    private async Task TournamentClocks()
    {
        var pending = new List<DueTable>();
        var registration = new DeckDto("walk", "参赛套牌", deck.LegendCardNo, deck.ChampionCardNo,
            deck.Battlefields, deck.RuneDeck, deck.MainDeck, [], deck.AdditionalLegendCardNos);
        var players = pages.Where(p => p != observer).Take(8).ToArray();
        foreach (int bestOf in new[] { 1, 3 })
        {
            var group = bestOf == 1 ? players[..4] : players[4..];
            var organizer = group[0];
            var format = bestOf == 1 ? "Constructed" : "ConstructedBestOfThree";
            var id = (await organizer.Call<TournamentSummaryDto>("CreateTournament",
                new TournamentCreateRequest("断线期限", "SingleElimination", format, 4))).Id;
            foreach (var p in group)
            {
                Check((await p.Call<SaveDecksResultDto>("SaveDecks", (object)new[] { registration })).Accepted, "deck");
                Check(await p.Call<TournamentSummaryDto>("RegisterTournament", id, registration.Id) is not null, "register");
            }
            Check((await organizer.Call<TournamentSummaryDto>("StartTournament", id)).TotalRounds == 2, "start");
            var round = await organizer.Call<TournamentDetailDto>("GetTournament", id);
            foreach (var table in round.Pairings)
            {
                Page[] seats = [group.Single(p => p.Name == table.FirstPlayer), group.Single(p => p.Name == table.SecondPlayer)];
                var room = table.RoomId!;
                foreach (var p in seats) await Claim(p, id, room);
                var live = table.Table == 1;
                var canWatch = live || bestOf == 3; // Spectators may watch between games.
                if (canWatch)
                {
                    await Prepare(seats, room, "tournament", bestOf, 1, null);
                    await Mulligan(seats, room);
                    if (!live) await Act(seats[0], room, new SurrenderCommand());
                }
                else await Act(seats[0], room, new ReadyCommand());

                var absent = seats[0];
                var present = seats[1];
                async Task<TournamentMatchTargetDto> Mine(Page p) =>
                    (await p.Call<TournamentDetailDto>("GetTournament", id)).MyMatch!;
                await absent.Send("LeaveRoom");
                var grace = (await Mine(absent)).DisconnectDeadline;
                Check(grace.HasValue && (await Mine(present)).DisconnectDeadline is null, "incorrect deadline visibility");
                await Claim(absent, id, room);
                Check((await Mine(absent)).DisconnectDeadline is null, "deadline survived return");

                var before = DateTimeOffset.UtcNow;
                await absent.DisposeAsync();
                await absent.Connect();
                var mine = await Mine(absent);
                var due = mine.DisconnectDeadline!.Value;
                Check(due.Offset == TimeSpan.Zero && due >= before.AddMinutes(2) && due <= DateTimeOffset.UtcNow.AddMinutes(2)
                    && due > grace && mine.HasStarted == live && (await Mine(present)).DisconnectDeadline is null,
                    "wrong grace period or game state");
                if (!live) Check(due < mine.PreparationDeadline, "expected overlapping preparation and disconnect deadlines");
                Log($"BO{bestOf} live={live} hasStarted={mine.HasStarted} disconnect due={due:O}");
                pending.Add(new(id, room, absent, present, due, live, canWatch));
            }
        }

        // Wait for the normal sweep to persist the observation. Do not inject a clock or a room.
        foreach (var table in pending)
        {
            await using var cmd = db.CreateCommand("""
                select data->>'firstDisconnectDeadline' from tournament_pairing_rooms where room_id = @room
                """);
            cmd.Parameters.AddWithValue("room", table.Room);
            for (int i = 0; i < 30; i++)
            {
                if (await cmd.ExecuteScalarAsync(ct) is string saved && DateTimeOffset.Parse(saved) == table.Due) break;
                Check(i < 29, "disconnect deadline not journalled");
                await Task.Delay(200, ct);
            }
        }
        await Restart();
        var watches = new Dictionary<DueTable, (Page Viewer, string Watch)>();
        foreach (var t in pending)
        {
            await Claim(t.Present, t.Id, t.Room);
            var mine = (await t.Absent.Call<TournamentDetailDto>("GetTournament", t.Id)).MyMatch!;
            Check(mine.DisconnectDeadline == t.Due && mine.HasStarted == t.Live
                && (await t.Present.Call<TournamentDetailDto>("GetTournament", t.Id)).MyMatch!.DisconnectDeadline is null,
                "deadline or visibility changed after API restart");
            if (!t.CanWatch) continue;
            var viewer = pages[9 + watches.Count];
            viewer.Events.Clear();
            var watch = await viewer.Call<SpectatorResultDto<SpectatorFrameDto>>("JoinSpectator", t.Room, null);
            Check(watch.Data?.RoomId == t.Room, "watch recovered tournament: " + watch.Error?.Code);
            watches.Add(t, (viewer, watch.Data!.WatchId));
        }

        foreach (var t in pending.OrderBy(t => t.Due))
        {
            await WaitUntil(t.Due.AddSeconds(-1));
            var before = await observer.Call<TournamentDetailDto>("GetTournament", t.Id);
            if (DateTimeOffset.UtcNow < t.Due)
                Check(before.Pairings.Single(p => p.RoomId == t.Room).Outcome is null, "early verdict");
            await WaitUntil(t.Due);
            for (int i = 0; i < 30; i++)
            {
                var match = (await observer.Call<TournamentDetailDto>("GetTournament", t.Id)).Pairings.Single(p => p.RoomId == t.Room);
                if (match.Outcome is not null)
                {
                    Check(match.Winner == t.Present.Name && match.Reason == "Disconnect", "incorrect tournament verdict");
                    break;
                }
                Check(i < 29, "no verdict");
                await Task.Delay(200, ct);
            }
            if (watches.TryGetValue(t, out var watching))
            {
                await Until(() => watching.Viewer.Revoked == watching.Watch);
                Check(watching.Viewer.Events.All(e => e.Room == t.Room && e.Watch == watching.Watch)
                    && watching.Viewer.Events.Count(e => e.Kind == "ended") == 1, "wrong tournament spectator push");
            }
            await t.Present.Send("LeaveRoom");
            results++;
            tables++;
        }
        await Totals();
        foreach (var staged in pending.GroupBy(t => t.Id))
        {
            var final = (await observer.Call<TournamentDetailDto>("GetTournament", staged.Key)).Pairings.Single(p => p.Round == 2);
            var seats = staged.Select(t => t.Present).ToArray();
            foreach (var p in seats) await Claim(p, staged.Key, final.RoomId!);
            await Play(seats, final.RoomId!, "tournament", (await seats[0].Read(final.RoomId!)).BestOf);
            tables++;
        }
        await Restart();
        foreach (var t in pending)
        {
            await using var cmd = db.CreateCommand("""
                select (r.data->>'recordedAt')::timestamptz from tournament_pairing_rooms p
                join tournament_results r using (tournament_id, round, table_number)
                join match_results m on m.match_id = p.room_id
                where p.room_id = @room and m.finish_reason = 'TOURNAMENT_DISCONNECT'
                  and (select count(*) from command_log where match_id = @room
                       and accepted and command_type = 'TOURNAMENT_GAME_LOSS') = 1
                """);
            cmd.Parameters.AddWithValue("room", t.Room);
            var verdict = new DateTimeOffset((DateTime)(await cmd.ExecuteScalarAsync(ct))!);
            Check(verdict >= t.Due && verdict <= t.Due.AddSeconds(10), "recorded verdict outside deadline window");
            Log($"one adjudication, recorded {(verdict - t.Due).TotalMilliseconds:F0}ms after displayed deadline");
        }
    }
}
