using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Riftbound.Api;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed class PlayerDisplayNameTests
{
    [Fact]
    public async Task ProfileAndBatchShareRegisteredOwnersDisplayNameOverHttp()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
        var results = new InMemoryMatchResultStore();
        builder.Services.AddSingleton<IMatchResultStore>(results);
        builder.Services.AddSingleton<ILadderStore>(results);
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<AccountOperations>();
        builder.Services.AddSingleton<IPlayerIdentityStore, InMemoryPlayerIdentityStore>();
        builder.Services.AddSingleton<PlayerIdentityService>();
        await using var app = builder.Build();
        app.MapPlayerProfileEndpoints();
        await app.StartAsync();

        var identity = app.Services.GetRequiredService<PlayerIdentityService>();
        var key = Guid.NewGuid().ToString("N");
        Assert.True((await identity.RegisterAsync("Alice", key, default)).Authenticated);
        Assert.True((await identity.RegisterAsync("Bob", Guid.NewGuid().ToString("N"), default)).Authenticated);
        Assert.True((await identity.AuthenticateAsync("practice", key, default)).Authenticated);

        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        Task<HttpResponseMessage> Set(string handle, string? name) =>
            client.PutAsJsonAsync($"/players/{handle}/display-name", new SetDisplayNameDto(name));
        Assert.Equal("alice", (await client.GetFromJsonAsync<PlayerProfileDto>("/players/ALICE"))!.DisplayName);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Set("alice", "小雨")).StatusCode);
        client.DefaultRequestHeaders.Authorization = new("Bearer", key);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Set("bob", "小雨")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Set("practice", "小雨")).StatusCode);

        var name = new string('雨', 14) + "𠮷e\u0301";
        var saved = await Set("Alice", $"  {name}　");
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.Equal(new PlayerNameDto("alice", name), await saved.Content.ReadFromJsonAsync<PlayerNameDto>());
        foreach (var invalid in new[] { null, "　 ", name + "字", "雨\n", "\r雨", "雨\t雨", "雨\u2028", "\u2029雨" })
        {
            var rejected = await Set("alice", invalid);
            Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
            Assert.Equal(ErrorCodes.InvalidPayload, (await rejected.Content.ReadFromJsonAsync<ErrorDto>())!.Code);
        }
        var collision = await Set("alice", " BoB ");
        Assert.Equal(HttpStatusCode.Conflict, collision.StatusCode);
        Assert.Equal(ErrorCodes.DisplayNameTaken, (await collision.Content.ReadFromJsonAsync<ErrorDto>())!.Code);
        Assert.Equal(name, (await client.GetFromJsonAsync<PlayerProfileDto>("/players/alice"))!.DisplayName);
        Assert.Equal(HttpStatusCode.OK, (await Set("alice", "雪")).StatusCode);

        using var reader = new HttpClient { BaseAddress = client.BaseAddress };
        var query = "/player-names?handles=ALICE&handles=bob&handles=%20alice%20&handles=x%2Cy"
            + string.Concat(Enumerable.Range(1, 97).Select(i => $"&handles=p{i}"));
        var names = await reader.GetFromJsonAsync<PlayerNameDto[]>(query);
        Assert.Equal(100, names!.Length);
        Assert.Equal(new PlayerNameDto("alice", "雪"), names[0]);
        Assert.Equal(new PlayerNameDto("bob", "bob"), names[1]);
        Assert.Equal(new PlayerNameDto("x,y", "x,y"), names[2]);
        var tooMany = await reader.GetAsync(query + "&handles=extra");
        Assert.Equal(HttpStatusCode.BadRequest, tooMany.StatusCode);
        Assert.Equal(ErrorCodes.InvalidPayload, (await tooMany.Content.ReadFromJsonAsync<ErrorDto>())!.Code);
    }

    [Fact]
    public async Task LadderShowsCurrentNamesForRankedEntriesAndMeOnOrOffThePage()
    {
        var clock = new LadderTests.TestClock(DateTimeOffset.Parse("2026-12-11T00:00:00Z"));
        var ladder = new InMemoryMatchResultStore();
        var identities = new InMemoryPlayerIdentityStore();
        var hash = PlayerKeyHasher.Hash(Guid.NewGuid().ToString("N"));
        foreach (var handle in new[] { "alice", "bob" })
            Assert.Equal(PlayerIdentityStatus.Registered, await identities.RegisterAsync(handle, hash, default));
        await ladder.RecordFinalMatchResultAsync(new("ranked-names",
            [new("alice", "P1", 8, true), new("bob", "P2", 4, false)], "alice", clock.GetUtcNow(), MatchModes.Ranked), default);
        Assert.Equal(PlayerIdentityStatus.Verified, await identities.SetDisplayNameAsync("bob", hash, "小雨", default));
        var page = await PlayerProfileEndpoints.GetLadderAsync(1, "Bob", ladder, clock, identities, default);
        Assert.Equal("alice", Assert.Single(page.Entries).DisplayName);
        Assert.Equal(("bob", "小雨", 2), (page.Me!.PlayerId, page.Me.DisplayName, page.Me.Rank));

        Assert.Equal(PlayerIdentityStatus.Verified, await identities.SetDisplayNameAsync("bob", hash, "晴天", default));
        var full = await PlayerProfileEndpoints.GetLadderAsync(2, "Bob", ladder, clock, identities, default);
        Assert.Equal("晴天", full.Entries[1].DisplayName);
        Assert.Equal(full.Entries[1], full.Me);
        Assert.Null((await PlayerProfileEndpoints.GetLadderAsync(null, null, ladder, clock, identities, default)).Me);
    }

    [Fact]
    public async Task DisplayNamesAndHandlesShareOneNamespaceAcrossClaimsAndAdminRenames()
    {
        var store = new InMemoryPlayerIdentityStore();
        var service = new PlayerIdentityService(store);
        var key = Guid.NewGuid().ToString("N");
        var hash = PlayerKeyHasher.Hash(key);
        Assert.True((await service.RegisterAsync("alice", key, default)).Authenticated);
        Assert.True((await service.RegisterAsync("bob", key, default)).Authenticated);
        Assert.Equal(PlayerIdentityStatus.Verified, await store.SetDisplayNameAsync("alice", hash, "Rain", default));
        Assert.Equal(PlayerIdentityStatus.HandleClaimed, await store.SetDisplayNameAsync("bob", hash, "RAIN", default));
        Assert.Equal(PlayerIdentityStatus.HandleClaimed, (await service.RegisterAsync("Rain", key, default)).Status);
        Assert.Equal(PlayerIdentityStatus.HandleClaimed, (await service.AuthenticateAsync("RAIN", key, default)).Status);
        Assert.Equal(PlayerIdentityStatus.HandleClaimed, await store.RenameAsync("bob", "rain", default));
        Assert.Equal(PlayerIdentityStatus.Verified, await store.RenameAsync("alice", "carol", default));
        Assert.Equal("Rain", (await store.GetDisplayNamesAsync(["carol"], default))["carol"]);
        Assert.Equal(PlayerIdentityStatus.Verified, await store.SetDisplayNameAsync("carol", hash, "RAIN", default));
        Assert.Equal(PlayerIdentityStatus.Verified, await store.SetDisplayNameAsync("carol", hash, "Carol", default));
        Assert.True((await service.RegisterAsync("rain", key, default)).Authenticated);
        Assert.True((await service.SignInAsync("carol", key, default)).Authenticated);
    }

    [Fact]
    public async Task DisplayNameAndPrivacyChangesPreserveEachOther()
    {
        var store = new InMemoryPlayerIdentityStore();
        var key = PlayerKeyHasher.Hash(Guid.NewGuid().ToString("N"));
        Assert.Equal(PlayerIdentityStatus.Registered, await store.RegisterAsync("alice", key, default));
        await store.UpdatePrivacyAsync("alice", new(ShowInOnlineList: false), default);
        Assert.Equal(PlayerIdentityStatus.Verified, await store.SetDisplayNameAsync("alice", key, "小雨", default));
        Assert.False((await store.ReadPrivacyAsync(["alice"], default))["alice"].ShowInOnlineList);
        await store.UpdatePrivacyAsync("alice", new(InvitesFrom: InvitePolicies.Friends), default);
        Assert.Equal("小雨", (await store.GetDisplayNamesAsync(["alice"], default))["alice"]);
    }

    [Fact]
    public async Task ConcurrentRegistrationAndDisplayNameHaveOneWinner()
    {
        var store = new InMemoryPlayerIdentityStore();
        var service = new PlayerIdentityService(store);
        var key = Guid.NewGuid().ToString("N");
        Assert.True((await service.RegisterAsync("alice", key, default)).Authenticated);
        var results = await Task.WhenAll(
            Task.Run(async () => await store.SetDisplayNameAsync("alice", PlayerKeyHasher.Hash(key), "Rain", default)),
            Task.Run(async () => (await service.RegisterAsync("RAIN", key, default)).Status));
        Assert.Single(results, r => r == PlayerIdentityStatus.HandleClaimed);
        Assert.Single(results, r => r is PlayerIdentityStatus.Registered or PlayerIdentityStatus.Verified);
    }
}
