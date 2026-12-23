using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Riftbound.Api;
using Riftbound.Contracts;
using Riftbound.Engine;
using Riftbound.Persistence;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed class MatchHistoryEndpointTests
{
    [Fact]
    public async Task HistoryDoesNotHoldLiveCommandLocksButRenameWaitsForBothHandles()
    {
        var operations = new AccountOperations();
        using var reading = operations.TryBeginHistory("Zara");
        Assert.NotNull(reading);
        var rename = operations.BeginRenameAsync("alice", "zara", default).AsTask();
        Assert.False(rename.IsCompleted);
        using (var live = operations.TryBegin("alice", "zara"))
            Assert.NotNull(live);
        reading.Dispose();
        using (await rename.WaitAsync(TimeSpan.FromSeconds(5)))
        {
            Assert.Null(operations.TryBeginHistory("alice"));
            Assert.Null(operations.TryBeginHistory("zara"));
        }
        using var after = operations.TryBeginHistory("alice");
        Assert.NotNull(after);
    }

    [Fact]
    public async Task AuthenticatedHistorySeeksPastTiesAndKeepsTheOldListUnchanged()
    {
        await using var app = await Start();
        var store = app.Services.GetRequiredService<IMatchResultStore>();
        var time = DateTimeOffset.Parse("2026-12-21T00:00:00.987654Z");
        for (var i = 1; i <= 26; i++)
        {
            var won = i % 2 == 0;
            var score = i <= 4 ? 8 : 2;
            await store.RecordMatchResultAsync(new MatchResultRecord($"game-{i:D2}",
                [new("小雨", "P1", won ? score : 1, won, "L1"), new("bob", "P2", won ? 1 : score, !won, "L2")],
                won ? "小雨" : "bob", time, i <= 4 ? MatchModes.Ranked : MatchModes.Sealed)
                { BestOf = i <= 4 ? 1 : 3, Settings = i <= 4 ? null : new(BestOf: 3, Format: MatchFormats.Sealed, SetCode: "OGN") }, default);
        }
        Assert.True(await store.VoidMatchAsync("game-02", "void", "admin", default));
        using var owner = await Login(app, "小雨");
        using var visitor = await Login(app, "Bob");
        const string history = "/players/小雨/history";
        var first = await Page(owner, history + "?cursor=&mode=&result=");
        Assert.Equal(26, first.Total);
        Assert.Equal(20, first.Items.Count);
        Assert.NotNull(first.NextCursor);
        Assert.Equal("game-26", first.Items[0].RoomId);
        Assert.Equal(("bob", "L1", "L2"), (first.Items[0].Opponent, first.Items[0].MyLegendCardNo,
            first.Items[0].OpponentLegendCardNo));
        Assert.Equal(2, first.Items[0].MyGameWins);
        Assert.Equal(1, first.Items[0].OpponentGameWins);
        Assert.Equal(new InviteOptionsDto(BestOf: 3, Format: MatchFormats.Sealed, SetCode: "OGN"), first.Items[0].Settings);
        // A newly completed match must not shift a previously issued cursor.
        await store.RecordMatchResultAsync(new("new", [new("小雨", "P1", 8, true), new("bob", "P2", 1, false)],
            "小雨", time.AddMinutes(1), MatchModes.Quick), default);
        var second = await Page(owner, history + "?cursor=" + first.NextCursor);
        Assert.Equal(27, second.Total);
        Assert.Null(second.NextCursor);
        Assert.Equal(Enumerable.Range(1, 26).Reverse().Select(i => $"game-{i:D2}"),
            first.Items.Concat(second.Items).Select(m => m.RoomId));
        Assert.All(first.Items.Concat(second.Items), item => Assert.False(item.ReplayAvailable));
        Assert.True(second.Items.Single(item => item.RoomId == "game-02").Voided);
        var other = await Page(visitor, history + "?limit=50");
        Assert.Equal(27, other.Items.Count);
        Assert.All(other.Items, item => Assert.False(item.ReplayAvailable));
        Assert.All(other.Items, item => Assert.Null(item.Settings));
        var wins = await Page(visitor, history + "?mode=ranked&result=win");
        Assert.Equal(1, wins.Total);
        Assert.Equal("game-04", Assert.Single(wins.Items).RoomId);
        var losses = await Page(owner, history + "?mode=ranked&result=loss&limit=1");
        Assert.Equal(2, losses.Total);
        Assert.Equal("game-03", Assert.Single(losses.Items).RoomId);
        var lastLoss = await Page(owner, history + "?mode=ranked&result=loss&limit=1&cursor=" + losses.NextCursor);
        Assert.Equal(2, lastLoss.Total);
        Assert.Equal("game-01", Assert.Single(lastLoss.Items).RoomId);
        Assert.Null(lastLoss.NextCursor);
        var empty = await Page(owner, history + "?mode=draft");
        Assert.Equal(0, empty.Total);
        Assert.Empty(empty.Items);
        Assert.Null(empty.NextCursor);

        using var guest = new HttpClient { BaseAddress = owner.BaseAddress };
        var old = await guest.GetFromJsonAsync<JsonElement>("/players/小雨/matches?limit=50");
        Assert.Equal(20, old.GetArrayLength());
        Assert.All(old.EnumerateArray(), row => Assert.False(row.TryGetProperty("replayAvailable", out _) || row.TryGetProperty("settings", out _)));
    }

    [Fact]
    public async Task HistoryAndReplayRequireLoginAndRejectInvalidRangesAndViewerSelection()
    {
        await using var app = await Start();
        using var player = await Login(app, "alice");
        using var guest = new HttpClient { BaseAddress = player.BaseAddress };
        const string history = "/players/alice/history";
        const string directory = "/matches/room/replay";
        const string frames = directory + "/games/1/frames";
        foreach (var url in new[] { history, directory, frames })
            await Error(guest, url, HttpStatusCode.Unauthorized, ErrorCodes.AuthenticationRequired);
        foreach (var query in new[] { "limit=0", "limit=51", "limit=abc", "cursor=bad", "mode=unknown", "result=draw" })
            await Error(player, history + "?" + query, HttpStatusCode.BadRequest, ErrorCodes.InvalidPayload);
        foreach (var url in new[] { frames, frames + "?replayId=v&from=-1", frames + "?replayId=v&limit=9",
            directory + "/games/0/frames?replayId=v", frames + "?replayId=v&view=public", directory + "?playerId=bob" })
            await Error(player, url, HttpStatusCode.BadRequest, ErrorCodes.InvalidPayload);
        // The memory store has results but no replay journal.
        await Error(player, directory, HttpStatusCode.Conflict, "REPLAY_UNAVAILABLE");
        await Error(player, frames + "?replayId=v", HttpStatusCode.Conflict, "REPLAY_UNAVAILABLE");
    }

    private static async Task<WebApplication> Start()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
        builder.Services.AddRiftboundPersistence(new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build());
        builder.Services.AddSingleton<TimeProvider>(TimeProvider.System);
        builder.Services.AddSingleton<AccountOperations>();
        builder.Services.AddSingleton<IPlayerIdentityStore, InMemoryPlayerIdentityStore>();
        builder.Services.AddSingleton<PlayerIdentityService>();
        builder.Services.AddSingleton<MatchHistoryEndpoints>();
        var app = builder.Build();
        app.Services.GetRequiredService<MatchHistoryEndpoints>().Map(app);
        app.MapPlayerProfileEndpoints();
        await app.StartAsync();
        return app;
    }

    private static async Task<HttpClient> Login(WebApplication app, string handle)
    {
        var key = Guid.NewGuid().ToString("N");
        var identity = app.Services.GetRequiredService<PlayerIdentityService>();
        Assert.True((await identity.RegisterAsync(handle, key, default)).Authenticated);
        var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        client.DefaultRequestHeaders.Authorization = new("Bearer", key);
        client.DefaultRequestHeaders.Add("X-Player-Handle", Uri.EscapeDataString(handle));
        return client;
    }

    private static async Task<PlayerHistoryDto> Page(HttpClient client, string path)
    {
        using var response = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl is { Private: true, NoStore: true });
        return (await response.Content.ReadFromJsonAsync<PlayerHistoryDto>())!;
    }

    private static async Task Error(HttpClient client, string path, HttpStatusCode status, string code)
    {
        using var response = await client.GetAsync(path);
        Assert.Equal(status, response.StatusCode);
        Assert.True(response.Headers.CacheControl is { Private: true, NoStore: true });
        Assert.Equal(code, (await response.Content.ReadFromJsonAsync<ErrorDto>())!.Code);
    }
}
