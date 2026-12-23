using System.Buffers;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Protocol;
using Microsoft.Extensions.Options;
using Riftbound.Api.Hubs;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed class GameHubMessagePackTests
{
    [Theory]
    [InlineData(null)]
    [InlineData(true)]
    [InlineData(false)]
    public void AllowSpectatorsDefaultsOnAndPreservesExplicitFalseInBothProtocols(bool? allowSpectators)
    {
        var (json, binary) = Protocols();
        var web = new JsonSerializerOptions(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
        var expected = allowSpectators ?? true;
        foreach (var protocol in new[] { json, binary })
        {
            var room = ReadInvocation(protocol, new InvocationMessage("CreatePublicMatchWithOptions",
                ["alice", JsonSerializer.SerializeToElement(new { format = "constructed", allowSpectators }, web)]),
                typeof(string), typeof(CreatePublicMatchOptionsDto));
            var invite = ReadInvocation(protocol, new InvocationMessage("InvitePlayer",
                ["bob", JsonSerializer.SerializeToElement(new { bestOf = 3, allowSpectators, packs = new[] { new { setCode = "OGN", count = 6 } } }, web)]),
                typeof(string), typeof(InviteOptionsDto));
            var tournament = ReadInvocation(protocol, new InvocationMessage("CreateTournament",
                [JsonSerializer.SerializeToElement(new { title = "周赛", format = "Swiss", gameFormat = "Constructed",
                    capacity = 4, allowSpectators }, web)]), typeof(TournamentCreateRequest));
            Assert.Equal(expected, Assert.IsType<CreatePublicMatchOptionsDto>(room.Arguments[1]).AllowSpectators);
            var invited = Assert.IsType<InviteOptionsDto>(invite.Arguments[1]);
            Assert.Equal((expected, MatchFormats.Constructed), (invited.AllowSpectators, invited.Format));
            Assert.Equal(new SealedPackChoiceDto("OGN", 6), Assert.Single(invited.Packs!));
            Assert.Equal(expected, Assert.IsType<TournamentCreateRequest>(tournament.Arguments[0]).AllowSpectators);
        }
    }

    [Fact]
    public void ChatWireFieldsMatchInJsonAndMessagePack()
    {
        var (jsonProtocol, messagePack) = Protocols();
        var sentAt = DateTimeOffset.UnixEpoch;
        var invocation = new InvocationMessage("Chat",
            [new WsServerMessage(MessageType.CHAT, "room", "P1", 42, new ChatMessageDto("id", "P1", "你好", sentAt))]);
        foreach (var protocol in new[] { jsonProtocol, messagePack })
        {
            var decoded = ReadInvocation(protocol, invocation, typeof(JsonElement));
            Assert.Equal("Chat", decoded.Target);
            var message = Assert.IsType<JsonElement>(Assert.Single(decoded.Arguments));
            Assert.Equal("CHAT", message.GetProperty("type").GetString());
            Assert.Equal("room", message.GetProperty("roomId").GetString());
            Assert.Equal("P1", message.GetProperty("playerId").GetString());
            Assert.Equal(42, message.GetProperty("serverTick").GetInt64());
            var payload = message.GetProperty("payload");
            Assert.Equal("id", payload.GetProperty("messageId").GetString());
            Assert.Equal("P1", payload.GetProperty("playerId").GetString());
            Assert.Equal("你好", payload.GetProperty("text").GetString());
            Assert.Equal(sentAt, payload.GetProperty("sentAt").GetDateTimeOffset());
        }
    }

    [Fact]
    public void PingWireFieldsMatchInJsonAndMessagePack()
    {
        var (jsonProtocol, messagePack) = Protocols();
        var sentAt = DateTimeOffset.UnixEpoch;
        var invocation = new InvocationMessage("Ping", [new WsServerMessage(
            MessageType.TABLE_PING, "room", "P1", 42, new PingMessageDto("id", "P1", "target", sentAt))]);
        foreach (var protocol in new[] { jsonProtocol, messagePack })
        {
            var decoded = ReadInvocation(protocol, invocation, typeof(JsonElement));
            Assert.Equal("Ping", decoded.Target);
            var message = Assert.IsType<JsonElement>(Assert.Single(decoded.Arguments));
            Assert.Equal("TABLE_PING", message.GetProperty("type").GetString());
            var payload = message.GetProperty("payload");
            Assert.Equal("id", payload.GetProperty("pingId").GetString());
            Assert.Equal("P1", payload.GetProperty("playerId").GetString());
            Assert.Equal("target", payload.GetProperty("targetId").GetString());
            Assert.Equal(sentAt, payload.GetProperty("sentAt").GetDateTimeOffset());
        }
    }

    [Fact]
    public void BanExpiryUsesUnixMillisecondsInHubArgumentsAndDtos()
    {
        var (jsonProtocol, messagePack) = Protocols();
        const long expiry = 1_800_000_000_123;
        foreach (var protocol in new[] { jsonProtocol, messagePack })
        {
            var invocation = ReadInvocation(protocol,
                new InvocationMessage("AdminBanPlayer", ["player", "review", expiry]),
                typeof(string), typeof(string), typeof(long?));
            Assert.Equal(expiry, Assert.IsType<long>(invocation.Arguments[2]));

            var result = CompletionMessage.WithResult("ban", new AdminResultDto<IReadOnlyList<AdminBanDto>>(
                true, [new AdminBanDto("player", true, "review", expiry, "admin")]));
            var bytes = new ReadOnlySequence<byte>(protocol.GetMessageBytes(result));
            Assert.True(protocol.TryParseMessage(ref bytes, new Binder([], typeof(JsonElement)), out var decoded));
            var payload = Assert.IsType<JsonElement>(Assert.IsType<CompletionMessage>(decoded).Result);
            Assert.Equal(expiry, payload.GetProperty("value")[0].GetProperty("untilUnixMs").GetInt64());

            var auth = CompletionMessage.WithResult("signin",
                new AuthResultDto(false, "Banned", "player") { BanUntilUnixMs = expiry });
            bytes = new ReadOnlySequence<byte>(protocol.GetMessageBytes(auth));
            Assert.True(protocol.TryParseMessage(ref bytes, new Binder([], typeof(JsonElement)), out decoded));
            payload = Assert.IsType<JsonElement>(Assert.IsType<CompletionMessage>(decoded).Result);
            Assert.Equal(expiry, payload.GetProperty("banUntilUnixMs").GetInt64());
        }
    }

    [Fact]
    public void MessagePackPromptMatchesTheJsonPayload()
    {
        var (jsonProtocol, messagePack) = Protocols();
        var state = PlayCostPreviewTests.Position(new(8, 4));
        var prompt = ResolutionResult.BuildPrompts(state)["P1"];
        var message = new WsServerMessage(MessageType.PROMPT, state.RoomId, "P1", state.Tick, prompt);
        var invocation = new InvocationMessage("Prompt", [message]);
        var json = ReadInvocation(jsonProtocol, invocation, typeof(JsonElement));
        var binary = ReadInvocation(messagePack, invocation, typeof(JsonElement));
        var expected = Assert.IsType<JsonElement>(Assert.Single(json.Arguments));
        var actual = Assert.IsType<JsonElement>(Assert.Single(binary.Arguments));
        Assert.Equal("PROMPT", actual.GetProperty("type").GetString());
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(expected.GetRawText()), JsonNode.Parse(actual.GetRawText())));
        Assert.True(messagePack.GetMessageBytes(invocation).Length < jsonProtocol.GetMessageBytes(invocation).Length);
    }

    [Fact]
    public void MessagePackBindsRawCommandsAndCamelCasePreviewRequests()
    {
        var (_, protocol) = Protocols();
        using var command = JsonDocument.Parse("""
            {"cmdType":"PLAY_CARD","sourceObjectId":"CARD","cardNo":"SFD·143/221","targetObjectIds":[],
             "optionalCosts":["TAP_RUNE:R1","RECYCLE_RUNE:R1"],"promptId":"prompt","snapshotTick":4294967299}
            """);
        var submit = ReadInvocation(protocol,
            new InvocationMessage("SubmitIntent", ["room", "P1", "intent", command.RootElement]),
            typeof(string), typeof(string), typeof(string), typeof(JsonElement));
        var raw = Assert.IsType<JsonElement>(submit.Arguments[3]);
        Assert.Equal(4_294_967_299L, raw.GetProperty("snapshotTick").GetInt64());
        var mapped = Assert.IsType<PlayCardCommand>(GameCommandJsonMapper.Map(raw));
        Assert.Equal(["TAP_RUNE:R1", "RECYCLE_RUNE:R1"], mapped.OptionalCosts);

        var preview = JsonSerializer.SerializeToElement(new
        {
            requestId = "quote",
            promptId = "prompt",
            snapshotTick = 4_294_967_299L,
            command = command.RootElement
        });
        var bound = ReadInvocation(protocol, new InvocationMessage("PreviewPlayCard", ["room", preview]),
            typeof(string), typeof(PlayCostPreviewRequestDto));
        var request = Assert.IsType<PlayCostPreviewRequestDto>(bound.Arguments[1]);
        Assert.Equal("quote", request.RequestId);
        Assert.Equal(4_294_967_299L, request.SnapshotTick);
        Assert.Equal(mapped.SourceObjectId, request.Command.SourceObjectId);
        Assert.Equal(mapped.OptionalCosts, request.Command.OptionalCosts);
    }

    [Fact]
    public void EventHistoryCompletionMatchesEventsInJsonAndMessagePack()
    {
        var (json, messagePack) = Protocols();
        var batch = new WsServerMessage(MessageType.EVENTS, "room", "P1", 42,
            new[] { new GameEvent("CARD_DRAWN", "抽牌", new Dictionary<string, object?> { ["sourceObjectId"] = "HIDDEN" }) })
            { EventPosition = new(1, 13, 10, 2, "P1", 2, "P1") };
        var completion = CompletionMessage.WithResult("history", new EventHistoryPageDto(1, 13, null, [batch]));
        foreach (var protocol in new[] { json, messagePack })
        {
            var bytes = new ReadOnlySequence<byte>(protocol.GetMessageBytes(completion));
            Assert.True(protocol.TryParseMessage(ref bytes, new Binder([], typeof(JsonElement)), out var decoded));
            Assert.True(bytes.IsEmpty);
            var response = Assert.IsType<JsonElement>(Assert.IsType<CompletionMessage>(decoded).Result);
            var historical = response.GetProperty("batches")[0];
            var live = ReadInvocation(protocol, new InvocationMessage("Events", [batch]), typeof(JsonElement));
            Assert.True(JsonElement.DeepEquals(historical, Assert.IsType<JsonElement>(Assert.Single(live.Arguments))));
            Assert.Equal(13, historical.GetProperty("eventPosition").GetProperty("step").GetInt64());
        }
    }

    internal static (IHubProtocol Json, IHubProtocol MessagePack) Protocols()
    {
        var json = new JsonHubProtocolOptions();
        json.PayloadSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
        json.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter());
        var messagePack = new MessagePackHubProtocolOptions();
        messagePack.SerializerOptions = GameMessagePackResolver.Configure(messagePack.SerializerOptions, json.PayloadSerializerOptions);
        return (new JsonHubProtocol(Options.Create(json)), new MessagePackHubProtocol(Options.Create(messagePack)));
    }

    internal static InvocationMessage ReadInvocation(IHubProtocol protocol, InvocationMessage invocation, params Type[] parameterTypes)
    {
        var bytes = new ReadOnlySequence<byte>(protocol.GetMessageBytes(invocation));
        Assert.True(protocol.TryParseMessage(ref bytes, new Binder(parameterTypes), out var decoded));
        Assert.True(bytes.IsEmpty);
        return Assert.IsType<InvocationMessage>(decoded);
    }

    internal static JsonElement ReadCompletion(IHubProtocol protocol, object result)
    {
        var bytes = new ReadOnlySequence<byte>(protocol.GetMessageBytes(CompletionMessage.WithResult("1", result)));
        Assert.True(protocol.TryParseMessage(ref bytes, new Binder([], typeof(JsonElement)), out var decoded));
        Assert.True(bytes.IsEmpty);
        return Assert.IsType<JsonElement>(Assert.IsType<CompletionMessage>(decoded).Result);
    }

    private sealed class Binder(Type[] parameterTypes, Type? returnType = null) : IInvocationBinder
    {
        public IReadOnlyList<Type> GetParameterTypes(string methodName) => parameterTypes;
        public Type GetReturnType(string invocationId) => returnType ?? throw new NotSupportedException();
        public Type GetStreamItemType(string streamId) => throw new NotSupportedException();
    }
}
