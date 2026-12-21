using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Riftbound.Engine;

namespace Riftbound.Persistence;

public static class PersistenceServiceCollectionExtensions
{
    public static IServiceCollection AddRiftboundPersistence(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("Riftbound");
        services.AddSingleton<TournamentService>();
        services.AddSingleton<MatchReplayReader>();
        services.AddSingleton<IPlayerHistoryStore>(provider =>
            (IPlayerHistoryStore)provider.GetRequiredService<IMatchResultStore>());
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            services.AddSingleton<IAdminAuditStore, InMemoryAdminAuditStore>();
            services.AddSingleton<IMatchJournal>(NoopMatchJournal.Instance);
            services.AddSingleton<IMatchRecoveryStore>(NoopMatchRecoveryStore.Instance);
            services.AddSingleton<IMatchPlayerStore>(NoopMatchPlayerStore.Instance);
            services.AddSingleton<IMatchResultStore, InMemoryMatchResultStore>();
            services.AddSingleton<ILadderStore>(provider =>
                (InMemoryMatchResultStore)provider.GetRequiredService<IMatchResultStore>());
            services.AddSingleton<ILegendStatsStore>(provider =>
                (InMemoryMatchResultStore)provider.GetRequiredService<IMatchResultStore>());
            services.AddSingleton<IDeckPlazaStore>(provider =>
                (InMemoryMatchResultStore)provider.GetRequiredService<IMatchResultStore>());
            services.AddSingleton<IAnnouncementStore, InMemoryAnnouncementStore>();
            services.AddSingleton<IIssueReportStore, InMemoryIssueReportStore>();
            services.AddSingleton<ISocialStore, InMemorySocialStore>();
            services.AddSingleton<IAccountDeckStore, InMemoryAccountDeckStore>();
            services.AddSingleton<ITournamentStore, InMemoryTournamentStore>();
            return services;
        }

        services.AddSingleton(_ => NpgsqlDataSource.Create(connectionString));
        services.AddSingleton<IMatchJournal, PostgresMatchJournal>();
        services.AddSingleton<IAdminAuditStore, PostgresAdminAuditStore>();
        services.AddSingleton<IMatchRecoveryStore, PostgresMatchRecoveryStore>();
        services.AddSingleton<IMatchPlayerStore, PostgresMatchPlayerStore>();
        services.AddSingleton<IMatchResultStore, PostgresMatchResultStore>();
        services.AddSingleton<ILadderStore>(provider =>
            (PostgresMatchResultStore)provider.GetRequiredService<IMatchResultStore>());
        services.AddSingleton<ILegendStatsStore>(provider =>
            (PostgresMatchResultStore)provider.GetRequiredService<IMatchResultStore>());
        services.AddSingleton<IDeckPlazaStore>(provider =>
            (PostgresMatchResultStore)provider.GetRequiredService<IMatchResultStore>());
        services.AddSingleton<IAnnouncementStore, PostgresAnnouncementStore>();
        services.AddSingleton<IIssueReportStore, PostgresIssueReportStore>();
        services.AddSingleton<IDevelopmentMatchStore, PostgresDevelopmentMatchStore>();
        services.AddSingleton<IPlayerIdentityStore, PostgresPlayerIdentityStore>();
        services.AddSingleton<ISocialStore, PostgresSocialStore>();
        services.AddSingleton<IAccountDeckStore, PostgresAccountDeckStore>();
        services.AddSingleton<PostgresTournamentStore>();
        services.AddSingleton<ITournamentStore>(provider => provider.GetRequiredService<PostgresTournamentStore>());
        services.AddHostedService<PostgresSchemaInitializer>();
        return services;
    }
}

internal sealed class PostgresSchemaInitializer(NpgsqlDataSource dataSource, PostgresTournamentStore tournaments) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var schemaDirectory = Path.Combine(AppContext.BaseDirectory, "Sql");
        if (!Directory.Exists(schemaDirectory))
        {
            throw new DirectoryNotFoundException($"Persistence SQL directory is missing: {schemaDirectory}");
        }

        var schemaPaths = Directory.GetFiles(schemaDirectory, "*.sql").Order(StringComparer.Ordinal).ToArray();
        if (schemaPaths.Length == 0)
        {
            throw new FileNotFoundException("Persistence SQL migrations are missing.", schemaDirectory);
        }

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        foreach (var schemaPath in schemaPaths)
        {
            var sql = await File.ReadAllTextAsync(schemaPath, cancellationToken).ConfigureAwait(false);
            await using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        await tournaments.LoadRegisteringCountAsync(connection, cancellationToken).ConfigureAwait(false);
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        return Task.CompletedTask;
    }
}
