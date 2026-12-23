using Npgsql;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Riftbound.Persistence;

internal static class DeckPlazaSqlAcceptance
{
    internal static async Task RunAsync(NpgsqlDataSource dataSource)
    {
        var suffix = Guid.NewGuid().ToString("N")[..10];
        var alice = "plaza-alice-" + suffix;
        var renamed = "plaza-renamed-" + suffix;
        var bob = "plaza-bob-" + suffix;
        var room = "PLAZA-" + suffix.ToUpperInvariant();
        var postgres = new PostgresMatchResultStore(dataSource);
        var memory = new InMemoryMatchResultStore();
        var identityStore = new PostgresPlayerIdentityStore(dataSource);
        var identity = new PlayerIdentityService(identityStore);
        var now = DateTimeOffset.FromUnixTimeMilliseconds(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        var catalog = await OfficialCardCatalog.LoadRuntimeAsync();
        var templates = PreconstructedDeckCatalog.Build(catalog, OfficialDeckFormat.ChinaStandard20260724);
        var aliceDeck = Deck("lillia-lowcurve");
        var bobDeck = Deck("jhin-lowcurve");
        var reserve = aliceDeck with { Sideboard = [aliceDeck.MainDeck[0]] };
        var decks = new[] { aliceDeck, bobDeck, reserve };
        var fingerprints = decks.Select(deck => DeckPlazaRules.Fingerprint(deck, catalog)).ToArray();
        try
        {
            foreach (var handle in new[] { alice, bob })
                Check((await identity.RegisterAsync(handle, "plaza-acceptance-key-1234", default)).Authenticated,
                    "Could not register plaza accounts.");
            var registry = new InMemoryMatchSessionRegistry(new CoreRuleEngine(), new PostgresMatchJournal(dataSource),
                new PostgresMatchRecoveryStore(dataSource), new PostgresMatchPlayerStore(dataSource),
                MatchSessionOptions.Default);
            var session = await registry.GetOrCreateAsync(room, MatchSessionOptions.ForRanked(alice, bob) with
            {
                MatchmakingDecks = new Dictionary<string, MatchmakingDeckDto> { [alice] = aliceDeck, [bob] = bobDeck }
            }, default);
            foreach (var player in new[] { alice, bob })
                await session.EnsurePlayerAsync(player, default);
            foreach (var player in new[] { alice, bob })
            {
                var ready = await session.ReadyAsync(player, "ready", null, default);
                Check(ready.Accepted, ready.ErrorMessage ?? "Could not ready queued deck.");
            }

            var finish = await session.SubmitAsync(bob, "surrender", new SurrenderCommand(), null, default);
            Check(finish.Accepted && await new PostgresMatchResultStore(dataSource).GetMatchResultAsync(room, default) is not null,
                "The journal did not commit the ranked result.");
            var result = MatchResultRecords.FromFinishedState(finish.State, now);
            await memory.RecordFinalMatchResultAsync(result, default);
            await Task.WhenAll(Enumerable.Range(0, 3).Select(_ =>
                new PostgresMatchResultStore(dataSource).RecordFinalMatchResultAsync(result, default).AsTask()));

            for (var i = 0; i < 22; i++)
            {
                var winner = i < 9 ? alice : bob;
                var use = new MatchResultRecord($"{room}-{i}",
                    [new(alice, "P1", 1, winner == alice), new(bob, "P2", 0, winner == bob)], winner, now, MatchModes.Quick)
                {
                    DecksBySeat = new Dictionary<string, MatchmakingDeckDto> { ["P1"] = i < 9 ? aliceDeck : reserve }
                };
                await postgres.RecordFinalMatchResultAsync(use, default);
                await memory.RecordFinalMatchResultAsync(use, default);
            }

            var publications = decks.Select((deck, i) =>
                new DeckPublication(alice, $"pub-{i}", $"Deck {i}", "description", deck, fingerprints[i], [], now)).ToArray();
            foreach (var publication in publications)
            {
                Check((await postgres.PublishAsync(publication, default)).Accepted, "PostgreSQL publication failed.");
                Check((await memory.PublishAsync(publication, default)).Accepted, "In-memory publication failed.");
            }
            var original = (await postgres.FindPublicationAsync(alice, "pub-0", default))!;
            var concurrent = await Task.WhenAll(Enumerable.Range(0, 3).Select(i =>
                new PostgresMatchResultStore(dataSource).PublishAsync(publications[0] with { Title = $"Retry {i}" }, default).AsTask()));
            Check(concurrent.All(row => row.Publication == original), "Concurrent retries changed the publication receipt.");

            foreach (var sort in Enum.GetValues<DeckPlazaSort>())
            {
                var legends = decks.Select(deck => deck.LegendCardNo).Distinct().ToArray();
                var query = new DeckPlazaQuery(sort, legends, 1, null);
                var first = (await postgres.ListPlazaAsync(query, default)).Single();
                Check(first.Summary.Author == alice, "The first PostgreSQL list page missed the fixture.");
                var decodedCursor = first.Cursor.Encode(sort);
                Check(DeckPlazaCursor.TryDecode(decodedCursor, sort, out var after), "Invalid PostgreSQL cursor.");
                var rest = await postgres.ListPlazaAsync(query with { Limit = 2, After = after }, default);
                var expected = await memory.ListPlazaAsync(query with { Limit = 3 }, default);
                Check(new[] { first }.Concat(rest).Select(Comparable).SequenceEqual(expected.Select(Comparable)),
                    $"Memory and PostgreSQL differ for {sort} or its next page.");
            }

            var byAuthor = new DeckPlazaQuery(DeckPlazaSort.New, [], 20, null, alice);
            Check((await postgres.ListPlazaAsync(byAuthor, default)).Count == publications.Length
                && (await postgres.ListPlazaAsync(byAuthor with { Author = bob }, default)).Count == 0,
                "Plaza author filter did not isolate the account.");
            var id = long.Parse(original.Id, System.Globalization.CultureInfo.InvariantCulture);
            var fresh = new PostgresMatchResultStore(dataSource);
            var detail = await fresh.FindPublishedDeckAsync(id, default);
            Check(detail is { Description: "description", Summary: { Matches: 10, Wins: 10, WinRate: 1d } }
                && detail.Deck.MainDeck.SequenceEqual(aliceDeck.MainDeck), "Persisted snapshot or usage mismatch.");
            Check(await fresh.WithdrawAsync(id, bob, false, default) == DeckWithdrawal.Forbidden,
                "A different account could withdraw a publication.");
            Check(await identityStore.RenameAsync(alice, renamed, default) == PlayerIdentityStatus.Verified,
                "Could not rename the plaza author.");
            Check((await fresh.FindPublishedDeckAsync(id, default))?.Summary.Author == renamed
                && await fresh.FindPublicationAsync(renamed, "pub-0", default) == original,
                "Rename lost the publication author or receipt.");
            for (var i = 3; i < 10; i++)
                Check((await fresh.PublishAsync(publications[0] with { Author = renamed, ClientId = $"pub-{i}" }, default)).Accepted,
                    "Account was limited before ten publications.");
            Check(await fresh.WithdrawAsync(id, bob, true, default) == DeckWithdrawal.Withdrawn,
                "Administrator could not withdraw a publication.");
            Check((await fresh.PublishAsync(publications[0] with { Author = renamed, ClientId = "eleven" }, default)).ErrorCode
                == ErrorCodes.RateLimited, "Withdrawal or rename bypassed the publication limit.");
            Check(await fresh.FindPublishedDeckAsync(id, default) is null
                && await fresh.FindPublicationAsync(renamed, "pub-0", default) == original,
                "Withdrawal did not hide the snapshot or retain its receipt.");
            Check((await fresh.ListPlazaAsync(byAuthor, default)).Count == 0
                && (await fresh.ListPlazaAsync(byAuthor with { Author = renamed }, default)).Count == 9,
                "Plaza author filter missed a rename or included a withdrawn publication.");
        }
        finally
        {
            await using var cleanup = dataSource.CreateCommand("""
                delete from matches where match_id = @room or match_id like @related;
                delete from ladder_standings where player_id = any(@handles);
                delete from player_identity where handle = any(@handles);
                delete from deck_usage where fingerprint = any(@fingerprints);
                """);
            cleanup.Parameters.AddWithValue("room", room);
            cleanup.Parameters.AddWithValue("related", room + "-%");
            cleanup.Parameters.AddWithValue("handles", new[] { alice, renamed, bob });
            cleanup.Parameters.AddWithValue("fingerprints", fingerprints);
            await cleanup.ExecuteNonQueryAsync();
        }

        MatchmakingDeckDto Deck(string id)
        {
            var deck = templates.Single(template => template.Id == id).Decklist;
            return new(deck.LegendCardNo, deck.ChampionCardNo, deck.MainDeck, deck.RuneDeck,
                deck.Battlefields, deck.AdditionalLegendCardNos);
        }
    }

    private static (string Title, string Author, int Matches, int Wins, double? WinRate) Comparable(DeckPlazaRow row) =>
        (row.Summary.Title, row.Summary.Author, row.Summary.Matches, row.Summary.Wins, row.Summary.WinRate);

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
