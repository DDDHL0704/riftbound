using System.Text.Json;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using static Page;

sealed partial class Walk
{
    private Page[] Order(Page[] pair) => rng.Next(2) == 0 ? pair : [pair[1], pair[0]];

    private async Task<long> Act(Page page, string room, object command, bool repeat = false)
    {
        var input = JsonSerializer.SerializeToElement(command, JsonSerializerOptions.Web);
        Log($"{page.Name} {input.GetProperty("cmdType").GetString()}");
        var id = $"walk-{seed}-{step}";
        if (retries != null) return await retries.Step(page, id, input);
        async Task<CommandReceiptDto> Submit() =>
            await page.Call<CommandReceiptDto>("SubmitIntent", room, page.Name, id, input);
        var receipt = await Submit();
        Check(receipt.Accepted, $"command {id}: {receipt.ErrorCode} {receipt.Message}");
        if (repeat)
        {
            var retry = await Submit();
            Check(retry.Accepted && retry.ServerTick == receipt.ServerTick, $"retry {id}: {retry.ErrorCode}");
        }
        return receipt.ServerTick;
    }

    private async Task Play(Page[] pair, string room, string mode, int bestOf, string? password = null)
    {
        Log($"room {room} {mode} bestOf={bestOf}");
        var lossOrder = Order(pair);
        var ladder = mode is "idle" or "disconnect" or "total";
        if (mode == "draft") await Draft(pair, room);
        string? previousLoser = null;
        for (var game = 1; game <= bestOf; game++)
        {
            await Prepare(pair, room, mode, bestOf, game, previousLoser);
            var first = (await pair[0].Read(room)).Clock!.RunningPlayerIds.Single();
            if (mode is "quick" or "password" or "sealed" && game == 1)
                await Watch(pair, room, mode, password);
            if (mode == "resume" && game == 1)
            {
                foreach (var player in pair) await player.Send("LeaveRoom");
                var resumed = await pair[0].Resume(room);
                Check(resumed != room && resumed == await pair[1].Resume(room), "two different continuations");
                room = resumed;
                Log("resume " + room);
                foreach (var player in pair) await player.Join(room);
                Check((await pair[0].Read(room)).Clock is { MatchRunning: false }, "resume not paused");
            }
            if (mode == "disconnect")
            {
                var absent = pair.Single(p => p.Name != first);
                await absent.SecondTab(room);
                var present = pair.Single(p => p.Name == first);
                Check((await present.Read(room)).RankedClock!.DisconnectedSinceUtc.Count == 0, "one tab lost a seat");
                await absent.DisposeAsync();
                await Verdict(present, room, first, RankedFinishReasons.Abandoned);
                await absent.Connect();
                break;
            }
            if (mode == "idle")
            {
                var actor = pair.Single(p => p.Name == first);
                var before = (await actor.Read(room)).RankedClock!;
                await Task.Delay(1000, ct);
                await SwitchDevice(actor, room);
                var current = (await actor.Read(room)).RankedClock!;
                Check(current.IdleRemainingMs[first] < before.IdleRemainingMs[first]
                    && current.TotalRemainingMs[first] < before.TotalRemainingMs[first], "reconnect reset a clock");
                await Verdict(actor, room, pair.Single(p => p != actor).Name, RankedFinishReasons.Idle);
                break;
            }
            if (mode == "password" || mode == "rematch" && game == 3) await DropBoth(pair, room);
            if (mode == "total") await Task.Delay(6000, ct);
            await Mulligan(pair, room);
            if (mode == "total")
            {
                var before = await pair[0].Read(room);
                Check(before.Clock!.RunningPlayerIds.Single() == first, "first turn responsibility");
                // The first player's time during mulligan has already been journalled.
                await Restart();
                foreach (var page in pair) await page.Join(room);
                var restored = await pair[0].Read(room);
                Check(restored.Tick == before.Tick && restored.Clock!.RunningPlayerIds.Single() == first
                    && restored.Clock.PlayerElapsedMs[first] >= 6000
                    && restored.RankedClock!.TotalRemainingMs[first] < restored.RankedClock.IdleRemainingMs[first],
                    "cold start lost the charged time");
                await Verdict(pair[0], room, pair.Single(p => p.Name != first).Name, RankedFinishReasons.Timeout);
                break;
            }
            if (game == 1 && mode is "friend" or "quick" or "practice")
            {
                await Order(pair)[0].SecondTab(room);
                await DropBoth(pair, room);
            }
            var active = await pair[0].Read(room);
            if (game == 1 && active.RewindAllowed && active.LastRewindTargetStep is { } target)
            {
                var order = Order(pair);
                await Act(order[0], room, new RequestRewindCommand(target));
                var pending = (await order[1].Read(room)).RewindRequest!;
                await SwitchDevice(order[1], room);
                await Act(order[1], room, new AcceptRewindCommand(pending.RequestStep));
                var back = await pair[0].Read(room);
                Check(back.Clock!.MatchElapsedMs >= active.Clock!.MatchElapsedMs, "rewind refunded time");
                if (back.Timing["phase"]!.ToString() == MatchPhases.Mulligan) await Mulligan(pair, room);
            }
            var loser = game < 3 ? lossOrder[game - 1] : Order(pair)[0];
            previousLoser = loser.Name;
            await Act(loser, room, new SurrenderCommand(), repeat: true);
            var end = await pair[0].Read(room);
            Check(end.Clock is { MatchRunning: false, RunningPlayerIds.Count: 0 }, "clock still running");
            Check(end.Timing["roomStatus"]!.ToString() == (game == bestOf ? MatchStatuses.Finished : MatchStatuses.Seating),
                "wrong end state");
            if (bestOf == 3)
            {
                Check(end.Series!.Wins.Values.Sum() == game && end.Series.Wins.Values.Max() == (game == 3 ? 2 : 1),
                    "incorrect series score");
                if (game < bestOf && mode != "tournament") await SwitchDevice(loser, room);
            }
        }
        if (ladder) ranked++;
        if (ladder || mode == "quick") counted++;
        results++;
        if (mode != "tournament") await Totals();
        if (mode == "friend") await SwitchDevice(Order(pair)[0], room);
        if (mode != "friend")
            foreach (var player in pair) await player.Send("LeaveRoom");
    }

    private async Task Verdict(Page player, string room, string winner, string reason)
    {
        for (int i = 0; i < 45; i++)
        {
            await Task.Delay(500, ct);
            await using var cmd = db.CreateCommand("select winner_player_id, finish_reason from match_results where match_id = @room");
            cmd.Parameters.AddWithValue("room", room);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct)) continue;
            Log($"ranked {r.GetString(1)} winner {r.GetString(0)}");
            Check(r.GetString(0) == winner && r.GetString(1) == reason, "wrong verdict");
            Check((await player.Read(room)).Clock is { MatchRunning: false }, "player clock not stopped");
            return;
        }
        throw new TimeoutException("no ranked result");
    }

    private async Task Prepare(Page[] pair, string room, string mode, int bestOf, int game, string? previousLoser,
        bool stopAtSelection = false, bool lastSecond = false)
    {
        var limited = mode is "draft" or "sealed";
        var view = await pair[0].Read(room);
        Check(view.BestOf == bestOf, "unexpected format");
        Check(view.MatchmakingReadyDeadlineUtc.HasValue == (mode is "quick" or "idle" or "disconnect" or "total"),
            "wrong mode for matchmaking deadline");
        string? expectedFirst = null;
        if (view.Series is { } series)
        {
            var chooser = pair.Single(p => p.Name == series.PlayOrderChooserPlayerId);
            Check(series.GameNumber == game && (game == 1 || chooser.Name == previousLoser), "wrong chooser");
            var first = rng.Next(2) == 0;
            expectedFirst = first ? chooser.Name : pair.Single(p => p != chooser).Name;
            Log($"game {game} choose first={first}");
            await Act(chooser, room, new ChoosePlayOrderCommand(first));
        }
        var order = Order(pair);
        if (limited)
        {
            foreach (var page in order)
            {
                var pool = (await page.Read(room)).SealedPool!;
                if (game == 1 && retries == null) await SwitchDevice(page, room);
                var selection = await Build(pool, bestOf);
                await Act(page, room, selection);
            }
        }
        else if (game == 1 && mode is not ("quick" or "idle" or "disconnect" or "total" or "tournament"))
        {
            foreach (var page in order)
                await Act(page, room, new SubmitDeckCommand(deck.LegendCardNo, deck.ChampionCardNo,
                    deck.MainDeck, deck.RuneDeck, deck.Battlefields, deck.AdditionalLegendCardNos, bestOf == 3 ? [spare] : null));
        }
        if (!limited && bestOf == 3)
        {
            foreach (var page in order)
            {
                await Act(page, room, new ChooseSeriesBattlefieldCommand(deck.Battlefields[game - 1]));
                if (stopAtSelection) return;
                if (mode == "friend" && page == order[0]) await SwitchDevice(page, room);
            }
            if (game > 1 && mode != "tournament")
            {
                var player = order[0];
                var selected = (await player.Read(room)).OpeningSetup!.OwnDeck!;
                var board = selected.Sideboard!.Single();
                var main = selected.MainDeck.ToArray();
                var index = Array.FindIndex(main, card => card != deck.ChampionCardNo && card != board);
                (main[index], board) = (board, main[index]);
                Log($"sideboard {player.Name} slot {index}");
                await Act(player, room, new SubmitDeckCommand(deck.LegendCardNo, deck.ChampionCardNo,
                    main, deck.RuneDeck, deck.Battlefields, deck.AdditionalLegendCardNos, [board]));
                if (retries == null) await SwitchDevice(player, room);
                Check((await player.Read(room)).OpeningSetup!.OwnDeck!.Sideboard!.Single() == board, "sideboard lost");
            }
        }
        await Act(order[0], room, new ReadyCommand());
        lastSecond |= mode == "idle";
        if (lastSecond)
        {
            Log("last second ready");
            var due = view.MatchmakingReadyDeadlineUtc!.Value;
            await WaitUntil(due.AddSeconds(-1));
            Check((due - DateTimeOffset.UtcNow).TotalSeconds is > 0 and <= 10, "outside final ten seconds");
        }
        await Act(order[1], room, new ReadyCommand());
        if (lastSecond) await WaitUntil(view.MatchmakingReadyDeadlineUtc!.Value.AddSeconds(2));
        var ready = await order[0].Read(room);
        Check(ready.MatchmakingReadyDeadlineUtc is null && order.All(p => p.Closed != room),
            "preparation deadline survived kickoff");
        Check(ready.Clock is { MatchRunning: true } && ready.Timing["phase"]!.ToString() == MatchPhases.Mulligan,
            "no mulligan clock");
        Check(expectedFirst is null || ready.ActivePlayerId == expectedFirst, "play order changed");
        foreach (var player in ready.Table!.Players)
            Check(player.IsViewer ? player.Zones.Hand.Count == 4 :
                player.Zones.Hand.Count == 0 && player.Zones.HandHidden == 4, "opening hand");
    }

    private async Task Mulligan(Page[] pair, string room)
    {
        for (int i = 0; i < 2; i++)
        {
            var current = await pair[0].Read(room);
            if (current.Timing["phase"]!.ToString() != MatchPhases.Mulligan) break;
            var responsible = current.Clock is { MatchRunning: false } && i == 0
                ? current.ActivePlayerId : current.Clock!.RunningPlayerIds.Single();
            var actor = pair.Single(p => p.Name == responsible);
            var hand = (await actor.Read(room)).Table!.Players.Single(p => p.IsViewer).Zones.Hand;
            var cards = hand.Take(rng.Next(3)).ToArray();
            Log($"mulligan {cards.Length}");
            await Act(actor, room, new MulliganCommand(cards));
        }
        var after = await pair[0].Read(room);
        Check(after.Timing["phase"]!.ToString() != MatchPhases.Mulligan && after.Clock!.MatchRunning, "stuck in mulligan");
    }

    private async Task SwitchDevice(Page page, string room)
    {
        var before = await page.Read(room);
        Log($"switch {page.Name} tick={before.Tick}");
        await page.DisposeAsync();
        await page.Reconnect(room);
        var after = await page.Read(room);
        Check(after.Tick == before.Tick && JsonSerializer.Serialize(after.Draft) == JsonSerializer.Serialize(before.Draft)
            && JsonSerializer.Serialize(after.SealedPool) == JsonSerializer.Serialize(before.SealedPool)
            && JsonSerializer.Serialize(after.OpeningSetup) == JsonSerializer.Serialize(before.OpeningSetup)
            && after.RewindRequest == before.RewindRequest, "changed after reconnect");
        if (before.Clock is { } saved)
            Check(after.Clock!.MatchElapsedMs >= saved.MatchElapsedMs &&
                saved.PlayerElapsedMs.All(p => after.Clock.PlayerElapsedMs[p.Key] >= p.Value), "lost time");
    }

    private async Task DropBoth(Page[] pair, string room)
    {
        var before = await pair[0].Read(room);
        Log("both disconnected");
        foreach (var page in Order(pair)) await page.DisposeAsync();
        await Task.Delay(250, ct);
        foreach (var page in Order(pair)) await page.Reconnect(room);
        var after = await pair[1].Read(room);
        Check(after.Tick == before.Tick && after.Clock!.MatchElapsedMs >= before.Clock!.MatchElapsedMs + 200,
            "clock paused on disconnect");
    }

    private async Task Watch(Page[] pair, string room, string mode, string? password)
    {
        Log("watch " + mode);
        async Task<string> Join()
        {
            var seen = await observer.Call<SpectatorResultDto<SpectatorFrameDto>>("JoinSpectator", room, new { password });
            Check(seen.Data?.Frame.Snapshot?.Table.Players.All(p => p.Zones.Hand.Count == 0) == true,
                "spectator opening: " + seen.Error?.Code);
            return seen.Data!.WatchId;
        }
        if (mode == "quick") await Presence("IN_MATCH", room);
        var watch = await Join();
        var left = await observer.Call<SpectatorResultDto<SpectatorLeftDto>>("LeaveSpectator", watch);
        Check(left.Data?.Left == true, "spectator leave");
        if (mode != "quick") return;
        watch = await Join();
        var player = Order(pair)[0];
        await player.Spectating(false);
        await Until(() => observer.Revoked == watch);
        await Presence("IN_MATCH");
        await player.Spectating(true);
        await Presence("IN_MATCH", room);
    }
}
