using System.Text.Json;
using Microsoft.AspNetCore.SignalR.Protocol;
using Riftbound.Contracts;
using Riftbound.Engine;
using Riftbound.Persistence;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using static Riftbound.ConformanceTests.OfficialGraveyardRecastTests;

namespace Riftbound.ConformanceTests;

public sealed class MatchViewingTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [Theory]
    [InlineData("P1")]
    [InlineData("P2")]
    public async Task StandbyPaymentAndTerminalDisclosureStayPrivateOnBothWires(string loser)
    {
        var journal = new SealedSubmittedOpeningTests.Journal();
        var initial = StandbyInlineResourcePaymentTests.Position(false);
        var session = new MatchSession(initial, new CoreRuleEngine(), journal);
        using var live = session.CreateSpectatorFeed();
        live.Capture();
        async Task<ResolutionResult> Submit(string player, GameCommand command)
        {
            var result = await session.SubmitAsync(player, "view-" + journal.Entries.Count, command,
                JsonSerializer.SerializeToElement(command, command.GetType(), Json), default);
            Assert.True(result.Accepted, result.ErrorMessage);
            return result;
        }
        var hidden = await Submit("P1", new HideCardCommand("SHADOW", "OGN·135/298", "BATTLEFIELD:F",
            ["STANDBY_A", "RECYCLE_RUNE:HIDE-RUNE"]));
        var ended = await Submit(loser, new SurrenderCommand());
        foreach (var result in new[] { hidden, ended })
        {
            Assert.True(live.Updates.TryRead(out var message));
            var streamed = message.Frame.Value;
            Assert.True(JsonElement.DeepEquals(JsonSerializer.SerializeToElement(View(result), Json),
                JsonSerializer.SerializeToElement(streamed with { Snapshot = streamed.Snapshot! with { Clock = null } }, Json)));
        }
        EventPrivacyGuard.AssertJournal(journal.Entries);
        FullGameEndToEndTests.AssertNoHiddenZoneLeak(ended);
        Assert.Contains("SHADOW", ended.Snapshots["P2"].Table!.Players.Single(p => p.PlayerId == "P1").Zones.Battlefields);
        AssertStandbyViews(hidden, "OGN·135/298");
        AssertStandbyViews(ended, "OGN·135/298");
        foreach (var frame in Views(hidden))
        {
            var cost = Assert.Single(frame.Events, e => e.Kind == "COST_PAID");
            Assert.Equal(1, cost.Payload["totalPowerCost"]);
            Assert.Equal(new[] { "UNL-R03" }, Assert.IsType<string[]>(cost.Payload["recycledRuneCardNos"]));
            Assert.DoesNotContain("HIDE-RUNE", JsonSerializer.Serialize(frame, Json));
        }
        var publicView = View(hidden);
        var paid = Assert.Single(publicView.Events, e => e.Kind == "COST_PAID");
        Assert.False(paid.Payload.ContainsKey("paymentId"));
        Assert.Contains(publicView.Events, item => item.Kind == "RUNE_RECYCLED");
        Assert.DoesNotContain("HIDE-RUNE", JsonSerializer.Serialize(publicView, Json));
        var placement = Assert.Single(publicView.Events, item => item.Kind == "CARD_HIDDEN");
        Assert.Equal("F", placement.Payload["battlefieldObjectId"]);
        Assert.False(placement.Payload.ContainsKey("sourceObjectId"));
    }

    [Fact]
    public async Task PublicHandRevealShowsFacesForThatEventOnlyAndNeverLinksToPrivateObjects()
    {
        var shown = await OfficialRevealedHandChoiceTests.Open();
        var done = await OfficialRevealedHandChoiceTests.Select(shown.State, "SPELL");
        Assert.NotEmpty(shown.Snapshots["P1"].Table!.Players.Single(p => p.PlayerId == "P2").Zones.Hand);
        AssertSeatViews(shown.State, shown.Events);
        AssertSeatViews(done.State, done.Events);
        foreach (string? viewer in new string?[] { null, "P1" })
        {
            var frame = View(shown, viewer);
            var reveal = Assert.Single(frame.Events, e => e.Kind == "HAND_REVEALED");
            var expected = shown.State.PlayerZones["P2"].Hand.Select(id => shown.State.CardObjects[id].CardNo)
                .Order(StringComparer.Ordinal).ToArray();
            Assert.Equal(expected, Assert.IsType<string[]>(reveal.Payload["revealedCardNos"]));
            var after = View(done, viewer);
            Assert.DoesNotContain(after.Events, item => item.Payload.ContainsKey("revealedCardNos"));
            Assert.Empty(frame.Snapshot!.Table.Players.Single(p => p.PlayerId == "P2").Zones.Hand);
        }
    }

    [Fact]
    public async Task EvenTheActingSeatDoesNotReceiveLookAtTopCandidatesOrPrivateTimingIds()
    {
        const string face = "UNL-063/219";
        var initial = OfficialInsightAndSpellLockTests.Position(face);
        var play = await Act(initial, "P1", OfficialInsightAndSpellLockTests.Play(face));
        var pending = await OfficialInsightAndSpellLockTests.ResolveTop(play.State);
        Assert.Contains("D1", pending.State.PendingCardChoice!.LegalObjectIds);
        AssertSeatViews(play.State, play.Events);
        AssertSeatViews(pending.State, pending.Events);
        var frame = View(play);
        var stack = JsonSerializer.SerializeToElement(Assert.Single(frame.Snapshot!.Stack), Json);
        Assert.Equal("C", stack.GetProperty("sourceObjectId").GetString());
        Assert.Equal(face, stack.GetProperty("cardNo").GetString());
        Assert.NotEqual(play.State.StackItems.Single().StackItemId, stack.GetProperty("stackItemId").GetString());
        var played = Assert.Single(frame.Events, e => e.Kind == "CARD_PLAYED");
        Assert.Contains(played.ObjectRefs!, item => item.ObjectId == "C" && item.CardNo == face);
        Assert.DoesNotContain(pending.State.PendingCardChoice.ChoiceId, JsonSerializer.Serialize(View(pending, "P1"), Json));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task InsightCompletionIncludesOnlyTheSeat(bool recycle)
    {
        const string face = "UNL-063/219";
        var play = await Act(OfficialInsightAndSpellLockTests.Position(face), "P1", OfficialInsightAndSpellLockTests.Play(face));
        var pending = await Top(play.State);
        var done = await Act(pending.State, "P1", new ChooseCardsCommand(pending.State.PendingCardChoice!.ChoiceId,
            "INSIGHT", recycle ? ["D1"] : []));
        AssertSeatViews(done.State, done.Events);
        foreach (var frame in Views(done))
        {
            var completed = Assert.Single(frame.Events, e => e.Kind == "INSIGHT_COMPLETED");
            Assert.Equal("已完成洞察", completed.Description);
            Assert.Equal("P1", Assert.Single(completed.Payload).Value);
            Assert.Null(completed.ObjectRefs);
            Assert.DoesNotContain("D1", WireStrings(JsonSerializer.SerializeToElement(frame.Events, Json)));
        }
    }

    [Fact]
    public async Task ImageCreationUsesTheTokenFaceAndHidesCopyContext()
    {
        var cast = await Act(OfficialCopyIdentityTests.Position(), "P1", new PlayCardCommand("C", "UNL-200/219", ["TARGET"]));
        var created = await Top(cast.State);
        var copied = await Top(created.State);
        AssertSeatViews(created.State, created.Events);
        foreach (var frame in Views(created))
        {
            var token = Assert.Single(frame.Events, e => e.Kind == "UNIT_TOKEN_CREATED");
            Assert.Equal("C-TOKEN-001", token.Payload["tokenObjectId"]);
            Assert.Equal(P6TokenFactoryCatalog.ImageTokenCardNo, token.Payload["tokenCardNo"]);
            Assert.Contains(token.ObjectRefs!, r => r.ObjectId == "C-TOKEN-001" && r.CardNo == P6TokenFactoryCatalog.ImageTokenCardNo);
            Assert.False(Assert.Single(frame.Events, e => e.Kind == "REFLEXIVE_COPY_CREATED").Payload.ContainsKey("reflexiveCopyContext"));
        }
        GameLogTextTests.AssertViewingText(copied.State, copied.Events, "UNIT_COPY_RESOLVED");
    }

    [Fact]
    public async Task PrintedPaymentIncludesManaColouredPowerAndExperience()
    {
        var result = await Act(AmbushPermissionTests.Position(), "P1", AmbushPermissionTests.Poppy());
        AssertSeatViews(result.State, result.Events);
        foreach (var frame in Views(result))
        {
            var cost = Assert.Single(frame.Events, e => e.Kind == "COST_PAID").Payload;
            Assert.Equal(3, cost["totalManaCost"]);
            Assert.Equal(1, cost["totalPowerCost"]);
            Assert.Equal(1, Assert.IsAssignableFrom<IReadOnlyDictionary<string, int>>(cost["powerByTrait"])[RuneTrait.Yellow]);
            Assert.Equal(3, cost["experienceCost"]);
        }
    }

    [Theory]
    [InlineData("ABILITY-RUNE-1", "ABILITY-RUNE-2")]
    [InlineData("ABILITY-RUNE-2", "ABILITY-RUNE-1")]
    public async Task RecycledFacesAreSortedRegardlessOfActionOrderAndSessionRestore(string first, string second)
    {
        const string skill = LegendActionAbilityCatalog.RenektonLegendAbilityId;
        var card = LegendActionAbilityCatalog.SourceCardNosForAbility(skill)[0];
        var initial = AbilityRunePaymentTests.Runes(LegendAttachmentTests.PositionFor(card));
        initial = initial with { CardObjects = new Dictionary<string, CardObjectState>(initial.CardObjects) {
            ["ABILITY-RUNE-2"] = initial.CardObjects["ABILITY-RUNE-2"] with {
                CardNo = "OGN·007/298", Tags = [CardObjectTags.RuneCard, "COLOR:red"] } } };
        // Run the very same accepted commands continuously and with a cold session between them.
        var game = new StandbyDefendObserverTests.Driver(initial);
        await game.Act("P1", new TapRuneCommand("ABILITY-RUNE-1"));
        using var restored = game.Session.CreateSpectatorFeed();
        restored.Capture();
        var result = await game.Act("P1", new LegendActCommand("LEGEND", skill, [],
            ["RECYCLE_RUNE:" + first, "RECYCLE_RUNE:" + second]));
        Assert.True(restored.Updates.TryRead(out var after));
        var live = new MatchSession(initial, new CoreRuleEngine(), new SealedSubmittedOpeningTests.Journal());
        ResolutionResult? continuous = null;
        foreach (var entry in game.Commands())
        {
            var raw = entry.RawCommand!.Value;
            continuous = await live.SubmitAsync(entry.PlayerId, entry.ClientIntentId, GameCommandJsonMapper.Map(raw), raw, default);
            Assert.True(continuous.Accepted, continuous.ErrorMessage);
        }
        Assert.Equal(JsonSerializer.Serialize(View(continuous!).Events, Json), JsonSerializer.Serialize(after.Frame.Value.Events, Json));
        AssertSeatViews(result.State, result.Events);
        foreach (var seat in initial.Seats.Keys)
        {
            var liveEvents = GameEventObjectRefProjector.ProjectEvents(result.Events, result.State, seat);
            foreach (var id in new[] { first, second })
            {
                var recycled = Assert.Single(liveEvents, e => e.Kind == "RUNE_RECYCLED" && Equals(e.Payload["sourceObjectId"], id));
                Assert.Equal(initial.CardObjects[id].CardNo, recycled.Payload["cardNo"]);
            }
        }
        foreach (var viewer in new string?[] { null, "P1", "P2" })
        {
            var events = View(result, viewer).Events;
            Assert.Equal(JsonSerializer.Serialize(View(continuous!, viewer).Events, Json), JsonSerializer.Serialize(events, Json));
            var paid = Assert.Single(events, e => e.Kind == "COST_PAID");
            Assert.Equal(new[] { "OGN·007/298", "OGN·228/298" }, Assert.IsType<string[]>(paid.Payload["recycledRuneCardNos"]));
            Assert.DoesNotContain("ABILITY-RUNE-", JsonSerializer.Serialize(events, Json));
            Assert.All(events.Where(e => e.Kind is "RUNE_RECYCLED" or "POWER_GAINED"), e =>
            {
                Assert.DoesNotContain("红色", e.Description);
                Assert.DoesNotContain("紫色", e.Description);
                Assert.Null(e.ObjectRefs);
            });
        }
    }

    [Fact]
    public async Task TapAndRecycleInOnePaymentKeepsBothFacesButNeitherInstance()
    {
        var game = new StandbyDefendObserverTests.Driver(AbilityRunePaymentTests.Runes(LegendAttachmentTests.PositionFor("VEN·149")));
        using var feed = game.Session.CreateSpectatorFeed();
        feed.Capture();
        var result = await game.Act("P1", new ActivateAbilityCommand("LEGEND", "EMPOWER:0:0", [], [
            "TAP_RUNE:ABILITY-RUNE-1", "RECYCLE_RUNE:ABILITY-RUNE-1", "TAP_RUNE:ABILITY-RUNE-2", "RECYCLE_RUNE:ABILITY-RUNE-2"]));
        Assert.True(feed.Updates.TryRead(out var message));
        Assert.Equal(JsonSerializer.Serialize(View(result).Events, Json), JsonSerializer.Serialize(message.Frame.Value.Events, Json));
        AssertSeatViews(result.State, result.Events);
        foreach (var frame in Views(result))
        {
            var paid = Assert.Single(frame.Events, e => e.Kind == "COST_PAID");
            Assert.Equal(2, paid.Payload["totalManaCost"]);
            Assert.Equal(2, paid.Payload["totalPowerCost"]);
            Assert.Equal(0, paid.Payload["experienceCost"]);
            Assert.True(paid.Payload.ContainsKey("powerByTrait"));
            foreach (var key in new[] { "tappedRuneCardNos", "recycledRuneCardNos" })
                Assert.Equal(new[] { "OGN·228/298", "OGN·228/298" }, Assert.IsType<string[]>(paid.Payload[key]));
            Assert.Empty(Assert.IsType<string[]>(paid.Payload["tappedRuneObjectIds"]));
            Assert.DoesNotContain("ABILITY-RUNE-", JsonSerializer.Serialize(frame.Events, Json));
        }
    }

    [Fact]
    public async Task VisibleSkillTapAndItsPowerEffectSurviveProjection()
    {
        var game = new StandbyDefendObserverTests.Driver(AbilityRunePaymentTests.Runes(ArmamentMightTests.Position(unit: "VEN·092", power: 4)));
        var result = await game.Act("P1", new ActivateAbilityCommand("HOST", "SELF-MIGHT:0", [], ["TAP_RUNE:ABILITY-RUNE-1"]));
        AssertSeatViews(result.State, result.Events);
        foreach (var frame in Views(result))
        {
            var paid = Assert.Single(frame.Events, e => e.Kind == "COST_PAID");
            Assert.Equal(1, paid.Payload["totalManaCost"]);
            Assert.Equal(new[] { "ABILITY-RUNE-1" }, Assert.IsType<string[]>(paid.Payload["tappedRuneObjectIds"]));
            Assert.Contains(paid.ObjectRefs!, r => r.Role == "符文" && r.ObjectId == "ABILITY-RUNE-1" && r.CardNo == "OGN·228/298");
        }
        var resolved = await game.Top();
        GameLogTextTests.AssertViewingText(resolved.State, resolved.Events, "POWER_MODIFIED_UNTIL_END_OF_TURN");
    }

    internal static IEnumerable<ViewingFrameDto> Views(ResolutionResult result) =>
        result.State.Seats.Keys.Cast<string?>().Prepend(null).Select(viewer => View(result, viewer));

    [Fact]
    public async Task ReturningASourceToHandHidesItWhileItsSkillRemainsOnTheStack()
    {
        var initial = RadGearTestPosition.Put(ApprenticeBlacksmithRevealTests.Position("SFD·022/221", 2),
            "RETURN", "OGN·104/298", "P1", "HAND");
        var game = new VenBasicFlowSpellTests.Driver(initial);
        await ApprenticeBlacksmithRevealTests.Move(game);
        await game.Act("P1", new PlayCardCommand("RETURN", "OGN·104/298", ["SMITH"]));
        await game.Top();
        Assert.Contains("SMITH", game.State.PlayerZones["P1"].Hand);
        var command = game.Commands()[^1];
        var events = game.Events().Where(e => e.Sequence > command.StartedEventSequence).Select(e => e.Event).ToArray();
        AssertSeatViews(game.State, events);
        foreach (string? player in new string?[] { null, "P2" })
        {
            var frame = ResolutionResult.BuildViewingFrame(game.State, events, 1, game.State.Tick, selfPlayerId: player);
            var row = JsonSerializer.SerializeToElement(Assert.Single(frame.Snapshot!.Stack), Json);
            Assert.Equal("HIDDEN", row.GetProperty("sourceObjectId").GetString());
            Assert.Equal(Assert.Single(game.State.StackItems).CardNo, row.GetProperty("cardNo").GetString());
            Assert.DoesNotContain("SMITH", JsonSerializer.Serialize(frame, Json));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SpectatorAndReplayKeepOnlyPublicDamageEffectsForTheForecast(bool replay)
    {
        var state = LocalDestructionRecallTests.At(VenUnitEntryBasicTests.Position("VEN·126"), "ALLY", "P1", "BATTLEFIELD", "BF");
        foreach (var (id, no) in new[] { ("WARD1", "SFD·194/221"), ("WARD2", "SFD·194/221"),
            ("TRAP1", "UNL-013/219"), ("TRAP2", "UNL-013/219"), ("STUN", "OGN·050/298") })
            state = AttackDamageDistributionTests.Spell(state, id, no, "P1");
        var game = new VenBasicFlowSpellTests.Driver(state);
        foreach (var id in new[] { "UNIT", "WARD1", "WARD2", "TRAP1", "TRAP2", "STUN" })
        {
            await game.Act("P1", new PlayCardCommand(id, state.CardObjects[id].CardNo!, ["ALLY"]));
            await game.Top();
        }
        await game.ColdCheckpoint();

        ViewingFrameDto frame;
        if (replay)
        {
            var events = game.Events();
            var batch = events.Where(e => e.Tick == game.State.Tick).Select(e => e.Event).ToArray();
            var index = new ReplayGameIndex(1, ReplayStartKind.Opening, null,
                [new(game.State.Tick, events.Length - batch.Length, events.Length)]);
            frame = Assert.IsType<ViewingFrameDto>(ReplayRead.Frame(game.State.RoomId, NullLogger.Instance, index, 0,
                new(game.State.Tick, events.Length, game.State), batch).Value);
        }
        else
        {
            var session = new MatchSession(game.State, new CoreRuleEngine(), new SealedSubmittedOpeningTests.Journal());
            using var feed = session.CreateSpectatorFeed();
            frame = feed.Capture().Frame.Value;
        }

        JsonElement Ally(IReadOnlyDictionary<string, object?> players) =>
            JsonSerializer.SerializeToElement(players["P1"], Json).GetProperty("objects").GetProperty("ALLY");
        var actual = Ally(frame.Snapshot!.Players);
        var effects = actual.GetProperty("untilEndOfTurnEffects").Deserialize<string[]>()!;
        Assert.Equal(5, effects.Length);
        Assert.Contains("PREVENT_NEXT_DAMAGE_THIS_TURN", effects);
        Assert.Contains("PREVENT_NEXT_DAMAGE_THIS_TURN:2", effects);
        Assert.Contains("DAMAGE_RECEIVED_DOUBLED_THIS_TURN", effects);
        Assert.Contains("DAMAGE_RECEIVED_DOUBLED_THIS_TURN:2", effects);
        Assert.Contains(effects, e => e.StartsWith("DAMAGE_PREVENTION_THIS_TURN:") && e.EndsWith(":7"));
        Assert.Contains("眩晕", actual.GetProperty("tags").Deserialize<string[]>()!);
        foreach (var player in game.State.Seats.Keys)
        {
            var expected = Ally(game.SnapshotFor(player).Players);
            var markers = expected.GetProperty("untilEndOfTurnEffects").Deserialize<string[]>()!;
            Assert.Contains("STUNNED", markers);
            Assert.Equal(markers.Where(e => e != "STUNNED"), effects);
            foreach (var field in new[] { "cardNo", "isFaceDown", "isAttacking", "isDefending", "damage", "effectivePower", "boonCount" })
                Assert.True(JsonElement.DeepEquals(expected.GetProperty(field), actual.GetProperty(field)), field);
            Assert.Equal(expected.TryGetProperty("cannotTakeDamage", out var immune) && immune.GetBoolean(),
                actual.GetProperty("cannotTakeDamage").GetBoolean());
        }
    }

    // The page works out from these who is left after a battle. The engine keeps a stun as a turn effect of the unit,
    // which viewers are not sent: they get the mark.
    [Fact]
    public async Task WatchersAndReplaysSeeWhichUnitIsStunnedAndWhichCannotBeDamaged()
    {
        const string kayn = "OGN·189/298";
        var state = RadGearTestPosition.Put(RadGearTestPosition.Put(RadGearTestPosition.Create(),
            "STUN", "OGN·050/298", "P1", "HAND"), "KAYN", kayn, "P1", "BASE");
        state = state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            ["KAYN"] = state.CardObjects["KAYN"] with { MovementCountThisTurn = 2 } } };
        var game = new VenBasicFlowSpellTests.Driver(state);
        await game.Act("P1", new PlayCardCommand("STUN", "OGN·050/298", ["ENEMY"]));
        await game.Top();
        foreach (string? viewer in new string?[] { null, "P1", "P2" })
        {
            var players = ResolutionResult.BuildViewingFrame(game.State, [], 1, game.State.Tick, selfPlayerId: viewer).Snapshot!.Players;
            JsonElement Card(string player, string id) => JsonSerializer.SerializeToElement(players[player], Json)
                .GetProperty("objects").GetProperty(id);
            string[] Tags(string player, string id) => Card(player, id).GetProperty("tags").Deserialize<string[]>()!;
            Assert.Contains("眩晕", Tags("P2", "ENEMY"));
            Assert.DoesNotContain("眩晕", Tags("P1", "ALLY"));
            Assert.True(Card("P1", "KAYN").GetProperty("cannotTakeDamage").GetBoolean());
            Assert.False(Card("P2", "ENEMY").GetProperty("cannotTakeDamage").GetBoolean());
        }
    }

    internal static void AssertStandbyViews(ResolutionResult result, string face)
    {
        var hash = MatchStateHasher.Hash(result.State);
        AssertSeatViews(result.State, result.Events);
        foreach (string? viewer in new string?[] { null, "P1", "P2" })
        {
            var frame = View(result, viewer);
            var slot = Assert.Single(frame.Snapshot!.Table.Battlefields.SelectMany(field => field.StandbySlots));
            Assert.Equal(viewer == "P1", slot.Visible);
            Assert.Equal(viewer == "P1" ? "SHADOW" : null, slot.ObjectId);
            var objects = JsonSerializer.SerializeToElement(frame.Snapshot.Players["P1"], Json).GetProperty("objects");
            if (viewer == "P1")
                Assert.Empty(objects.GetProperty("SHADOW").GetProperty("untilEndOfTurnEffects").EnumerateArray());
            else
                Assert.False(objects.TryGetProperty("SHADOW", out _));
            var fields = WireStrings(JsonSerializer.SerializeToElement(frame, Json)).ToArray();
            Assert.Equal(viewer == "P1", fields.Contains(face));
            Assert.DoesNotContain(fields, s => s.EndsWith(":SHADOW", StringComparison.Ordinal));
            if (viewer != "P1")
                Assert.DoesNotContain(fields, s => s.Contains(OfficialCardSourceIdentityGroups.DisplayName(face), StringComparison.Ordinal));
        }
        Assert.Equal(hash, MatchStateHasher.Hash(result.State));
    }

    internal static void AssertSeatViews(MatchState state, IReadOnlyList<GameEvent> events)
    {
        var cold = JsonSerializer.Deserialize<MatchState>(JsonSerializer.Serialize(state, Json), Json)!;
        var batch = JsonSerializer.Deserialize<GameEvent[]>(JsonSerializer.Serialize(events, Json), Json)!;
        var (json, messagePack) = GameHubMessagePackTests.Protocols();
        foreach (var viewer in state.Seats.Keys.Cast<string?>().Prepend(null))
        {
            var frame = ResolutionResult.BuildViewingFrame(state, events, 1, state.Tick, selfPlayerId: viewer);
            var game = new ReplayGameIndex(1, ReplayStartKind.Opening, null, [new(cold.Tick, 0, batch.Length)]);
            var restored = Assert.IsType<ViewingFrameDto>(ReplayRead.Frame(cold.RoomId, NullLogger.Instance, game, 0,
                new(cold.Tick, batch.Length, cold), batch, viewer).Value);
            var wire = JsonSerializer.SerializeToElement(frame, Json);
            Assert.True(JsonElement.DeepEquals(wire, JsonSerializer.SerializeToElement(restored, Json)));
            foreach (var protocol in new[] { json, messagePack })
            {
                var decoded = GameHubMessagePackTests.ReadInvocation(protocol,
                    new InvocationMessage("ViewingFrame", [frame]), typeof(JsonElement));
                Assert.True(JsonElement.DeepEquals(wire, Assert.IsType<JsonElement>(Assert.Single(decoded.Arguments))));
            }

            // Derive forbidden IDs from the authoritative zones, independent of
            // the implementation. Include dictionary keys and nested event refs.
            var strings = WireStrings(wire).ToHashSet(StringComparer.Ordinal);
            foreach (var key in new[] { "prompt", "queuedDeck", "sealedPool", "lockedDeck", "pendingPayment",
                "sideboardCounts", "pendingCardChoice", "rewindTargets", "choiceId", "paymentId", "triggerId",
                "rngCursor", "seed", "ruleInputs", "authoritativeStateHash", "setAsidePositions" })
                Assert.DoesNotContain(key, strings);
            foreach (var (player, zones) in state.PlayerZones)
            {
                var seat = frame.Snapshot!.Table.Players.Single(p => p.PlayerId == player);
                Assert.Equal(player == viewer, seat.IsViewer);
                Assert.Equal(viewer is null ? "spectator" : player == viewer ? "self" : "opponent", seat.Perspective);
                Assert.Equal(player == viewer ? zones.Hand : [], seat.Zones.Hand);
                Assert.Equal(player == viewer ? 0 : zones.Hand.Count, seat.Zones.HandHidden);
                foreach (var id in zones.MainDeck.Concat(zones.RuneDeck).Concat(player == viewer ? [] : zones.Hand))
                    Assert.DoesNotContain(id, strings);
            }
            foreach (var card in state.CardObjects.Values.Where(card => card.IsFaceDown && card.ControllerId != viewer))
                Assert.DoesNotContain(card.ObjectId, strings);
        }
    }

    private static ViewingFrameDto View(ResolutionResult result, string? viewer = null) =>
        ResolutionResult.BuildViewingFrame(result.State, result.Events, 1, result.State.Tick, selfPlayerId: viewer);

    private static IEnumerable<string> WireStrings(JsonElement item)
    {
        switch (item.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var field in item.EnumerateObject())
                {
                    yield return field.Name;
                    foreach (var text in WireStrings(field.Value)) yield return text;
                }
                break;
            case JsonValueKind.Array:
                foreach (var value in item.EnumerateArray())
                    foreach (var text in WireStrings(value)) yield return text;
                break;
            case JsonValueKind.String:
                yield return item.GetString()!;
                break;
        }
    }
}
