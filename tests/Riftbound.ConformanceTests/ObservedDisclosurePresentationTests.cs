using System.Text.Json;
using System.Text.Json.Nodes;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed class ObservedDisclosurePresentationTests
{
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task OnlyAPublicRevealTellsEveryoneThatAnObservedCardIsBeingDecided(bool reveal)
    {
        var (initial, driver) = await Open(reveal);
        var choice = Assert.IsType<RuleChoiceContinuation>(driver.State.PendingRuleChoice);
        Assert.Equal("DECK_OBSERVATION_BANISH", choice.Request.Kind);
        Assert.Equal(reveal, choice.Request.Preview!.DeckObservationView!.Public);
        var prompts = ResolutionResult.BuildPrompts(driver.State);
        var candidate = Assert.Single(prompts["P1"].Candidates!, c => c.Action == CommandTypes.PayCost);
        Assert.Contains(reveal ? "展示" : "查看", prompts["P1"].Reason);
        Assert.Contains(reveal ? "展示" : "查看", Assert.Single(candidate.SelectionSteps!).Label);
        Assert.DoesNotContain(prompts["P2"].Candidates!, c => c.Action == CommandTypes.PayCost && c.Enabled);
        var snapshots = ResolutionResult.BuildSnapshots(driver.State);
        foreach (var snapshot in snapshots.Values.Append(ResolutionResult.BuildSpectatorSnapshot(driver.State)))
        {
            var payment = JsonSerializer.SerializeToElement(snapshot.Timing).GetProperty("pendingPayment");
            var asked = ReferenceEquals(snapshot, snapshots["P1"]);
            // A look only ever pauses for one card, so the pause itself would say that the player has seen it.
            if (!reveal && !asked) { Assert.Equal(JsonValueKind.Null, payment.ValueKind); continue; }
            Assert.Equal(reveal ? "REVEAL" : "LOOK", payment.GetProperty("deckObservationKind").GetString());
            Assert.Equal(asked ? "DECK_OBSERVATION_BANISH" : null, payment.GetProperty("choiceKind").GetString());
        }
        // A card found by a private look stays unknown to the opponent, also in the log.
        var latest = driver.Events().Where(e => e.Tick == driver.State.Tick).Select(e => e.Event).ToArray();
        var logged = GameEventObjectRefProjector.ProjectEvents(latest, driver.State, "P2").Where(e => e.Kind == "RULE_CHOICE_REQUESTED").ToArray();
        Assert.Equal(reveal ? 1 : 0, logged.Length);
        Assert.All(logged, item => Assert.Contains("放逐", item.Description));
        ArmamentMightTests.PublicRecovery(driver.State);
        await RideTheWindCurrentMovementTests.Replay(initial, driver);
    }

    public static IEnumerable<object[]> ViewAttacks()
    {
        foreach (var reveal in new[] { false, true })
        foreach (var viewer in new[] { "P1", "P2", "SPECTATOR" })
        foreach (var mutation in new[] { "MISSING", "FLIP", "INVALID", "NUMBER", "NULL" })
            // Everyone but the player who looks is shown no payment at all. The other mutations add one.
            if (reveal || viewer == "P1" || mutation != "MISSING") yield return [reveal, viewer, mutation];
    }

    [Theory]
    [MemberData(nameof(ViewAttacks))]
    public async Task IndependentRecoveryRejectsForgedObservationDisclosureOnEitherPlayerAndSpectator(bool reveal, string viewer, string mutation)
    {
        var (_, driver) = await Open(reveal);
        var state = driver.State;
        var snapshots = ResolutionResult.BuildSnapshots(state); var prompts = ResolutionResult.BuildPrompts(state);
        var views = state.Seats.Keys.ToDictionary(id => id, id => new RecoveredPlayerView(id, state.Tick, 0, snapshots[id], state.Tick, 0, prompts[id]));
        var spectator = MatchReplayRedactor.BuildSpectatorFrame(state.RoomId, state.Tick, 0, [], state);
        Assert.Empty(MatchRecoveryValidator.ValidateComponentStateAndViews(state, views, spectator));
        var original = viewer == "SPECTATOR" ? spectator.SpectatorSnapshot : snapshots[viewer];
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var node = JsonSerializer.SerializeToNode(original, options)!;
        if (node["timing"]!["pendingPayment"] is not JsonObject payment) node["timing"]!["pendingPayment"] = payment = [];
        if (mutation == "MISSING") payment.Remove("deckObservationKind");
        else payment["deckObservationKind"] = mutation switch {
            "FLIP" => JsonValue.Create(reveal ? "LOOK" : "REVEAL"),
            "INVALID" => JsonValue.Create("PUBLIC"), "NUMBER" => JsonValue.Create(1),
            "NULL" => null, _ => throw new InvalidOperationException(mutation) };
        var forged = JsonSerializer.Deserialize<SnapshotDto>(node.ToJsonString(), options)!;
        if (viewer == "SPECTATOR") spectator = spectator with { SpectatorSnapshot = forged };
        else views[viewer] = views[viewer] with { Snapshot = forged };
        var errors = MatchRecoveryValidator.ValidateComponentStateAndViews(state, views, spectator);
        Assert.Contains(errors, error => error.Contains("deck observation disclosure kind", StringComparison.Ordinal));
    }

    private static async Task<(MatchState Initial, StandbyDefendObserverTests.Driver Driver)> Open(bool reveal)
    {
        var initial = reveal ? PakaaProtectorRevealTests.ControlledJournalPosition(DeckObservationPlayTests.Nocturne)
            : DeckObservationPlayTests.Position();
        var driver = new StandbyDefendObserverTests.Driver(initial);
        if (reveal) await PakaaProtectorRevealTests.Move(driver);
        else await driver.Act("P1", new PlayCardCommand("TRICK", "OGN·183/298", []));
        await driver.Top();
        return (initial, driver);
    }
}
