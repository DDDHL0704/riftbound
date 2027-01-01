using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using Riftbound.Contracts;

sealed class Page(TestApi api, string name, CancellationToken ct) : IAsyncDisposable
{
    private readonly string key = Guid.NewGuid().ToString("N");
    private HubConnection hub = null!;
    private ClientWebSocket? socket;
    private volatile WsServerMessage? prompt;
    public WsServerMessage? CurrentPrompt => prompt;
    public string? PromptId => prompt?.Payload is JsonElement json && json.TryGetProperty("promptId", out var id)
        ? id.GetString() : null;
    public ConcurrentQueue<(string Kind, string Room, string? Watch)> Events { get; } = new();
    private int frames;
    public int Frames => Volatile.Read(ref frames);

    public async Task<JsonElement> ReadPrompt(string room)
    {
        prompt = null;
        var snapshot = await Read(room);
        await WaitFor(() => prompt?.ServerTick == snapshot.Tick);
        Check(prompt?.ServerTick == snapshot.Tick, "missing contemporaneous prompt");
        return (JsonElement)prompt!.Payload!;
    }

    public string[] PrivateValues() => [key, hub.ConnectionId!, credential!];

    public async Task<string?> Disconnect(string how)
    {
        string? reason = null;
        if (how == "stop") await hub.StopAsync(ct);
        if (how == "abort")
        {
            var closed = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            hub.Closed += error => { closed.TrySetResult(error?.Message); return Task.CompletedTask; };
            socket!.Abort();
            reason = await closed.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
        }
        await DisposeAsync();
        return reason;
    }

    private volatile SnapshotDto? latest;
    private volatile string? joined;
    private string? credential;
    private volatile string? error;
    private string? errorMessage;
    public string Name => name;
    public SnapshotDto? Latest => latest;
    public volatile RoomClosedDto? Closure;
    public string? Closed => Closure?.RoomId;
    public string? Revoked { get; private set; }

    public Task Connect(bool register = false) => ConnectAs(register, key);

    private async Task ConnectAs(bool register, string accountKey)
    {
        hub = new HubConnectionBuilder().WithUrl(new Uri(api.Http.BaseAddress!, "/hubs/game"), options =>
        {
            if (!api.Preflight) return;
            // Keep the live socket so the network-loss case can break transport without a Hub close.
            options.WebSocketFactory = async (context, token) =>
            {
                socket = new ClientWebSocket();
                await socket.ConnectAsync(context.Uri, token);
                return socket;
            };
        })
            .AddJsonProtocol(options =>
            {
                options.PayloadSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
                options.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter());
            }).Build();
        hub.On<WsServerMessage>("Joined", message =>
        {
            credential = ((JsonElement)message.Payload!).GetProperty("reconnectToken").GetString();
            joined = message.RoomId;
        });
        hub.On<WsServerMessage>("Snapshot", message =>
        {
            Interlocked.Increment(ref frames);
            if (api.Preflight) Events.Enqueue(("snapshot", message.RoomId, null));
            if (message.RoomId == joined)
                latest = ((JsonElement)message.Payload!).Deserialize<SnapshotDto>(JsonSerializerOptions.Web);
        });
        hub.On<WsServerMessage>("Prompt", message =>
        {
            Interlocked.Increment(ref frames);
            if (api.Preflight) Events.Enqueue(("prompt", message.RoomId, null));
            if (message.RoomId == joined) prompt = message;
        });
        hub.On<WsServerMessage>("Events", _ => Interlocked.Increment(ref frames));
        hub.On<WsServerMessage>("Error", message =>
        {
            var payload = (JsonElement)message.Payload!;
            errorMessage = payload.GetProperty("message").GetString();
            error = payload.GetProperty("code").GetString();
        });
        hub.On<RoomClosedDto>("RoomClosed", message =>
        {
            if (api.Preflight) Events.Enqueue(("closed", message.RoomId, null));
            Closure = message;
        });
        if (api.Preflight) hub.On<SpectatorFrameDto>("SpectatorFrame", message =>
            { Events.Enqueue(("frame", message.RoomId, message.WatchId)); });
        hub.On<SpectatorEndedDto>("SpectatorEnded", message =>
        {
            if (api.Preflight) Events.Enqueue(("ended", message.RoomId, message.WatchId));
            Revoked = message.WatchId;
        });
        await api.Connect(hub, ct);
        var result = await Call<AuthResultDto>(register ? "Register" : "SignIn", name, accountKey);
        Check(result.Authenticated && result.Handle == name, $"login {name}: {result.Status}");
    }

    // A full draft and three games can otherwise exhaust the ordinary method budget.
    public async Task<T> Call<T>(string method, params object?[] args)
    {
        await Task.Delay(105, ct);
        return await hub.InvokeCoreAsync<T>(method, args, ct);
    }

    public async Task Send(string method, params object?[] args)
    {
        await Task.Delay(105, ct);
        await hub.InvokeCoreAsync(method, args, ct);
    }

    // SignalR dispatches client callbacks separately from the invocation's completion.
    private async Task WaitFor(Func<bool> received)
    {
        for (var i = 0; i < 500 && !received() && error is null; i++)
            await Task.Delay(10, ct);
    }

    public async Task Join(string room, string? password = null)
    {
        joined = null;
        latest = null;
        error = null;
        if (password is null) await Send("JoinRoom", room, name, null);
        else await Send("JoinRoomWithOptions", room, name, new { password });
        await WaitFor(() => joined == room);
        Check(joined == room && credential is not null, $"join {name}: {error}");
    }

    public async Task<SnapshotDto> Read(string room)
    {
        latest = null;
        error = null;
        await Send("RequestSnapshot", room, name);
        await WaitFor(() => latest is not null);
        return latest ?? throw new InvalidOperationException($"snapshot {room} {name}: {error}");
    }

    public async Task Reconnect(string room)
    {
        var previous = credential ?? throw new InvalidOperationException("missing seat receipt");
        joined = null;
        latest = null;
        prompt = null;
        error = null;
        await Connect();
        await Send("Reconnect", room, name, previous);
        await WaitFor(() => joined == room);
        Check(joined == room && credential is not null && previous != credential, $"reconnect {name}: {error}");
    }

    public async Task<string> ReadRejection(CommandReceiptDto reply)
    {
        // The caller's error callback may still be queued when the receipt arrives.
        // Consume it before the next RequestSnapshot starts waiting for its own result.
        await WaitFor(() => error != null);
        Check(error != null && error == reply.ErrorCode && errorMessage != null, "missing rejection notification");
        error = null;
        return errorMessage!;
    }

    public async Task WaitForView(long tick, WsServerMessage? previous = null)
    {
        // READY can keep the same tick. Its events and snapshot alone don't mean the new prompt arrived.
        bool Received() => prompt is { } current && !ReferenceEquals(current, previous)
            && latest?.Tick == tick && current.ServerTick == tick;
        // The same page can receive a rejection of its own choice and the other
        // tab's accepted choice. A rejection cannot stand in for the new view.
        for (var i = 0; i < 500 && !Received(); i++) await Task.Delay(10, ct);
        Check(Received(), $"missing pushed view {name} at {tick}");
    }

    public async Task SecondTab(string room)
    {
        await using var other = await OpenTab(room);
    }

    public Task<CommandReceiptDto> Submit(string room, string id, JsonElement input, CancellationToken token) =>
        hub.InvokeCoreAsync<CommandReceiptDto>("SubmitIntent", [room, name, id, input], token);

    public async Task<Page> OpenTab(string room)
    {
        var other = new Page(api, name, ct);
        try
        {
            await other.ConnectAs(false, key);
            await other.Join(room);
            Check((await other.Read(room)).Tick == (await Read(room)).Tick, "tabs disagree on tick");
            credential = other.credential;
            return other;
        }
        catch
        {
            await other.DisposeAsync();
            throw;
        }
    }

    public async Task<string> Resume(string room)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/dev/matches/{room}/resume")
            { Content = JsonContent.Create(new { playerId = name }) };
        request.Headers.Authorization = new("Bearer", key);
        using var response = await api.Http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("roomId").GetString()!;
    }

    public async Task Spectating(bool allow)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, $"/players/{name}/privacy")
            { Content = JsonContent.Create(new PlayerPrivacyUpdateDto(FriendsMaySpectate: allow)) };
        request.Headers.Authorization = new("Bearer", key);
        using var response = await api.Http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        Check((await response.Content.ReadFromJsonAsync<PlayerPrivacyDto>(ct))!.FriendsMaySpectate == allow,
            "privacy did not change");
    }

    public ValueTask DisposeAsync() => hub?.DisposeAsync() ?? ValueTask.CompletedTask;

    public static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }
}
