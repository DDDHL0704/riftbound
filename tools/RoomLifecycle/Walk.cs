using System.Net.Http.Json;
using System.Text.Json;
using Npgsql;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using static Page;

sealed partial class Walk(TestApi api, NpgsqlDataSource db, int seed, CancellationToken ct) : IAsyncDisposable
{
    private readonly Random rng = new(seed);
    private readonly List<Page> pages = [];
    private MatchmakingDeckDto deck = null!;
    private string spare = null!;
    private Page observer = null!;
    private int step;
    private int counted;
    private int ranked;
    private int results;
    private int tables;
    private void Log(string action) => Console.WriteLine($"{++step:D4} {action}");

    public async Task Run(bool deadlines, string? retryMode, int rounds)
    {
        var choices = await api.Http.GetFromJsonAsync<JsonElement[]>("/decks/preconstructed", ct);
        deck = choices!.Single(item => item.GetProperty("id").GetString() == "lillia-lowcurve")
            .Deserialize<MatchmakingDeckDto>(JsonSerializerOptions.Web)!;
        var catalog = await OfficialCardCatalog.LoadRuntimeAsync(ct);
        var list = new OfficialDecklist(deck.LegendCardNo, deck.ChampionCardNo, deck.MainDeck, deck.RuneDeck,
            deck.Battlefields, deck.AdditionalLegendCardNos);
        spare = catalog.Cards.First(c => c.CardCategoryName == "单位" && !deck.MainDeck.Contains(c.CardNo)
            && CityOpeningRules.RegisteredSideboardErrors(list, [c.CardNo], catalog,
                OfficialDeckFormat.ChinaStandard20260724).Count == 0).CardNo;
        var a = await Register("north");
        var b = await Register("south");
        if (retryMode != null)
        {
            await RetryRooms([a, b], retryMode, rounds);
            return;
        }
        observer = await Register("observer");
        Check((await a.Call<FriendReceiptDto>("RequestFriend", observer.Name)).Accepted
            && (await observer.Call<FriendReceiptDto>("RespondFriend", a.Name, true)).Accepted, "friendship");
        Page[] pair = [a, b];
        if (api.Preflight)
        {
            await Preflight(pair);
            return;
        }
        if (!deadlines)
        {
            await Abandon(pair);
            await ExpirePreparation(pair, ladder: false, "switch");
            await ExpirePreparation(pair, ladder: false, "cold");
        }
        var quickRoom = await Pair(pair, false);
        await Play(pair, quickRoom, "quick", 1);
        var invite = await a.Call<InviteReceiptDto>("InvitePlayer", b.Name, new InviteOptionsDto(BestOf: 3));
        var room = await Accept(pair, invite);
        await Play(pair, room, "friend", 3);
        var rematch = await Accept(pair, await b.Call<InviteReceiptDto>("InviteRematch", room), reverse: true);
        Check(rematch != room, "rematch reused a room");
        await Play(pair, rematch, "rematch", 3);
        if (deadlines)
        {
            await SimultaneousDisconnect(pair);
            await Register("west");
            await Register("east");
            await Tournament(1, deadlines: true);
            await Restart();
            await EmptyLobby();
            return;
        }
        await Play(pair, await Pair(pair, true), "idle", 1);
        await ExpirePreparation(pair, ladder: true, "withdraw");
        await ExpirePreparation(pair, ladder: true, "late");
        await Play(pair, await Pair(pair, true), "disconnect", 1);
        await Play(pair, await Pair(pair, true), "total", 1);

        await Restart();
        await Register("west");
        await Register("east");
        await Tournament(1);
        await Tournament(3);
        foreach (var (mode, bestOf) in new (string, int)[]
            { ("password", 1), ("practice", 1), ("practice", 3), ("resume", 1), ("resume", 3),
              ("sealed", 1), ("sealed", 3), ("draft", 3) })
        {
            var limited = mode is "sealed" or "draft";
            var secret = mode == "password" ? Guid.NewGuid().ToString("N") : null;
            var created = await a.Call<CreatePublicMatchResultDto>("CreatePublicMatchWithOptions", a.Name, new
            {
                format = limited ? "sealed" : "constructed", bestOf, setCode = limited ? "OGN" : null,
                twoPlayerDraft = mode == "draft", practice = mode == "practice",
                access = secret is null ? "public" : "password", password = secret
            });
            Check(created is not null, "create " + mode);
            room = created!.Match.RoomId;
            await b.Join(room, secret);
            await Play(pair, room, mode, bestOf, secret);
        }
        await Restart();
        Log("reopen the finished quick match");
        var settled = await Ledger();
        foreach (var player in pair)
        {
            await player.Join(quickRoom);
            var end = await player.Read(quickRoom);
            Check(end.Timing["roomStatus"]!.ToString() == MatchStatuses.Finished, "finished room reopened as active");
            await player.Send("LeaveRoom");
        }
        Check(settled == await Ledger(), "reading results changed the ledger");
        await Totals();
        await EmptyLobby();
    }

    private async Task<Page> Register(string name)
    {
        var page = new Page(api, name, ct);
        pages.Add(page);
        await page.Connect(register: true);
        return page;
    }

    private async Task<string> Accept(Page[] pair, InviteReceiptDto invite, bool reverse = false)
    {
        Check(invite.Accepted, $"invite: {invite.ErrorCode}");
        var response = await pair[reverse ? 0 : 1].Call<InviteResultDto>("RespondInvite", invite.InviteId, true);
        Check(response.Outcome == "ACCEPTED", $"accept: {response.ErrorCode}");
        foreach (var page in pair) await page.Join(response.RoomId!);
        return response.RoomId!;
    }

    private async Task<string> Pair(Page[] pair, bool ladder, bool joinBoth = true)
    {
        // Wait before starting the ranked clocks, never inside a timed device switch.
        if (ladder) await api.WaitForConnections(2, ct);
        var method = ladder ? "EnqueueRankedMatchmaking" : "EnqueueMatchmaking";
        Log(method);
        var first = await pair[0].Call<MatchmakingStatusDto>(method, pair[0].Name, deck);
        Check(first.State == "QUEUED", $"enqueue: {first.State} {first.ErrorCode}");
        var second = await pair[1].Call<MatchmakingStatusDto>(method, pair[1].Name, deck);
        Check(second.State == "MATCHED", $"pair: {second.State} {second.ErrorCode}");
        Check(pair.All(page => page.Closed != second.RoomId), "matched back into a closed room");
        await pair[0].Join(second.RoomId!);
        if (joinBoth) await pair[1].Join(second.RoomId!);
        return second.RoomId!;
    }

    private async Task Abandon(Page[] pair)
    {
        var host = pair[0];
        var room = (await host.Call<CreatePublicMatchResultDto>("CreatePublicMatch", host.Name)).Match.RoomId;
        Log("empty room / close tab / return / leave");
        await Lobby(m => m.Friend.Waiting == 1);
        await Presence("WAITING");
        await host.DisposeAsync();
        await EmptyLobby();
        await Presence("OFFLINE");
        await host.Reconnect(room);
        await host.Send("LeaveRoom");
        Check(await Rows(room) == 0, "abandoned room survived");
        Log("queue / close tab / return");
        Check((await host.Call<MatchmakingStatusDto>("EnqueueMatchmaking", host.Name, deck)).State == "QUEUED", "queue");
        await Lobby(m => m.Quick.Queued == 1);
        await Presence("MATCHMAKING");
        await host.DisposeAsync();
        await EmptyLobby();
        await Presence("OFFLINE");
        await host.Connect();
        await Presence("LOBBY");
        foreach (var stage in new[] { "seated", "selecting", "building", "drafting", "mulligan", "in-game", "between" })
        {
            var settings = stage is "building" or "drafting"
                ? new CreatePublicMatchOptionsDto("sealed", "OGN", 3, TwoPlayerDraft: stage == "drafting")
                : new CreatePublicMatchOptionsDto(BestOf: 3);
            room = (await host.Call<CreatePublicMatchResultDto>("CreatePublicMatchWithOptions", host.Name, settings)).Match.RoomId;
            await pair[1].Join(room);
            Log("admin close " + stage);
            if (stage == "building")
            {
                var view = await host.Read(room);
                var chooser = pair.Single(p => p.Name == view.Series!.PlayOrderChooserPlayerId);
                await Act(chooser, room, new ChoosePlayOrderCommand(true));
                await Act(host, room, await Build((await host.Read(room)).SealedPool!, 3));
            }
            if (stage == "drafting") Check((await host.Read(room)).Draft is not null, "draft not open");
            if (stage is "selecting" or "mulligan" or "in-game" or "between")
                await Prepare(pair, room, "friend", 3, 1, null, stopAtSelection: stage == "selecting");
            if (stage is "in-game" or "between") await Mulligan(pair, room);
            if (stage == "between") await Act(host, room, new SurrenderCommand());
            Check((await observer.Call<PasswordChangeResult>("AdminEndMatch", room)).Accepted, "admin close");
            await Until(() => pair.All(p => p.Closed == room));
            Check(await Rows(room) == 0, "admin close left match data");
            await Presence("LOBBY");
            foreach (var page in pair) await page.Send("LeaveRoom");
        }
    }

    private async Task SimultaneousDisconnect(Page[] pair)
    {
        var room = await Pair(pair, true);
        await Prepare(pair, room, "idle", 1, 1, null);
        Log("restart with both ranked seats away");
        // Both seat watches have the same origin during cold recovery. Logging into the
        // lobby without taking a seat lets the two grace periods expire together.
        await Restart();
        await using var cmd = db.CreateCommand("""
            select reason from development_removed_rooms where room_id = @room
            """);
        cmd.Parameters.AddWithValue("room", room);
        for (var i = 0; i < 30; i++)
        {
            if (await cmd.ExecuteScalarAsync(ct) is string reason)
            {
                Log($"ranked void {reason}");
                Check(reason == RankedFinishReasons.BothDisconnected, "one-sided disconnect");
                await Totals();
                await EmptyLobby();
                return;
            }
            await Task.Delay(500, ct);
        }
        throw new TimeoutException("simultaneous disconnect did not close the room");
    }

    private async Task Restart()
    {
        await Totals();
        var before = await Ledger();
        Log("restart API");
        await DisposeAsync();
        await api.Start(ct);
        foreach (var page in pages) await page.Connect();
        Check(before == await Ledger(), "settlements changed across restart");
        await Totals();
    }

    // Compare the actual winners, points and ratings too. Equal totals can hide opposite changes.
    private async Task<string> Ledger()
    {
        await using var cmd = db.CreateCommand("""
            select jsonb_build_array(
                (select jsonb_agg(r order by match_id) from match_results r),
                (select jsonb_agg(p order by match_id, seat) from match_result_players p),
                (select jsonb_agg(l order by season_id, player_id) from ladder_standings l),
                (select jsonb_agg(d order by fingerprint) from deck_usage d),
                (select jsonb_agg(t order by tournament_id, round, table_number) from tournament_results t)
            )::text
            """);
        return (string)(await cmd.ExecuteScalarAsync(ct))!;
    }

    private async Task<long> Rows(string room)
    {
        await using var cmd = db.CreateCommand("select count(*) from matches where match_id = @room");
        cmd.Parameters.AddWithValue("room", room);
        return (long)(await cmd.ExecuteScalarAsync(ct))!;
    }

    private async Task Totals()
    {
        await using var cmd = db.CreateCommand("""
            select (select count(*) from match_results),
                   (select count(*) from match_result_players),
                   (select count(*) from match_result_players where rating_change is not null),
                   (select coalesce(sum(games), 0) from ladder_standings),
                   (select coalesce(sum(matches), 0) from deck_usage),
                   (select coalesce(sum(wins), 0) from deck_usage),
                   (select count(*) from tournament_results)
            """);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        Check(await reader.ReadAsync(ct), "missing totals");
        long[] expected = [results, 2 * results, 2 * ranked, 2 * ranked, 2 * counted, counted, tables];
        var actual = Enumerable.Range(0, expected.Length).Select(reader.GetInt64).ToArray();
        Log("results/seats/ratings/ladder/decks/wins/tables " + string.Join("/", actual));
        Check(actual.SequenceEqual(expected), "expected " + string.Join("/", expected));
    }

    private Task EmptyLobby() => Lobby(m => m == new LobbyModesDto(new(0, 0), new(0, 0), new(0, 0), new(0, 0), new(0)));

    private async Task Presence(string status, string? room = null)
    {
        FriendDto? friend = null;
        for (int attempt = 0; attempt < 20; attempt++)
        {
            friend = (await observer.Call<FriendListDto>("ListFriends")).Friends.Single(f => f.Handle == "north");
            if (friend.Status == status && friend.RoomId == room) return;
            await Task.Delay(150, ct);
        }
        throw new InvalidOperationException($"expected {status}/{room} actual {friend?.Status}/{friend?.RoomId}");
    }

    private async Task Lobby(Func<LobbyModesDto, bool> expected)
    {
        // The two public lobby feeds share a short-lived snapshot.
        for (var attempt = 0; attempt < 20; attempt++)
        {
            var lobby = (await api.Http.GetFromJsonAsync<LobbyStatsDto>("/lobby/stats", ct))!.Modes;
            if (expected(lobby)) return;
            await Task.Delay(250, ct);
        }
        throw new InvalidOperationException("unexpected lobby counts");
    }

    private async Task Until(Func<bool> done)
    {
        for (var count = 0; count < 100 && !done(); count++) await Task.Delay(50, ct);
        Check(done(), "missing notification");
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var page in pages) await page.DisposeAsync();
    }
}
