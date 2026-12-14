using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Riftbound.Persistence;

namespace Riftbound.Api;

internal static class MatchResumeConfiguration
{
    internal const string EnabledKey = "Riftbound:MatchResume:Enabled";

    internal static bool IsEnabled(IConfiguration? configuration, IHostEnvironment? environment) =>
        configuration?.GetValue<bool?>(EnabledKey) ?? environment?.IsDevelopment() == true;

    internal static void AddCleanupServices(IServiceCollection services, bool enabled, bool development)
    {
        if (!enabled || !services.Any(service => service.ServiceType == typeof(IDevelopmentMatchStore))) return;

        services.AddSingleton<DevelopmentMatchCleanup>();
        if (development) services.AddHostedService<DevelopmentMatchCleanupService>();
    }
}
