using System.Diagnostics;
using System.Text.Json;
using Riftbound.Api.Hubs;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Xunit.Abstractions;

namespace Riftbound.ConformanceTests;

public sealed class RoomOperationWalkTests(ITestOutputHelper output)
{
    [Fact]
    public Task RealConnectionsFollowTheRoomAcrossActionsAndRecovery() => GameHubJoinTests.WalkRooms(output);
}

public sealed partial class GameHubJoinTests
{
    internal static async Task WalkRooms(ITestOutputHelper output)
    {
        var rounds = int.Parse(Environment.GetEnvironmentVariable("RIFTBOUND_ROOM_ROUNDS") ?? "5");
        var start = int.Parse(Environment.GetEnvironmentVariable("RIFTBOUND_ROOM_START") ?? "0");
        Assert.True(rounds > 0 && start >= 0);
        var counts = new Dictionary<string, int>();
        var failures = new List<Exception>();
        string[] modes = ["quick", "friends", "series", "sealed", "draft"];
        for (var i = start; i < start + rounds; i++)
        {
            var seed = 20261229 + i;
            var openingSeed = 2L * seed;
            var mode = modes[i % modes.Length];
            var timer = Stopwatch.StartNew();
            var walk = new RoomWalk(mode, seed, openingSeed, counts);
            try { await walk.Run().WaitAsync(TimeSpan.FromMinutes(2)); }
            catch (Exception error)
            {
                failures.Add(new InvalidOperationException(
                    $"{mode} seed={seed} openingSeed={openingSeed} rematchSeed={openingSeed + 1} {walk.Trace}\n" +
                    $"~/.claude/scripts/win-run.sh env RIFTBOUND_ROOM_START={i} RIFTBOUND_ROOM_ROUNDS=1 " +
                    "dotnet test tests/Riftbound.ConformanceTests -m:1 --filter FullyQualifiedName~RoomOperationWalkTests", error));
                if (failures.Count == 5 || error is TimeoutException) break;
            }
            finally { output.WriteLine($"{mode} seed={seed} openingSeed={openingSeed} {timer.Elapsed.TotalSeconds:F2}s"); }
        }
        output.WriteLine($"{rounds} requested rooms from {start}, {failures.Count} failures: " +
            string.Join(", ", counts.OrderBy(x => x.Key).Select(x => $"{x.Key}={x.Value}")));
        if (failures.Count > 0) throw new AggregateException(failures);
    }

    private sealed class RoomWalk(string mode, int seed, long openingSeed, Dictionary<string, int> counts)
    {
        private static readonly string[] Players = ["alice", "bob"];
        private readonly Random rng = new(seed);
        private readonly SocialLobbyFixture fixture = CreateFixture(openingSeed);
        private static SocialLobbyFixture CreateFixture(long nextSeed) =>
            new(recoveryEnabled: true, roomClock: new RoomMessageClock(), pairOpeningSeed: () => nextSeed++);
        private readonly List<Page> online = [];
        private readonly Dictionary<string, string> tokens = [];
        private readonly Queue<string> history = [];
        private string id = "";
        private MatchSession room = null!;
        private int serial;
        private string? watch;
        private long spectatorSeq;
        private bool privacy = true;
        public string Trace => string.Join(" ", history);
        private MatchState State => fixture.LastEntry(id).AuthoritativeState;
        private string Next() => $"w{++serial}";
        private T Pick<T>(IReadOnlyList<T> items) => items[rng.Next(items.Count)];
        private Page PageFor(string player) => Pick(online.Where(p => p.Name == player).ToArray());
        private static string Other(string player) => player == "alice" ? "bob" : "alice";

        private sealed class Page(string name, GameHub hub, RecordingHubClients clients)
        {
            public string Name => name;
            public GameHub Hub => hub;
            public RecordingHubClients Clients => clients;
            public HashSet<string> Groups { get; } = [];
            public string? Room;
            public readonly List<WsServerMessage> Inbox = [];
            public SnapshotDto? Snapshot;
            public ActionPromptDto? Prompt;
        }

        private async Task<Page> Connect(string name, bool register = false)
        {
            var (hub, clients, groups) = fixture.Connect(Next(), routeGroup: group =>
                group.StartsWith("room:", StringComparison.Ordinal) ? new RecordingGameClient
                {
                    Observe = msg =>
                    {
                        foreach (var page in online.Where(p => p.Groups.Contains(group))) page.Inbox.Add(msg);
                    }
                } : null);
            var page = new Page(name, hub, clients);
            groups.MembershipChanged = (group, added) =>
            {
                if (added) page.Groups.Add(group);
                else page.Groups.Remove(group);
            };
            clients.CallerClient.Observe = page.Inbox.Add;
            online.Add(page);
            var auth = register ? await hub.Register(name, SocialLobbyFixture.Key) : await hub.SignIn(name, SocialLobbyFixture.Key);
            Assert.True(auth.Authenticated);
            return page;
        }

        private async Task Join(Page page, bool reconnect = false)
        {
            var name = page.Name;
            Step(reconnect ? "reconnect" : "join");
            var caller = page.Clients.CallerClient;
            var count = caller.JoinedMessages.Count;
            if (reconnect) await page.Hub.Reconnect(id, name, tokens[name]);
            else await page.Hub.JoinRoom(id, name);
            Assert.True(caller.JoinedMessages.Count == count + 1, $"{name} {caller.Errors.LastOrDefault()?.Payload}");
            tokens[name] = Assert.IsType<PlayerSessionDto>(caller.JoinedMessages[^1].Payload).ReconnectToken;
            page.Room = id;
            Check();
        }

        private async Task Disconnect(Page page)
        {
            Step("disconnect");
            await page.Hub.OnDisconnectedAsync(null);
            online.Remove(page);
            Check();
        }

        private void Step(string action)
        {
            if (history.Count >= 18) history.Dequeue();
            history.Enqueue(action);
            Count(action);
        }

        private void Count(string action) => counts[action] = counts.GetValueOrDefault(action) + 1;

        public async Task Run()
        {
            Step(mode);
            fixture.EnableSpectators();
            var first = await Connect("alice", true);
            var second = await Connect("bob", true);
            var friend = await Connect("carol", true);
            Assert.True((await friend.Hub.RequestFriend("alice")).Accepted);
            Assert.True((await first.Hub.RespondFriend("carol", true)).Accepted);
            if (mode == "quick")
            {
                var deck = await QueueDeckAsync();
                Assert.Equal(MatchmakingStates.Queued, (await first.Hub.EnqueueMatchmaking("alice", deck)).State);
                id = (await second.Hub.EnqueueMatchmaking("bob", deck)).RoomId!;
            }
            else
            {
                var options = mode switch
                {
                    "series" => new InviteOptionsDto(OpeningRules.S5CityMode2, BestOf: 3),
                    "sealed" or "draft" => new InviteOptionsDto(BestOf: 3, Format: MatchFormats.Sealed,
                        SetCode: "OGN", TwoPlayerDraft: mode == "draft"),
                    _ => new InviteOptionsDto()
                };
                var sent = await first.Hub.InvitePlayer("bob", options);
                Assert.True(sent.Accepted, sent.ErrorCode);
                id = (await second.Hub.RespondInvite(sent.InviteId!, true)).RoomId!;
            }
            room = Assert.IsType<MatchSession>(await fixture.Sessions.FindAsync(id, default));
            Assert.Equal(openingSeed, fixture.LastEntry(id).OpeningSeed);
            foreach (var name in Players.OrderBy(_ => rng.Next())) await Join(PageFor(name));
            await Join(await Connect(Pick(Players)));
            await Watch();
            await Play(Pick(Players), new EndTurnCommand(), legal: false);
            if (mode == "draft")
            {
                while (State.PlayerSealedPools is null)
                {
                    var actor = Pick(Players.Where(p => room.PromptFor(p).Actionable).ToArray());
                    var prompt = room.PromptFor(actor);
                    var draft = room.SnapshotFor(actor).Draft!;
                    var copy = Pick(Assert.Single(prompt.Candidates!).Sources!);
                    var raw = JsonSerializer.SerializeToElement(new { cmdType = CommandTypes.DraftPick,
                        pickNumber = draft.PickNumber, copyId = copy.Id, promptId = prompt.PromptId, snapshotTick = prompt.SnapshotTick });
                    await Send(actor, CommandTypes.DraftPick, raw, true);
                    if (rng.Next(18) == 0) await Social(Pick(Players));
                }
            }
            await Open(0);
            await Watch();
            // Mix interrupted and uninterrupted play, but require every room to cross a cold restart.
            var restartAt = rng.Next(2, 9);
            for (var i = 0; i < 15; i++)
            {
                var player = Pick(Players);
                if (i == restartAt) await Restart();
                else if (i == 0 || rng.Next(3) == 0) await Advance();
                else if (i == 1 || rng.Next(5) == 0) await Rewind(player);
                else await Social(player);
            }
            await Advance();
            await Play(Pick(Players), new SurrenderCommand());
            if (room.IsUnfinished)
            {
                await Open(1);
                await Advance();
                await Play(Pick(Players), new SurrenderCommand());
            }
            else
            {
                await fixture.CheckReplay(id);
                Step("rematch");
                var sent = await PageFor("alice").Hub.InviteRematch(id);
                Assert.True(sent.Accepted, sent.ErrorCode);
                var next = await PageFor("bob").Hub.RespondInvite(sent.InviteId!, true);
                Assert.NotEqual(id, next.RoomId);
                id = Assert.IsType<string>(next.RoomId);
                room = Assert.IsType<MatchSession>(await fixture.Sessions.FindAsync(id, default));
                Assert.Equal(openingSeed + 1, fixture.LastEntry(id).OpeningSeed);
                foreach (var page in online.Where(p => p.Name != "carol"))
                {
                    page.Snapshot = null;
                    await Join(page);
                }
            }
            await fixture.CheckReplay(id);
        }

        private async Task Open(int game)
        {
            if (room.SnapshotFor("alice").Series?.PlayOrderChooserPlayerId is { } chooser)
                await Play(chooser, new ChoosePlayOrderCommand(rng.Next(2) == 0));
            var order = Players.OrderBy(_ => rng.Next()).ToArray();
            if (mode != "quick")
            {
                var (deck, reserve) = await CityDeck(nightmare: mode == "series");
                // Later constructed games keep the registered deck and start at battlefield selection.
                foreach (var name in order.Where(_ => mode != "series" || game == 0))
                {
                    if (mode is "sealed" or "draft")
                        deck = await SealedSubmittedOpeningTests.Deck(State.PlayerSealedPools![name], false, false, 1);
                    await Play(name, mode == "series" ? CityCommand(deck, reserve) :
                        new SubmitDeckCommand(deck.LegendCardNo, deck.ChampionCardNo, deck.MainDeck, deck.RuneDeck,
                            deck.Battlefields, deck.AdditionalLegendCardNos));
                }
                if (mode == "series")
                    foreach (var name in order) await Play(name, new ChooseSeriesBattlefieldCommand(deck.Battlefields[game]));
            }
            await Play(order[0], new ReadyCommand());
            if (rng.Next(2) == 0)
            {
                await Play(order[0], new UnreadyCommand());
                await Play(order[0], new ReadyCommand());
            }
            await Play(order[1], new ReadyCommand());
            Assert.Equal(MatchStatuses.InProgress, room.Status);
        }

        private async Task Advance()
        {
            if (State.PendingRuleChoice?.Request is { Kind: "DECK_OBSERVATION_BANISH" } question)
            {
                await Play(question.PlayerId, new PayCostCommand(question.Id, "RULE_REPLACEMENT", ["KEEP"]));
                return;
            }
            if (State.PendingCardChoice is { ChoiceWindow: "S5_OPENING_INSIGHT" } insight)
            {
                await Play(insight.PlayerId, new ChooseCardsCommand(insight.ChoiceId, insight.ChoiceWindow, []));
                return;
            }
            var actions = new List<(string, GameCommand)>();
            foreach (var player in Players)
            {
                var prompt = room.PromptFor(player);
                foreach (var candidate in prompt.Candidates?.Where(c => c.Enabled) ?? [])
                {
                    GameCommand? command = candidate.Action switch
                    {
                        CommandTypes.Mulligan => new MulliganCommand(State.PlayerZones[player].Hand.Take(rng.Next(2)).ToArray()),
                        CommandTypes.TapRune when candidate.Sources is { Count: > 0 } sources => new TapRuneCommand(Pick(sources).Id),
                        CommandTypes.PassPriority => new PassPriorityCommand(),
                        CommandTypes.PassFocus => new PassFocusCommand(),
                        CommandTypes.Pass => new PassCommand(),
                        CommandTypes.EndTurn => new EndTurnCommand(),
                        _ => null
                    };
                    if (command is not null) actions.Add((player, command));
                }
            }
            if (actions.Count == 0)
            {
                Step("other-prompt");
                await Social(Pick(Players));
                return;
            }
            var (name, chosen) = Pick(actions);
            await Play(name, chosen);
        }

        private async Task Rewind(string player)
        {
            var list = await online.First(page => page.Name == player).Hub.RequestRewindTargets(id);
            Assert.Null(list.Error);
            if (list.Targets.Count == 0) { await Advance(); return; }
            await Play(player, new RequestRewindCommand(Pick(list.Targets).Step));
            var request = room.SnapshotFor(player).RewindRequest!;
            if (rng.Next(2) == 0) await Play(player, new CancelRewindCommand(request.RequestStep));
            else
            {
                await Play(Other(player), new AcceptRewindCommand(request.RequestStep));
                // Rewinding kickoff takes the room back to the second player's ready window.
                if (room.Status == MatchStatuses.Seating)
                    await Play(Players.Single(p => !State.ReadyPlayerIds.Contains(p)), new ReadyCommand());
            }
        }

        private Task Play(string player, GameCommand command, bool legal = true) =>
            Send(player, command.CmdType, CityRaw(command), legal);

        private async Task Send(string player, string action, JsonElement raw, bool legal)
        {
            var intent = Next();
            Step(legal ? action : "invalid");
            Task<CommandReceiptDto> Submit() => PageFor(player).Hub.SubmitIntent(id, player, intent, raw);
            var receipt = await Submit();
            Assert.True(receipt.Accepted == legal, $"{player} {action}: {receipt.ErrorCode} {receipt.Message}");
            Check();
            if (watch is not null && receipt.Accepted && fixture.LastEntry(id) is { Events.Count: > 0 } entry &&
                entry.ClientIntentId == intent)
                await CheckBroadcast(entry);
            if (rng.Next(6) != 0) return;
            Step("duplicate");
            var repeat = await Submit();
            Assert.Equal((receipt.Accepted, receipt.ErrorCode, receipt.ServerTick),
                (repeat.Accepted, repeat.ErrorCode, repeat.ServerTick));
            Check();
        }

        private async Task Social(string name)
        {
            var page = PageFor(name);
            switch (rng.Next(8))
            {
                case 0:
                    Step("chat");
                    var chat = await page.Hub.SendChat(id, name, Next(), "加油");
                    Assert.True(chat.Accepted || chat.ErrorCode is not null);
                    break;
                case 1:
                    Step("stop");
                    var enabled = !room.PromptFor(name).StopAtEveryWindow;
                    var saved = await page.Hub.SetStopAtEveryWindow(id, name, Next(), JsonSerializer.SerializeToElement(new { enabled }));
                    Assert.True(saved.Accepted, saved.Message);
                    break;
                case 2:
                    Step("privacy");
                    var api = fixture.PrivacyEndpoints(fixture.Spectators!.RecheckFriendSpectatorsAsync);
                    privacy = !privacy;
                    Assert.Equal(privacy, PrivacyValue(await api.PutAsync("alice", new(privacy), Request(SocialLobbyFixture.Key), default)).FriendsMaySpectate);
                    if (!privacy && mode == "quick" && watch is not null)
                    {
                        var end = await fixture.ReadSpectatorAsync<SpectatorEndedDto>(PageFor("carol").Hub.Context.ConnectionId);
                        Assert.Equal(watch, end.WatchId);
                        watch = null;
                    }
                    break;
                case 3:
                    await Watch();
                    break;
                case 4:
                    await Disconnect(page);
                    await Join(await Connect(name), true);
                    break;
                case 5:
                    Step("device");
                    if (online.Count(p => p.Name == name) == 2) await Disconnect(page);
                    await Join(await Connect(name));
                    break;
                case 6 when room.Status == MatchStatuses.InProgress:
                    Step("leave");
                    await page.Hub.LeaveRoom();
                    page.Room = null;
                    Check();
                    await Join(page);
                    break;
                default:
                    await Play(name, new UnreadyCommand(), legal: false);
                    break;
            }
            Check();
        }

        private async Task Watch()
        {
            var viewer = PageFor("carol").Hub;
            if (watch is null)
            {
                var result = await viewer.JoinSpectator(id, new());
                var denial = room.Status != MatchStatuses.InProgress ? ErrorCodes.MatchNotStarted
                    : mode == "quick" && !privacy ? ErrorCodes.SpectatingDisabled : null;
                if (denial is null)
                {
                    Step("spectate");
                    Assert.Null(result.Error);
                    var data = Assert.IsType<SpectatorFrameDto>(result.Data);
                    watch = data.WatchId;
                    spectatorSeq = data.Seq;
                    var snapshot = room.SnapshotFor("alice");
                    Same(ResolutionResult.BuildViewingFrame(State, [], snapshot.Series?.GameNumber ?? 1,
                        snapshot.Tick, clock: snapshot.Clock), data.Frame, "spectator join");
                    InspectFrame(data);
                }
                else
                {
                    Step("watch-denied");
                    Assert.Null(result.Data);
                    Assert.Equal(denial, result.Error?.Code);
                }
            }
            else
            {
                Step("unwatch");
                Assert.True(viewer.LeaveSpectator(watch).Data!.Left);
                watch = null;
            }
            Check();
        }

        private async Task Restart()
        {
            if (watch is not null) await Watch();
            var previous = Players.ToDictionary(p => p, p => (room.SnapshotFor(p), room.PromptFor(p)));
            var names = online.Select(p => p.Name).ToArray();
            foreach (var page in online.ToArray()) await Disconnect(page);
            Step("restart");
            await fixture.CheckReplay(id);
            await fixture.RestartFromRecovery(id);
            fixture.EnableSpectators();
            room = Assert.IsType<MatchSession>(await fixture.Sessions.GetOrCreateAsync(id, default));
            Assert.Equal(openingSeed, State.Seed);
            foreach (var player in Players)
            {
                Same(previous[player].Item1, room.SnapshotFor(player), "cold snapshot");
                Same(previous[player].Item2, room.PromptFor(player), "cold prompt");
            }
            foreach (var name in names)
            {
                var page = await Connect(name);
                if (name != "carol") await Join(page, true);
            }
            await Watch();
        }

        private void Check()
        {
            Count("check");
            var current = Players.ToDictionary(p => p, p => (Snapshot: room.SnapshotFor(p), Prompt: room.PromptFor(p)));
            Assert.True(!room.IsUnfinished || current.Values.Any(pair => pair.Prompt.Actionable),
                string.Join(", ", current.Values.Select(pair => pair.Prompt.Reason)));
            if (CoreRuleEngine.PrivateLooker(State) is not null) Count("private-check");
            if (State.CardObjects.Values.Any(c => c.IsFaceDown)) Count("face-down-check");
            foreach (var page in online)
            {
                foreach (var message in page.Inbox)
                {
                    Count("player-message");
                    Assert.Equal((id, page.Name), (message.RoomId, message.PlayerId));
                    InspectPrivate(message.Payload!, page.Name);
                    if (message.Payload is SnapshotDto snapshot)
                    {
                        Assert.True(page.Snapshot is null || snapshot.Tick >= page.Snapshot.Tick);
                        page.Snapshot = snapshot;
                    }
                    if (message.Payload is ActionPromptDto prompt) page.Prompt = prompt;
                }
                page.Inbox.Clear();
                Assert.Equal(page.Room == id, page.Groups.Contains(GameHub.PlayerGroup(id, page.Name)));
                if (page.Room != id) continue;
                var expected = current[page.Name];
                Same(expected.Snapshot, page.Snapshot, $"{page.Name} snapshot");
                Same(expected.Prompt, page.Prompt, $"{page.Name} prompt");
            }
        }

        // Delivery runs on the spectator feed. Read the committed frames before advancing the room again.
        private async Task CheckBroadcast(MatchJournalEntry entry)
        {
            var position = entry.AuthoritativeState;
            var completed = entry.Events.Any(e => e.Kind == "SERIES_GAME_COMPLETED");
            if (position.Status == MatchStatuses.Seating && !completed && entry.CommandType != CommandTypes.AcceptRewind) return;
            var viewer = PageFor("carol").Hub.Context.ConnectionId;
            var snapshot = room.SnapshotFor("alice");
            if (completed) await Read(position.LastCompletedSeriesGame!.GameNumber, true);
            if (!completed || room.IsUnfinished) await Read(snapshot.Series?.GameNumber ?? 1, false);
            if (!room.IsUnfinished)
            {
                var end = await fixture.ReadSpectatorAsync<SpectatorEndedDto>(viewer);
                Assert.Equal(watch, end.WatchId);
                watch = null;
            }

            async Task Read(int game, bool terminal)
            {
                var frame = await fixture.ReadSpectatorAsync<SpectatorFrameDto>(viewer);
                Count("spectator-frame");
                Assert.Equal((watch, ++spectatorSeq), (frame.WatchId, frame.Seq));
                var reset = entry.CommandType == CommandTypes.AcceptRewind;
                Assert.Equal(reset, frame.Reset);
                var expected = ResolutionResult.BuildViewingFrame(position,
                    reset || completed && !terminal ? [] : entry.Events, game, snapshot.Tick, terminal, clock: entry.Clock);
                Same(expected, frame.Frame, "spectator");
                InspectFrame(frame);
            }
        }

        private static void Same<T>(T expected, T? received, string label)
        {
            var live = JsonSerializer.SerializeToElement(expected, CityJson);
            var wire = JsonSerializer.SerializeToElement(received, CityJson);
            if (JsonElement.DeepEquals(live, wire)) return;
            var changed = live.EnumerateObject().Where(x => wire.ValueKind != JsonValueKind.Object ||
                !wire.TryGetProperty(x.Name, out var field) || !JsonElement.DeepEquals(x.Value, field)).Select(x => x.Name);
            Assert.Fail($"{label} differs: {string.Join(", ", changed)}");
        }

        private void InspectFrame(SpectatorFrameDto frame)
        {
            Assert.Equal(id, frame.RoomId);
            if (frame.Frame.Snapshot is { } snapshot)
                Assert.All(snapshot.Table.Players, seat => Assert.Empty(seat.Zones.Hand));
            InspectPrivate(frame, null);
        }

        private void InspectPrivate(object payload, string? viewer)
        {
            if (payload is SnapshotDto { Table: { } table })
                Assert.All(table.Players.Where(p => p.PlayerId != viewer), p => Assert.Empty(p.Zones.Hand));
            if (payload is ActionPromptDto prompt) Assert.Equal(viewer, prompt.PlayerId);
            var json = JsonSerializer.Serialize(payload, CityJson);
            if (viewer is null)
                foreach (var field in new[] { "prompt", "promptId", "queuedDeck", "sealedPool", "reconnectToken" })
                    Assert.DoesNotContain(JsonSerializer.Serialize(field), json);
            if (CoreRuleEngine.PrivateLooker(State) is { } looker && viewer != looker)
            {
                Assert.DoesNotContain(State.PendingRuleChoice!.Request.Id, json);
                Assert.DoesNotContain("DECK_OBSERVATION_BANISH", json);
            }
            foreach (var (owner, zones) in State.PlayerZones)
            {
                if (viewer == owner) continue;
                foreach (var hidden in zones.Hand.Concat(zones.MainDeck).Concat(zones.RuneDeck))
                    Assert.DoesNotContain(JsonSerializer.Serialize(hidden), json);
            }
            foreach (var card in State.CardObjects.Values.Where(c => c.IsFaceDown && c.OwnerId != viewer))
                Assert.DoesNotContain(JsonSerializer.Serialize(card.ObjectId), json);
        }
    }
}
