using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;
using static Riftbound.ConformanceTests.RadGearTestPosition;

namespace Riftbound.ConformanceTests;

public sealed class LegacyUnitedTests
{
    private const string Body = "OGN·219/298", Syndra = "UNL-146/219", Strength = "SFD·034/221";
    private const string Diana = "UNL-197/219", Field = "BATTLEFIELD:OTHER";
    private const string Ride = "OGN·173/298", Lux = "LGC·223/239", Condition = "UNITED";

    private static UnitedScope Preview() => new((Lux, Condition));
    private static bool United(MatchState state, string player = "P1")
        => UnitedScope.MetAtOpening(state, player, Lux, Condition);

    internal static MatchState Position(string second = Body)
    {
        var state = LocalDestructionRecallTests.At(VenUnitEntryBasicTests.Position(Body), "ENEMY", "P2", "BATTLEFIELD", "OTHER");
        return Put(state, "SECOND", second, "P1", "BASE");
    }

    internal static Task Open(Driver game, bool group = true)
        => game.Act("P1", new MoveUnitCommand("ALLY", "BASE", Field, [], group ? ["ALLY", "SECOND"] : null));

    private static async Task Close(Driver game)
    {
        await game.Act(game.State.FocusPlayerId!, new PassFocusCommand());
        await game.Act(game.State.FocusPlayerId!, new PassFocusCommand());
        Assert.False(game.State.SpellDuelState.IsActive);
        Assert.Null(game.State.UnitedOpening);
    }

    // Hash every accepted event, including the opening and closing, on main 928d76883.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SyndraAndPrintedEchoKeepTheirEntireEventStream(bool preview)
    {
        using var scope = preview ? Preview() : null;
        await AssertSyndraStream(preview);
    }

    internal static async Task AssertSyndraStream(bool preview)
    {
        var game = new Driver(Put(Position(Syndra), "SPELL", Strength, "P1", "HAND"));
        await Open(game);
        Assert.Equal(preview, game.State.UnitedOpening is not null);
        var play = new PlayCardCommand("SPELL", Strength, ["ALLY"],
            OptionalCosts: ["ECHO", "ECHO:SOURCE:SECOND"], RepeatChoices: [new("", ["ALLY"]), new("", ["ALLY"])]);
        await game.PlayQuoted("P1", play);
        Assert.Equal(3, Assert.Single(game.State.StackItems).EffectRepeatCount);
        await game.Top();
        await Close(game);
        Assert.Equal("bf0405d9e4b076e63ae94cb4ab564a62f67e635877ebb82b259854885a4894a8", MatchStateHasher.HashValue(game.Events()));
        await game.Replay();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DianaDuelManaKeepsItsEntireEventStream(bool preview)
    {
        using var scope = preview ? Preview() : null;
        var state = Position();
        var game = new Driver(state with {
            CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
                ["LEGEND"] = OfficialGarenConquestBattlefieldCountTests.Printed("LEGEND", Diana, "P1") },
            PlayerZones = new Dictionary<string, PlayerZones>(state.PlayerZones) {
                ["P1"] = state.PlayerZones["P1"] with { LegendZone = ["LEGEND"] } },
            ObjectLocations = new Dictionary<string, ObjectLocationState>(state.ObjectLocations) {
                ["LEGEND"] = new("P1", "LEGEND") } });
        await Open(game);
        Assert.Equal(preview, United(game.State));
        await game.Act("P1", new LegendActCommand("LEGEND", LegendActionAbilityCatalog.DianaLegendAbilityId, [], []));
        Assert.Equal(1, game.State.RunePools["P1"].DuelOnlyMana);
        await Close(game);
        Assert.Equal("4f559548fe686c65d25fb8eb7350ab8402180d433533fcf02579efebd233568c", MatchStateHasher.HashValue(game.Events()));
        await game.Replay();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MovingAcrossTheThresholdCannotChangeTheOpeningAfterResponseOrFocusPass(bool startedTogether)
    {
        using var scope = Preview();
        var game = new Driver(Put(Position(), "RIDE", Ride, "P1", "HAND"));
        await Open(game, startedTogether);
        var opening = Assert.IsType<UnitedOpening>(game.State.UnitedOpening);
        Assert.Equal("OTHER", opening.BattlefieldId);
        Assert.Equal(startedTogether, United(game.State));
        Assert.False(United(game.State, "P2"));
        Assert.True(CardBehaviorRegistry.TryGetByCardNo(Ride, out var behavior));
        Assert.Empty(EchoCostRules.Available(game.State, "P1", behavior));
        var command = new PlayCardCommand("RIDE", Ride, ["SECOND"], Destination: startedTogether ? "BASE:P1" : Field);
        await game.PlayQuoted("P1", command);
        Assert.Equal(1, Assert.Single(game.State.StackItems).EffectRepeatCount);
        Assert.True(game.State.SpellDuelState.IsClosed);
        await game.ColdCheckpoint();
        Assert.Equal(startedTogether, United(game.State));
        await game.Top();
        Assert.Equal(startedTogether ? 1 : 2, game.State.BattleState.AttackerObjectIds.Count);
        Assert.Equal(startedTogether, United(game.State));
        var focus = game.State.FocusPlayerId!;
        await game.Act(focus, new PassFocusCommand());
        Assert.NotEqual(focus, game.State.FocusPlayerId);
        await game.ColdCheckpoint();
        var restored = OfficialInsightAndSpellLockTests.Restore(game.State);
        Assert.Equal(startedTogether, United(restored));
        Assert.Equal(opening.ControllerIds, restored.UnitedOpening!.ControllerIds);
        await game.Act(game.State.FocusPlayerId!, new PassFocusCommand());
        Assert.Null(game.State.UnitedOpening);
        Assert.False(United(game.State));
        await game.Replay();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BothSidesUseControlAtThisFieldAndOnlyTheMarkedAbilityCanReadIt(bool group)
    {
        using var scope = Preview();
        var state = Put(Position(), "BORROWED", Body, "P1", "BASE");
        state = LocalDestructionRecallTests.At(state, "BORROWED", "P2", "BATTLEFIELD", "OTHER");
        var game = new Driver(Put(state, "ELSEWHERE", Body, "P1", "BATTLEFIELD", "BF"));
        await Open(game, group);
        Assert.Equal("P1", game.State.CardObjects["BORROWED"].OwnerId);
        Assert.Equal(group, United(game.State));
        Assert.True(United(game.State, "P2"));
        Assert.False(UnitedScope.MetAtOpening(game.State, "P2", Diana, Condition));
        Assert.False(UnitedScope.MetAtOpening(game.State, "P2", Lux, "UNMARKED"));
        using (new UnitedScope()) Assert.False(United(game.State, "P2"));
        await game.Act("P1", new PassFocusCommand());
        Assert.True(United(game.State, "P2"));
        await game.ColdCheckpoint();
        await game.Act("P2", new PassFocusCommand());
        Assert.Null(game.State.UnitedOpening);
        await game.Replay();
    }

    [Fact]
    public async Task ANewShowdownAtAnotherFieldTakesItsOwnSnapshotWithoutCombatRoles()
    {
        using var scope = Preview();
        var initial = Put(VenUnitEntryBasicTests.Position(Body), "SECOND", Body, "P1", "BASE");
        initial = Put(initial, "RIDE", Ride, "P1", "HAND");
        var game = new Driver(initial with { CardObjects = new Dictionary<string, CardObjectState>(initial.CardObjects) {
            ["BF"] = initial.CardObjects["BF"] with { ControllerId = null },
            ["OTHER"] = initial.CardObjects["OTHER"] with { ControllerId = null } } });
        await Open(game);
        Assert.False(game.State.BattleState.IsActive);
        Assert.Equal(["P1"], game.State.UnitedOpening!.ControllerIds);
        await game.Act("P1", new PlayCardCommand("RIDE", Ride, ["SECOND"], Destination: "BATTLEFIELD:BF"));
        await game.Top();
        Assert.Equal("OTHER", game.State.UnitedOpening!.BattlefieldId);
        Assert.Equal(["P1"], game.State.UnitedOpening.ControllerIds);
        await game.Act(game.State.FocusPlayerId!, new PassFocusCommand());
        await game.Act(game.State.FocusPlayerId!, new PassFocusCommand());
        Assert.Equal("BF", game.State.SpellDuelState.BattlefieldObjectId);
        Assert.Equal("BF", game.State.UnitedOpening!.BattlefieldId);
        Assert.Empty(game.State.UnitedOpening.ControllerIds);
        await game.ColdCheckpoint();
        await Close(game);
        await game.Replay();
    }

    [Fact]
    public async Task SecondShowdownAtTheSameFieldRecountsTheNewGroup()
    {
        using var scope = Preview();
        var initial = Put(VenUnitEntryBasicTests.Position(Body), "SECOND", Body, "P1", "BASE");
        var game = new Driver(Put(initial, "RIDE", Ride, "P1", "HAND"));
        await Open(game, group: false);
        Assert.Empty(game.State.UnitedOpening!.ControllerIds);
        await game.Act("P1", new PlayCardCommand("RIDE", Ride, ["ALLY"], Destination: "BASE:P1"));
        await game.Top();
        await Close(game);
        await Open(game);
        Assert.Equal(2, game.Events().Count(e => e.Event.Kind == "SPELL_DUEL_STARTED"));
        Assert.Equal(["P1"], game.State.UnitedOpening!.ControllerIds);
        await Close(game);
        await game.Replay();
    }

    [Fact]
    public async Task AFaceDownStandbyUnitDoesNotCountEvenOnItsOwnField()
    {
        using var scope = Preview();
        const string pup = "OGN·135/298";
        var state = Put(Position(), "PUP", pup, "P2", "HAND");
        var game = new Driver(state with { ActivePlayerId = "P2", TurnPlayerId = "P2" });
        await game.Act("P2", new HideCardCommand("PUP", pup, Field, ["STANDBY_A"]));
        await game.Act("P2", new EndTurnCommand());
        await Open(game, group: false);
        Assert.True(game.State.CardObjects["PUP"].IsFaceDown);
        Assert.Contains("PUP", game.State.BattlefieldStates["OTHER"].StandbyObjectIds);
        Assert.Empty(game.State.UnitedOpening!.ControllerIds);
        await game.ColdCheckpoint();
        await Close(game);
        await game.Replay();
    }

    [Fact]
    public async Task OpeningIsRecordedBeforeAttackTargetSelectionAndDoesNotRepeatTheSkill()
    {
        using var scope = Preview();
        var game = new Driver(Position("OGN·041/298"));
        await Open(game);
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.True(United(game.State));
        await game.ColdCheckpoint();
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["ENEMY"]));
        Assert.Equal(1, Assert.Single(game.State.StackItems).EffectRepeatCount);
        await game.Top();
        var allocation = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Equal("EFFECT_DAMAGE_DISTRIBUTION", allocation.ChoiceWindow);
        Assert.True(United(game.State));
        await game.Act("P1", new AssignEffectDamageCommand(allocation.ResolvingStackItemId!,
            [new CombatDamageAssignmentDto("SECOND", "ENEMY", 5)]));
        Assert.Single(game.Events(), e => e.Event.Kind == "DAMAGE_APPLIED");
        Assert.True(United(game.State));
        await Close(game);
        await game.Replay();
    }

    [Fact]
    public async Task PrivateOpeningIsBoundToTheActiveFieldAndClearedOnSurrender()
    {
        using var scope = Preview();
        var initial = Position();
        var game = new Driver(initial);
        await Open(game);
        var state = OfficialInsightAndSpellLockTests.Restore(game.State);
        static string PublicView(MatchState s) => MatchStateHasher.HashValue(new {
            Players = ResolutionResult.BuildSnapshots(s), Spectator = ResolutionResult.BuildSpectatorSnapshot(s),
            Prompts = ResolutionResult.BuildPrompts(s) });
        Assert.Equal(PublicView(state), PublicView(state with { UnitedOpening = null }));
        foreach (var invalid in new UnitedOpening[] { new("BF", ["P1"]), new("OTHER", ["P3"]), new("OTHER", ["P1", "P1"]) })
            Assert.Contains("invalid United opening", OfficialInsightAndSpellLockTests.Errors(state with { UnitedOpening = invalid }));
        foreach (var altered in new UnitedOpening?[] { null, new("OTHER", ["P2"]) })
        {
            var replay = await MatchActionLogReplayer.VerifyFinalStateAsync(initial, game.Commands(),
                state with { UnitedOpening = altered }, new CoreRuleEngine(), default, game.Events());
            Assert.False(replay.IsMatch);
        }
        await game.Act("P1", new SurrenderCommand());
        Assert.Null(game.State.UnitedOpening);
        await game.Replay();
    }
}
