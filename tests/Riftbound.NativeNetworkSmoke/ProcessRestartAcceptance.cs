using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Npgsql;
using Riftbound.Contracts;
using Riftbound.GodotClient;

internal static class ProcessRestartAcceptance
{
    private sealed record Peer(string Actor, string Key, string Token, JsonElement Snapshot);
    private sealed record Checkpoint(string Room, Peer[] Peers);
    private sealed record LiveTable(Guid Tournament, string Room, long Tick);
    private sealed record MatchedLobbyCheckpoint(string Room, string EnteredPlayer, string EnteredKey,
        string EnteredToken, string UnenteredPlayer, string UnenteredKey, Guid? CancelledTournament);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private static void RequireSameSnapshot(JsonElement expected, JsonElement actual)
    {
        if (!JsonNode.DeepEquals(JsonNode.Parse(expected.GetRawText()), JsonNode.Parse(actual.GetRawText())))
            throw new InvalidOperationException("Cold process recovery changed the original private snapshot.");
    }

    public static async Task RunAsync(string[] args)
    {
        if (args.SequenceEqual(new[] { "restart-json-self-test" }))
        {
            using var wire = JsonDocument.Parse("{\"tick\":2,\"players\":{\"a\":{},\"b\":{}}}");
            using var stored = JsonDocument.Parse(JsonSerializer.Serialize(wire.RootElement, Json));
            RequireSameSnapshot(stored.RootElement, wire.RootElement);
            foreach (var changed in new[] { "{\"tick\":3,\"players\":{\"a\":{},\"b\":{}}}", "{\"tick\":2,\"players\":{\"a\":{}}}" })
            {
                using var invalid = JsonDocument.Parse(changed);
                var rejected = false;
                try { RequireSameSnapshot(stored.RootElement, invalid.RootElement); }
                catch (InvalidOperationException) { rejected = true; }
                if (!rejected) throw new InvalidOperationException("Changed tick or private players must fail snapshot parity.");
            }
            await SealedSeriesNetworkAcceptance.VerifyRefreshContractAsync();
            Console.WriteLine("Restart JSON contract passed: retained indented checkpoint, compact wire, changed tick/player negatives.");
            return;
        }
        if (args.Length != 2 || args[0] is not ("restart-prepare" or "restart-recover" or "restart-sealed-resume"))
            throw new ArgumentException("Expected restart-prepare/restart-recover/restart-sealed-resume and an evidence folder.");
        var url = Environment.GetEnvironmentVariable("RIFTBOUND_SERVER_URL")
            ?? throw new InvalidOperationException("A dedicated local API is required.");
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != "http" || !uri.IsLoopback)
            throw new InvalidOperationException("Restart acceptance requires a dedicated loopback API.");
        if (args[0] == "restart-sealed-resume")
        {
            await SealedSeriesNetworkAcceptance.RunAsync(url, Path.Combine(args[1], "sealed"), "resume");
            return;
        }
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var ct = timeout.Token;
        var folder = args[1];
        Directory.CreateDirectory(folder);
        var input = Path.Combine(folder, "restart-input.json");
        var recover = args[0] == "restart-recover";
        var suffix = Guid.NewGuid().ToString("N");
        var checkpoint = recover
            ? JsonSerializer.Deserialize<Checkpoint>(await File.ReadAllTextAsync(input, ct), Json)!
            : new Checkpoint(string.Empty, new[] { "a", "b" }.Select(seat =>
                new Peer("restart-" + seat + suffix[..12], "restart-key-" + seat + suffix, "", default)).ToArray());
        if (checkpoint.Peers.Length != 2 || checkpoint.Peers.Select(p => p.Actor).Distinct().Count() != 2)
            throw new InvalidOperationException("Two distinct original authenticated players are required.");

        var clients = new List<RiftboundGameHubClient>();
        var channels = new List<Channel<(string Kind, WsServerMessage Message)>>();
        var tokens = new List<string>();
        try
        {
            foreach (var peer in checkpoint.Peers)
            {
                var client = new RiftboundGameHubClient(url);
                clients.Add(client);
                var messages = Channel.CreateUnbounded<(string, WsServerMessage)>();
                channels.Add(messages);
                client.ServerMessageReceived += (kind, message) => messages.Writer.TryWrite((kind, message));
                await client.StartAsync(ct);
                var auth = await client.AuthenticateAsync(peer.Actor, peer.Key, ct);
                if (!auth.Authenticated || auth.Handle != peer.Actor)
                    throw new InvalidOperationException("The original player could not authenticate.");
                if (recover) await client.ReconnectAsync(checkpoint.Room, peer.Actor, peer.Token, ct);
                else if (clients.Count == 1)
                {
                    var created = await client.CreatePublicMatchAsync(peer.Actor, ct)
                        ?? throw new InvalidOperationException("Could not create the restart room.");
                    checkpoint = checkpoint with { Room = created.Match.RoomId };
                }
                else await client.JoinRoomAsync(checkpoint.Room, peer.Actor, null, ct);
                while (true)
                {
                    var (kind, message) = await messages.Reader.ReadAsync(ct);
                    if (kind == "Error") throw new InvalidOperationException("Actual join/reconnect rejected.");
                    if (kind != "Joined") continue;
                    var expected = recover ? MessageType.RECONNECT : MessageType.JOIN;
                    if (message.Type != expected || message.RoomId != checkpoint.Room || message.PlayerId != peer.Actor
                        || message.Payload is not JsonElement payload || payload.GetProperty("playerId").GetString() != peer.Actor)
                        throw new InvalidOperationException("Joined identity, room or phase differs from the original session.");
                    var token = payload.GetProperty("reconnectToken").GetString();
                    if (string.IsNullOrWhiteSpace(token) || recover && token == peer.Token)
                        throw new InvalidOperationException("Successful reconnect must rotate the original receipt.");
                    tokens.Add(token);
                    break;
                }
            }
            var peers = new List<Peer>();
            for (var i = 0; i < clients.Count; i++)
            {
                var peer = checkpoint.Peers[i];
                while (channels[i].Reader.TryRead(out _)) { }
                await clients[i].RequestSnapshotAsync(checkpoint.Room, peer.Actor, ct);
                while (true)
                {
                    var (kind, message) = await channels[i].Reader.ReadAsync(ct);
                    if (kind == "Error") throw new InvalidOperationException("Actual restored snapshot rejected.");
                    if (kind != "Snapshot") continue;
                    if (message.RoomId != checkpoint.Room || message.PlayerId != peer.Actor
                        || message.Payload is not JsonElement view)
                        throw new InvalidOperationException("Private snapshot crossed an authenticated identity boundary.");
                    if (view.GetProperty("tick").GetInt64() < 2) continue;
                    var text = view.GetRawText();
                    await File.WriteAllTextAsync(Path.Combine(folder, args[0] + $"-player-{i}-actual-view.json"),
                        JsonSerializer.Serialize(view, Json), ct);
                    if (view.GetProperty("players").EnumerateObject().Count() != 2
                        || checkpoint.Peers.Any(p => text.Contains(p.Key, StringComparison.Ordinal)
                            || p.Token.Length != 0 && text.Contains(p.Token, StringComparison.Ordinal))
                        || tokens.Any(t => text.Contains(t, StringComparison.Ordinal)))
                        throw new InvalidOperationException("Both private players and credential redaction are required.");
                    if (recover) RequireSameSnapshot(peer.Snapshot, view);
                    peers.Add(peer with { Token = tokens[i], Snapshot = view.Clone() });
                    break;
                }
            }
            if (!recover)
            {
                using var stream = new FileStream(input, FileMode.CreateNew);
                await JsonSerializer.SerializeAsync(stream, checkpoint with { Peers = peers.ToArray() }, Json, ct);
            }
            foreach (var mode in new[] { "quick", "ranked" })
            {
                var checkpointPath = Path.Combine(folder, $"matched-lobby-{mode}.json");
                if (recover)
                    await RecoverMatchedLobbySeatAsync(url, checkpointPath, ct);
                else
                    await PrepareMatchedLobbySeatAsync(url, checkpointPath, mode, ct);
            }
            await VerifyTournamentSpectatingAsync(url, Path.Combine(folder, "live-table.json"), recover, ct);
            var receipt = new { status = "PASSED", phase = args[0], room = checkpoint.Room, actualJoinedPlayers = 2,
                originalPrivateViewsEqual = recover, originalReconnectReceiptsRotated = recover,
                tournamentSpectatingRecovered = recover,
                matchedLobbySeatRecovered = recover, hiddenCredentialsExposed = false, wholeBackendCertified = false };
            using var result = new FileStream(Path.Combine(folder, args[0] + ".json"), FileMode.CreateNew);
            await JsonSerializer.SerializeAsync(result, receipt, Json, ct);
            Console.WriteLine(JsonSerializer.Serialize(receipt, Json));
            await VerifyAnnouncementAsync(url, folder, recover, ct);
            await SealedSeriesNetworkAcceptance.RunAsync(url, Path.Combine(folder, "sealed"), recover ? "recover" : "prepare");
        }
        finally
        {
            foreach (var client in clients) await client.DisposeAsync();
        }
    }

    private static async Task VerifyTournamentSpectatingAsync(string url, string path, bool recover, CancellationToken ct)
    {
        await using var viewer = NewHub(url);
        var suffix = Guid.NewGuid().ToString("N");
        await Authenticate(viewer, "Register", "audience-" + suffix[..12], suffix, ct);
        if (recover)
        {
            var saved = JsonSerializer.Deserialize<LiveTable>(await File.ReadAllTextAsync(path, ct), Json)!;
            // The tournament sweep owns recovery. The audience must not bring a saved room online.
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            while (!(await viewer.InvokeAsync<TournamentDetailDto>("GetTournament", saved.Tournament, timeout.Token))
                   .Pairings.Any(pair => pair.RoomId == saved.Room && pair.CanSpectate))
                await Task.Delay(250, timeout.Token);
            Check(await Watch(saved.Room) == saved.Tick, "The recovered live table changed its position.");
            return;
        }

        using var http = new HttpClient { BaseAddress = new Uri(url) };
        var decks = await http.GetFromJsonAsync<JsonElement[]>("/decks/preconstructed", ct);
        var deck = decks!.Single(d => d.GetProperty("id").GetString() == "lillia-lowcurve").Deserialize<MatchmakingDeckDto>(Json)!;
        var registration = new DeckDto("registration", "报名卡组", deck.LegendCardNo, deck.ChampionCardNo,
            deck.Battlefields, deck.RuneDeck, deck.MainDeck, [], deck.AdditionalLegendCardNos);
        var tournament = await viewer.InvokeAsync<TournamentSummaryDto>("CreateTournament",
            new TournamentCreateRequest("直播恢复", "Swiss", "Constructed", 4), ct);
        var players = new Dictionary<string, HubConnection>();
        try
        {
            for (var i = 0; i < 4; i++)
            {
                var name = $"table{i}-" + suffix[..12];
                var hub = NewHub(url);
                players.Add(name, hub);
                await Authenticate(hub, "Register", name, Guid.NewGuid().ToString("N"), ct);
                Check((await hub.InvokeAsync<SaveDecksResultDto>("SaveDecks", new[] { registration }, ct)).Accepted
                    && await hub.InvokeAsync<TournamentSummaryDto>("RegisterTournament", tournament.Id, registration.Id, ct)
                        is not null, "A player could not register for the live table.");
            }
            await viewer.InvokeAsync("StartTournament", tournament.Id, ct);
            var detail = await viewer.InvokeAsync<TournamentDetailDto>("GetTournament", tournament.Id, ct);
            Check(detail.MyMatch is null && detail.Pairings.All(p => !p.CanSpectate), "A reserved table was advertised.");
            var pair = detail.Pairings.First();
            var seats = new[] { pair.FirstPlayer!, pair.SecondPlayer! };
            foreach (var name in seats)
            {
                var target = (await players[name].InvokeAsync<TournamentDetailDto>("GetTournament", tournament.Id, ct)).MyMatch!;
                Check(await players[name].InvokeAsync<PlayerSessionDto>("JoinTournamentMatch",
                    new TournamentMatchTargetRequest(tournament.Id, target.Round, target.Table, target.Attempt, target.RoomId), ct)
                    is not null, "A tournament seat could not be claimed.");
            }
            var kickoff = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var update = viewer.On<TournamentUpdatedDto>("TournamentUpdated", notice =>
            {
                if (notice.Tournament.Id == tournament.Id) kickoff.TrySetResult();
            });
            foreach (var name in seats)
                Check((await players[name].InvokeAsync<CommandReceiptDto>("Ready", pair.RoomId, name, "ready", ct)).Accepted,
                    "The live table did not start.");
            await kickoff.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
            var live = (await viewer.InvokeAsync<TournamentDetailDto>("GetTournament", tournament.Id, ct)).Pairings.Single(p => p.CanSpectate);
            Check(live.RoomId == pair.RoomId, "The wrong tournament table was advertised.");
            var table = new LiveTable(tournament.Id, live.RoomId!, await Watch(live.RoomId!));
            await File.WriteAllTextAsync(path, JsonSerializer.Serialize(table, Json), ct);
        }
        finally
        {
            foreach (var player in players.Values) await player.DisposeAsync();
        }

        async Task<long> Watch(string room)
        {
            var receipt = await viewer.InvokeAsync<JsonElement>("JoinSpectator", room, new { }, ct);
            var watch = receipt.GetProperty("data");
            var board = watch.GetProperty("frame").GetProperty("snapshot");
            var seats = board.GetProperty("table").GetProperty("players");
            Check(watch.GetProperty("roomId").GetString() == room && seats.GetArrayLength() == 2
                && seats.EnumerateArray().All(p => p.GetProperty("perspective").GetString() == "spectator"
                    && p.GetProperty("zones").GetProperty("hand").GetArrayLength() == 0
                    && p.GetProperty("zones").GetProperty("handHidden").GetInt32() > 0),
                "The tournament audience did not receive a masked board.");
            return board.GetProperty("tick").GetInt64();
        }
    }

    private static async Task PrepareMatchedLobbySeatAsync(string url, string checkpointPath, string mode, CancellationToken ct)
    {
        using var http = new HttpClient { BaseAddress = new Uri(url) };
        var decks = await http.GetFromJsonAsync<JsonElement[]>("/decks/preconstructed", ct)
            ?? throw new InvalidOperationException("The preconstructed deck list was unavailable.");
        var deck = decks.Single(item => item.GetProperty("id").GetString() == "lillia-lowcurve")
            .Deserialize<MatchmakingDeckDto>(Json)!;
        var suffix = Guid.NewGuid().ToString("N");
        var enteredPlayer = "aud072-a-" + suffix[..12];
        var unenteredPlayer = "aud072-b-" + suffix[..12];
        var enteredKey = "aud072-a-key-" + suffix;
        var unenteredKey = "aud072-b-key-" + suffix;
        var enqueue = mode == "ranked" ? "EnqueueRankedMatchmaking" : "EnqueueMatchmaking";

        await using var unentered = NewHub(url);
        await using var entered = NewHub(url);
        var enteredMessages = Listen(entered);
        await Authenticate(unentered, "Register", unenteredPlayer, unenteredKey, ct);
        await Authenticate(entered, "Register", enteredPlayer, enteredKey, ct);
        var changed = new TaskCompletionSource<PlayerPrivacyDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var subscription = unentered.On<PlayerPrivacyDto>("PrivacyChanged", settings => { changed.TrySetResult(settings); });
        http.DefaultRequestHeaders.Authorization = new("Bearer", unenteredKey);
        var privacyPath = $"/players/{unenteredPlayer}/privacy";
        Check(await http.GetFromJsonAsync<PlayerPrivacyDto>(privacyPath, ct) == new PlayerPrivacyDto(),
            "A new account did not receive the privacy defaults.");
        var hidden = new PlayerPrivacyDto(false, InvitePolicies.Friends, false);
        using var saved = await http.PutAsJsonAsync(privacyPath, hidden, ct);
        Check(saved.IsSuccessStatusCode && await saved.Content.ReadFromJsonAsync<PlayerPrivacyDto>(ct) == hidden
            && await changed.Task.WaitAsync(TimeSpan.FromSeconds(5), ct) == hidden,
            "Saving privacy preferences did not update the owner's session.");
        Check((await entered.InvokeAsync<OnlinePlayersDto>("ListOnlinePlayers", ct)).Players.All(row => row.Handle != unenteredPlayer),
            "The hidden player was still in the public online list.");

        Guid? cancelledTournament = null;
        if (mode == "quick")
            cancelledTournament = await VerifyTournamentCancellationAsync(entered, unentered, deck, ct);

        if (mode == "ranked")
        {
            // Keep this restart test focused on the two committed seats and their receipts.
            await using var database = NpgsqlDataSource.Create(Environment.GetEnvironmentVariable("ConnectionStrings__Riftbound")
                ?? throw new InvalidOperationException("Restart acceptance requires its PostgreSQL service."));
            await using var seed = database.CreateCommand("""
                insert into matches (match_id, status)
                select @prefix || i, 'FINISHED' from generate_series(1, 3) i;
                insert into match_results (match_id, winner_player_id, finished_at, mode)
                select @prefix || i, @first, now(), 'quick' from generate_series(1, 3) i;
                insert into match_result_players (match_id, player_id, seat, score, won)
                select @prefix || i, @first, 'P1', 8, true from generate_series(1, 3) i
                union all
                select @prefix || i, @second, 'P2', 0, false from generate_series(1, 3) i;
                """);
            seed.Parameters.AddWithValue("prefix", "RANKED-ELIGIBILITY-" + suffix + "-");
            seed.Parameters.AddWithValue("first", enteredPlayer);
            seed.Parameters.AddWithValue("second", unenteredPlayer);
            await seed.ExecuteNonQueryAsync(ct);
        }

        var queued = await unentered.InvokeAsync<MatchmakingStatusDto>(enqueue, unenteredPlayer, deck, ct);
        Check(queued.State == "QUEUED", $"The first player did not enter the {mode} queue.");
        var receipt = await entered.InvokeAsync<MatchmakingStatusDto>(enqueue, enteredPlayer, deck, ct);
        Check(receipt.State == "MATCHED", $"The second player could not enter the {mode} queue.");
        var matched = receipt;
        await unentered.StopAsync(ct);
        var room = matched.RoomId ?? throw new InvalidOperationException("The paired room ID is missing.");
        var seat = matched.PlayerSession ?? throw new InvalidOperationException("The paired seat is missing.");
        Check(seat.PlayerId == enteredPlayer, "Matchmaking returned the wrong player's seat.");
        await entered.InvokeAsync("JoinRoom", room, enteredPlayer, (string?)null, ct);
        var token = await ReadJoinedTokenAsync(enteredMessages, room, enteredPlayer, MessageType.JOIN, ct);
        var rooms = await entered.InvokeAsync<RoomListDto>("ListPublicMatchesWithOptions", new RoomListQueryDto(), ct);
        Check(rooms.Matches.All(row => row.RoomId != room), "A queue match appeared in the player-created room list.");

        // Only the entered player keeps a room credential across the API restart.
        var checkpoint = new MatchedLobbyCheckpoint(room, enteredPlayer, enteredKey, token, unenteredPlayer, unenteredKey, cancelledTournament);
        await File.WriteAllTextAsync(checkpointPath, JsonSerializer.Serialize(checkpoint, Json), ct);
    }

    private static async Task<Guid> VerifyTournamentCancellationAsync(HubConnection organizer, HubConnection entrant,
        MatchmakingDeckDto deck, CancellationToken ct)
    {
        var saved = new DeckDto("registration", "报名卡组", deck.LegendCardNo, deck.ChampionCardNo,
            deck.Battlefields, deck.RuneDeck, deck.MainDeck, [], deck.AdditionalLegendCardNos);
        Check((await entrant.InvokeAsync<SaveDecksResultDto>("SaveDecks", new[] { saved }, ct)).Accepted,
            "Could not save the tournament deck.");
        var created = await organizer.InvokeAsync<TournamentSummaryDto>("CreateTournament",
            new TournamentCreateRequest("取消比赛", "Swiss", "Constructed", 4), ct);
        var registration = await entrant.InvokeAsync<TournamentSummaryDto>("RegisterTournament", created.Id, saved.Id, ct);
        Check(registration is { Entrants: 1 }, "Tournament registration failed.");

        var notification = new TaskCompletionSource<TournamentSummaryDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var subscription = entrant.On<TournamentUpdatedDto>("TournamentUpdated", update =>
        {
            if (update.Tournament.Id == created.Id && update.Tournament.Status == "Cancelled")
                notification.TrySetResult(update.Tournament);
        });
        var cancelled = await organizer.InvokeAsync<TournamentSummaryDto>("CancelTournament", created.Id, ct);
        Check(cancelled is { Status: "Cancelled", Entrants: 0 }, "Tournament cancellation failed.");
        Check(await notification.Task.WaitAsync(TimeSpan.FromSeconds(10), ct) == cancelled,
            "The entrant received a different cancellation summary.");
        return created.Id;
    }

    private static async Task RecoverMatchedLobbySeatAsync(string url, string checkpointPath, CancellationToken ct)
    {
        var checkpoint = JsonSerializer.Deserialize<MatchedLobbyCheckpoint>(
            await File.ReadAllTextAsync(checkpointPath, ct), Json)!;
        await using (var unentered = NewHub(url))
        {
            var unenteredMessages = Listen(unentered);
            await Authenticate(unentered, "SignIn", checkpoint.UnenteredPlayer, checkpoint.UnenteredKey, ct);
            using var http = new HttpClient { BaseAddress = new Uri(url) };
            http.DefaultRequestHeaders.Authorization = new("Bearer", checkpoint.UnenteredKey);
            Check(await http.GetFromJsonAsync<PlayerPrivacyDto>($"/players/{checkpoint.UnenteredPlayer}/privacy", ct)
                == new PlayerPrivacyDto(false, InvitePolicies.Friends, false), "API restart lost the saved privacy settings.");
            if (checkpoint.CancelledTournament is { } id)
            {
                var detail = await unentered.InvokeAsync<TournamentDetailDto>("GetTournament", id, ct);
                Check(detail is { Tournament.Status: "Cancelled", IsRegistered: false, Entrants.Count: 0 },
                    "API restart restored a cancelled tournament or its registration.");
            }
            var replay = await ReadMatchedAsync(unenteredMessages, ct);
            Check(replay.RoomId == checkpoint.Room && replay.OpponentPlayerId == checkpoint.EnteredPlayer
                && replay.PlayerSession?.PlayerId == checkpoint.UnenteredPlayer,
                "The restored MATCHED receipt did not identify the signed-in player's original seat.");
            await using var entered = NewHub(url);
            var enteredMessages = Listen(entered);
            await Authenticate(entered, "SignIn", checkpoint.EnteredPlayer, checkpoint.EnteredKey, ct);
            Check((await entered.InvokeAsync<OnlinePlayersDto>("ListOnlinePlayers", ct)).Players
                .All(row => row.Handle != checkpoint.UnenteredPlayer), "The hidden account was listed again after restart.");
            await entered.InvokeAsync("Reconnect", checkpoint.Room, checkpoint.EnteredPlayer, checkpoint.EnteredToken, ct);
            await ReadJoinedTokenAsync(enteredMessages, checkpoint.Room, checkpoint.EnteredPlayer, MessageType.RECONNECT, ct);

            await unentered.InvokeAsync("Reconnect", checkpoint.Room, checkpoint.UnenteredPlayer,
                replay.PlayerSession!.ReconnectToken, ct);
            await ReadJoinedTokenAsync(unenteredMessages, checkpoint.Room, checkpoint.UnenteredPlayer, MessageType.RECONNECT, ct);
            await VerifyFriendSpectatingAsync(url, checkpoint, entered, unentered, http, ct);
        }

        await using var enteredAgain = NewHub(url);
        var enteredAgainMessages = Listen(enteredAgain);
        await Authenticate(enteredAgain, "SignIn", checkpoint.UnenteredPlayer, checkpoint.UnenteredKey, ct);
        Check(!enteredAgainMessages.TryRead(out _),
            "A player who entered the restored room received another MATCHED notification.");
    }

    private static async Task VerifyFriendSpectatingAsync(string url, MatchedLobbyCheckpoint checkpoint,
        HubConnection first, HubConnection second, HttpClient secondPlayer, CancellationToken ct)
    {
        var suffix = Guid.NewGuid().ToString("N");
        var viewer = "observer-" + suffix[..12];
        await using var spectator = NewHub(url);
        await Authenticate(spectator, "Register", viewer, suffix, ct);
        Check((await spectator.InvokeAsync<FriendReceiptDto>("RequestFriend", checkpoint.EnteredPlayer, ct)).Accepted
            && (await first.InvokeAsync<FriendReceiptDto>("RespondFriend", viewer, true, ct)).Accepted,
            "A confirmed friendship was required for the recovered match.");

        async Task<FriendDto> ReadFriend() => (await spectator.InvokeAsync<FriendListDto>("ListFriends", ct)).Friends.Single();
        Check(await ReadFriend() is { Status: "IN_MATCH", CanSpectate: false, RoomId: null },
            "A reserved match must not publish a spectator entry before play.");
        var changed = Channel.CreateUnbounded<bool>();
        using var refresh = spectator.On("FriendActivityChanged", () => { changed.Writer.TryWrite(true); });
        var ended = new TaskCompletionSource<SpectatorEndedDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var revoked = spectator.On<SpectatorEndedDto>("SpectatorEnded", notice => { ended.TrySetResult(notice); });
        foreach (var (hub, handle) in new[] { (first, checkpoint.EnteredPlayer), (second, checkpoint.UnenteredPlayer) })
            Check((await hub.InvokeAsync<CommandReceiptDto>("Ready", checkpoint.Room, handle, "ready", ct)).Accepted,
                "A recovered match could not start.");
        await changed.Reader.ReadAsync(ct);
        Check(await ReadFriend() is { CanSpectate: false, RoomId: null },
            "The other player's saved opt-out must hide the room.");
        using var enabled = await secondPlayer.PutAsJsonAsync($"/players/{checkpoint.UnenteredPlayer}/privacy",
            new PlayerPrivacyUpdateDto(true), ct);
        enabled.EnsureSuccessStatusCode();
        await changed.Reader.ReadAsync(ct);
        var entry = await ReadFriend();
        Check(entry.CanSpectate && entry.RoomId == checkpoint.Room, "The friend list did not offer the recovered room.");
        var joined = await spectator.InvokeAsync<JsonElement>("JoinSpectator", entry.RoomId, new { }, ct);
        var watch = joined.GetProperty("data").GetProperty("watchId").GetString();
        Check((await first.InvokeAsync<FriendReceiptDto>("RemoveFriend", viewer, ct)).Accepted,
            "The player could not remove the viewer.");
        var notice = await ended.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
        Check(notice.WatchId == watch && notice.Reason == "revoked"
            && (await spectator.InvokeAsync<FriendListDto>("ListFriends", ct)).Friends.Count == 0,
            "Removing the only friendship did not revoke the subscription and entry.");
    }

    private static HubConnection NewHub(string url) => new HubConnectionBuilder()
        .WithUrl(url + "/hubs/game")
        .AddJsonProtocol(options =>
        {
            options.PayloadSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
            options.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter());
        })
        .Build();

    private static ChannelReader<WsServerMessage> Listen(HubConnection hub)
    {
        var messages = Channel.CreateUnbounded<WsServerMessage>();
        foreach (var method in new[] { "Matchmaking", "Joined", "Error" })
            hub.On<WsServerMessage>(method, message => { messages.Writer.TryWrite(message); });
        return messages.Reader;
    }

    private static async Task Authenticate(HubConnection hub, string method, string player, string key, CancellationToken ct)
    {
        await hub.StartAsync(ct);
        var auth = await hub.InvokeAsync<AuthResultDto>(method, player, key, ct);
        Check(auth.Authenticated && auth.Handle == player, $"The matched-seat account could not {method}.");
    }

    private static async Task<MatchmakingStatusDto> ReadMatchedAsync(ChannelReader<WsServerMessage> messages, CancellationToken ct)
    {
        while (true)
        {
            var message = await messages.ReadAsync(ct);
            if (message.Type == MessageType.MATCHMAKING
                && ((JsonElement)message.Payload!).Deserialize<MatchmakingStatusDto>(Json) is { State: "MATCHED" } status)
                return status;
            Check(message.Type != MessageType.ERROR, "The matched-seat notification failed.");
        }
    }

    private static async Task<string> ReadJoinedTokenAsync(ChannelReader<WsServerMessage> messages, string room,
        string player, MessageType expected, CancellationToken ct)
    {
        while (true)
        {
            var message = await messages.ReadAsync(ct);
            if (message.Type == MessageType.ERROR)
                throw new InvalidOperationException("The player could not enter the matched room with their seat token.");
            if (message.Type != MessageType.JOIN && message.Type != MessageType.RECONNECT) continue;
            Check(message.Type == expected && message.RoomId == room && message.PlayerId == player,
                "The player could not enter the matched room with their seat token.");
            return ((JsonElement)message.Payload!).GetProperty("reconnectToken").GetString()!;
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static async Task VerifyAnnouncementAsync(string url, string folder, bool recover, CancellationToken ct)
    {
        var path = Path.Combine(folder, "announcement.json");
        using var http = new HttpClient { BaseAddress = new Uri(url) };
        if (recover)
        {
            var original = JsonSerializer.Deserialize<AnnouncementDto>(await File.ReadAllTextAsync(path, ct), Json);
            var visible = await http.GetFromJsonAsync<AnnouncementDto[]>("/announcements", ct);
            if (original is null || visible?.Contains(original) != true)
                throw new InvalidOperationException("The public announcement changed or disappeared after the API restart.");
            return;
        }

        const string admin = "restart-announcement-admin";
        var key = "restart-announcement-key-" + Guid.NewGuid().ToString("N");
        await using var client = new HubConnectionBuilder().WithUrl(url + "/hubs/game").AddMessagePackProtocol().Build();
        await client.StartAsync(ct);
        await client.InvokeAsync("Register", admin, key, ct);
        await client.InvokeAsync("SignIn", admin, key, ct);
        var durableId = Guid.NewGuid().ToString("N");
        var expiringId = Guid.NewGuid().ToString("N");
        var expiresAt = DateTimeOffset.UtcNow.AddSeconds(3).ToUnixTimeMilliseconds();
        await client.InvokeAsync("AdminPostAnnouncement", durableId, "重启验收公告", (long?)null, ct);
        await client.InvokeAsync("AdminPostAnnouncement", expiringId, "到期验收公告", (long?)expiresAt, ct);
        var active = await http.GetFromJsonAsync<AnnouncementDto[]>("/announcements", ct);
        var announcement = active?.SingleOrDefault(item => item.Text == "重启验收公告");
        var expiringAnnouncement = active?.SingleOrDefault(item => item.Text == "到期验收公告");
        if (announcement is not { ExpiresAtUtc: null } || expiringAnnouncement?.ExpiresAtUtc != expiresAt)
            throw new InvalidOperationException("MessagePack announcement calls or their Unix-millisecond expiry were missing from the anonymous response.");
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(announcement, Json), ct);
        await Task.Delay(TimeSpan.FromMilliseconds(3200), ct);
        var expired = await http.GetFromJsonAsync<AnnouncementDto[]>("/announcements", ct);
        if (expired?.Any(item => item.Id == expiringAnnouncement.Id) == true
            || expired?.Contains(announcement) != true)
            throw new InvalidOperationException("A MessagePack announcement remained public after expiry or the persistent announcement disappeared.");
    }

}

internal static class SealedSeriesNetworkAcceptance
{
    private const string Blank = "SEALED·BLANK-BATTLEFIELD";
    private static readonly HashSet<string> AdmittedSetCodes = ["OGN", "SFD", "UNL", "VEN", "RAD"];
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true, Converters = { new JsonStringEnumConverter() }
    };
    private sealed record Peer(string Actor, string Key, string Token, JsonElement Snapshot, JsonElement Prompt);
    private sealed record Duplicate(string Actor, string Id, JsonElement Raw, long Tick);
    private sealed record Checkpoint(string Room, string? SetCode, IReadOnlyList<SealedPackChoiceDto>? Packs,
        int BestOf, Peer[] Peers, Duplicate Submission);

    public static async Task RunAsync(string url, string output, string mode)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var ct = timeout.Token;
        Directory.CreateDirectory(output);
        using var http = new HttpClient { BaseAddress = new Uri(url) };
        var sets = await http.GetFromJsonAsync<SealedSetDto[]>("/sealed/sets", ct);
        Check(sets is not null && sets.Length == AdmittedSetCodes.Count
            && sets.Select(s => s.SetCode).ToHashSet(StringComparer.Ordinal).SetEquals(AdmittedSetCodes),
            "The real series directory must expose exactly the admitted OGN, SFD, UNL, VEN and RAD sets.");
        Peer? previousPlayer = null;
        await RunCase("OGN", "OGN", 1);
        await RunCase("SFD", "SFD", 3);
        await RunCase("MIXED", null, 1, [new("OGN", 3), new("SFD", 3)]);
        await File.WriteAllTextAsync(Path.Combine(output, mode + ".json"), JsonSerializer.Serialize(new
        {
            status = "PASSED_REAL_SEALED_SIGNALR", mode, cases = 3,
            actualProcessRestartDrivenExternally = true, completeScoringGameCoverage = false
        }, Json), ct);

        async Task RunCase(string caseName, string? setCode, int bestOf, IReadOnlyList<SealedPackChoiceDto>? packs = null)
        {
            var folder = Path.Combine(output, caseName);
            Directory.CreateDirectory(folder);
            var inputPath = Path.Combine(folder, mode == "resume" ? "recovered-input.json" : "input.json");
            var suffix = Guid.NewGuid().ToString("N");
            var input = mode == "prepare" ? null
                : JsonSerializer.Deserialize<Checkpoint>(await File.ReadAllTextAsync(inputPath, ct), Json)!;
            Check(input is null || input.SetCode == setCode && input.BestOf == bestOf
                && (input.Packs ?? []).SequenceEqual(packs ?? []), "The saved restart input changed its sealed room options.");
            var peers = input?.Peers ?? new[] { "a", "b" }.Select(seat =>
                new Peer("sealed-" + seat + suffix[..12], "sealed-key-" + seat + suffix, "", default, default)).ToArray();
            var room = input?.Room ?? "";
            // Use the lock for the mixed set. Existing seats reconnect without saving the password to disk.
            var locked = caseName == "MIXED";
            var password = locked && mode == "prepare" ? Guid.NewGuid().ToString("N") : null;
            var clients = new Dictionary<string, HubConnection>(StringComparer.Ordinal);
            var messages = new Dictionary<string, Channel<WsServerMessage>>(StringComparer.Ordinal);
            var views = new Dictionary<string, (JsonElement Snapshot, JsonElement Prompt)>(StringComparer.Ordinal);
            var issuedTokens = new Dictionary<string, string>(StringComparer.Ordinal);
            var pools = input?.Peers.ToDictionary(p => p.Actor, p => p.Snapshot.GetProperty("sealedPool"), StringComparer.Ordinal)
                ?? new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            var intent = 0;
            try
            {
                foreach (var peer in peers)
                {
                    var client = new HubConnectionBuilder().WithUrl(url + "/hubs/game").AddJsonProtocol(options =>
                        options.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter())).Build();
                    clients.Add(peer.Actor, client);
                    var channel = Channel.CreateUnbounded<WsServerMessage>();
                    messages.Add(peer.Actor, channel);
                    foreach (var method in new[] { "Joined", "Snapshot", "Prompt", "Events", "Error" })
                        client.On<WsServerMessage>(method, message => { channel.Writer.TryWrite(message); });
                    await client.StartAsync(ct);
                    var auth = await client.InvokeAsync<AuthResultDto>("Authenticate", peer.Actor, peer.Key, ct);
                    Check(auth.Authenticated && auth.Handle == peer.Actor, "Sealed wire authentication failed.");
                    if (mode != "prepare")
                    {
                        var preview = await client.InvokeAsync<RoomPreviewDto?>("PreviewRoom", room, ct);
                        Check(preview?.HasPassword == locked, "Cold preview lost the sealed room lock setting.");
                        await client.InvokeAsync("Reconnect", room, peer.Actor, peer.Token, ct);
                    }
                    else if (peer == peers[0])
                    {
                        var created = await client.InvokeAsync<CreatePublicMatchResultDto?>("CreatePublicMatchWithOptions",
                            peer.Actor, new { format = "sealed", setCode, bestOf, packs, access = locked ? "password" : "public", password }, ct);
                        Check(created is not null && created.Match.Format == "sealed" && created.Match.SetCode == setCode
                            && created.Match.BestOf == bestOf && created.Match.HasPassword == locked
                            && (created.Match.SealedPacks ?? []).SequenceEqual(packs ?? []),
                            "Wire room creation lost its explicit format, set, composition or bestOf.");
                        room = created!.Match.RoomId;
                        var directory = await http.GetFromJsonAsync<PublicMatchDto[]>("/matches", ct);
                        Check(directory!.Any(m => m.RoomId == room && m.Format == "sealed" && m.SetCode == setCode
                            && m.BestOf == bestOf && m.HasPassword == locked && (m.SealedPacks ?? []).SequenceEqual(packs ?? [])),
                            "The public HTTP room directory lost the sealed options.");
                    }
                    else if (locked) await client.InvokeAsync("JoinRoomWithOptions", room, peer.Actor, new { password }, ct);
                    else await client.InvokeAsync("JoinRoom", room, peer.Actor, (string?)null, ct);
                    while (true)
                    {
                        var message = await channel.Reader.ReadAsync(ct);
                        Check(message.Type != MessageType.ERROR, "Sealed room join or reconnect failed.");
                        if (message.Type is not (MessageType.JOIN or MessageType.RECONNECT)) continue;
                        Check(message.Type == (mode == "prepare" ? MessageType.JOIN : MessageType.RECONNECT)
                            && message.RoomId == room && message.PlayerId == peer.Actor && message.Payload is JsonElement,
                            "A sealed reconnect crossed the original authenticated viewer boundary.");
                        var token = ((JsonElement)message.Payload!).GetProperty("reconnectToken").GetString()!;
                        Check(!string.IsNullOrWhiteSpace(token) && (mode == "prepare" || token != peer.Token),
                            "An actual cold reconnect must rotate the original token.");
                        issuedTokens.Add(peer.Actor, token);
                        break;
                    }
                }
                var checkpointTick = input?.Peers[0].Snapshot.GetProperty("tick").GetInt64() ?? 2;
                await Refresh(checkpointTick);
                Duplicate submission;
                if (mode == "prepare")
                {
                    await Choose();
                    submission = await SubmitDeck(peers[0].Actor);
                    if (bestOf == 3)
                    {
                        await SubmitDeck(peers[1].Actor);
                        await Act(peers[0].Actor, new { cmdType = "READY" });
                        await Act(peers[1].Actor, new { cmdType = "READY" });
                        await MulliganAndSurrender();
                        Check(Series().GetProperty("gameNumber").GetInt32() == 2
                            && Series().GetProperty("playOrderChooserPlayerId").GetString() == peers[1].Actor,
                            "After game one the previous loser must choose the next play order.");
                        Check((await History()).Length == 0, "Game one of a series wrote public match history.");
                        await Choose();
                        submission = await SubmitDeck(peers[0].Actor);
                    }
                    await Act(peers[0].Actor, new { cmdType = "READY" });
                    Check(Series().GetProperty("phase").GetString() == "submitting_decks"
                        && views[peers[0].Actor].Snapshot.GetProperty("timing").GetProperty("readyPlayerIds").GetArrayLength() == 1,
                        "The restart checkpoint must preserve one private submission and one ready player.");
                    await Save(inputPath, Current(submission));
                }
                else
                {
                    submission = input!.Submission;
                    foreach (var peer in peers)
                    {
                        Same(peer.Snapshot, views[peer.Actor].Snapshot, "API restart changed the original sealed private snapshot.");
                        Same(peer.Prompt, views[peer.Actor].Prompt, "API restart changed the original sealed prompt.");
                    }
                    var duplicate = await clients[submission.Actor].InvokeAsync<CommandReceiptDto>("SubmitIntent", room,
                        submission.Actor, submission.Id, submission.Raw, ct);
                    Check(duplicate.Accepted && duplicate.ServerTick == submission.Tick,
                        "Cold duplicate deck submission must return its original receipt.");
                    await Refresh(checkpointTick);
                    foreach (var peer in peers) Same(peer.Snapshot, views[peer.Actor].Snapshot,
                        "A repeated private submission changed the current state after restart.");
                    if (mode == "recover") await Save(Path.Combine(folder, "recovered-input.json"), Current(submission));
                    else
                    {
                        // Resume only after the external driver has captured and
                        // compared the two original SQL histories.
                        await SubmitDeck(peers[1].Actor);
                        await Act(peers[1].Actor, new { cmdType = "READY" });
                        Check(views[peers[0].Actor].Snapshot.GetProperty("timing").GetProperty("phase").GetString() == "MULLIGAN",
                            "The original ready submission was lost across the actual API restart.");
                        await MulliganAndSurrender();
                        Check(Series().GetProperty("phase").GetString() == "finished", "Resumed sealed series did not finish.");
                        var history = await History();
                        Check(history.Length == 1 && history[0].Won && history[0].Mode == "sealed"
                            && history[0].Opponent == peers[1].Actor && history[0].RatingDelta is null
                            && history[0].MyGameWins == (bestOf == 3 ? 2 : (int?)null)
                            && history[0].OpponentGameWins == (bestOf == 3 ? 0 : (int?)null)
                            && Series().GetProperty("wins").GetProperty(peers[0].Actor).GetInt32() == (bestOf == 1 ? 1 : 2)
                            && Series().GetProperty("wins").GetProperty(peers[1].Actor).GetInt32() == 0,
                            "The real public history must contain one series result with game wins.");
                        await VerifyHistory();
                        previousPlayer = peers[0];
                    }
                }
                await Save(Path.Combine(folder, mode + ".json"), new
                {
                    status = "PASSED_REAL_SEALED_SIGNALR", room, caseName, setCode, packs, bestOf, mode, actualJoinedPlayers = 2,
                    gameNumber = Series().GetProperty("gameNumber").GetInt32(), originalSubmissionId = submission.Id,
                    originalPoolsUnchanged = true, privateViewsEqual = mode != "prepare", resumedAfterHistoryCapture = mode == "resume"
                });
            }
            finally { foreach (var client in clients.Values) await client.DisposeAsync(); }

            Checkpoint Current(Duplicate duplicate) => new(room, setCode, packs?.ToArray(), bestOf, peers.Select(peer => peer with
            {
                Token = issuedTokens[peer.Actor], Snapshot = views[peer.Actor].Snapshot, Prompt = views[peer.Actor].Prompt
            }).ToArray(), duplicate);

            JsonElement Series() => views[peers[0].Actor].Snapshot.GetProperty("series");
            async Task<PlayerMatchDto[]> History() => (await http.GetFromJsonAsync<PlayerMatchDto[]>(
                "/players/" + peers[0].Actor + "/matches", ct))!.Where(m => m.RoomId == room).ToArray();

            async Task VerifyHistory()
            {
                var path = $"/players/{peers[0].Actor}/history?mode=sealed&result=win";
                var directory = $"/matches/{room}/replay";
                var mine = await Read(peers[0], path);
                var theirs = await Read(peers[1], path);
                Check(mine.GetProperty("total").GetInt32() == 1
                    && mine.GetProperty("items")[0].GetProperty("replayAvailable").GetBoolean()
                    && !theirs.GetProperty("items")[0].GetProperty("replayAvailable").GetBoolean(),
                    "History did not restrict the replay link to the profile owner.");
                var index = await Read(peers[0], directory);
                Check(index.GetProperty("games").GetArrayLength() == (bestOf == 3 ? 2 : 1)
                    && !index.TryGetProperty("views", out _), "Unexpected replay directory.");
                var page = directory + "/games/1/frames?from=0&limit=1&replayId=" + index.GetProperty("replayId").GetString();
                foreach (var peer in peers)
                {
                    var step = await Read(peer, page);
                    var table = step.GetProperty("frames")[0].GetProperty("frame").GetProperty("snapshot").GetProperty("table");
                    Check(step.GetProperty("view").GetString() == "self" && step.GetProperty("nextFrom").GetInt32() == 1
                        && table.GetProperty("viewerPlayerId").GetString() == peer.Actor
                        && table.GetProperty("players").EnumerateArray().All(p =>
                            (p.GetProperty("zones").GetProperty("hand").GetArrayLength() > 0) ==
                            (p.GetProperty("playerId").GetString() == peer.Actor)), "Wrong hand in a private replay.");
                }
                if (previousPlayer is { } visitor)
                {
                    await Read(visitor, directory, System.Net.HttpStatusCode.Forbidden);
                    await Read(visitor, page, System.Net.HttpStatusCode.Forbidden);
                }

                async Task<JsonElement> Read(Peer viewer, string target, System.Net.HttpStatusCode status = System.Net.HttpStatusCode.OK)
                {
                    using var request = new HttpRequestMessage(HttpMethod.Get, target);
                    request.Headers.Authorization = new("Bearer", viewer.Key);
                    request.Headers.Add("X-Player-Handle", Uri.EscapeDataString(viewer.Actor));
                    using var response = await http.SendAsync(request, ct);
                    Check(response.StatusCode == status && response.Headers.CacheControl is { Private: true, NoStore: true },
                        $"History access or caching failed ({response.StatusCode}).");
                    var body = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
                    if (status == System.Net.HttpStatusCode.Forbidden)
                        Check(body.GetProperty("code").GetString() == "REPLAY_VIEW_FORBIDDEN"
                            && !body.TryGetProperty("frames", out _), "A third party received replay data.");
                    return body;
                }
            }

            async Task Save(string path, object value) => await File.WriteAllTextAsync(path, JsonSerializer.Serialize(value, Json), ct);

            async Task Choose()
            {
                var chooser = Series().GetProperty("playOrderChooserPlayerId").GetString()!;
                foreach (var peer in peers)
                {
                    var prompt = views[peer.Actor].Prompt.Deserialize<ActionPromptDto>(Json)!;
                    Check(prompt.Candidates!.Any(c => c.Action == "CHOOSE_PLAY_ORDER" && c.Enabled) == (chooser == peer.Actor),
                        "Only the designated actor may receive an enabled play-order action.");
                }
                await Act(chooser, new { cmdType = "CHOOSE_PLAY_ORDER", goFirst = true });
            }

            async Task<Duplicate> SubmitDeck(string actor)
            {
                var receipt = await Act(actor, Deck(pools[actor], bestOf));
                var expected = pools[actor].GetProperty("pool").EnumerateArray().Sum(card => card.GetProperty("count").GetInt32()) - 25;
                foreach (var view in views.Values)
                    Check(view.Snapshot.GetProperty("sideboardCounts").GetProperty(actor).GetInt32() == expected,
                        "Only the number of unused pool cards may be published after private submission.");
                return receipt;
            }
            async Task<Duplicate> Act(string actor, object command)
            {
                var raw = JsonSerializer.SerializeToNode(command, Json)!.AsObject();
                raw["promptId"] = views[actor].Prompt.GetProperty("promptId").GetString();
                raw["snapshotTick"] = views[actor].Prompt.GetProperty("snapshotTick").GetInt64();
                var element = JsonSerializer.SerializeToElement(raw, Json);
                var id = "sealed-wire-" + mode + "-" + ++intent;
                var receipt = await clients[actor].InvokeAsync<CommandReceiptDto>("SubmitIntent", room, actor, id, element, ct);
                Check(receipt.Accepted, receipt.Message);
                await Refresh(receipt.ServerTick);
                return new(actor, id, element, receipt.ServerTick);
            }

            async Task MulliganAndSurrender()
            {
                var first = views[peers[0].Actor].Snapshot.GetProperty("activePlayerId").GetString()!;
                var second = peers.Single(p => p.Actor != first).Actor;
                await Act(first, new { cmdType = "MULLIGAN", handObjectIds = Array.Empty<string>() });
                await Act(second, new { cmdType = "MULLIGAN", handObjectIds = Array.Empty<string>() });
                await Act(peers[1].Actor, new { cmdType = "SURRENDER" });
            }

            async Task Refresh(long? expectedTick = null)
            {
                foreach (var peer in peers)
                {
                    JsonElement snapshot = default, prompt = default;
                    await ReadCurrentView(messages[peer.Actor].Reader,
                        () => clients[peer.Actor].InvokeAsync("RequestSnapshot", room, peer.Actor, ct),
                        message =>
                    {
                        Check(message.Type != MessageType.ERROR, "A sealed wire input produced an unexpected server error.");
                        if (message.Payload is not JsonElement payload) return;
                        if (message.Type == MessageType.EVENTS)
                        {
                            Check(CountProperty(payload, "sealedPool") == 0 && !ContainsPrivateState(payload),
                                "Shared wire events exposed a private sealed pool or server state.");
                            foreach (var item in payload.EnumerateArray().Where(e => e.GetProperty("kind").GetString() == "DECK_SUBMITTED"))
                                Check(item.GetProperty("payload").EnumerateObject().All(p => p.Name is "playerId" or "mainDeckCount" or "runeDeckCount" or "battlefieldCount"),
                                    "Shared submission events exposed private deck identities.");
                        }
                        if (message.Type is not (MessageType.SNAPSHOT or MessageType.PROMPT)) return;
                        Check(message.RoomId == room && message.PlayerId == peer.Actor, "A sealed private view crossed wire recipients.");
                        Check(CountProperty(payload, "sealedPool") == (message.Type == MessageType.SNAPSHOT ? 1 : 0)
                            && (message.Type == MessageType.SNAPSHOT ? payload.GetProperty("tick").GetInt64()
                                : payload.GetProperty("snapshotTick").GetInt64()) == message.ServerTick,
                            "A wire payload contained an extra private pool or disagreed with its envelope tick.");
                        Check(!ContainsPrivateState(payload) && !peers.Any(p => payload.GetRawText().Contains(p.Key, StringComparison.Ordinal)
                            || p.Token.Length > 0 && payload.GetRawText().Contains(p.Token, StringComparison.Ordinal))
                            && !issuedTokens.Values.Any(t => payload.GetRawText().Contains(t, StringComparison.Ordinal)),
                            "A sealed public projection exposed server-only state or credentials.");
                        if (message.Type == MessageType.SNAPSHOT) snapshot = payload.Clone();
                        else prompt = payload.Clone();
                    }, () => snapshot.ValueKind != JsonValueKind.Undefined && prompt.ValueKind != JsonValueKind.Undefined
                        && snapshot.GetProperty("tick").GetInt64() == prompt.GetProperty("snapshotTick").GetInt64()
                        && (expectedTick is null || snapshot.GetProperty("tick").GetInt64() == expectedTick), ct);
                    var projectedSetCode = snapshot.TryGetProperty("setCode", out var setCodeValue)
                        && setCodeValue.ValueKind == JsonValueKind.String ? setCodeValue.GetString() : null;
                    var projectedPacks = snapshot.TryGetProperty("sealedPacks", out var packsValue)
                        && packsValue.ValueKind == JsonValueKind.Array
                            ? packsValue.Deserialize<SealedPackChoiceDto[]>(Json) ?? [] : [];
                    Check(snapshot.GetProperty("format").GetString() == "sealed" && projectedSetCode == setCode
                        && snapshot.GetProperty("bestOf").GetInt32() == bestOf
                        && projectedPacks.SequenceEqual(packs ?? []), "A real sealed snapshot lost room options.");
                    var pool = snapshot.GetProperty("sealedPool");
                    var expectedPackSetCodes = packs is null
                        ? Enumerable.Repeat(setCode!, 6).ToArray()
                        : packs.SelectMany(choice => Enumerable.Repeat(choice.SetCode, choice.Count)).ToArray();
                    var actualPacks = pool.GetProperty("packs");
                    Check(pool.GetProperty("setCode").GetString() == (setCode ?? string.Empty)
                        && actualPacks.GetArrayLength() == expectedPackSetCodes.Length
                        && actualPacks.EnumerateArray().Select(pack => pack.GetProperty("setCode").GetString())
                            .SequenceEqual(expectedPackSetCodes)
                        && actualPacks.EnumerateArray().All(pack => pack.GetProperty("cards").GetArrayLength() == 14
                            && pack.GetProperty("cards").EnumerateArray().All(card => card.GetProperty("slot").ValueKind == JsonValueKind.String
                                && card.GetProperty("foil").ValueKind is JsonValueKind.True or JsonValueKind.False)
                            && pack.GetProperty("cards").EnumerateArray().All(card =>
                                card.GetProperty("cardNo").GetString()!.StartsWith(pack.GetProperty("setCode").GetString() + "·", StringComparison.Ordinal))),
                        "The actual private opening must contain the ordered configured packs with series, slot and foil metadata.");
                    if (pools.TryGetValue(peer.Actor, out var original)) Same(original, pool, "Wire reconnect or intergame transition regenerated the private pool.");
                    else pools.Add(peer.Actor, pool.Clone());
                    views[peer.Actor] = (snapshot, prompt);
                }
            }
        }
    }

    private static async Task ReadCurrentView(ChannelReader<WsServerMessage> reader, Func<Task> request,
        Action<WsServerMessage> receive, Func<bool> complete, CancellationToken ct)
    {
        await request();
        // RequestSnapshot sends both views before its invocation completes.
        // Consume that whole queue: READY may change a view without advancing tick.
        do { receive(await reader.ReadAsync(ct)); }
        while (reader.TryPeek(out _) || !complete());
    }

    public static async Task VerifyRefreshContractAsync()
    {
        foreach (var currentTick in new long[] { 7, 8 })
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var channel = Channel.CreateUnbounded<WsServerMessage>();
            JsonElement snapshot = default, prompt = default;
            void Queue(long tick, bool ready)
            {
                channel.Writer.TryWrite(new(MessageType.SNAPSHOT, "fixture", "alice", tick,
                    JsonSerializer.SerializeToElement(new { tick, timing = new { readyPlayerIds = ready ? new[] { "alice" } : Array.Empty<string>() } })));
                channel.Writer.TryWrite(new(MessageType.PROMPT, "fixture", "alice", tick,
                    JsonSerializer.SerializeToElement(new { snapshotTick = tick, promptId = ready ? "after-ready" : "before-ready" })));
            }
            Queue(7, false);
            await ReadCurrentView(channel.Reader, () =>
            {
                Queue(currentTick, true);
                return Task.CompletedTask;
            }, message =>
            {
                if (message.Type == MessageType.SNAPSHOT) snapshot = (JsonElement)message.Payload!;
                else if (message.Type == MessageType.PROMPT) prompt = (JsonElement)message.Payload!;
            }, () => snapshot.ValueKind != JsonValueKind.Undefined && prompt.ValueKind != JsonValueKind.Undefined
                && snapshot.GetProperty("tick").GetInt64() == currentTick
                && prompt.GetProperty("snapshotTick").GetInt64() == currentTick, timeout.Token);
            var ready = snapshot.GetProperty("timing").GetProperty("readyPlayerIds");
            Check(ready.GetArrayLength() == 1 && ready[0].GetString() == "alice"
                && prompt.GetProperty("promptId").GetString() == "after-ready",
                "Snapshot refresh reused a stale same-tick view before the accepted READY command.");
        }
        Console.WriteLine("Sealed refresh contract passed: queued old views, same-tick READY, advanced ticks and current prompts.");
    }

    private static bool ContainsPrivateState(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Object => value.EnumerateObject().Any(p => p.Name is "playerSealedPools" or "openingSeed" or "seed" or "deckBlueprints"
            or "playerDecklists" or "configurationSha256" || ContainsPrivateState(p.Value)),
        JsonValueKind.Array => value.EnumerateArray().Any(ContainsPrivateState),
        _ => false
    };

    private static int CountProperty(JsonElement value, string name) => value.ValueKind switch
    {
        JsonValueKind.Object => value.EnumerateObject().Sum(p => (p.Name == name ? 1 : 0) + CountProperty(p.Value, name)),
        JsonValueKind.Array => value.EnumerateArray().Sum(v => CountProperty(v, name)),
        _ => 0
    };

    private static object Deck(JsonElement pool, int bestOf)
    {
        // Test-side construction consumes only the actual player's wire pool.
        // The server independently validates every print and trait in SUBMIT_DECK.
        using var source = JsonDocument.Parse(File.ReadAllBytes(Path.Combine("data", "official", "card-catalog.zh-CN.json")));
        var cards = source.RootElement.GetProperty("cards").EnumerateArray().ToDictionary(c => c.GetProperty("cardNo").GetString()!, StringComparer.Ordinal);
        var traits = new[] { "red", "green", "blue", "orange", "purple", "yellow" };
        for (var a = 0; a < traits.Length; a++)
        for (var b = a + 1; b < traits.Length; b++)
        for (var c = b + 1; c < traits.Length; c++)
        {
            var allowed = new[] { traits[a], traits[b], traits[c] };
            bool Fits(JsonElement card) => card.GetProperty("cardColorList").EnumerateArray().All(t => t.GetString() == "colorless" || allowed.Contains(t.GetString()));
            var main = pool.GetProperty("pool").EnumerateArray().OrderBy(p => p.GetProperty("cardNo").GetString(), StringComparer.Ordinal)
                .Where(p => cards.TryGetValue(p.GetProperty("cardNo").GetString()!, out var card) && Fits(card)
                    && card.GetProperty("cardCategoryName").GetString() is "单位" or "英雄单位" or "法术" or "专属法术" or "装备")
                .SelectMany(p => Enumerable.Repeat(p.GetProperty("cardNo").GetString()!, p.GetProperty("count").GetInt32())).Take(25).ToArray();
            if (main.Length < 25) continue;
            var rune = cards.Values.First(card => card.GetProperty("cardCategoryName").GetString() == "符文" && Fits(card)
                && card.GetProperty("cardName").GetString() is "炽烈符文" or "翠意符文" or "灵光符文" or "摧破符文" or "混沌符文" or "序理符文"
                && string.IsNullOrWhiteSpace(card.GetProperty("cardEffect").GetString())).GetProperty("cardNo").GetString()!;
            return new { cmdType = "SUBMIT_DECK", legendCardNo = (string?)null, championCardNo = (string?)null,
                mainDeck = main, runeDeck = Enumerable.Repeat(rune, 12).ToArray(), battlefields = Enumerable.Repeat(Blank, bestOf == 1 ? 3 : 1).ToArray() };
        }
        throw new InvalidOperationException("The actual six-pack pool did not yield this fixture's legal 25-card configuration.");
    }

    private static void Same(JsonElement expected, JsonElement actual, string message) =>
        Check(JsonNode.DeepEquals(JsonNode.Parse(expected.GetRawText()), JsonNode.Parse(actual.GetRawText())), message);
    private static void Check(bool condition, string? message)
    { if (!condition) throw new InvalidOperationException(message); }
}
