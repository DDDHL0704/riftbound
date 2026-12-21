using System.Text.Json;
using Microsoft.AspNetCore.SignalR.Protocol;
using Riftbound.Contracts;
using Riftbound.Engine;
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
            Assert.Null(row.GetProperty("cardNo").GetString());
            Assert.DoesNotContain("SMITH", JsonSerializer.Serialize(frame, Json));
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
            var restored = ResolutionResult.BuildViewingFrame(cold, batch, 1, state.Tick, selfPlayerId: viewer);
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
