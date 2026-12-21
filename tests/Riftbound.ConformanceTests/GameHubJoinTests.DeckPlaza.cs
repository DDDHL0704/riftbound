using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Riftbound.Api;
using Riftbound.Api.Hubs;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed partial class GameHubJoinTests
{
    [Theory]
    [InlineData("legend", "还差 1 张传奇牌")]
    [InlineData("champion", "还差 1 张英雄牌")]
    [InlineData("battlefields", "战场要 3 张，现在 2 张")]
    [InlineData("extra-battlefield", "战场要 3 张，现在 4 张")]
    [InlineData("runes", "符文要 12 张，现在 13 张")]
    [InlineData("main", "主牌 38 张，还差 2 张")]
    [InlineData("main-with-sideboard", "有备牌时主牌要 40 张，现在 41 张")]
    [InlineData("sideboard", "备牌最多 10 张，现在 11 张，多了 1 张")]
    public async Task DeckPlazaAndBothQueuesReportTheInvalidDeckZone(string zone, string message)
    {
        var alice = PlazaHub(new(), new(), new(), "alice");
        await Register(alice, "alice");
        var saved = await SaveLegalDeck(alice);
        var invalid = zone switch
        {
            "legend" => saved with { LegendCardNo = "" },
            "champion" => saved with { ChampionCardNo = "" },
            "battlefields" => saved with { Battlefields = saved.Battlefields.Take(2).ToArray() },
            "extra-battlefield" => saved with { Battlefields = [.. saved.Battlefields, saved.Battlefields[0]] },
            "runes" => saved with { RuneDeck = [.. saved.RuneDeck, saved.RuneDeck[0]] },
            "main" => saved with { MainDeck = saved.MainDeck.Take(38).ToArray() },
            "main-with-sideboard" => saved with { MainDeck = [.. saved.MainDeck, saved.MainDeck[0]], Sideboard = [saved.MainDeck[0]] },
            "sideboard" => saved with { Sideboard = Enumerable.Repeat(saved.MainDeck[0], 11).ToArray() },
            _ => throw new ArgumentOutOfRangeException(nameof(zone))
        };
        Assert.True((await alice.SaveDecks([invalid])).Accepted);

        var publish = await alice.PublishDeck("invalid", invalid.Id, "Title", null);
        Assert.Equal(ErrorCodes.DeckInvalid, publish.ErrorCode);
        Assert.Equal(message, publish.Message);

        var queueDeck = new MatchmakingDeckDto(invalid.LegendCardNo, invalid.ChampionCardNo,
            invalid.MainDeck, invalid.RuneDeck, invalid.Battlefields, invalid.AdditionalLegendCardNos, invalid.Sideboard);
        foreach (var result in new[]
        {
            await alice.EnqueueMatchmaking("alice", queueDeck),
            await alice.EnqueueRankedMatchmaking("alice", queueDeck)
        })
        {
            Assert.Equal(MatchmakingStates.Rejected, result.State);
            Assert.Equal(ErrorCodes.InvalidDeck, result.ErrorCode);
            Assert.Equal(message, result.Message);
        }
    }

    [Fact]
    public async Task DeckPlazaPublishesOnlyOwnLegalDeckAndKeepsAnIndependentSnapshot()
    {
        var accounts = new InMemoryPlayerIdentityStore();
        var decks = new InMemoryAccountDeckStore();
        var plaza = new InMemoryMatchResultStore();
        var alice = PlazaHub(accounts, decks, plaza, "alice");
        var bob = PlazaHub(accounts, decks, plaza, "bob");
        Assert.Equal(ErrorCodes.AccountRequired, (await alice.PublishDeck("one", "private", "Title", null)).ErrorCode);
        Assert.Equal(ErrorCodes.AccountRequired, (await alice.WithdrawDeck("1")).ErrorCode);
        await Register(alice, "alice");
        await Register(bob, "bob");
        Assert.True((await alice.SaveDecks([Deck("partial")])).Accepted);
        var invalid = await alice.PublishDeck("one", "partial", "Title", null);
        Assert.Equal(ErrorCodes.DeckInvalid, invalid.ErrorCode);
        Assert.NotEmpty(invalid.Message!);

        var saved = await SaveLegalDeck(alice);
        Assert.Equal(ErrorCodes.DeckNotFound, (await bob.PublishDeck("one", saved.Id, "Title", null)).ErrorCode);
        Assert.Equal(ErrorCodes.InvalidPayload, (await alice.PublishDeck("one", saved.Id, new string('长', 31), null)).ErrorCode);
        var published = (await alice.PublishDeck("one", saved.Id, "Title", "说明")).Publication!;
        Assert.True((await alice.DeleteDeck(saved.Id)).Accepted);
        var retry = await alice.PublishDeck("one", saved.Id, "", null);
        Assert.Equal(published, retry.Publication);

        var detail = Value<PublishedDeckDetailDto>(await DeckPlazaEndpoints.GetAsync(published.Id, plaza, default));
        Assert.Equal(("alice", "Title", "说明"), (detail.Summary.Author, detail.Summary.Title, detail.Description));
        Assert.Equal(saved.MainDeck, detail.Deck.MainDeck);
        Assert.Equal(saved.Sideboard, detail.Deck.Sideboard);
        Assert.NotEmpty(detail.Summary.MainColors);
        Assert.Null(detail.Summary.WinRate);

        Assert.Equal(ErrorCodes.DeckWithdrawForbidden, (await bob.WithdrawDeck(published.Id)).ErrorCode);
        Assert.True((await alice.WithdrawDeck(published.Id)).Accepted);
        Assert.True((await alice.WithdrawDeck(published.Id)).Accepted);
        Assert.Equal(404, Assert.IsAssignableFrom<IStatusCodeHttpResult>(
            await DeckPlazaEndpoints.GetAsync(published.Id, plaza, default)).StatusCode);
        Assert.Empty((await PlazaPage(plaza, "new")).Items);
        Assert.Equal(published, (await alice.PublishDeck("one", saved.Id, "Title", null)).Publication);
    }

    [Fact]
    public async Task DeckPlazaKeepsReceiptsAndRateLimitAcrossRenameAndWithdrawal()
    {
        var accounts = new InMemoryPlayerIdentityStore();
        var decks = new InMemoryAccountDeckStore();
        var plaza = new InMemoryMatchResultStore();
        var clock = new LadderTests.TestClock(DateTimeOffset.Parse("2026-12-14T12:00:00Z"));
        var alice = PlazaHub(accounts, decks, plaza, "alice", clock);
        var admin = PlazaHub(accounts, decks, plaza, "admin", clock);
        await Register(alice, "alice");
        await Register(admin, "admin");
        Assert.True((await admin.SignIn("admin", PlazaKey)).Authenticated);
        var saved = await SaveLegalDeck(alice);

        var requests = Enumerable.Range(0, 11).Select(index =>
            alice.PublishDeck($"request-{index}", saved.Id, $"Title {index}", null)).ToArray();
        var results = await Task.WhenAll(requests);
        Assert.Equal(10, results.Count(result => result.Accepted));
        Assert.Equal(ErrorCodes.RateLimited, Assert.Single(results, result => !result.Accepted).ErrorCode);
        var first = results.First(result => result.Accepted).Publication!;
        Assert.True((await admin.WithdrawDeck(first.Id)).Accepted);

        Assert.True((await admin.AdminRename("alice", "renamed")).Accepted);
        var renamed = PlazaHub(accounts, decks, plaza, "renamed", clock);
        Assert.True((await renamed.SignIn("renamed", PlazaKey)).Authenticated);
        Assert.All((await PlazaPage(plaza, "new")).Items, deck => Assert.Equal("renamed", deck.Author));
        var index = Array.FindIndex(results, result => result.Publication == first);
        Assert.Equal(first, (await renamed.PublishDeck($"request-{index}", saved.Id, "Retry", null)).Publication);
        Assert.Equal(ErrorCodes.RateLimited, (await renamed.PublishDeck("extra", saved.Id, "Title", null)).ErrorCode);
        clock.Advance(TimeSpan.FromHours(1));
        Assert.True((await renamed.PublishDeck("extra", saved.Id, "Title", null)).Accepted);
    }

    [Fact]
    public async Task DeckPlazaCountsActualRankedFinishOnlyOnceAndIgnoresDifferentDecksAndFriendlyGames()
    {
        var plaza = new InMemoryMatchResultStore();
        var accounts = new InMemoryPlayerIdentityStore();
        var alice = PlazaHub(accounts, new(), plaza, "alice");
        await Register(alice, "alice");
        var saved = await SaveLegalDeck(alice);
        var published = (await alice.PublishDeck("one", saved.Id, "Title", null)).Publication!;
        var catalog = await OfficialCardCatalog.LoadRuntimeAsync();
        var original = await QueueDeckAsync();
        var opponent = await QueueDeckAsync("jhin-lowcurve");
        var replacement = original.MainDeck.Select(number => catalog.Cards.First(card => card.CardNo == number))
            .Select(card => (Card: card, Alternate: catalog.Cards.FirstOrDefault(other => other.CardNo != card.CardNo
                && other.CardName == card.CardName && other.SubTitle == card.SubTitle)))
            .First(pair => pair.Alternate is not null);
        var alternate = original with { MainDeck = original.MainDeck
            .Select(number => number == replacement.Card.CardNo ? replacement.Alternate!.CardNo : number).Reverse().ToArray() };
        Assert.Equal(DeckPlazaRules.Fingerprint(original, catalog), DeckPlazaRules.Fingerprint(alternate, catalog));
        var changed = original with { MainDeck = [.. original.MainDeck.Skip(1), original.MainDeck.First(no => no != original.MainDeck[0])] };
        Assert.NotEqual(DeckPlazaRules.Fingerprint(original, catalog), DeckPlazaRules.Fingerprint(changed, catalog));
        Assert.NotEqual(DeckPlazaRules.Fingerprint(original, catalog),
            DeckPlazaRules.Fingerprint(original with { Sideboard = [original.MainDeck[0]] }, catalog));

        var sessions = new InMemoryMatchSessionRegistry(new CoreRuleEngine(), NoopMatchJournal.Instance);
        var session = await sessions.GetOrCreateAsync("PLAZA-RANKED", MatchSessionOptions.ForRanked("alice", "bob") with
        {
            MatchmakingDecks = new Dictionary<string, MatchmakingDeckDto> { ["alice"] = original, ["bob"] = opponent }
        }, default);
        await session.EnsurePlayerAsync("alice", default);
        await session.EnsurePlayerAsync("bob", default);
        foreach (var player in new[] { "alice", "bob" })
        {
            var ready = await session.ReadyAsync(player, "ready", null, default);
            Assert.True(ready.Accepted, ready.ErrorMessage);
        }
        var finish = await session.SubmitAsync("bob", "surrender", new SurrenderCommand(), null, default);
        Assert.True(finish.Accepted, finish.ErrorMessage);
        await MatchResultRecords.RecordRankedFinishAsync(plaza, finish, TimeProvider.System);
        await MatchResultRecords.RecordRankedFinishAsync(plaza, finish, TimeProvider.System);
        Assert.Null((await plaza.GetMatchResultAsync("PLAZA-RANKED", default))!.DecksBySeat);

        var result = MatchResultRecords.FromFinishedState(finish.State, DateTimeOffset.UtcNow);
        Assert.Equal(1, (await PlazaPage(plaza, "new")).Items.Single().Matches);
        await plaza.RecordFinalMatchResultAsync(result with { RoomId = "ALTERNATE", Mode = MatchModes.Quick,
            DecksBySeat = new Dictionary<string, MatchmakingDeckDto> { ["P1"] = alternate } }, default);
        await plaza.RecordFinalMatchResultAsync(result with { RoomId = "CHANGED", Mode = MatchModes.Quick,
            DecksBySeat = new Dictionary<string, MatchmakingDeckDto> { ["P1"] = changed } }, default);
        foreach (var mode in new[] { MatchModes.Friend, MatchModes.Sealed, MatchModes.Practice, "tournament" })
            await plaza.RecordFinalMatchResultAsync(result with { RoomId = mode, Mode = mode }, default);
        var summary = Value<PublishedDeckDetailDto>(await DeckPlazaEndpoints.GetAsync(published.Id, plaza, default)).Summary;
        Assert.Equal((2, 2, (double?)null), (summary.Matches, summary.Wins, summary.WinRate));
    }

    [Fact]
    public async Task DeckPlazaSupportsAllSortsAndKeysetPages()
    {
        var plaza = new InMemoryMatchResultStore();
        var deck = await QueueDeckAsync();
        var catalog = await OfficialCardCatalog.LoadRuntimeAsync();
        var used = deck with { Sideboard = [deck.MainDeck[0]] };
        var other = await QueueDeckAsync("jhin-lowcurve");
        var now = DateTimeOffset.Parse("2026-12-14T12:00:00Z");
        await Publish("popular", used, now);
        await Publish("top", deck, now.AddSeconds(1));
        await Publish("few", other, now.AddSeconds(1));
        await Count(used, "popular", 12, 6);
        await Count(deck, "top", 10, 7);
        await Count(other, "few", 9, 9);

        foreach (var (sort, expected) in new[]
        {
            ("new", new[] { "few", "top", "popular" }),
            ("used", new[] { "popular", "top", "few" }),
            ("winrate", new[] { "top", "popular", "few" })
        })
        {
            var first = await PlazaPage(plaza, sort, limit: "1");
            Assert.NotNull(first.NextCursor);
            var second = await PlazaPage(plaza, sort, limit: "2", cursor: first.NextCursor);
            Assert.Null(second.NextCursor);
            Assert.Equal(expected, first.Items.Concat(second.Items).Select(row => row.Title));
        }

        var filtered = await PlazaPage(plaza, "winrate", [deck.LegendCardNo, other.LegendCardNo]);
        Assert.Equal((10, 7, (double?)0.7), (filtered.Items[0].Matches, filtered.Items[0].Wins, filtered.Items[0].WinRate));
        Assert.Null(filtered.Items[2].WinRate);
        Assert.Equal(new[] { "top", "popular" },
            (await PlazaPage(plaza, "new", [deck.LegendCardNo, "MISSING"])).Items.Select(item => item.Title));
        Assert.Equal(400, Assert.IsAssignableFrom<IStatusCodeHttpResult>(
            await DeckPlazaEndpoints.ListAsync("used", [], "20", "invalid", plaza, default)).StatusCode);

        await Publish("newer", deck, now.AddSeconds(2), "bob");
        foreach (var sort in new[] { "new", "used", "winrate" })
        {
            var page = await PlazaPage(plaza, sort, [deck.LegendCardNo], "1", author: " Alice ");
            Assert.NotNull(page.NextCursor);
            var next = await PlazaPage(plaza, sort, [deck.LegendCardNo], "1", page.NextCursor, "alice");
            Assert.Null(next.NextCursor);
            Assert.All(page.Items.Concat(next.Items), item => Assert.Equal("alice", item.Author));
            Assert.NotEqual(Assert.Single(page.Items).Id, Assert.Single(next.Items).Id);
        }
        Assert.Equal("newer", Assert.Single((await PlazaPage(plaza, "new", author: "bob")).Items).Title);
        Assert.Empty((await PlazaPage(plaza, "new", author: "missing")).Items);
        Assert.Equal(400, Assert.IsAssignableFrom<IStatusCodeHttpResult>(
            await DeckPlazaEndpoints.ListAsync("new", [], null, null, plaza, default, " ")).StatusCode);

        async Task Publish(string title, MatchmakingDeckDto snapshot, DateTimeOffset instant, string author = "alice") =>
            Assert.True((await plaza.PublishAsync(new(author, title, title, "", snapshot,
                DeckPlazaRules.Fingerprint(snapshot, catalog), [], instant), default)).Accepted);
        async Task Count(MatchmakingDeckDto snapshot, string prefix, int matches, int wins)
        {
            for (var index = 0; index < matches; index++)
                await plaza.RecordFinalMatchResultAsync(new MatchResultRecord($"{prefix}-{index}",
                    [new("alice", "P1", 0, index < wins), new("bob", "P2", 0, index >= wins)],
                    index < wins ? "alice" : "bob", now, MatchModes.Quick)
                {
                    DecksBySeat = new Dictionary<string, MatchmakingDeckDto> { ["P1"] = snapshot }
                }, default);
        }
    }

    private const string PlazaKey = "plaza-account-key-1234";

    private static async Task Register(GameHub hub, string name) =>
        Assert.True((await hub.Register(name, PlazaKey)).Authenticated);

    private static GameHub PlazaHub(InMemoryPlayerIdentityStore accounts, InMemoryAccountDeckStore decks,
        InMemoryMatchResultStore plaza, string connection, TimeProvider? clock = null)
    {
        var registry = new InMemoryMatchSessionRegistry(new CoreRuleEngine(), NoopMatchJournal.Instance);
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Riftbound:Admin:Handles:0"] = "admin"
        }).Build();
        return new GameHub(registry, playerIdentity: new(accounts), playerIdentityStore: accounts,
            accountDeckStore: decks, matchResultStore: plaza, deckPlaza: plaza, configuration: config, clock: clock,
            matchmakingQueue: new InMemoryMatchmakingQueue(registry),
            rankedQueue: new RankedMatchmakingQueue(registry, plaza, clock ?? TimeProvider.System))
        {
            Clients = new RecordingHubClients(),
            Groups = new RecordingGroupManager(),
            Context = new TestHubCallerContext(connection, null)
        };
    }

    private static async Task<DeckDto> SaveLegalDeck(GameHub hub)
    {
        var source = await QueueDeckAsync();
        var saved = new DeckDto("private", "Private name", source.LegendCardNo, source.ChampionCardNo,
            source.Battlefields, source.RuneDeck, source.MainDeck, [], source.AdditionalLegendCardNos);
        Assert.True((await hub.SaveDecks([saved])).Accepted);
        return saved;
    }

    private static async Task<DeckPlazaPageDto> PlazaPage(IDeckPlazaStore plaza, string sort, string[]? legends = null,
        string? limit = null, string? cursor = null, string? author = null) =>
        Value<DeckPlazaPageDto>(await DeckPlazaEndpoints.ListAsync(sort, legends ?? [], limit, cursor, plaza, default, author));

    private static T Value<T>(IResult result) => Assert.IsType<T>(Assert.IsAssignableFrom<IValueHttpResult>(result).Value);
}
