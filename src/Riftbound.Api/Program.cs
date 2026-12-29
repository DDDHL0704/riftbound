using Riftbound.Api.Hubs;
using Riftbound.Api;
using Riftbound.CardCatalog;
using Riftbound.Engine;
using Riftbound.Persistence;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Options;
using System.Text.Json;
using System.Text.Json.Serialization;
using StackExchange.Redis;

var builder = WebApplication.CreateBuilder(args);

var useJsonConsoleLogging = builder.Configuration.GetValue("Riftbound:Logging:JsonConsole", !builder.Environment.IsDevelopment());
builder.Logging.ClearProviders();
if (useJsonConsoleLogging)
{
    builder.Logging.AddJsonConsole(options =>
    {
        options.JsonWriterOptions = new JsonWriterOptions { Indented = false };
    });
}
else
{
    builder.Logging.AddSimpleConsole(options =>
    {
        options.SingleLine = true;
        options.TimestampFormat = "HH:mm:ss ";
    });
}

builder.Logging.Configure(options =>
{
    options.ActivityTrackingOptions =
        ActivityTrackingOptions.TraceId
        | ActivityTrackingOptions.SpanId
        | ActivityTrackingOptions.ParentId;
});

var devUiOrigins = RiftboundOperationalStatus.ResolveDevUiOrigins(builder.Configuration);

builder.Services.AddCors(options =>
{
    options.AddPolicy("DevUi", policy =>
    {
        DevUiCorsPolicy.Apply(policy, devUiOrigins, builder.Environment.IsDevelopment());
    });
});

WebClientFiles.AddCompression(builder.Services);
var signalR = builder.Services.AddSignalR();
var antiCheatRateLimitSettings = AntiCheatRateLimitSettings.From(builder.Configuration);
builder.Services.AddSingleton(antiCheatRateLimitSettings);
builder.Services.AddSingleton<InMemoryAntiCheatRateLimiter>();
builder.Services.AddHostedService<AntiCheatRateLimitCleanupService>();
builder.Services.AddHostedService(services => new MatchWarmupService(
    services.GetRequiredService<IHostApplicationLifetime>(),
    services.GetRequiredService<ILogger<MatchWarmupService>>(), OfficialCardCatalog.LoadRuntimeAsync));
builder.Services.AddRateLimiter(options => AntiCheatHttpRateLimiting.Configure(
    options, antiCheatRateLimitSettings, TimeProvider.System));
signalR.AddHubOptions<GameHub>(options => options.AddFilter<AntiCheatHubFilter>());
var redisBackplaneConnectionString = RiftboundOperationalStatus.ResolveRedisBackplaneConnectionString(builder.Configuration);
var redisBackplaneEnabled = !string.IsNullOrWhiteSpace(redisBackplaneConnectionString);
if (!string.IsNullOrWhiteSpace(redisBackplaneConnectionString))
{
    var channelPrefix = RiftboundOperationalStatus.ResolveRedisChannelPrefix(builder.Configuration);
    signalR.AddStackExchangeRedis(redisBackplaneConnectionString, options =>
    {
        options.Configuration.ChannelPrefix = RedisChannel.Literal(channelPrefix);
    });
}

signalR.AddJsonProtocol(options =>
{
    options.PayloadSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
    options.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter());
    PromptWireProjection.Configure(options.PayloadSerializerOptions);
});
// A Redis group broadcast encodes every enabled protocol for the backplane.
var messagePackEnabled = builder.Configuration.GetValue("Riftbound:SignalR:EnableMessagePack", !redisBackplaneEnabled);
if (messagePackEnabled)
{
    signalR.AddMessagePackProtocol();
    builder.Services.AddOptions<MessagePackHubProtocolOptions>()
        .Configure<IOptions<JsonHubProtocolOptions>>((options, json) =>
            options.SerializerOptions = GameMessagePackResolver.Configure(
                options.SerializerOptions, json.Value.PayloadSerializerOptions));
}
builder.Services.AddRiftboundPersistence(builder.Configuration);
builder.Services.TryAddSingleton<IPlayerIdentityStore, InMemoryPlayerIdentityStore>();
builder.Services.AddSingleton<PlayerIdentityService>();
builder.Services.AddSingleton<PlayerConnections>();
builder.Services.AddSingleton<LobbyChat>();
builder.Services.AddSingleton<DirectMessageChat>();
builder.Services.AddSingleton<SocialLobby>();
builder.Services.AddSingleton<SpectatorSubscriptions>();
builder.Services.AddSingleton<RecheckFriendSpectators>(services =>
    services.GetRequiredService<SpectatorSubscriptions>().RecheckFriendSpectatorsAsync);
builder.Services.AddSingleton<PlayerPrivacyEndpoints>();
builder.Services.AddSingleton<MatchHistoryEndpoints>();
builder.Services.AddSingleton<LobbyActivity>();
builder.Services.AddHostedService<InviteExpiryService>();
builder.Services.AddSingleton<IRuleEngine, CoreRuleEngine>();
builder.Services.TryAddSingleton<TimeProvider>(TimeProvider.System);
builder.Services.AddSingleton<TournamentRoomService>();
builder.Services.AddSingleton(services => new MatchTournamentAdjudicationService(
    services.GetRequiredService<IMatchResultStore>(),
    services.GetRequiredService<TimeProvider>(),
    result => GameHub.PublishRankedResultAsync(services.GetRequiredService<IHubContext<GameHub, IGameClient>>().Clients,
        services.GetRequiredService<ILogger<MatchTournamentAdjudicationService>>(), result)));
builder.Services.AddSingleton<TournamentService>(services => new(
    services.GetRequiredService<ITournamentStore>(),
    services.GetRequiredService<IPlayerIdentityStore>(),
    services.GetRequiredService<IAccountDeckStore>(),
    services.GetRequiredService<TimeProvider>()));
builder.Services.AddSingleton<TournamentHubService>();
builder.Services.AddHostedService<TournamentDeadlineService>();
builder.Services.AddSingleton<IMatchSessionRegistry>(services => new InMemoryMatchSessionRegistry(
    services.GetRequiredService<IRuleEngine>(),
    services.GetRequiredService<IMatchJournal>(),
    services.GetRequiredService<IMatchRecoveryStore>(),
    services.GetRequiredService<IMatchPlayerStore>(),
    new MatchSessionOptions(AllowLegacyReadyWithoutDeck: false,
        DeckFormat: OfficialDeckFormat.ChinaStandard20260724),
    (roomId, eventSequence, reason) => services.GetRequiredService<ILogger<InMemoryMatchSessionRegistry>>()
        .LogWarning("Match recovery failed for room {RoomId} at event {EventSequence}. {Reason}",
            roomId, eventSequence, reason),
    services.GetRequiredService<TimeProvider>(),
    () => CanCreateRoom(services),
    services.GetRequiredService<IMatchResultStore>(),
    services.GetRequiredService<PlayerConnections>().IsRoomInUse,
    TimeSpan.FromMinutes(Math.Max(0,
        builder.Configuration.GetValue<int?>("Riftbound:Rooms:FinishedSessionRetentionMinutes") ?? 10))));
if (!string.IsNullOrWhiteSpace(builder.Configuration.GetConnectionString("Riftbound")))
    builder.Services.AddHostedService<FinishedSessionEvictionService>();
builder.Services.AddSingleton<IMatchmakingQueue>(services => new InMemoryMatchmakingQueue(
    services.GetRequiredService<IMatchSessionRegistry>(), RoomCodeGenerator.NewRoomId,
    () => CanCreateRoom(services), services.GetRequiredService<PlayerConnections>(),
    services.GetRequiredService<ITournamentStore>()));
builder.Services.AddHostedService<QuickMatchmakingService>();
builder.Services.AddSingleton<RankedMatchmakingQueue>(services => new RankedMatchmakingQueue(
    services.GetRequiredService<IMatchSessionRegistry>(), services.GetRequiredService<ILadderStore>(),
    services.GetRequiredService<TimeProvider>(),
    canCreateSession: () => CanCreateRoom(services),
    playerConnections: services.GetRequiredService<PlayerConnections>(),
    tournaments: services.GetRequiredService<ITournamentStore>()));
builder.Services.AddHostedService<RankedMatchmakingService>();
builder.Services.AddSingleton(services =>
{
    var settings = builder.Configuration.GetSection("Riftbound:AntiCheat");
    return new RankedMatchClock(
        services.GetRequiredService<IMatchSessionRegistry>(),
        services.GetRequiredService<PlayerConnections>(),
        services.GetRequiredService<TimeProvider>(),
        new RankedClockLimits(
            TimeSpan.FromSeconds(Math.Max(1, settings.GetValue("RankedTotalSeconds", 1800))),
            TimeSpan.FromSeconds(Math.Max(1, settings.GetValue("RankedIdleSeconds", 180))),
            TimeSpan.FromSeconds(Math.Max(1, settings.GetValue("RankedDisconnectSeconds", 120)))),
        services.GetRequiredService<MatchTournamentAdjudicationService>(),
        services.GetRequiredService<IHubContext<GameHub, IGameClient>>().Clients,
        services.GetRequiredService<ILogger<RankedMatchClock>>(),
        services.GetRequiredService<SocialLobby>(),
        services.GetRequiredService<IPublicMatchDirectory>(),
        services.GetService<IDevelopmentMatchStore>(),
        services.GetRequiredService<SpectatorSubscriptions>());
});
builder.Services.AddHostedService(services => services.GetRequiredService<RankedMatchClock>());
builder.Services.AddSingleton<IPublicMatchDirectory>(services => new InMemoryPublicMatchDirectory(
    () => DateTimeOffset.UtcNow, services.GetRequiredService<PlayerConnections>()));
builder.Services.AddSingleton<AccountOperations>(services => services.GetRequiredService<IMatchSessionRegistry>().AccountOperations);

MatchResumeConfiguration.AddCleanupServices(builder.Services,
    MatchResumeConfiguration.IsEnabled(builder.Configuration, builder.Environment), builder.Environment.IsDevelopment());

var app = builder.Build();
app.Logger.LogInformation("SignalR transport initialized. MessagePackEnabled={MessagePackEnabled} RedisBackplaneEnabled={RedisBackplaneEnabled}",
    messagePackEnabled, redisBackplaneEnabled);

var devUiDistPath = Path.GetFullPath(Path.Combine(app.Environment.ContentRootPath, "../Riftbound.DevUi/dist"));
var devUiDistProvider = Directory.Exists(devUiDistPath)
    ? new PhysicalFileProvider(devUiDistPath)
    : null;

app.UseResponseCompression();
app.UseCors("DevUi");
app.UseRateLimiter();
if (devUiDistProvider is not null)
{
    app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = devUiDistProvider });
    app.UseStaticFiles(new StaticFileOptions { FileProvider = devUiDistProvider });
}

WebClientFiles.Use(app);

app.MapGet("/health", (IConfiguration configuration, IHostEnvironment environment, IMatchSessionRegistry sessions) => Results.Ok(
    RiftboundOperationalStatus.Build(configuration, environment, sessions.ActiveCount)));

app.MapGet("/metrics", (IConfiguration configuration, IHostEnvironment environment, IMatchSessionRegistry sessions) =>
{
    var status = RiftboundOperationalStatus.Build(configuration, environment, sessions.ActiveCount);
    return status.MetricsEnabled
        ? Results.Text(
            RiftboundOperationalStatus.ToPrometheus(status),
            "text/plain; version=0.0.4; charset=utf-8")
        : Results.NotFound();
});

app.MapGet("/catalog/summary", async (CancellationToken cancellationToken) =>
{
    var catalog = await OfficialCardCatalog.LoadRuntimeAsync(cancellationToken);
    var units = FunctionalUnitBuilder.Build(catalog.Cards);
    var summary = FunctionalUnitBuilder.Summarize(units);
    var schema = OfficialCardSchemaValidator.Validate(catalog);
    var specs = BehaviorSpecCatalogBuilder.Build(catalog.Cards, units, ImplementedBehaviors(catalog.Cards));
    var behaviorReport = BehaviorSpecCatalogBuilder.BuildReport(specs);
    var keywordCoverage = KeywordCoverageReporter.Build(specs);
    return Results.Ok(new
    {
        catalog.Source,
        catalog.FetchedAt,
        catalog.Total,
        loadedCards = catalog.Cards.Count,
        summary.FunctionalUnits,
        summary.DuplicateGroups,
        summary.DuplicateEntries,
        summary.SavedLogicImplementations,
        schemaValid = schema.IsValid,
        schemaViolationCount = schema.Violations.Count,
        behaviorStatusCounts = behaviorReport.StatusCounts,
        behaviorConformanceTierCounts = behaviorReport.ConformanceTierCounts,
        keywordCoverage
    });
});

app.MapGet("/catalog/p3-status", async (CancellationToken cancellationToken) =>
{
    var catalog = await OfficialCardCatalog.LoadRuntimeAsync(cancellationToken);
    var units = FunctionalUnitBuilder.Build(catalog.Cards);
    var summary = FunctionalUnitBuilder.Summarize(units);
    var schema = OfficialCardSchemaValidator.Validate(catalog);
    var stability = FunctionalUnitReporter.Build(units);
    var specs = BehaviorSpecCatalogBuilder.Build(catalog.Cards, units, ImplementedBehaviors(catalog.Cards));
    var behaviorReport = BehaviorSpecCatalogBuilder.BuildReport(specs);
    var keywordCoverage = KeywordCoverageReporter.Build(specs);

    return Results.Ok(new
    {
        officialEntries = catalog.Cards.Count,
        catalog.Total,
        schemaValid = schema.IsValid,
        schemaViolationCount = schema.Violations.Count,
        summary.FunctionalUnits,
        stability.IdsAreUnique,
        behaviorReport.BehaviorSpecs,
        behaviorReport.StatusCounts,
        behaviorReport.ConformanceTierCounts,
        behaviorReport.MissingReasonCardNos,
        keywordCoverage
    });
});

app.MapGet("/catalog/behavior-specs", async (string? cardNo, CancellationToken cancellationToken) =>
{
    var catalog = await OfficialCardCatalog.LoadRuntimeAsync(cancellationToken);
    var units = FunctionalUnitBuilder.Build(catalog.Cards);
    var specs = BehaviorSpecCatalogBuilder.Build(catalog.Cards, units, ImplementedBehaviors(catalog.Cards));
    if (string.IsNullOrWhiteSpace(cardNo))
    {
        return Results.Ok(specs);
    }

    var spec = specs.FirstOrDefault(candidate => string.Equals(candidate.CardNo, cardNo.Trim(), StringComparison.Ordinal));
    return spec is null
        ? Results.NotFound(new { cardNo, message = "找不到该卡牌的行为规格。" })
        : Results.Ok(spec);
});

app.MapGet("/catalog/keyword-coverage", async (CancellationToken cancellationToken) =>
{
    var catalog = await OfficialCardCatalog.LoadRuntimeAsync(cancellationToken);
    var units = FunctionalUnitBuilder.Build(catalog.Cards);
    var specs = BehaviorSpecCatalogBuilder.Build(catalog.Cards, units, ImplementedBehaviors(catalog.Cards));
    return Results.Ok(KeywordCoverageReporter.Build(specs));
});

app.MapGet("/sealed/sets", () => Results.Ok(SealedEndpoints.ListSets()));

app.MapGet("/decks/preconstructed", async (CancellationToken cancellationToken) =>
{
    var catalog = await OfficialCardCatalog.LoadRuntimeAsync(cancellationToken);
    var decks = PreconstructedDeckCatalog.Build(catalog, OfficialDeckFormat.ChinaStandard20260724).Select(deck => new
    {
        deck.Id,
        deck.Name,
        deck.Description,
        legendCardNo = deck.Decklist.LegendCardNo,
        championCardNo = deck.Decklist.ChampionCardNo,
        mainDeck = deck.Decklist.MainDeck,
        runeDeck = deck.Decklist.RuneDeck,
        battlefields = deck.Decklist.Battlefields
    });
    return Results.Ok(decks);
});

app.MapGet("/matches", async (IPublicMatchDirectory publicMatches, CancellationToken cancellationToken) =>
{
    return Results.Ok(await publicMatches.ListOpenAsync(cancellationToken));
});

app.MapDevelopmentMatchEndpoints();

app.MapPlayerProfileEndpoints();
app.Services.GetRequiredService<MatchHistoryEndpoints>().Map(app);
var privacy = app.Services.GetRequiredService<PlayerPrivacyEndpoints>();
app.MapGet("/players/{handle}/privacy", privacy.GetAsync);
app.MapPut("/players/{handle}/privacy", privacy.PutAsync);
app.MapGet("/lobby/summary", HomeEndpoints.GetSummaryAsync);
app.MapGet("/lobby/stats", (LobbyActivity lobby, CancellationToken ct) => lobby.GetStatsAsync(ct));
app.MapGet("/lobby/matches", (LobbyActivity lobby, CancellationToken ct) => lobby.GetMatchesAsync(ct));
app.MapGet("/stats/legends", HomeEndpoints.GetLegendsAsync);
app.MapGet("/stats/legend-matches", HomeEndpoints.GetLegendMatchesAsync);
app.MapGet("/announcements", HomeEndpoints.GetAnnouncementsAsync);
app.MapGet("/decks/plaza", DeckPlazaEndpoints.ListAsync);
app.MapGet("/decks/plaza/{id}", DeckPlazaEndpoints.GetAsync);

app.MapGet("/ladder", PlayerProfileEndpoints.GetLadderAsync);
app.MapGet("/leaderboard", PlayerProfileEndpoints.GetLeaderboardAsync);

// Group sends do not identify the stalled socket. Close it at the transport before the queue expires.
app.MapHub<GameHub>("/hubs/game", options => options.TransportSendTimeout = TimeSpan.FromSeconds(3));
if (devUiDistProvider is not null)
{
    app.MapFallback(async context =>
    {
        context.Response.ContentType = "text/html; charset=utf-8";
        await context.Response.SendFileAsync(Path.Combine(devUiDistPath, "index.html"));
    });
}
else
{
    WebClientFiles.MapFallback(app);
}

app.Run();

static IReadOnlyList<ImplementedCardBehavior> ImplementedBehaviors(IReadOnlyList<OfficialCard> cards)
{
    var playCardBehaviors = CardBehaviorRegistry.GetAll()
        .Select(definition => new ImplementedCardBehavior(
            definition.CardNo,
            definition.EffectKind,
            definition.DisplayName,
            CardBehaviorRegistry.TriggerEffectKinds(definition)))
        .ToArray();

    return OfficialRuleDomainBehaviorCatalog.MergeWithNonPlayCardDomains(cards, playCardBehaviors);
}

static bool CanCreateRoom(IServiceProvider services)
{
    var maximum = services.GetRequiredService<IConfiguration>().GetValue<int>("Riftbound:Rooms:MaxActive");
    return maximum <= 0 || services.GetRequiredService<IMatchSessionRegistry>().ActiveCount < maximum;
}
