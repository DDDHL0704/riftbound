using System.Text.Json;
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
        await CheckDisconnects(pair[1], room, password);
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

    private async Task CheckDisconnects(Page page, string room, string password)
    {
        api.Diagnostics.Clear();
        var values = new List<string> { password };
        foreach (var how in new[] { "stop", "dispose", "abort" })
        {
            values.AddRange(page.PrivateValues());
            await page.Disconnect(how);
            await Until(() => api.Diagnostics.Any(line => line.Contains("SignalR disconnected ")));
            await page.Reconnect(room);
            await Until(() => api.Diagnostics.Any(line => line.Contains("SignalR seat resumed ")));
            values.AddRange(page.PrivateValues());
            var lines = api.Diagnostics.ToArray();
            Check(values.All(value => !string.IsNullOrEmpty(value)) &&
                !lines.Any(line => values.Any(value => line.Contains(value, StringComparison.Ordinal))),
                "credential, password or raw connection ID in diagnostics");
            JsonElement State(string name) => JsonSerializer.Deserialize<JsonElement>(
                lines.Single(line => line.Contains("SignalR " + name + " "))).GetProperty("State");
            var closed = State("disconnected");
            var resumed = State("seat resumed");
            Check(closed.GetProperty("RoomId").GetString() == room
                && closed.GetProperty("CorrelationId").GetString() == resumed.GetProperty("PreviousCorrelationId").GetString(),
                "unrelated close and resume");
            var handleLogged = closed.TryGetProperty("PlayerId", out var player) && player.GetString() == page.Name;
            Log($"connection {how} reason={closed.GetProperty("Reason").GetString()} single close and resume, PlayerId present={handleLogged}");
            api.Diagnostics.Clear();
        }
    }
}
