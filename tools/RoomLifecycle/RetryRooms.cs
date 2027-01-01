using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using static Page;

sealed partial class Walk
{
    private RetryChecks? retries;

    private async Task RetryRooms(Page[] pair, string selection, int rounds)
    {
        foreach (var mode in new[] { "single", "series", "sealed", "draft", "quick" })
        {
            if (selection != "all" && selection != mode) continue;
            for (int round = 1; round <= rounds; round++)
            {
                var bestOf = mode is "series" or "draft" ? 3 : 1;
                string room;
                if (mode == "quick")
                {
                    // Never wait for the next connection budget inside matchmaking's ready window.
                    await api.WaitForConnections(4, ct);
                    room = await Pair(pair, false);
                }
                else
                {
                    var limited = mode is "draft" or "sealed";
                    var created = await pair[0].Call<CreatePublicMatchResultDto>("CreatePublicMatchWithOptions",
                        pair[0].Name, new { format = limited ? "sealed" : "constructed", bestOf,
                            setCode = limited ? "OGN" : null, twoPlayerDraft = mode == "draft" });
                    room = created.Match.RoomId;
                    await pair[1].Join(room);
                }

                Log($"retries {mode} round={round} bestOf={bestOf}");
                retries = new(api, db, pair, room, ct);
                if (mode == "draft") await Draft(pair, room);
                var order = Order(pair);
                string? lastLoser = null;
                for (int game = 1; game <= bestOf; game++)
                {
                    await Prepare(pair, room, mode, bestOf, game, lastLoser);
                    await Mulligan(pair, room);
                    // Take real main phase actions on both sides before conceding. Alternate
                    // concessions so the series crosses both game boundaries and sideboarding.
                    for (int turn = 0; turn < 2; turn++)
                    {
                        var snapshot = await pair[0].Read(room);
                        var actor = pair.Single(p => p.Name == snapshot.ActivePlayerId);
                        var prompt = (await actor.ReadPrompt(room)).Deserialize<ActionPromptDto>(JsonSerializerOptions.Web)!;
                        var rune = prompt.Candidates?.FirstOrDefault(c => c.Action == CommandTypes.TapRune && c.Enabled);
                        if (rune?.Sources is { Count: > 0 }) await Act(actor, room, new TapRuneCommand(rune.Sources[0].Id));
                        await Act(actor, room, new EndTurnCommand());
                    }
                    var loser = order[(game - 1) % 2];
                    lastLoser = loser.Name;
                    await Act(loser, room, new SurrenderCommand());
                    var end = await pair[0].Read(room);
                    Check(end.Timing["roomStatus"]!.ToString() == (game == bestOf ? MatchStatuses.Finished : MatchStatuses.Seating)
                        && (bestOf == 1 || end.Series!.Wins.Values.Sum() == game && end.Series.Wins.Values.Max() == (game == 3 ? 2 : 1)),
                        "wrong room status or series score");
                }
                retries.Report(mode, round, bestOf);
                foreach (var page in pair) await page.Send("LeaveRoom");
            }
        }
    }
}
