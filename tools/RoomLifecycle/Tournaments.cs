using Riftbound.Contracts;
using static Page;

sealed partial class Walk
{
    private async Task Tournament(int bestOf, bool deadlines = false)
    {
        var swiss = bestOf == 1;
        var format = swiss ? "Swiss" : "SingleElimination";
        var game = swiss ? "Constructed" : "ConstructedBestOfThree";
        Log("start " + format);
        var competition = await observer.Call<TournamentSummaryDto>("CreateTournament",
            new TournamentCreateRequest("整场流程", format, game, 8));
        var id = competition.Id;
        var registration = new DeckDto("walk", "参赛套牌", deck.LegendCardNo, deck.ChampionCardNo,
            deck.Battlefields, deck.RuneDeck, deck.MainDeck, [], deck.AdditionalLegendCardNos);
        foreach (var player in pages)
        {
            if (swiss) Check((await player.Call<SaveDecksResultDto>("SaveDecks", (object)new[] { registration })).Accepted,
                "deck save");
            Check(await player.Call<TournamentSummaryDto>("RegisterTournament", id, registration.Id) is not null,
                "registration " + player.Name);
        }
        Check((await observer.Call<TournamentSummaryDto>("StartTournament", id)).TotalRounds == 3, "round count");
        var withdrawals = 0;
        var timedOut = new Dictionary<int, (string Winner, string Reason)>();
        Task<TournamentDetailDto> Detail() => observer.Call<TournamentDetailDto>("GetTournament", id);
        for (var round = 1; round <= 3; round++)
        {
            var current = await Detail();
            Check(current.Tournament.CurrentRound == round, "next round");
            timedOut.Clear();
            var matches = current.Pairings.Where(p => p.Round == round).ToArray();
            foreach (var match in matches)
            {
                Log($"{format} round={round} table={match.Table}");
                if (match.FirstPlayer is null || match.SecondPlayer is null)
                {
                    Check(match.Outcome == "Bye" && match.FirstPoints + match.SecondPoints == 3, "bye");
                    continue;
                }
                Page[] seats = [pages.Single(p => p.Name == match.FirstPlayer), pages.Single(p => p.Name == match.SecondPlayer)];
                if (swiss && round == 2 && withdrawals == 0)
                {
                    var dropout = Order(seats)[0];
                    Log($"withdraw {dropout.Name}");
                    Check(await dropout.Call<TournamentSummaryDto>("WithdrawTournament", id) is not null, "withdraw");
                    withdrawals++;
                    results++;
                    continue;
                }
                var skipArrival = deadlines && round == 1 && timedOut.Count == 0;
                foreach (var player in skipArrival ? seats.Take(1) : Order(seats))
                {
                    var target = (await player.Call<TournamentDetailDto>("GetTournament", id)).MyMatch!;
                    Check(target.RoomId == match.RoomId && target.Round == round, "wrong pairing");
                    Check(await player.Call<PlayerSessionDto>("JoinTournamentMatch",
                        new TournamentMatchTargetRequest(id, round, target.Table, target.Attempt, target.RoomId)) is not null,
                        "claim seat");
                }
                if (deadlines && round == 1)
                {
                    // Both tables start together. Leave one opponent absent and the other unready.
                    if (!skipArrival) await Act(seats[0], match.RoomId!, new ReadyCommand());
                    timedOut.Add(match.Table, (seats[0].Name, "NoShow"));
                    Log(skipArrival ? "one arrival" : "two arrivals, one ready");
                    results++;
                }
                else if (deadlines && round == 2)
                {
                    await Prepare(seats, match.RoomId!, "tournament", 1, 1, null);
                    await seats[1].DisposeAsync();
                    Log("disconnect in mulligan, wait two minutes");
                    await Task.Delay(TimeSpan.FromSeconds(123), ct);
                    await seats[1].Connect();
                    timedOut.Add(match.Table, (seats[0].Name, "Disconnect"));
                    results++;
                }
                else await Play(seats, match.RoomId!, "tournament", bestOf);
            }
            if (deadlines && round == 1)
            {
                var pending = (await Detail()).Pairings.Where(p => timedOut.ContainsKey(p.Table)).ToArray();
                Check(pending.Length == 2 && pending.All(p => p.FirstEntered && p.ArrivalDeadline is not null)
                    && pending.Count(p => p.SecondEntered && p.PreparationDeadline is not null) == 1, "due tables");
                Log("wait for arrival and preparation deadlines");
                var firstDue = pending.Min(p => (p.PreparationDeadline ?? p.ArrivalDeadline)!.Value);
                await Task.Delay(firstDue - DateTimeOffset.UtcNow - TimeSpan.FromSeconds(8), ct);
                Check((await Detail()).Pairings.All(p => !timedOut.ContainsKey(p.Table) || p.Outcome is null),
                    "table ended before the deadline");
                Log("both tables still pending just before the first deadline");
            }
            tables += matches.Length;
            var after = await Detail();
            for (var i = 0; i < 30 && timedOut.Count > 0 && after.Tournament.CurrentRound == round; i++)
            {
                await Task.Delay(1000, ct);
                after = await Detail();
            }
            foreach (var (table, expected) in timedOut)
            {
                var result = after.Pairings.Single(p => p.Round == round && p.Table == table);
                Log($"table={table} reason={result.Reason} winner={result.Winner}");
                Check(result.Reason == expected.Reason && result.Winner == expected.Winner && result.FirstPoints == 3,
                    "wrong deadline result");
            }
            Check(after.Pairings.Count(p => p.Outcome is not null) == after.Pairings.Count(p => p.Round <= round || p.Outcome == "Bye"),
                "missing result");
            if (swiss)
                foreach (var standing in after.Standings)
                    Check(standing.Points == after.Pairings.Sum(p => p.FirstPlayer == standing.Player
                        ? p.FirstPoints : p.SecondPlayer == standing.Player ? p.SecondPoints : 0), "points mismatch");
        }
        var final = await Detail();
        Check(final.Tournament.Status == "Finished" && final.Standings.Count == 5
            && final.Standings.Count(p => p.Place == 1) == 1, "missing champion");
        if (!swiss) Check(final.Standings.Count(p => p.Place == 3) == 2, "semifinal places");
        await Totals();
    }
}
