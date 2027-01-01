using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;
using Riftbound.Contracts;
using static Page;

sealed partial class RetryChecks(TestApi api, NpgsqlDataSource db, Page[] pair, string room, CancellationToken ct)
{
    private int steps, same, reconnected, stale, stillLegal, waiting, races, lost, journalled;
    private (JsonElement Input, long Sequence)? secondReady;

    public void Report(string mode, int round, int games)
    {
        Console.WriteLine($"retries {mode} round={round} games={games} steps={steps} same={same} reconnect={reconnected} " +
            $"stale={stale} stillLegal={stillLegal} waiting={waiting} races={races} lost={lost} rejectedRows={journalled}");
        Check(steps == same && steps == reconnected && steps == stale && stillLegal == games
            && races == games * 2 && waiting >= games * 4,
            "incomplete retry coverage");
    }

    private sealed record Frame(JsonElement View, JsonElement Prompt, int Messages);
    private sealed record Checkpoint(History History, Frame[] Seats);

    private async Task<Checkpoint> Read()
    {
        var frames = await Task.WhenAll(pair.Select(async page =>
        {
            var prompt = await page.ReadPrompt(room);
            var s = page.Latest!;
            var view = JsonSerializer.SerializeToElement(new
            {
                snapshot = s with { Clock = null }, s.Clock?.MatchRunning, s.Clock?.RunningPlayerIds
            });
            return new Frame(view, prompt, page.Frames);
        }));
        return new(await HistoryNow(), frames);
    }

    private static void Unchanged(Checkpoint before, Checkpoint after, string label, bool reconnect = false)
    {
        var a = before.History;
        var b = after.History;
        // Rotating the reconnect token also refreshes matches.updated_at.
        if (reconnect) a = a with { Connection = b.Connection };
        if (a != b)
        {
            var fields = typeof(History).GetProperties().Where(p => !Equals(p.GetValue(a), p.GetValue(b)));
            throw new InvalidOperationException($"{label} changed SQL {string.Join(',', fields.Select(p => p.Name))}");
        }
        foreach (var (old, current) in before.Seats.Zip(after.Seats))
        {
            Check(JsonElement.DeepEquals(old.View, current.View) && JsonElement.DeepEquals(old.Prompt, current.Prompt),
                $"{label} changed snapshot or prompt");
            // The read itself requests exactly one snapshot and one prompt per seat.
            Check(reconnect || current.Messages == old.Messages + 2, $"{label} sent {current.Messages - old.Messages - 2} extra frames");
        }
    }

    private static JsonElement FromPrompt(Page page, JsonElement command)
    {
        var input = JsonSerializer.Deserialize<JsonObject>(command)!;
        input["promptId"] = page.PromptId ?? throw new InvalidOperationException("missing prompt id");
        input["snapshotTick"] = page.Latest!.Tick;
        return JsonSerializer.SerializeToElement(input);
    }

    private Task<CommandReceiptDto> Submit(Page page, string id, JsonElement input) =>
        page.Call<CommandReceiptDto>("SubmitIntent", room, page.Name, id, input);

    private async Task<Checkpoint> Repeat(Page page, CommandReceiptDto receipt, JsonElement input, Checkpoint before)
    {
        var reply = await Submit(page, receipt.ClientIntentId, input);
        Check(JsonElement.DeepEquals(JsonSerializer.SerializeToElement(reply), JsonSerializer.SerializeToElement(receipt)),
            $"retry receipt changed {receipt.ClientIntentId} {reply.ErrorCode}");
        var after = await Read();
        Unchanged(before, after, "retry " + receipt.ClientIntentId);
        return after;
    }

    private async Task<Checkpoint> Reject(Page page, string id, JsonElement input, Checkpoint before)
    {
        var reply = await Submit(page, id, input);
        Check(!reply.Accepted && reply.ErrorCode is not null && reply.ClientIntentId == id && reply.PlayerId == page.Name
            && (reply.State == "REJECTED" || reply.ErrorCode is ErrorCodes.MatchFinished or ErrorCodes.MatchNotStarted)
            && reply.Followup is { EventCount: 0, SnapshotCount: 0, PromptCount: 0 }, $"expected rejection {id}: {reply.ErrorCode}");
        var opponent = pair.Single(p => p != page);
        var body = JsonSerializer.Serialize(reply) + await page.ReadRejection(reply);
        foreach (var card in opponent.Latest!.Table?.Players.Single(p => p.IsViewer).Zones.Hand ?? [])
        {
            var objects = ((JsonElement)opponent.Latest.Players[opponent.Name]!).GetProperty("objects");
            var number = objects.GetProperty(card).GetProperty("cardNo").GetString()!;
            Check(!body.Contains(card, StringComparison.Ordinal) && !body.Contains(number, StringComparison.Ordinal),
                "opponent hand in rejection");
        }
        var after = await Read();
        // The journal intentionally retains a rejected intent for idempotence and cold replay.
        // It must account for exactly that row and leave the game and both views identical.
        if (reply.State == "REJECTED")
        {
            await VerifyRow(page, id, false, before.History, after.History);
            journalled++;
            before = before with { History = before.History with
                { Rejected = before.History.Rejected + 1, Versions = after.History.Versions } };
        }
        Unchanged(before, after, id);
        return after;
    }

    // Rule 117: keep the hand or exchange one card. Both tabs have a real legal
    // choice, but the first confirmation consumes this seat's entire mulligan.
    private async Task<(Page, string, JsonElement, CommandReceiptDto)> Race(
        Page actor, Page tab, string id, JsonElement input, History before)
    {
        var hand = tab.Latest!.Table!.Players.Single(p => p.IsViewer).Zones.Hand;
        var keep = input.GetProperty("handObjectIds").GetArrayLength() != 0;
        var other = FromPrompt(tab, JsonSerializer.SerializeToElement(
            new MulliganCommand(keep ? [] : [hand[0]]), JsonSerializerOptions.Web));
        Check(actor.PromptId == tab.PromptId, "tabs received different prompts");
        var receipts = await Task.WhenAll(Submit(actor, id, input), Submit(tab, id + "-tab", other));
        var winner = receipts.Single(r => r.Accepted);
        var refused = receipts.Single(r => !r.Accepted);
        Check(refused.ErrorCode == ErrorCodes.PromptExpired, "second tab did not see the consumed prompt");
        await (refused == receipts[0] ? actor : tab).ReadRejection(refused);
        var after = await HistoryNow();
        Check(after.Accepted == before.Accepted + 1 && after.Rejected == before.Rejected + 1, "tab row counts");
        await VerifyRow(actor, refused.ClientIntentId, false, after, after);
        races++;
        journalled++;
        return winner == receipts[0] ? (actor, id, input, winner) : (tab, id + "-tab", other, winner);
    }

    // Stop waiting for the result only after a separate SQL connection sees the commit.
    // If the receipt wins this race it is a normal command, not a missed receipt.
    private async Task<CommandReceiptDto?> UntilCommit(Page page, string id, JsonElement input)
    {
        await using var query = CommandRow(page, id);
        using var pending = CancellationTokenSource.CreateLinkedTokenSource(ct);
        await Task.Delay(105, ct);
        var receipt = page.Submit(room, id, input, pending.Token);
        while (!receipt.IsCompleted)
        {
            if (await query.ExecuteScalarAsync(ct) is true && !receipt.IsCompleted)
            {
                pending.Cancel();
                try { return await receipt; }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    await page.DisposeAsync();
                    await page.Reconnect(room);
                    await page.WaitForView((await HistoryNow()).Tick);
                    lost++;
                    return null;
                }
            }
            await Task.Delay(1, ct);
        }
        return await receipt;
    }

    public async Task<long> Step(Page actor, string id, JsonElement command)
    {
        var type = command.GetProperty("cmdType").GetString()!;
        var other = pair.Single(p => p != actor);
        await api.WaitForConnections(type == CommandTypes.Mulligan ? 2 : 1, ct);
        await using var tab = type == CommandTypes.Mulligan ? await actor.OpenTab(room) : null;
        var before = await Read();
        // Only test exclusive windows. A deck submission, a pick or a concession can
        // be legal for both players. Never transfer a private selection to the other seat.
        if (type is CommandTypes.Mulligan or CommandTypes.EndTurn or CommandTypes.ChoosePlayOrder)
        {
            var attempt = type == CommandTypes.Mulligan
                ? JsonSerializer.SerializeToElement(new MulliganCommand([]), JsonSerializerOptions.Web) : command;
            before = await Reject(other, id + "-waiting", FromPrompt(other, attempt), before);
            waiting++;
        }

        var input = FromPrompt(actor, command);
        if (type == CommandTypes.Ready)
        {
            // Both players click Ready on the same screen. The second seat's choice
            // stays legal across the first confirmation; send that original input as-is.
            if (secondReady is { } held)
            {
                // PLAYER_READY advances the event sequence without advancing the game tick.
                Check(held.Sequence < before.History.Sequence
                    && ((JsonElement)actor.CurrentPrompt!.Payload!).GetProperty("actions").EnumerateArray()
                        .Any(action => action.ValueEquals(CommandTypes.Ready)), "old ready no longer offered");
                input = held.Input;
                secondReady = null;
                stillLegal++;
            }
            else secondReady = (FromPrompt(other, command), before.History.Sequence);
        }
        Page sender = actor;
        var actorPrompt = actor.CurrentPrompt;
        var otherPrompt = other.CurrentPrompt;
        CommandReceiptDto? reply;
        if (tab != null) (sender, id, input, reply) = await Race(actor, tab, id, input, before.History);
        else if (lost == 0 && type is CommandTypes.EndTurn or CommandTypes.TapRune or CommandTypes.Ready)
            reply = await UntilCommit(actor, id, input);
        else reply = await Submit(actor, id, input);

        Check(reply is null || reply.Accepted, $"command {id}: {reply?.ErrorCode}");
        // Drain the accepted command on both connections before measuring the repeat.
        if (reply != null) await actor.WaitForView(reply.ServerTick, actorPrompt);
        await other.WaitForView(reply?.ServerTick ?? actor.Latest!.Tick, otherPrompt);
        var after = await Read();
        Check(after.History.Accepted == before.History.Accepted + 1 && after.Seats.All(s =>
            s.View.GetProperty("snapshot").GetProperty("Tick").GetInt64() == after.History.Tick), "wrong tick or accepted count");
        await VerifyRow(actor, id, true, before.History, after.History);
        if (reply == null)
        {
            // We have no original reply. The first resend must retrieve the committed
            // result without changing anything; use it for both subsequent comparisons.
            reply = await Submit(actor, id, input);
            var recovered = await Read();
            Unchanged(after, recovered, "lost receipt " + id);
            after = recovered;
        }
        Check(reply.Accepted && reply.ClientIntentId == id && reply.ServerTick == after.History.Tick, $"receipt {id}");
        after = await Repeat(sender, reply, input, after);
        same++;
        await actor.DisposeAsync();
        await actor.Reconnect(room);
        await actor.WaitForView(reply.ServerTick);
        var restored = await Read();
        Unchanged(after, restored, "reconnect " + id, reconnect: true);
        after = await Repeat(actor, reply, input, restored);
        reconnected++;
        await Reject(actor, id + "-stale", input, after);
        stale++;
        steps++;
        return reply.ServerTick;
    }
}
