using System.Buffers;
using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using static Riftbound.ConformanceTests.RadGearTestPosition;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;
using Xunit;

namespace Riftbound.ConformanceTests;

// 107.3.f、108.4.e、108.5.d、108.7.c、128：从权威区域枚举无权查看的牌，独立于各个投影字段。
public static class PrivateObjectIdAudit
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static IEnumerable<string> Leaks(int game, ResolutionResult result, Action? onPublicToken = null)
    {
        var room = result.State;
        var publicRunes = EventPrivacyGuard.PublicRecycledRunes(result.Events);
        var completed = room.LastCompletedSeriesGame?.GameNumber == game;
        foreach (var viewer in room.Seats.Keys.Append(ProjectionViewers.Spectator))
        {
            var self = viewer == ProjectionViewers.Spectator ? null : viewer;
            var state = CoreRuleEngine.VisibleRuleChoiceState(room, self);
            var hidden = Hidden(state, viewer);
            var privateIds = new PrivateIds(hidden, state, onPublicToken);
            var board = completed ? CoreRuleEngine.VisibleRuleChoiceState(room.LastCompletedSeriesGame!.State, self) : state;
            var boardHidden = completed ? Hidden(board, viewer) : hidden;
            var frameIds = completed ? new PrivateIds(boardHidden, board, onPublicToken) : privateIds;
            var label = self ?? "spectator";
            var snapshot = self is null ? ResolutionResult.BuildSpectatorSnapshot(room) : result.Snapshots[self];
            if (Find(snapshot, privateIds) is { } snapshotPath) yield return $"{label} snapshot{snapshotPath}";
            if (self is not null && Find(result.Prompts[self], privateIds) is { } promptPath)
                yield return $"{label} prompt{promptPath}";
            var frame = ResolutionResult.BuildViewingFrame(room, result.Events, game, result.ServerTick, completed, self);
            if (Find(frame, frameIds) is { } framePath) yield return $"{label} frame{framePath}";
            // 基地符文的公开移动限于本批事件。425.1 的公开展示仅豁免展示事件本身。
            var eventIds = publicRunes.Count == 0 ? frameIds
                : new PrivateIds(boardHidden.Except(publicRunes).ToArray(), board, onPublicToken);
            var message = result.EventMessages.SingleOrDefault(m => m.PlayerId == self);
            var live = message?.Payload as IReadOnlyList<GameEvent>
                ?? GameEventObjectRefProjector.ProjectEvents(result.Events, room, self);
            var history = message is null ? null : MatchSession.ForHistory(message).Payload as IReadOnlyList<GameEvent>;
            for (var i = 0; i < live.Count; i++)
            {
                var item = live[i];
                var shown = GameEventObjectRefProjector.PublicReveals(item);
                var ids = shown.Count == 0 ? eventIds
                    : new PrivateIds(boardHidden.Except(publicRunes).Except(shown).ToArray(), board, onPublicToken);
                if (Find(item, ids) is { } eventPath) yield return $"{label} {item.Kind}{eventPath}";

                // 本步补发与直播共用其余事件。展示结束后，即使本人也只从记录里取牌面。
                if (history is null) continue;
                var temporary = item.Kind is "HAND_REVEALED" or "CARDS_REVEALED";
                if (!temporary && ReferenceEquals(history[i], item)) continue;
                var historyIds = temporary
                    ? new PrivateIds(boardHidden.Except(publicRunes).Union(shown).ToArray(), board, onPublicToken)
                    : ids;
                if (Find(history[i], historyIds) is { } path) yield return $"{label} history {item.Kind}{path}";
            }
        }
    }

    // 日志保留完整来源。检查实际下发的事件，不能把权威日志当作对手收到的内容。
    internal static void AssertPrivateEvents(MatchState state, IEnumerable<RecoveredEvent> entries, string id)
        => AssertPrivateEvents(state, entries.Select(e => e.Event).ToArray(), id);

    internal static void AssertPrivateEvents(MatchState state, IReadOnlyList<GameEvent> events, string id)
    {
        foreach (var viewer in state.Seats.Keys.Append(ProjectionViewers.Spectator))
        {
            if (viewer != ProjectionViewers.Spectator && state.PlayerZones[viewer].Hand.Contains(id)) continue;
            var projected = GameEventObjectRefProjector.ProjectEvents(events, state, viewer);
            Assert.DoesNotContain(JsonSerializer.Serialize(id), JsonSerializer.Serialize(projected));
        }
    }

    private static string[] Hidden(MatchState state, string viewer)
    {
        var ids = new List<string>();
        foreach (var (owner, zones) in state.PlayerZones)
        {
            if (owner != viewer)
                ids.AddRange(zones.Hand.Where(id => !CoreRuleEngine.IsPubliclyRevealedHandCard(state, id)));
            foreach (var id in zones.MainDeck.Concat(zones.RuneDeck))
            {
                if (CoreRuleEngine.CanViewObservedDeckCard(state, id, viewer) || CoreRuleEngine.IsPubliclyRevealedDeckCard(state, id)) continue;
                if (state.PendingCardChoice is { } choice && choice.PlayerId == viewer
                    && (choice.DeckContext != null || choice.ChoiceWindow == CoreRuleEngine.OpeningInsightWindow)
                    && choice.ContextObjectIds.Contains(id)) continue;
                ids.Add(id);
            }
            ids.AddRange(zones.Battlefields.Where(id => state.CardObjects[id].IsFaceDown
                && !CoreRuleEngine.CanInspectFaceDown(state, id, viewer)));
        }
        return ids.ToArray();
    }

    internal sealed class PrivateIds(string[] ids, MatchState? state = null, Action? onPublicToken = null)
    {
        private readonly SearchValues<string> search = SearchValues.Create(ids, StringComparison.Ordinal);

        internal bool Contains(string text)
        {
            if (!text.AsSpan().ContainsAny(search)) return false;
            if (state?.LastTokenNumbers is null || !text.Contains("-TOKEN-", StringComparison.Ordinal)) return true;

            // 已发行的指示物编号整体公开。只跳过这一处，仍检查同一段文字里的其他引用。
            foreach (var id in ids)
                for (var start = text.IndexOf(id, StringComparison.Ordinal); start >= 0;
                    start = text.IndexOf(id, start + 1, StringComparison.Ordinal))
                    if (!ResolutionResult.IsIssuedTokenPrefix(state, text, start + id.Length, id)) return true;
            onPublicToken?.Invoke();
            return false;
        }
    }

    // 读解码后的键和值，连拼在别的编号或说明里的片段一起检查。诊断不打印牌号或原文。
    internal static string? Find(object value, PrivateIds ids)
    {
        string? Scan(JsonElement node)
        {
            if (node.ValueKind == JsonValueKind.String && ids.Contains(node.GetString()!)) return "";
            if (node.ValueKind == JsonValueKind.Object)
                foreach (var property in node.EnumerateObject())
                {
                    if (ids.Contains(property.Name)) return ".<key>";
                    if (Scan(property.Value) is { } path) return "." + property.Name + path;
                }
            if (node.ValueKind == JsonValueKind.Array)
                foreach (var child in node.EnumerateArray())
                    if (Scan(child) is { } path) return "[]" + path;
            return null;
        }
        return Scan(JsonSerializer.SerializeToElement(value, Json));
    }
}

public sealed class PrivateObjectIdAuditTests
{
    // 取服务器实际完成该链项的回执，逐步恢复和原日志回放由 Driver 核对。
    internal static async Task<ResolutionResult> Resolve(Driver game)
    {
        var top = game.State.StackItems[^1].StackItemId;
        for (var pass = 0; pass < 4; pass++)
        {
            var result = await game.TryAct(game.State.PriorityPlayerId!, new PassPriorityCommand());
            Assert.True(result.Accepted, result.ErrorMessage);
            if (!result.State.StackItems.Any(item => item.StackItemId == top) || result.State.PriorityPlayerId is null)
            {
                Assert.Empty(PrivateObjectIdAudit.Leaks(1, result));
                return result;
            }
        }
        throw new InvalidOperationException("The top item did not resolve.");
    }

    [Fact]
    public async Task RecycledRuneIsPublicInThisEventBatchOnly()
    {
        const string rune = "SPENT-RUNE", face = "UNL-R03";
        var game = new Driver(Put(Put(Create(), rune, face, "P1", "BASE"), "OTHER-RUNE", face, "P1", "BASE"));
        Assert.Contains(rune, JsonSerializer.Serialize(game.SnapshotFor("P2")));
        var result = await game.TryAct("P1", new RecycleRuneCommand(rune));
        Assert.True(result.Accepted, result.ErrorMessage);
        Assert.Contains(rune, game.State.PlayerZones["P1"].RuneDeck);
        foreach (var viewer in new[] { "P1", "P2" })
        {
            var events = GameEventObjectRefProjector.ProjectEvents(result.Events, result.State, viewer);
            var recycled = Assert.Single(events, e => e.Kind == "RUNE_RECYCLED");
            Assert.Equal(rune, recycled.Payload["sourceObjectId"]);
            Assert.Equal(face, recycled.Payload["cardNo"]);
            Assert.Equal(rune, Assert.Single(events, e => e.Kind == "POWER_GAINED").Payload["sourceObjectId"]);
            Assert.DoesNotContain(rune, JsonSerializer.Serialize(result.Snapshots[viewer]));
            Assert.DoesNotContain(rune, JsonSerializer.Serialize(result.Prompts[viewer]));
        }
        Assert.Empty(PrivateObjectIdAudit.Leaks(1, result));

        var next = await game.TryAct("P1", new RecycleRuneCommand("OTHER-RUNE"));
        Assert.True(next.Accepted, next.ErrorMessage);
        Assert.DoesNotContain(rune, EventPrivacyGuard.PublicRecycledRunes(next.Events));
        Assert.Empty(PrivateObjectIdAudit.Leaks(1, next));
    }

    [Fact]
    public async Task ShowcaseHistoryKeepsTheGearFaceWithoutItsHandId()
    {
        const string gear = "REVEALED-GEAR", face = "SFD·022/221";
        var state = Put(Put(Create(), "RITE", "RAD·032/167", "P1", "HAND"), gear, face, "P1", "HAND");
        state = Put(Put(state, "R1", "OGN·007/298", "P1", "BASE"), "R2", "OGN·007/298", "P2", "BASE");
        var game = new Driver(state) { RecoverAfterEveryCommand = false };
        var live = await game.TryAct("P1", new PlayCardCommand("RITE", "RAD·032/167", ["ALLY", "R1", "R2"],
            OptionalCosts: ["SHOWCASE:" + gear]));
        Assert.True(live.Accepted, live.ErrorMessage);
        Assert.Empty(PrivateObjectIdAudit.Leaks(1, live));
        Assert.Equal(2, live.EventMessages.Count);
        foreach (var message in live.EventMessages)
            Assert.Contains(gear, GameEventObjectRefProjector.PublicReveals(Reveal(message)));
        await game.Top();
        await CheckHistory();
        await game.RestoreWithHistory();
        await CheckHistory();

        static GameEvent Reveal(WsServerMessage message) =>
            Assert.Single(Assert.IsAssignableFrom<IReadOnlyList<GameEvent>>(message.Payload), e => e.Kind == "CARDS_REVEALED");

        async Task CheckHistory()
        {
            foreach (var seat in new[] { "P1", "P2" })
            {
                var page = await game.History(seat);
                Assert.Null(page.Error);
                var item = Reveal(page.Batches.First());
                Assert.DoesNotContain(gear, JsonSerializer.Serialize(item));
                var cards = JsonSerializer.SerializeToElement(item.Payload["cards"]);
                Assert.Equal(face, Assert.Single(Assert.Single(cards.EnumerateArray()).EnumerateObject()).Value.GetString());
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CounteredSpellIsPrivateDuringInsightAndOnCompletion(bool fizz)
    {
        const string source = "RETURNED-SPELL";
        var spell = fizz ? "OGN·048/298" : "UNL-061/219";
        var state = Put(Create(), source, spell, "P1", fizz ? "GRAVEYARD" : "HAND");
        if (fizz) state = Put(state, "FIZZ", "SFD·140/221", "P1", "HAND");
        var game = new Driver(Put(state, "ABANDON", "UNL-131/219", "P2", "HAND"));
        if (fizz)
        {
            await game.Act("P1", new PlayCardCommand("FIZZ", "SFD·140/221", []));
            var confirm = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
            await game.Act("P1", new ChooseCardsCommand(confirm.ChoiceId, confirm.ChoiceWindow, [source]));
            await game.Top();
        }
        await game.Act("P1", new PlayCardCommand(source, spell, []));
        var target = Assert.Single(game.State.StackItems).StackItemId;
        await game.Act("P1", new PassPriorityCommand());
        await game.Act("P2", new PlayCardCommand("ABANDON", "UNL-131/219", [target]));
        var suspended = await Resolve(game);
        var zones = game.State.PlayerZones["P1"];
        Assert.Contains(source, fizz ? zones.MainDeck : zones.Hand);
        if (fizz)
        {
            foreach (var message in suspended.EventMessages)
                CheckFace(Assert.IsAssignableFrom<IReadOnlyList<GameEvent>>(message.Payload));
            foreach (var viewer in new string?[] { null, "P1", "P2" })
                CheckFace(ResolutionResult.BuildViewingFrame(game.State, suspended.Events, 1, game.State.Tick, selfPlayerId: viewer).Events);

            void CheckFace(IReadOnlyList<GameEvent> events)
            {
                var item = Assert.Single(events, e => e.Kind == "STACK_ITEM_COUNTERED");
                Assert.Contains("冥想", item.Description);
                Assert.Equal(spell, item.Payload["cardNo"]);
                Assert.DoesNotContain(source, JsonSerializer.Serialize(item));
            }
        }
        foreach (var seat in new[] { "P1", "P2" })
        {
            var row = Assert.IsType<Dictionary<string, object?>>(Assert.Single(suspended.Snapshots[seat].Stack));
            Assert.Equal(!fizz && seat == "P1" ? target : "HIDDEN", Assert.Single(Assert.IsAssignableFrom<IReadOnlyList<string>>(row["targetObjectIds"])));
        }
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        var completed = await game.TryAct("P2", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, []));
        Assert.True(completed.Accepted, completed.ErrorMessage);
        Assert.Empty(PrivateObjectIdAudit.Leaks(1, completed));
    }

    [Fact]
    public async Task VolibearKeepsHisDamagePoolButOnlyTheOwnerSeesTheReturnedSource()
    {
        var game = new Driver(AttackDamageDistributionTests.Spell(AttackDamageDistributionTests.Position(),
            "RETURN-SPELL", "OGN·104/298", "P1"));
        await game.Act("P1", new MoveUnitCommand("HOST", "BASE", "BATTLEFIELD:F", []));
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["ENEMY1", "ENEMY2"]));
        await game.Act("P1", new PlayCardCommand("RETURN-SPELL", "OGN·104/298", ["HOST"]));
        var result = await Resolve(game);
        Assert.Contains("HOST", game.State.PlayerZones["P1"].Hand);
        foreach (var seat in new[] { "P1", "P2" })
        {
            var row = Assert.IsType<Dictionary<string, object?>>(Assert.Single(result.Snapshots[seat].Stack));
            var captured = Assert.IsType<DamageDistributionContext>(row["damageDistribution"]);
            Assert.Equal(5, captured.InitialDamage);
            Assert.Equal("OGN·041/298", row["cardNo"]);
            Assert.Equal(seat == "P1" ? "HOST" : "HIDDEN", row["sourceObjectId"]);
            Assert.Equal(row["sourceObjectId"], captured.Source.ObjectId);
            Assert.Equal(seat == "P1" ? game.State.StackItems.Single().DamageDistribution!.Source.Generation : -1, captured.Source.Generation);
        }
    }

    [Fact]
    public async Task ElderDragonDoesNotPublishAReturnedTargetAsALocationKey()
    {
        const string target = "RESCUED-UNIT";
        var state = Put(Create(), "ELDER", "UNL-118/219", "P1", "HAND");
        state = Put(state, target, "OGN·219/298", "P2", "BASE");
        var game = new Driver(Put(state, "RESCUE", "OGN·104/298", "P2", "HAND"));
        await game.Act("P1", new PlayCardCommand("ELDER", "UNL-118/219", []));
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, [target]));
        await game.Act("P1", new PassPriorityCommand());
        await game.Act("P2", new PlayCardCommand("RESCUE", "OGN·104/298", [target]));
        var result = await Resolve(game);
        Assert.Contains(target, game.State.PlayerZones["P2"].Hand);
        Assert.True(Assert.Single(game.State.StackItems).LocationDamage!.TargetLocations!.ContainsKey(target));
        foreach (var seat in new[] { "P1", "P2" })
        {
            var row = Assert.IsType<Dictionary<string, object?>>(Assert.Single(result.Snapshots[seat].Stack));
            var locations = Assert.IsType<LocationDamageContext>(row["locationDamage"]).TargetLocations!;
            Assert.Equal(seat == "P2", locations.ContainsKey(target));
        }
        await game.Top();
        Assert.Contains(target, game.State.PlayerZones["P2"].Hand);
    }

    [Fact]
    public async Task SpriteMotherResolutionPreservesTheEarnedSkillWithoutIdentifyingTheHandCard()
    {
        const string source = "SPRITE-MOTHER", no = "OGN·106/298";
        var game = new Driver(Put(Put(Create(), source, no, "P1", "HAND"), "RETURN", "OGN·104/298", "P1", "HAND"));
        await game.Act("P1", new PlayCardCommand(source, no, [], Destination: "BASE"));
        var skill = Assert.Single(game.State.StackItems);
        await game.Act("P1", new PlayCardCommand("RETURN", "OGN·104/298", [source]));
        await Resolve(game);
        Assert.Contains(source, game.State.PlayerZones["P1"].Hand);
        var result = await Resolve(game);
        foreach (var viewer in new string?[] { "P1", "P2", null })
        {
            var live = GameEventObjectRefProjector.ProjectEvents(result.Events, game.State, viewer);
            var frame = ResolutionResult.BuildViewingFrame(game.State, result.Events, 1, result.ServerTick, selfPlayerId: viewer);
            foreach (var batch in new[] { live, frame.Events })
            {
                var line = Assert.Single(batch, e => e.Kind == "STACK_ITEM_RESOLVED");
                Assert.Equal(no, line.Payload["cardNo"]);
                Assert.Equal(skill.EffectKind, line.Payload["effectKind"]);
                if (viewer == "P1") Assert.Equal(source, line.Payload["sourceObjectId"]);
                else Assert.DoesNotContain(source, JsonSerializer.Serialize(line));
            }
        }
    }

    [Fact]
    public async Task TwoDiscardSkillsUseTheirActualTextInBothOrderingChoices()
    {
        var initial = Put(Put(Create(), "JINX", "OGN·202/298", "P1", "BASE"), "OTHER-JINX", "OGN·202/298", "P1", "BASE");
        initial = LocalDestructionRecallTests.At(initial, "ENEMY", "P2", "BATTLEFIELD", "OTHER");
        var game = new Driver(Put(Put(initial, "SPELL", "VEN·008", "P1", "HAND"), "FODDER", "VEN·049", "P1", "HAND"));
        var result = await game.TryAct("P1", HandDiscardObserverTests.DiscardCost());
        Assert.True(result.Accepted, result.ErrorMessage);
        Assert.Empty(PrivateObjectIdAudit.Leaks(1, result));
        var candidate = Assert.Single(result.Prompts["P1"].Candidates!, c => c.Action == CommandTypes.OrderTriggers);
        var choices = Assert.IsType<ActionPromptChoiceDto[]>(candidate.Metadata!["triggerChoices"]);
        Assert.Equal(2, choices.Length);
        foreach (var choice in choices)
        {
            Assert.Contains("弃牌后活跃，本回合战力 +1", choice.Label);
            Assert.Contains("弃牌后活跃，本回合战力 +1", choice.Reason);
        }
        await game.Act("P1", new OrderTriggersCommand(OrderedTriggerIds: CoreRuleEngine.TriggerResolutionOrderIds(game.State)));
        await game.Top();
        await game.Top();
    }

    [Fact]
    public void ChecksEmbeddedKeysAndTextIncludingEscapedCharacters()
    {
        var ids = new PrivateObjectIdAudit.PrivateIds(["PRIVATE·实例"]);
        Assert.Equal(".objects.<key>", PrivateObjectIdAudit.Find(new { objects = new Dictionary<string, int> { ["prefix-PRIVATE·实例-1"] = 1 } }, ids));
        Assert.Equal(".lines[].text", PrivateObjectIdAudit.Find(new { lines = new[] { new { text = "来自 PRIVATE·实例 的技能" } } }, ids));
        Assert.Null(PrivateObjectIdAudit.Find(new { sourceObjectId = "HIDDEN", cardNo = "OGN·104/298" }, ids));
    }
}
