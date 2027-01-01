using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.SignalR.Client;
using Npgsql;

var seed = args.Length == 0 ? 20261230 : int.Parse(args[0]);
var deadlines = args.Length == 2 && args[1] == "deadlines";
var preflight = args.Length == 2 && args[1] == "preflight";
var retries = args.Length is >= 2 and <= 4 && args[1] == "retries";
var mode = args.ElementAtOrDefault(2) ?? "all";
var rounds = args.Length == 4 ? int.Parse(args[3]) : 3;
if (args.Length > 1 && !deadlines && !preflight && !retries || rounds < 1 ||
    mode is not ("all" or "single" or "series" or "sealed" or "draft" or "quick"))
    throw new ArgumentException("Expected [seed] [deadlines|preflight|retries [all|single|series|sealed|draft|quick] [rounds]]");
var elapsed = Stopwatch.StartNew();
Console.WriteLine($"RoomLifecycle seed={seed} deadlines={deadlines} preflight={preflight} elapsed={elapsed.Elapsed}");
var connection = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("ConnectionStrings__Riftbound"));
if (connection.Database != "room_walk" || connection.Host is not { } host || !Path.IsPathRooted(host))
    throw new InvalidOperationException("Use the disposable local cluster from run.sh.");
await using var db = NpgsqlDataSource.Create(connection.ConnectionString);
using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(retries ? 90 : preflight ? 10 : 20));
await using var api = new TestApi(preflight);
await api.Start(timeout.Token);
await using var walk = new Walk(api, db, seed, timeout.Token);
try
{
    await walk.Run(deadlines, retries ? mode : null, rounds);
}
catch (Exception error)
{
    // Return normally so the client and API are disposed before run.sh stops PostgreSQL.
    Console.Error.WriteLine($"FAIL seed={seed} deadlines={deadlines} preflight={preflight} elapsed={elapsed.Elapsed} {error}");
    return 1;
}
Console.WriteLine($"PASS seed={seed} deadlines={deadlines} preflight={preflight} elapsed={elapsed.Elapsed}");
return 0;

// Only the API process is replaced. The PostgreSQL cluster, users and room history survive.
sealed class TestApi(bool preflight) : IAsyncDisposable
{
    public const int ReadySeconds = 16;
    private Process? process;
    public bool Preflight => preflight;
    public ConcurrentQueue<string> Diagnostics { get; } = new();

    public long WorkingSetMiB()
    {
        process!.Refresh();
        return process.WorkingSet64 / 1048576;
    }
    public HttpClient Http { get; } = new() { BaseAddress = Address() };

    // All pages use the same loopback address. Stay within the normal 30 admissions/minute,
    // even when the previous API process or the test machine was faster than expected.
    private readonly Queue<long> connections = new();

    public async Task WaitForConnections(int needed, CancellationToken token)
    {
        while (connections.Count + needed > 30)
        {
            var remaining = TimeSpan.FromSeconds(61) - Stopwatch.GetElapsedTime(connections.Dequeue());
            if (remaining <= TimeSpan.Zero) continue;
            Console.WriteLine($"waiting {remaining.TotalSeconds:F1}s for hub capacity");
            await Task.Delay(remaining, token);
        }
    }

    public async Task Connect(HubConnection hub, CancellationToken token)
    {
        await WaitForConnections(1, token);
        await hub.StartAsync(token);
        connections.Enqueue(Stopwatch.GetTimestamp());
    }

    private static Uri Address()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return new Uri($"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}");
    }

    public async Task Start(CancellationToken token)
    {
        await Stop();
        connections.Clear();
        var command = new ProcessStartInfo("dotnet", "Riftbound.Api.dll")
        {
            WorkingDirectory = Path.GetFullPath("src/Riftbound.Api/bin/Debug/net10.0"),
            UseShellExecute = false
        };
        command.Environment["ASPNETCORE_URLS"] = Http.BaseAddress!.ToString();
        command.Environment["ASPNETCORE_ENVIRONMENT"] = "Development";
        command.Environment["Logging__LogLevel__Default"] = "Error";
        command.Environment["Riftbound__Admin__Handles__0"] = "observer";
        if (preflight)
        {
            // Inspect the actual console sink in memory. Never echo its input, even on failure.
            command.RedirectStandardOutput = true;
            command.Environment["Riftbound__Logging__JsonConsole"] = "true";
            command.Environment["Logging__LogLevel__Riftbound.Api.Hubs.GameHub"] = "Information";
        }
        else
        {
            command.Environment["Riftbound__AntiCheat__RankedDisconnectSeconds"] = "5";
            command.Environment["Riftbound__AntiCheat__RankedIdleSeconds"] = "12";
            command.Environment["Riftbound__AntiCheat__RankedTotalSeconds"] = "16";
        }
        command.Environment["Riftbound__AntiCheat__MatchmakingReadySeconds"] = ReadySeconds.ToString();
        process = Process.Start(command)!;
        if (preflight)
        {
            Diagnostics.Clear();
            process.OutputDataReceived += (_, e) =>
            {
                if (e.Data is { } line && line.Contains("SignalR ", StringComparison.Ordinal)) Diagnostics.Enqueue(line);
            };
            process.BeginOutputReadLine();
        }
        for (int i = 0; i < 240 && !process.HasExited; i++)
        {
            try
            {
                using var health = await Http.GetAsync("/health", token);
                if (health.IsSuccessStatusCode) return;
            }
            catch (HttpRequestException) { }
            await Task.Delay(250, token);
        }
        throw new InvalidOperationException("The test API did not become healthy.");
    }

    private async Task Stop()
    {
        if (process is null) return;
        if (!process.HasExited) process.Kill();
        await process.WaitForExitAsync();
        process.Dispose();
        process = null;
    }

    public async ValueTask DisposeAsync()
    {
        await Stop();
        Http.Dispose();
    }
}
