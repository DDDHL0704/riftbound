using System.Diagnostics;
using System.Text.Json;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using static Page;

sealed partial class Walk
{
    private async Task Preflight(Page[] pair)
    {
        // Collect the twelve independent logins over the actual restarts. Keep registration,
        // connection and method budgets unchanged.
        await Matchmaking(pair, false);
        await Register("west");
        await Register("east");
        await Register("dawn");
        await Play(pair, await Pair(pair, false), "quick", 1);
        await RewindAndFinish(pair);
        await Register("dusk");
        await Register("cloud");
        await Register("river");
        // Seed real standings before checking that abandoned rooms leave all five tables untouched.
        await FinishPair(pair, true, false);
        await Matchmaking(pair, true);
        await Register("amber");
        await Register("indigo");
        await Register("teal");
        await FourTables(pair);
        await TournamentClocks();
        await EmptyLobby();
    }

    private async Task Matchmaking(Page[] pair, bool ladder)
    {
        await ExpirePreparation(pair, ladder, "offline");
        await ExpirePreparation(pair, ladder, "late");
        await FinishPair(pair, ladder, true);
    }

    private async Task FinishPair(Page[] pair, bool ladder, bool late)
    {
        var room = await Pair(pair, ladder);
        var deadline = (await pair[1].Read(room)).MatchmakingReadyDeadlineUtc;
        await SwitchDevice(pair[1], room);
        Check(deadline.HasValue && (await pair[1].Read(room)).MatchmakingReadyDeadlineUtc == deadline,
            "reconnect moved deadline");
        await Prepare(pair, room, ladder ? "disconnect" : "quick", 1, 1, null, lastSecond: late);
        await Mulligan(pair, room);
        await Act(pair[1], room, new SurrenderCommand());
        foreach (var p in pair) await p.Send("LeaveRoom");
        results++;
        counted++;
        if (ladder) ranked++;
        await Totals();
    }

    private async Task RewindAndFinish(Page[] pair)
    {
        var password = Guid.NewGuid().ToString("N");
        var room = (await pair[0].Call<CreatePublicMatchResultDto>("CreatePublicMatchWithOptions", pair[0].Name,
            new { access = "password", password })).Match.RoomId;
        await pair[1].Join(room, password);
        await Prepare(pair, room, "password", 1, 1, null);
        await Mulligan(pair, room);
        await CheckDisconnects(pair, room, password);
        var target = (await pair[0].Read(room)).LastRewindTargetStep!.Value;
        foreach (var accept in new[] { false, true })
        {
            await Act(pair[0], room, new RequestRewindCommand(target));
            var request = (await pair[1].Read(room)).RewindRequest!;
            Check(request.TargetStep == target, "wrong rewind target");
            var tick = await Act(pair[1], room, accept
                ? new AcceptRewindCommand(request.RequestStep) : new RejectRewindCommand(request.RequestStep));
            await Until(() => pair.All(p => p.Latest is { RewindRequest: null } view
                && view.Tick == tick && p.CurrentPrompt?.ServerTick == view.Tick));
        }

        // Save the pushes, before any RequestSnapshot can overwrite the view after acceptance.
        var live = pair.Select(p => (View: p.Latest!, Prompt: (JsonElement)p.CurrentPrompt!.Payload!)).ToArray();
        await Restart();
        foreach (var p in pair) await p.Join(room, password);
        for (var i = 0; i < pair.Length; i++)
        {
            var prompt = await pair[i].ReadPrompt(room);
            var restored = pair[i].Latest!;
            var view = live[i].View;
            Check(JsonElement.DeepEquals(JsonSerializer.SerializeToElement(view with { Clock = null }),
                JsonSerializer.SerializeToElement(restored with { Clock = null })), "rewind changed private snapshot");
            Check(view.Clock!.MatchRunning == restored.Clock!.MatchRunning
                && view.Clock.RunningPlayerIds.SequenceEqual(restored.Clock.RunningPlayerIds),
                "rewind changed clock responsibility");
            Check(JsonElement.DeepEquals(live[i].Prompt, prompt), "rewind changed private prompt");
        }
        Log("rewind pushes agree with both restored snapshots and prompts");
        await Mulligan(pair, room);
        // Play through draw exhaustion. No scripted state, administrative close or surrender.
        for (int turn = 0; turn < 100; turn++)
        {
            var view = await pair[0].Read(room);
            if (view.Timing["roomStatus"]!.ToString() == MatchStatuses.Finished) break;
            var actor = pair.Single(p => p.Name == view.ActivePlayerId);
            var prompt = await actor.ReadPrompt(room);
            Check(prompt.GetProperty("actions").EnumerateArray().Any(a => a.GetString() == CommandTypes.EndTurn),
                "no end turn in live prompt");
            await Act(actor, room, new { cmdType = CommandTypes.EndTurn, promptId = actor.PromptId, snapshotTick = view.Tick });
        }
        foreach (var p in pair)
        {
            Check((await p.Read(room)).Timing["roomStatus"]!.ToString() == MatchStatuses.Finished, "game unfinished");
            await p.Send("LeaveRoom");
        }
        results++;
        await Totals();
    }

    private async Task CheckDisconnects(Page[] pair, string room, string password)
    {
        // Only the owner sees the whole hand. Neither seat plays a card during these reconnects.
        var catalog = await OfficialCardCatalog.LoadRuntimeAsync(ct);
        var values = new HashSet<string>(StringComparer.Ordinal) { password };
        foreach (var seat in pair)
        {
            values.UnionWith(seat.PrivateValues());
            var view = await seat.Read(room);
            var hand = view.Table!.Players.Single(p => p.IsViewer).Zones.Hand;
            Check(hand.Count > 0, "empty hand in diagnostic check");
            var objects = ((JsonElement)view.Players[seat.Name]!).GetProperty("objects");
            foreach (var id in hand)
            {
                var number = objects.GetProperty(id).GetProperty("cardNo").GetString()!;
                values.Add(id);
                values.Add(number);
                values.Add(catalog.Cards.First(c => c.CardNo == number).CardName);
            }
        }

        api.Diagnostics.Clear();
        foreach (var (page, how) in new[] { (pair[1], "stop"), (pair[0], "dispose"), (pair[1], "abort") })
        {
            var started = Stopwatch.GetTimestamp();
            var reason = await page.Disconnect(how);
            await Until(() => api.Diagnostics.Any(line => line.Contains("SignalR disconnected ")));
            await page.Reconnect(room);
            await Until(() => api.Diagnostics.Any(line => line.Contains("SignalR seat resumed ")));
            if (how == "abort")
            {
                // This client stayed in the foreground and online. Only its socket was lost.
                var duration = (int)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                await page.Send("ReportDisconnect", reason is { Length: > 256 } ? reason[..256] : reason,
                    duration, false, false, 1);
                await Until(() => api.Diagnostics.Any(line => line.Contains("SignalR client disconnect ")));
            }

            values.UnionWith(page.PrivateValues());
            var entries = api.Diagnostics.Select(line => JsonSerializer.Deserialize<JsonElement>(line)).ToArray();
            Check(values.All(value => !string.IsNullOrEmpty(value)) && !entries.Any(HasPrivateValue),
                "credential, password, raw connection ID or hand card in diagnostics");
            JsonElement State(string name)
            {
                var state = entries.Single(e => e.GetProperty("Message").GetString()!
                    .StartsWith("SignalR " + name + " ", StringComparison.Ordinal)).GetProperty("State");
                Check(state.GetProperty("RoomId").GetString() == room && state.GetProperty("PlayerId").GetString() == page.Name,
                    "wrong room or player in connection diagnostics");
                return state;
            }
            var closed = State("disconnected");
            var resumed = State("seat resumed");
            Check(closed.GetProperty("CorrelationId").GetString() == resumed.GetProperty("PreviousCorrelationId").GetString(),
                "unrelated close and resume");
            if (how == "abort")
                Check(State("client disconnect").GetProperty("CorrelationId").GetString() == resumed.GetProperty("CorrelationId").GetString(),
                    "unrelated client report");
            Log($"connection {how} reason={closed.GetProperty("Reason").GetString()} single close and resume, player verified");
            api.Diagnostics.Clear();
        }

        // Console JSON can escape card numbers and Chinese names. Inspect decoded values and keys.
        bool ContainsPrivate(string text) => values.Any(value => text.Contains(value, StringComparison.Ordinal));
        bool HasPrivateValue(JsonElement element) => element.ValueKind switch
        {
            JsonValueKind.String => ContainsPrivate(element.GetString()!),
            JsonValueKind.Object => element.EnumerateObject().Any(p => ContainsPrivate(p.Name) || HasPrivateValue(p.Value)),
            JsonValueKind.Array => element.EnumerateArray().Any(HasPrivateValue),
            _ => false
        };
    }
}
