using System.Text.Json;
using Riftbound.Api.Hubs;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;
using static Riftbound.ConformanceTests.RadGearTestPosition;

namespace Riftbound.ConformanceTests;

public sealed class SpellChoiceRemakePromptTests
{
    private const string Reversal = ReversalTargetChoiceTests.Card;
    private const string Strength = "SFD·034/221";
    private const string Starfall = "OGN·029/298";

    [Fact]
    public async Task EchoedReversalNamesTheSpellBeingEditedOnEachQuestion()
    {
        var state = Position(Strength) with { UntilEndOfTurnEffects = [EchoCostRules.GrantPrefix + "P2"] };
        var game = new Driver(Put(state, "WALL", "OGN·064/298", "P1", "HAND"));
        await game.Act("P1", new PlayCardCommand("SPELL", Strength, ["ALLY"]));
        var strength = Assert.Single(game.State.StackItems).StackItemId;
        await game.Act("P1", new PlayCardCommand("WALL", "OGN·064/298", [strength]));
        var wall = game.State.StackItems[^1].StackItemId;
        await game.Act("P1", new PassPriorityCommand());
        await game.PlayQuoted("P2", new("REVERSAL", Reversal, [wall], OptionalCosts: ["ECHO"],
            RepeatChoices: [new("", [strength])]));
        await game.Top();

        var first = await Question(game);
        Assert.Equal(wall, first.StackItemId);
        Assert.Equal([strength], Assert.Single(first.Executions).TargetObjectIds);
        await Answer(game, "KEEP_ALL");
        var second = await Question(game);
        Assert.Equal(strength, second.StackItemId);
        Assert.Equal("SAVAGE_STRENGTH_POWER_PLUS_2", Assert.Single(second.Executions).EffectKind);
        await Edit(game, "TARGET", 0, "ENEMY");
        await Answer(game, "CONFIRM");
        Assert.Equal(["ENEMY"], game.State.StackItems.Single(s => s.StackItemId == strength).TargetObjectIds);
        await game.ColdCheckpoint();
    }

    [Fact]
    public async Task AResumedDraftIsOnlyInTheChoosersLivePromptNotTheBaselineOrReport()
    {
        var game = await Open(Position(Strength), Strength, ["ALLY"]);
        await Edit(game, "TARGET", 0, "ENEMY");
        var storage = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var saved = JsonSerializer.SerializeToElement(game.State, storage).Deserialize<MatchState>(storage)!;
        var resumed = Assert.IsType<MatchState>(ResumedMatchState.In("NEW-ROOM", saved));
        var room = await new InMemoryMatchSessionRegistry(new CoreRuleEngine(), NoopMatchJournal.Instance)
            .CreateDevelopmentResumeAsync(resumed.RoomId, resumed, default);

        // The resume baseline serializes each player's rebuilt prompt with the web JSON defaults.
        var baseline = ResolutionResult.BuildPrompts(resumed)["P2"];
        Assert.NotNull(baseline.SpellChoiceRemake);
        Assert.False(JsonSerializer.SerializeToElement(baseline, storage).TryGetProperty("spellChoiceRemake", out _));
        var wire = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        PromptWireProjection.Configure(wire);
        var report = await room.CaptureIssuePromptAsync("P2", default);
        Assert.NotNull(report);
        Assert.Null(report.Value.Prompt.SpellChoiceRemake);
        Assert.False(JsonSerializer.SerializeToElement(report.Value.Prompt, wire).TryGetProperty("spellChoiceRemake", out _));
        var live = JsonSerializer.SerializeToElement(room.PromptFor("P2"), wire).GetProperty("spellChoiceRemake");
        Assert.Equal("ENEMY", live.GetProperty("executions")[0].GetProperty("targetObjectIds")[0].GetString());
    }

    [Fact]
    public async Task AlphaStrikeUsesTheNewAttackersMightForConfirmationAndDamage()
    {
        const string alpha = AlphaStrikeReflexiveExperienceTests.Alpha;
        var state = AlphaStrikeReflexiveExperienceTests.Position(power: 4, enemies: 1);
        state = Put(state, "FIELD", "OGN·219/298", "P1", "BATTLEFIELD", "BF");
        state = Put(state, "ATTACKER", "OGN·175/298", "P2", "BASE");
        state = Put(state, "REVERSAL", Reversal, "P2", "HAND");
        var game = await Open(state, alpha, ["SOURCE", "E0"]);
        await Edit(game, "TARGET", 0, "ATTACKER");
        await Edit(game, "TARGET", 1, "FIELD");
        var draft = await Question(game);
        Assert.Equal([true, true], Assert.Single(draft.Executions).TargetLegal);
        Assert.Contains("CONFIRM", draft.OptionsById.Keys);
        await Answer(game, "CONFIRM");
        Assert.Equal(["ATTACKER", "FIELD"], Assert.Single(game.State.StackItems).TargetObjectIds);
        await game.Top();
        var damage = Assert.Single(game.Events(), e => e.Event.Kind == "DAMAGE_APPLIED").Event.Payload;
        Assert.Equal("ATTACKER", damage["damageSourceObjectId"]);
        Assert.Equal("FIELD", damage["targetObjectId"]);
        Assert.Equal(3, damage["damage"]);
        Assert.Equal(3, game.State.CardObjects["FIELD"].Damage);
        await game.ColdCheckpoint();
    }

    [Fact]
    public async Task RemovingTheFirstPiercingLightTargetRechecksTheNewFirstSlot()
    {
        const string light = "SFD·023/221";
        var game = await Open(Position(light), light, ["FIELD", "ALLY"]);
        await Edit(game, "REMOVE", 0, null);
        var draft = await Question(game);
        var execution = Assert.Single(draft.Executions);
        Assert.Equal(["ALLY"], execution.TargetObjectIds);
        Assert.Equal([false], execution.TargetLegal);
        Assert.DoesNotContain("CONFIRM", draft.OptionsById.Keys);
        await Edit(game, "TARGET", 0, "FIELD");
        await Answer(game, "CONFIRM");
        await game.ColdCheckpoint();
    }

    [Fact]
    public async Task ChangingCrescentStrikesBattlefieldInvalidatesTheRetainedUnit()
    {
        const string crescent = "UNL-072/219";
        var state = Put(Position(crescent), "THEIRS", "OGN·219/298", "P2", "BATTLEFIELD", "OTHER");
        var game = await Open(state, crescent, ["OTHER", "THEIRS"]);
        await Edit(game, "TARGET", 0, "BF");
        await Edit(game, "TARGET", 1, "FIELD");
        Assert.Equal([true, true], Assert.Single((await Question(game)).Executions).TargetLegal);
        await Edit(game, "TARGET", 0, "OTHER");
        var draft = await Question(game);
        var execution = Assert.Single(draft.Executions);
        Assert.Equal(["OTHER", "FIELD"], execution.TargetObjectIds);
        Assert.Equal([true, false], execution.TargetLegal);
        Assert.DoesNotContain("CONFIRM", draft.OptionsById.Keys);
        await Answer(game, "KEEP_ALL");
        await game.ColdCheckpoint();
    }

    [Fact]
    public async Task StarfallKeepsBothOccurrencesOfTheSameUnit()
    {
        var game = await Open(Position(Starfall), Starfall, ["ALLY", "ALLY"]);
        var execution = Assert.Single((await Question(game)).Executions);
        Assert.Equal(["ALLY", "ALLY"], execution.TargetObjectIds);
        Assert.Equal([true, true], execution.TargetLegal);
        await Answer(game, "CONFIRM");
        Assert.Equal(["ALLY", "ALLY"], Assert.Single(game.State.StackItems).TargetObjectIds);
        await game.ColdCheckpoint();
    }

    [Fact]
    public async Task AConflictWithTheFirstBattlefieldDoesNotInvalidateTheNextMatchingTarget()
    {
        const string spell = "RAD·006/167";
        var state = Put(Position(spell), "SECOND", "OGN·219/298", "P1", "BATTLEFIELD", "BF");
        state = Put(state, "THIRD", "OGN·219/298", "P1", "BATTLEFIELD", "BF");
        state = Put(state, "AWAY", "OGN·219/298", "P2", "BATTLEFIELD", "OTHER");
        var game = await Open(state, spell, ["FIELD", "SECOND", "THIRD"]);
        await Edit(game, "TARGET", 1, "AWAY");
        var draft = await Question(game);
        Assert.Equal([true, false, true], Assert.Single(draft.Executions).TargetLegal);
        Assert.DoesNotContain("CONFIRM", draft.OptionsById.Keys);
        await Answer(game, "KEEP_ALL");
    }

    [Fact]
    public async Task ATargetReturnedToTheOpponentsHandKeepsItsSlotWithoutAnId()
    {
        var state = Put(Position(Starfall), "RETURN", "OGN·104/298", "P1", "HAND");
        var game = await PlayReversal(state, Starfall, ["ALLY", "ENEMY"]);
        await game.Act("P2", new PassPriorityCommand());
        await game.Act("P1", new PlayCardCommand("RETURN", "OGN·104/298", ["ALLY"]));
        await game.Top();
        Assert.Contains("ALLY", game.State.PlayerZones["P1"].Hand);
        await game.Top();
        var draft = await Question(game);
        var execution = Assert.Single(draft.Executions);
        Assert.Equal(new string?[] { null, "ENEMY" }, execution.TargetObjectIds);
        Assert.Equal([false, true], execution.TargetLegal);
        Assert.DoesNotContain("ALLY", JsonSerializer.Serialize(draft));
        await Edit(game, "TARGET", 0, "FIELD");
        await Answer(game, "CONFIRM");
    }

    [Fact]
    public async Task ReturningWithTheSameIdRequiresChoosingTheNewUnitAgain()
    {
        var state = Put(Position(Strength), "HUNT", "UNL-184/219", "P1", "HAND");
        var game = await PlayReversal(state, Strength, ["ALLY"]);
        var original = game.State.StackItems[0].TargetGenerations!["ALLY"];
        await game.Act("P2", new PassPriorityCommand());
        await game.PlayQuoted("P1", new("HUNT", "UNL-184/219", ["ALLY"]));
        await game.Top();
        await game.PlayQuoted("P1", new("ALLY", "OGN·219/298", [], Destination: "BATTLEFIELD:BF"));
        var current = game.State.CardObjects["ALLY"].ObjectGeneration;
        Assert.True(current > original);
        await game.Top();
        var draft = await Question(game);
        var target = Assert.Single(draft.Executions);
        Assert.Equal(["ALLY"], target.TargetObjectIds);
        Assert.Equal([false], target.TargetLegal);
        Assert.DoesNotContain("CONFIRM", draft.OptionsById.Keys);
        await Edit(game, "TARGET", 0, "ALLY");
        Assert.Equal([true], Assert.Single((await Question(game)).Executions).TargetLegal);
        await Answer(game, "CONFIRM");
        Assert.Equal(current, Assert.Single(game.State.StackItems).TargetGenerations!["ALLY"]);
    }

    [Fact]
    public async Task EachMovementDestinationIsCheckedAgainstItsOwnTarget()
    {
        var state = await RebuttalRulesTests.Open(spell: "UNL-202/219", targets: ["R-OTHER", "R-TARGET"],
            movementDestinations: ["BATTLEFIELD:F", "BATTLEFIELD:F"]);
        state = await RebuttalRulesTests.Choose(state, "PAY:ANY");
        var draft = ResolutionResult.BuildPrompts(state)["P2"].SpellChoiceRemake!;
        var edit = Assert.Single(draft.OptionsById, pair => pair.Value == new SpellChoiceRemakeOptionDto(
            "DESTINATION", 0, 0, "BASE:P2"));
        state = await RebuttalRulesTests.Choose(state, edit.Key);
        var execution = Assert.Single(ResolutionResult.BuildPrompts(state)["P2"].SpellChoiceRemake!.Executions);
        Assert.Equal(["BASE:P2", "BATTLEFIELD:F"], execution.MovementDestinations);
        Assert.Equal([false, true], execution.MovementDestinationLegal);
    }

    private static MatchState Position(string spell)
    {
        var state = Put(Create(), "FIELD", "OGN·219/298", "P1", "BATTLEFIELD", "BF");
        return Put(Put(state, "SPELL", spell, "P1", "HAND"), "REVERSAL", Reversal, "P2", "HAND");
    }

    private static async Task<Driver> Open(MatchState state, string spell, string[] targets)
    {
        var game = await PlayReversal(state, spell, targets);
        await game.Top();
        return game;
    }

    private static async Task<Driver> PlayReversal(MatchState state, string spell, string[] targets)
    {
        var game = new Driver(state);
        await game.Act("P1", new PlayCardCommand("SPELL", spell, targets));
        await game.Act("P1", new PassPriorityCommand());
        await game.Act("P2", new PlayCardCommand("REVERSAL", Reversal, [Assert.Single(game.State.StackItems).StackItemId]));
        return game;
    }

    private static Task Answer(Driver game, string id) =>
        game.Act("P2", new PayCostCommand(game.State.PendingRuleChoice!.Request.Id, "RULE_REPLACEMENT", [id]));

    private static Task Edit(Driver game, string kind, int position, string? value)
    {
        var draft = Assert.IsType<SpellChoiceRemakeDto>(game.PromptFor("P2").SpellChoiceRemake);
        var option = Assert.Single(draft.OptionsById, pair => pair.Value == new SpellChoiceRemakeOptionDto(kind, 0, position, value));
        return Answer(game, option.Key);
    }

    private static async Task<SpellChoiceRemakeDto> Question(Driver game)
    {
        var wire = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        PromptWireProjection.Configure(wire);
        var prompt = ResolutionResult.BuildPrompts(game.State)["P2"];
        var draft = Assert.IsType<SpellChoiceRemakeDto>(prompt.SpellChoiceRemake);
        var options = game.State.PendingRuleChoice!.Request.Options;
        Assert.Equal(options.Select(o => o.Id).Order(), draft.OptionsById.Keys.Order());
        var payload = JsonSerializer.SerializeToElement(prompt, wire);
        var choices = payload.GetProperty("view").GetProperty("metadata").GetProperty("paymentChoices");
        Assert.Equal(options.Select(o => (o.Id, o.Label)), choices.EnumerateArray().Select(c =>
            (c.GetProperty("id").GetString()!, c.GetProperty("label").GetString()!)));
        var json = payload.GetProperty("spellChoiceRemake");
        Assert.Equal(draft.StackItemId, json.GetProperty("stackItemId").GetString());
        Assert.Null(game.PromptFor("P1").SpellChoiceRemake);
        var events = game.Events().Where(e => e.Tick == game.State.Tick).Select(e => e.Event).ToArray();
        var replay = MatchReplayRedactor.BuildSpectatorFrame(game.State.RoomId, game.State.Tick,
            game.Events()[^1].Sequence, events, game.State);
        foreach (var view in new object?[] { game.PromptFor("P1"), game.SnapshotFor("P2"), events,
            ResolutionResult.BuildSpectatorSnapshot(game.State), replay,
            ResolutionResult.BuildViewingFrame(game.State, events, 1, game.State.Tick),
            ResolutionResult.BuildViewingFrame(game.State, events, 1, game.State.Tick, selfPlayerId: "P2") })
            Assert.DoesNotContain("spellChoiceRemake", JsonSerializer.Serialize(view, wire));
        Assert.DoesNotContain("spellChoiceRemake", JsonSerializer.Serialize(game.State, wire));
        await game.ColdCheckpoint();
        Assert.Equal(json.GetRawText(), JsonSerializer.Serialize(game.PromptFor("P2").SpellChoiceRemake, wire));
        return draft;
    }
}
