using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using static Riftbound.ConformanceTests.RadGearTestPosition;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

public sealed class ReturnedCardIdentityPrivacyTests
{
    private const string Source = "PRIVATE-INSTANCE-37";

    private static async Task CheckPrivate(Driver game, string opponent)
    {
        var events = game.Events().Select(row => row.Event).ToArray();
        var replay = MatchReplayRedactor.BuildSpectatorFrame(game.State.RoomId, game.State.Tick, events.Length, events, game.State);
        foreach (var projection in new object[] { game.SnapshotFor(opponent), game.PromptFor(opponent),
            GameEventObjectRefProjector.ProjectEvents(events, game.State, opponent), replay.SpectatorSnapshot, replay.Events })
            Assert.DoesNotContain(Source, JsonSerializer.Serialize(projection));
        var skill = Assert.Single(game.State.StackItems);
        if (skill.SourceObjectId == Source)
        {
            foreach (var view in new[] { game.SnapshotFor(opponent), replay.SpectatorSnapshot })
            {
                var row = JsonSerializer.SerializeToElement(Assert.Single(view.Stack));
                Assert.Equal("HIDDEN", row.GetProperty("sourceObjectId").GetString());
                Assert.Equal(skill.EffectKind, row.GetProperty("effectKind").GetString());
            }
        }
        await game.ColdCheckpoint();
    }

    [Fact]
    public async Task AUnitReturnedForTimeWarpIsHiddenInTheCostReceipt()
    {
        var state = Put(Create(), Source, "OGN·219/298", "P1", "BASE");
        state = Put(state, "VICTIM", "OGN·219/298", "P2", "BATTLEFIELD", "OTHER");
        var game = new Driver(Put(state, "WARP", "RAD·051/167", "P1", "HAND"));
        await game.Act("P1", new PlayCardCommand("WARP", "RAD·051/167", ["VICTIM"],
            OptionalCosts: ["RETURN_FRIENDLY_UNIT:" + Source]));
        Assert.Contains(Source, game.State.PlayerZones["P1"].Hand);
        var history = game.Events().Select(row => row.Event).ToArray();
        var paid = Assert.Single(history, e => e.Kind == "COST_PAID");
        Assert.Contains("RETURN_FRIENDLY_UNIT:" + Source, JsonSerializer.Serialize(paid.Payload["optionalCosts"]));
        var shown = Assert.Single(GameEventObjectRefProjector.ProjectEvents(history, game.State, "P2"), e => e.Kind == "COST_PAID");
        Assert.Contains("RETURN_FRIENDLY_UNIT:HIDDEN", JsonSerializer.Serialize(shown.Payload["optionalCosts"]));
        await CheckPrivate(game, "P2");
        await game.Top();
        await game.Replay();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReturnedPlayAndEntrySourcesRemainPrivateWhileTheirSkillsResolve(bool drake)
    {
        var owner = drake ? "P1" : "P2";
        var state = drake ? Put(Create(), Source, "VEN·048", owner, "HAND")
            : Put(Put(Create(), Source, "UNL-150/219", owner, "BATTLEFIELD", "OTHER"), "ENTER", "OGN·219/298", "P1", "HAND");
        var game = new Driver(Put(state, "RETURN", "OGN·104/298", owner, "HAND"));
        await game.Act("P1", drake ? new PlayCardCommand(Source, "VEN·048", [], Destination: "BASE")
            : new PlayCardCommand("ENTER", "OGN·219/298", [], Destination: "BASE"));
        var skill = Assert.Single(game.State.StackItems);
        Assert.Equal(Source, skill.SourceObjectId);
        Assert.DoesNotContain(Source, skill.StackItemId);
        if (game.State.PriorityPlayerId != owner)
            await game.Act(game.State.PriorityPlayerId!, new PassPriorityCommand());
        await game.Act(owner, new PlayCardCommand("RETURN", "OGN·104/298", [Source]));
        await game.Top();
        Assert.Contains(Source, game.State.PlayerZones[owner].Hand);
        Assert.Equal(skill.StackItemId, Assert.Single(game.State.StackItems).StackItemId);
        await CheckPrivate(game, drake ? "P2" : "P1");
        await game.Top();
        if (drake) Assert.Contains("P1-D0", game.State.PlayerZones[owner].Hand);
        else Assert.Contains("STUNNED", game.State.CardObjects["ENTER"].UntilEndOfTurnEffects);
        await game.Replay();
    }

    private static MatchState EmptyDeck(string player)
    {
        var state = Create();
        foreach (var id in state.PlayerZones[player].MainDeck)
            state = RadUnitEffectTestFixture.Place(state, id, player, "HAND");
        return state;
    }

    [Fact]
    public async Task BurnoutDrawsTheHeroBackBeforeItsPowerfulLastBreathResolves()
    {
        var state = Put(EmptyDeck("P2"), Source, "SFD·167/221", "P2", "BASE");
        state = Put(state, "WEAPON", "SFD·056/221", "P2", "BASE");
        state = state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            ["WEAPON"] = state.CardObjects["WEAPON"] with { AttachedToObjectId = Source } } };
        state = Put(state, "KILL", "OGN·229/298", "P1", "HAND");
        var game = new Driver(CoreRuleEngine.RecomputeRuleDerivedKeywords(Put(state, "MEDITATE", "OGN·048/298", "P2", "HAND")));
        await game.Act("P1", new PlayCardCommand("KILL", "OGN·229/298", [Source]));
        await game.Top();
        var skill = Assert.Single(game.State.StackItems);
        Assert.Equal(5, skill.LastBreathMight!.Might);
        if (game.State.PriorityPlayerId == "P1") await game.Act("P1", new PassPriorityCommand());
        await game.Act("P2", new PlayCardCommand("MEDITATE", "OGN·048/298", []));
        await game.Top();
        Assert.Contains(Source, game.State.PlayerZones["P2"].Hand);
        Assert.DoesNotContain(Source, Assert.Single(game.State.StackItems).StackItemId);
        await CheckPrivate(game, "P1");
        await game.Top();
        Assert.Empty(game.State.StackItems);
        await game.Replay();
    }

    [Fact]
    public async Task PowerfulLastBreathShowsOnlyMightWhenAnotherCapturedUnitReturnsToHand()
    {
        var state = Put(Create(), Source, "OGN·219/298", "P1", "BASE");
        state = Put(state, "HERO", "SFD·167/221", "P1", "BASE");
        state = Put(state, "WEAPON", "SFD·056/221", "P1", "BASE");
        state = state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            ["WEAPON"] = state.CardObjects["WEAPON"] with { AttachedToObjectId = "HERO" } } };
        state = Put(state, "KILL", "OGN·229/298", "P1", "HAND");
        var game = new Driver(CoreRuleEngine.RecomputeRuleDerivedKeywords(Put(state, "RETURN", "OGN·104/298", "P1", "HAND")));
        await game.Act("P1", new PlayCardCommand("KILL", "OGN·229/298", ["HERO"]));
        await game.Top();
        Assert.Contains(Source, Assert.Single(game.State.StackItems).LastBreathMight!.Frame.CardObjects.Keys);
        if (game.State.PriorityPlayerId == "P2") await game.Act("P2", new PassPriorityCommand());
        await game.Act("P1", new PlayCardCommand("RETURN", "OGN·104/298", [Source]));
        await game.Top();
        Assert.Contains(Source, game.State.PlayerZones["P1"].Hand);
        var row = JsonSerializer.SerializeToElement(Assert.Single(game.SnapshotFor("P2").Stack));
        Assert.Equal(5, row.GetProperty("lastBreathMight").GetInt32());
        await CheckPrivate(game, "P2");
        var hand = game.State.PlayerZones["P1"].Hand.Count;
        await game.Top();
        Assert.Equal(hand + 2, game.State.PlayerZones["P1"].Hand.Count);
        await game.Replay();
    }

    [Fact]
    public async Task AResumedPlayRetainsTheOriginalStackAndHistoryIds()
    {
        var game = new Driver(Put(Create(), Source, "VEN·048", "P1", "HAND"));
        await game.Act("P1", new PlayCardCommand(Source, "VEN·048", [], Destination: "BASE"));
        var skill = Assert.Single(game.State.StackItems);
        var history = game.State.CardPlays;
        var oldId = $"STACK-{game.State.Tick}-{Source}";
        var saved = game.State with {
            StackItems = [skill with { StackItemId = oldId }],
            CardPlays = history with {
                Finalized = [Assert.Single(history.Finalized) with { PlayId = oldId }],
                Resolved = [Assert.Single(history.Resolved) with { PlayId = oldId }] } };
        var resumed = new Driver(Assert.IsType<MatchState>(ResumedMatchState.In("RESUMED-DRAKE", saved)));
        await resumed.ColdCheckpoint();
        Assert.Equal(oldId, Assert.Single(resumed.State.StackItems).StackItemId);
        await resumed.Top();
        Assert.Equal(oldId, Assert.Single(resumed.State.CardPlays.Resolved).PlayId);
        Assert.Contains("P1-D0", resumed.State.PlayerZones["P1"].Hand);
        await resumed.Replay();
    }

    [Fact]
    public async Task AResumedPowerfulLastBreathStillResolvesWithItsOriginalId()
    {
        var state = (await PowerfulLastBreathTests.Destroy(ArmamentMightTests.Position(
            gear: "SFD·056/221", unit: "SFD·167/221", power: 2, attached: true))).State;
        var skill = Assert.Single(state.StackItems);
        var oldId = $"ordered-TRIGGER-death-{state.Tick - 1}-0-HOST-{skill.EffectKind}";
        var saved = state with { StackItems = [skill with { StackItemId = oldId }] };
        var resumed = new Driver(Assert.IsType<MatchState>(ResumedMatchState.In("RESUMED-HERO", saved)));
        await resumed.ColdCheckpoint();
        Assert.Equal(oldId, Assert.Single(resumed.State.StackItems).StackItemId);
        await resumed.Top();
        Assert.Equal(2, resumed.State.PlayerZones["P1"].Hand.Count);
        await resumed.Replay();
    }

    [Fact]
    public async Task AnExpiredPreselectionKeepsTheFullPublicImageIdAfterTheTurnChanges()
    {
        const string mirror = "IMAGE-SPELL";
        var state = Put(RengarUnitPlayConfirmationTests.WithLegend(EmptyDeck("P1")), mirror, "UNL-200/219", "P1", "HAND");
        state = Put(state, "MEDITATE", "OGN·048/298", "P1", "HAND");
        var game = new Driver(Put(state, "RETURN", "OGN·104/298", "P1", "HAND"));
        await game.Act("P1", new PlayCardCommand(mirror, "UNL-200/219", ["ALLY"]));
        await game.Top();
        var image = Assert.Single(OfficialTokenReplacementTests.Tokens(game.State)).ObjectId;
        Assert.StartsWith(mirror + "-TOKEN-", image);
        if (CoreRuleEngine.NextTriggerChoiceControllerId(game.State) is { } player)
            await game.Act(player, new OrderTriggersCommand(OrderedTriggerIds: CoreRuleEngine.TriggerResolutionOrderIds(game.State)));
        var target = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        await game.Act("P1", new ChooseCardsCommand(target.ChoiceId, target.ChoiceWindow, ["ALLY"]));
        await game.Top();
        await game.Top();
        Assert.Empty(game.State.StackItems);
        await game.Act("P1", new PlayCardCommand("MEDITATE", "OGN·048/298", []));
        await game.Top();
        Assert.Contains(mirror, game.State.PlayerZones["P1"].Hand);
        await game.Act("P1", new PlayCardCommand("P1-D0", "OGN·219/298", [image], Destination: "BASE"));
        Assert.Equal(image, Assert.Single(Assert.Single(game.State.StackItems).TargetObjectIds));
        await game.Top();
        await game.Act("P1", new PlayCardCommand("RETURN", "OGN·104/298", [image]));
        await game.Top();
        Assert.False(game.State.CardObjects.ContainsKey(image));
        await game.Act("P1", new EndTurnCommand());
        Assert.Equal("P2", game.State.TurnPlayerId);
        var history = game.Events().Select(row => row.Event).ToArray();
        var expiry = Assert.Single(history, e => e.Kind == "UNTIL_END_OF_TURN_EXPIRED");
        Assert.Contains(image, JsonSerializer.Serialize(expiry.Payload["effectIds"]));
        Assert.DoesNotContain(mirror, JsonSerializer.Serialize(game.SnapshotFor("P2")).Replace(image, ""));
        Assert.DoesNotContain(mirror, JsonSerializer.Serialize(game.PromptFor("P2")).Replace(image, ""));
        foreach (var viewer in new[] { "P2", ProjectionViewers.Spectator })
        {
            var shown = Assert.Single(GameEventObjectRefProjector.ProjectEvents(history, game.State, viewer), e => e.Kind == expiry.Kind);
            Assert.Contains(image, JsonSerializer.Serialize(shown.Payload["effectIds"]));
            Assert.DoesNotContain("HIDDEN-TOKEN-", JsonSerializer.Serialize(shown));
            Assert.DoesNotContain(mirror, JsonSerializer.Serialize(shown).Replace(image, ""));
        }
        await game.ColdCheckpoint();
        await game.Replay();
    }
}
