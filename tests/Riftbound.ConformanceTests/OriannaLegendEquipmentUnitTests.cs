using System.Text.Json;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;
using static Riftbound.ConformanceTests.RadGearTestPosition;

namespace Riftbound.ConformanceTests;

public sealed class OriannaLegendEquipmentUnitTests
{
    private const string RetiredActivation = "LEGEND_PAY_1_EXHAUST_TURN_EQUIPMENT_INTO_UNIT";

    internal static MatchState Position(string legendNo = "RAD·145/167")
    {
        var state = Put(Create(), "GEAR", "SFD·022/221", "P1", "BASE");
        state = Put(state, "SECOND", "SFD·033/221", "P1", "BASE");
        state = Put(state, "ENEMY-GEAR", "SFD·033/221", "P2", "BASE");
        for (var i = 0; i < 4; i++) state = Put(state, "RUNE-" + i, "UNL-R03", "P1", "BASE");
        state = Put(state, "RED", "UNL-R01", "P1", "BASE");
        state = Put(state, "GREEN", "UNL-R02", "P1", "BASE");
        var legend = OfficialGarenConquestBattlefieldCountTests.Printed("LEGEND", legendNo, "P1");
        return state with { TurnPlayerId = "P2", ActivePlayerId = "P2",
            CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) { ["LEGEND"] = legend },
            PlayerZones = new Dictionary<string, PlayerZones>(state.PlayerZones) {
                ["P1"] = state.PlayerZones["P1"] with { LegendZone = ["LEGEND"] } },
            ObjectLocations = new Dictionary<string, ObjectLocationState>(state.ObjectLocations) { ["LEGEND"] = new("P1", "LEGEND") } };
    }

    internal static async Task BeginMain(Driver game)
    {
        await game.Act("P2", new EndTurnCommand());
        Assert.Equal(MatchPhases.Main, game.State.Phase);
        Assert.Equal("MAIN", Assert.Single(game.State.StackItems).UnitEvent!.Timing);
        Assert.NotNull(game.State.PendingCardChoice);
    }

    internal static async Task Select(Driver game, string target)
    {
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, [target]));
        var payment = Assert.IsType<PendingPaymentState>(game.State.PendingPayment);
        Assert.Equal(1, payment.ManaCost);
        Assert.Equal(0, payment.PowerCost);
    }

    internal static async Task Pay(Driver game)
    {
        await game.TapRunes("P1", ["RUNE-0"]);
        var payment = game.State.PendingPayment!;
        await game.Act("P1", new PayCostCommand(payment.PaymentId, payment.PaymentWindow, ["PAY"]));
    }

    private static int Might(MatchState state, string id = "GEAR")
        => CurrentPowerTargetTests.Snapshot(state).GetProperty("players").GetProperty("P1")
            .GetProperty("objects").GetProperty(id).GetProperty("effectivePower").GetInt32();

    private static void AssertMight(Driver game, int expectedBase, int expectedMight)
    {
        foreach (var snapshot in ResolutionResult.BuildSnapshots(game.State).Values.Append(
            MatchReplayRedactor.BuildSpectatorFrame(game.State.RoomId, game.State.Tick, 0, [], game.State).SpectatorSnapshot))
        {
            var gear = JsonSerializer.SerializeToElement(snapshot, new JsonSerializerOptions(JsonSerializerDefaults.Web))
                .GetProperty("players").GetProperty("P1").GetProperty("objects").GetProperty("GEAR");
            Assert.Equal(expectedBase, gear.GetProperty("basePower").GetInt32());
            Assert.Equal(expectedMight, gear.GetProperty("effectivePower").GetInt32());
        }
        ArmamentMightTests.PublicRecovery(game.State);
    }

    internal static async Task NextOwnMain(Driver game)
    {
        await game.Act("P1", new EndTurnCommand());
        Assert.DoesNotContain(game.State.StackItems, item => item.UnitEvent?.Timing == "MAIN");
        await BeginMain(game);
    }

    internal static MatchState DeployedOrb(MatchState state)
    {
        state = Put(state, "GEAR", "RAD·146/167", "P1", "BATTLEFIELD", "BF");
        // PrintedCardFactory restores the card's face; battlefield fixtures
        // also need the Deploy keyword materialized by normal equipment entry.
        return state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            ["GEAR"] = state.CardObjects["GEAR"] with {
                Tags = state.CardObjects["GEAR"].Tags.Append(CardEquipmentKeywordNames.Deploy).Order(StringComparer.Ordinal).ToArray() } } };
    }

    [Theory]
    [InlineData("RAD·145/167", 39653)]
    [InlineData("RAD·171*/167", 39682)]
    [InlineData("RAD·171/167", 39683)]
    public async Task EachPrintTriggersOnlyAtOwnMainAndPaysWithoutExhaustingTheLegend(string no, long id)
    {
        var official = Assert.Single((await OfficialCardCatalog.LoadRuntimeAsync()).Cards, card => card.CardNo == no);
        Assert.Equal(id, official.Id);
        var initial = Position(no);
        await Reject(initial, "P2", new LegendActCommand("LEGEND", RetiredActivation, ["GEAR"], ["SPEND_MANA:1"]));
        var game = new Driver(initial);
        await BeginMain(game);
        var choice = game.State.PendingCardChoice!;
        Assert.Contains("GEAR", choice.LegalObjectIds);
        Assert.Contains("SECOND", choice.LegalObjectIds);
        Assert.DoesNotContain("ENEMY-GEAR", choice.LegalObjectIds);
        Assert.DoesNotContain("ALLY", choice.LegalObjectIds);
        await Select(game, "GEAR");
        await Pay(game);
        Assert.False(game.State.CardObjects["LEGEND"].IsExhausted);
        Assert.Equal(0, game.State.RunePools["P1"].Mana);
        Assert.Null(game.State.CardObjects["GEAR"].LegendEquipmentUnit);
        await game.Top();
        var gear = game.State.CardObjects["GEAR"];
        Assert.Equal(gear.ManaCost, Might(game.State));
        Assert.Contains(CardObjectTags.EquipmentCard, gear.Tags);
        Assert.Contains(CardObjectTags.UnitCard, gear.Tags);
        Assert.NotNull(gear.LegendEquipmentUnit);
        await Reject(game.State, "P1", new LegendActCommand("LEGEND", RetiredActivation, ["GEAR"], ["SPEND_MANA:1"]));
        await game.Replay();
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task TheOptionalTriggerCanBeDeclinedAtSelectionOrPayment(bool afterSelection)
    {
        var game = new Driver(Position());
        await BeginMain(game);
        if (afterSelection) {
            await Select(game, "GEAR");
            var payment = game.State.PendingPayment!;
            await Reject(game.State, "P1", new PayCostCommand(payment.PaymentId, payment.PaymentWindow, ["PAY"]));
            await game.Act("P1", new PayCostCommand(payment.PaymentId, payment.PaymentWindow, ["DECLINE"]));
        } else {
            var choice = game.State.PendingCardChoice!;
            await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, []));
        }
        Assert.Empty(game.State.StackItems);
        Assert.Null(game.State.CardObjects["GEAR"].LegendEquipmentUnit);
        Assert.False(game.State.CardObjects["LEGEND"].IsExhausted);
        await game.Replay();
    }

    [Fact]
    public async Task InvalidTargetsAndTheWrongPlayerCannotMutateTheConfirmation()
    {
        var game = new Driver(Position()); await BeginMain(game);
        var choice = game.State.PendingCardChoice!;
        foreach (var id in new[] { "ALLY", "ENEMY-GEAR", "LEGEND", "MISSING" })
            await Reject(game.State, "P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, [id]));
        await Reject(game.State, "P2", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["GEAR"]));
        await Select(game, "GEAR"); await Pay(game); await game.Top(); await game.Replay();
    }

    [Fact]
    public async Task PayingForAnotherEquipmentEndsTheOldEffectBeforeResponsesAndPreservesOtherTags()
    {
        var game = new Driver(Position()); await BeginMain(game);
        await Select(game, "GEAR"); await Pay(game); await game.Top();
        await NextOwnMain(game);
        Assert.NotNull(game.State.CardObjects["GEAR"].LegendEquipmentUnit);
        await Select(game, "SECOND");
        Assert.NotNull(game.State.CardObjects["GEAR"].LegendEquipmentUnit);
        await Pay(game);
        Assert.Null(game.State.CardObjects["GEAR"].LegendEquipmentUnit);
        Assert.DoesNotContain(CardObjectTags.UnitCard, game.State.CardObjects["GEAR"].Tags);
        Assert.Contains(CardEquipmentKeywordNames.Weapon, game.State.CardObjects["GEAR"].Tags);
        Assert.Null(game.State.CardObjects["SECOND"].LegendEquipmentUnit);
        await game.Top();
        Assert.Equal(1, Might(game.State, "SECOND"));
        await game.Replay();
    }

    [Fact]
    public async Task DecliningANewSelectionPreservesTheExistingEffectAcrossTurns()
    {
        var game = new Driver(Position()); await BeginMain(game);
        await Select(game, "GEAR"); await Pay(game); await game.Top();
        await NextOwnMain(game); await Select(game, "SECOND");
        var payment = game.State.PendingPayment!;
        await game.Act("P1", new PayCostCommand(payment.PaymentId, payment.PaymentWindow, ["DECLINE"]));
        Assert.NotNull(game.State.CardObjects["GEAR"].LegendEquipmentUnit);
        Assert.Equal(2, Might(game.State));
        await game.Replay();
    }

    private static MatchState WithSecondLegend(MatchState initial)
    {
        var other = OfficialGarenConquestBattlefieldCountTests.Printed("OTHER-LEGEND", "RAD·171/167", "P1");
        return initial with {
            CardObjects = new Dictionary<string, CardObjectState>(initial.CardObjects) { [other.ObjectId] = other },
            PlayerZones = new Dictionary<string, PlayerZones>(initial.PlayerZones) {
                ["P1"] = initial.PlayerZones["P1"] with { LegendZone = ["LEGEND", other.ObjectId] } },
            ObjectLocations = new Dictionary<string, ObjectLocationState>(initial.ObjectLocations) {
                [other.ObjectId] = new("P1", "LEGEND") } };
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task IndependentLegendConversionsEndOnlyTheirOwnDuration(bool endLatest)
    {
        var initial = WithSecondLegend(RadUnitEffectTestFixture.Place(Position(), "ALLY", "P1", "BATTLEFIELD", "BF"));
        var game = new Driver(initial) { RecoverAfterEveryCommand = false };
        await game.Act("P2", new EndTurnCommand());
        await ResolveMainTriggers(game, _ => "GEAR");
        await game.ColdCheckpoint();
        var latest = game.State.CardObjects["GEAR"].LegendEquipmentUnit!;
        var earlier = Assert.Single(latest.EarlierEffects!);
        Assert.NotEqual(latest.SourceLegend, earlier.SourceLegend);
        Assert.Empty(HistoryErrors(game, game.State));
        // Rebuilt views cannot authorize deleting an older duration or changing
        // its source or application time; the accepted resolutions bind both.
        foreach (var forged in new[] {
            latest with { EarlierEffects = null },
            latest with { EarlierEffects = [] },
            latest with { EarlierEffects = [earlier with { AppliedTick = earlier.CapturedTick }] },
            latest with { EarlierEffects = [earlier with { SourceLegend = latest.SourceLegend }] },
            latest with { EarlierEffects = [earlier with { EarlierEffects = [earlier] }] },
            latest with { EarlierEffects = [null!] } })
        {
            var bad = game.State with { CardObjects = new Dictionary<string, CardObjectState>(game.State.CardObjects) {
                ["GEAR"] = game.State.CardObjects["GEAR"] with { LegendEquipmentUnit = forged } } };
            Assert.NotEmpty(HistoryErrors(game, bad));
        }
        await game.Act("P1", new MoveUnitCommand("GEAR", "BASE", "BATTLEFIELD:BF"));
        var selected = endLatest ? latest.SourceLegend.ObjectId : earlier.SourceLegend.ObjectId;
        var retained = endLatest ? earlier : latest with { EarlierEffects = null };
        await game.Act("P1", new EndTurnCommand());
        await game.Act("P2", new EndTurnCommand());
        await ResolveMainTriggers(game, source => source == selected ? "SECOND" : null);
        Assert.Equal(retained, game.State.CardObjects["GEAR"].LegendEquipmentUnit);
        Assert.Contains(CardObjectTags.UnitCard, game.State.CardObjects["GEAR"].Tags);
        Assert.Equal(new ObjectLocationState("P1", "BATTLEFIELD", "BF"), game.State.ObjectLocations["GEAR"]);
        Assert.DoesNotContain(game.Events(), e => e.Event.Kind == "EQUIPMENT_RECALLED_TO_BASE"
            && Equals(e.Event.Payload["equipmentObjectId"], "GEAR"));
        Assert.Equal(selected, game.State.CardObjects["SECOND"].LegendEquipmentUnit!.SourceLegend.ObjectId);
        AssertMight(game, 2, 2);
        await game.ColdCheckpoint();
        await game.Act("P1", new EndTurnCommand());
        await game.Act("P2", new EndTurnCommand());
        await ResolveMainTriggers(game, source => source == retained.SourceLegend.ObjectId ? "SECOND" : null);
        Assert.Null(game.State.CardObjects["GEAR"].LegendEquipmentUnit);
        Assert.DoesNotContain(CardObjectTags.UnitCard, game.State.CardObjects["GEAR"].Tags);
        Assert.Equal(new ObjectLocationState("P1", "BASE"), game.State.ObjectLocations["GEAR"]);
        Assert.Single(game.Events(), e => e.Event.Kind == "EQUIPMENT_RECALLED_TO_BASE"
            && Equals(e.Event.Payload["equipmentObjectId"], "GEAR"));
        Assert.NotNull(game.State.CardObjects["SECOND"].LegendEquipmentUnit!.EarlierEffects);
        await game.ColdCheckpoint(); await game.Replay();
    }

    private static async Task ResolveMainTriggers(Driver game, Func<string, string?> targetForSource)
    {
        for (var step = 0; game.State.StackItems.Count > 0 || game.State.TriggerQueue.Count > 0; step++) {
            Assert.True(step < 12, "Main-phase confirmation did not complete.");
            if (game.State.PendingCardChoice is { } choice) {
                var target = targetForSource(choice.SourceObjectId!);
                if (target is null) {
                    await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, []));
                    continue;
                }
                await Select(game, target);
                if (game.State.RunePools["P1"].Mana == 0)
                    await game.TapRunes("P1", ["RUNE-0", "RUNE-1"]);
                var payment = game.State.PendingPayment!;
                await game.Act("P1", new PayCostCommand(payment.PaymentId, payment.PaymentWindow, ["PAY"]));
            } else if (game.State.TriggerQueue.Count > 0)
                await game.Act("P1", new OrderTriggersCommand(OrderedTriggerIds: game.State.TriggerQueue.Select(t => t.TriggerId).ToArray()));
            else await game.Top();
        }
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task ReentryCannotRestoreEitherOldLegendDuration(bool useLatestSource)
    {
        var initial = Put(Put(WithSecondLegend(Position()), "RETURN", "OGN·104/298", "P1", "HAND"),
            "RUNE-4", "UNL-R03", "P1", "BASE");
        var game = new Driver(initial) { RecoverAfterEveryCommand = false };
        await game.Act("P2", new EndTurnCommand());
        await ResolveMainTriggers(game, _ => "GEAR");
        var old = game.State.CardObjects["GEAR"];
        var latest = old.LegendEquipmentUnit!;
        var earlier = Assert.Single(latest.EarlierEffects!);
        var selected = useLatestSource ? latest.SourceLegend.ObjectId : earlier.SourceLegend.ObjectId;
        await game.ColdCheckpoint();
        await game.TapRunes("P1", ["RUNE-2"]);
        await game.Act("P1", new PlayCardCommand("RETURN", "OGN·104/298", ["GEAR"]));
        await game.Top();
        Assert.Contains("GEAR", game.State.PlayerZones["P1"].Hand);
        Assert.Null(game.State.CardObjects["GEAR"].LegendEquipmentUnit);
        Assert.True(game.State.CardObjects["GEAR"].ObjectGeneration > old.ObjectGeneration);
        await game.ColdCheckpoint();
        await game.TapRunes("P1", ["RUNE-3", "RUNE-4"]);
        await game.Act("P1", new PlayCardCommand("GEAR", "SFD·022/221", ["ALLY"],
            OptionalCosts: ["RECYCLE_RUNE:RED"]));
        await game.Top();
        Assert.Null(game.State.CardObjects["GEAR"].LegendEquipmentUnit);
        Assert.DoesNotContain(CardObjectTags.UnitCard, game.State.CardObjects["GEAR"].Tags);
        Assert.Equal("ALLY", game.State.CardObjects["GEAR"].AttachedToObjectId);
        await game.Act("P1", new EndTurnCommand());
        await game.Act("P2", new EndTurnCommand());
        await ResolveMainTriggers(game, source => source == selected ? "GEAR" : null);
        var reentered = game.State.CardObjects["GEAR"];
        Assert.Null(reentered.AttachedToObjectId);
        Assert.Equal(selected, reentered.LegendEquipmentUnit!.SourceLegend.ObjectId);
        Assert.Null(reentered.LegendEquipmentUnit.EarlierEffects);
        Assert.Equal(reentered.ObjectGeneration, reentered.LegendEquipmentUnit.TargetGeneration);
        Assert.Empty(HistoryErrors(game, game.State));
        // Rebuilt views do not make an old generation's otherwise authentic
        // source records valid for the reentered physical card.
        foreach (var stale in new[] { earlier, latest with { EarlierEffects = null }, latest }) {
            var bad = game.State with { CardObjects = new Dictionary<string, CardObjectState>(game.State.CardObjects) {
                ["GEAR"] = reentered with { LegendEquipmentUnit = stale } } };
            Assert.Contains("invalid legend equipment unit state", HistoryErrors(game, bad));
        }
        await game.ColdCheckpoint();
        await game.Act("P1", new EndTurnCommand());
        await game.Act("P2", new EndTurnCommand());
        await ResolveMainTriggers(game, source => source == selected ? null : "SECOND");
        Assert.Equal(reentered.LegendEquipmentUnit, game.State.CardObjects["GEAR"].LegendEquipmentUnit);
        Assert.Null(game.State.CardObjects["SECOND"].LegendEquipmentUnit!.EarlierEffects);
        await game.ColdCheckpoint();
        await game.Replay();
    }

    internal static IReadOnlyList<string> HistoryErrors(Driver game, MatchState state)
    {
        var sequence = game.Events()[^1].Sequence;
        var snapshots = ResolutionResult.BuildSnapshots(state);
        var prompts = ResolutionResult.BuildPrompts(state);
        var views = state.Seats.Keys.ToDictionary(player => player, player => new RecoveredPlayerView(player,
            state.Tick, sequence, snapshots[player], state.Tick, sequence, prompts[player]));
        var spectator = MatchReplayRedactor.BuildSpectatorFrame(state.RoomId, state.Tick, sequence, [], state);
        return MatchRecoveryValidator.Validate(state.RoomId, sequence, game.Commands(), game.Events(), views,
            state, state.Tick, spectator);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task ConfirmingAnotherEquipmentImmediatelyRecallsOnlyTheOrdinaryFormerUnit(bool deployed)
    {
        var initial = RadUnitEffectTestFixture.Place(Position(), "ALLY", "P1", "BATTLEFIELD", "BF");
        if (deployed) initial = DeployedOrb(initial);
        var game = new Driver(initial);
        await BeginMain(game); await Select(game, "GEAR"); await Pay(game); await game.Top();
        if (!deployed) await game.Act("P1", new MoveUnitCommand("GEAR", "BASE", "BATTLEFIELD:BF"));
        Assert.Equal("BF", game.State.ObjectLocations["GEAR"].BattlefieldObjectId);
        await NextOwnMain(game); await Select(game, "SECOND");
        Assert.NotNull(game.State.CardObjects["GEAR"].LegendEquipmentUnit);
        var generation = game.State.CardObjects["GEAR"].ObjectGeneration;
        await Pay(game);
        Assert.Null(game.State.CardObjects["GEAR"].LegendEquipmentUnit);
        Assert.DoesNotContain(CardObjectTags.UnitCard, game.State.CardObjects["GEAR"].Tags);
        Assert.Equal(new ObjectLocationState("P1", deployed ? "BATTLEFIELD" : "BASE", deployed ? "BF" : null),
            game.State.ObjectLocations["GEAR"]);
        Assert.Equal(generation, game.State.CardObjects["GEAR"].ObjectGeneration);
        Assert.False(game.State.CardObjects["GEAR"].IsExhausted);
        Assert.Equal(deployed ? 0 : 1, game.Events().Count(e => e.Event.Kind == "EQUIPMENT_RECALLED_TO_BASE"
            && Equals(e.Event.Payload["equipmentObjectId"], "GEAR")));
        Assert.Null(game.State.CardObjects["SECOND"].LegendEquipmentUnit);
        Assert.Single(game.State.StackItems);
        Assert.Empty(game.State.PendingCleanupTasks);
        await game.Top(); await game.Replay();
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task ADeployedEquipmentBecomingAUnitStartsTheEnemyOrOpenBattlefieldContestAfterResolution(bool enemy)
    {
        var initial = DeployedOrb(Position());
        if (enemy) {
            initial = RadUnitEffectTestFixture.Place(initial, "BF", "P2", "BATTLEFIELD", "BF");
            initial = RadUnitEffectTestFixture.Place(initial, "ENEMY", "P2", "BATTLEFIELD", "BF");
        } else initial = initial with { CardObjects = new Dictionary<string, CardObjectState>(initial.CardObjects) {
            ["BF"] = initial.CardObjects["BF"] with { ControllerId = null } } };
        var game = new Driver(initial);
        await BeginMain(game); await Select(game, "GEAR"); await Pay(game);
        Assert.False(game.State.BattlefieldStates["BF"].Contested);
        Assert.False(game.State.SpellDuelState.IsActive);
        Assert.DoesNotContain(game.Events(), e => e.Event.Kind == "SPELL_DUEL_STARTED");
        await game.Top();
        Assert.Empty(game.State.StackItems);
        Assert.True(game.State.BattlefieldStates["BF"].Contested);
        Assert.True(game.State.SpellDuelState.IsActive);
        Assert.Equal("BF", game.State.SpellDuelState.BattlefieldObjectId);
        Assert.Equal("P1", game.State.SpellDuelState.FocusPlayerId);
        var contested = Assert.Single(game.Events(), e => e.Event.Kind == "BATTLEFIELD_CONTESTED");
        Assert.Equal("P1", contested.Event.Payload["playerId"]);
        Assert.Contains(game.State.BattlefieldTasks, task => task.Kind == "START_SPELL_DUEL"
            && task.BattlefieldObjectId == "BF");
        await game.Act("P1", new PassFocusCommand());
        await game.Act("P2", new PassFocusCommand());
        Assert.False(game.State.SpellDuelState.IsActive);
        if (enemy) Assert.Contains(game.State.PendingTaskQueue.Tasks, task => task.Kind == "START_BATTLE"
            && task.BattlefieldObjectId == "BF");
        else Assert.Equal("P1", game.State.BattlefieldStates["BF"].ControllerId);
        await game.Replay();
    }

    [Fact]
    public async Task RepeatedSelectionDoesNotStackAndARealReturnResponseClearsTheOldGeneration()
    {
        var initial = Put(Position(), "RETURN", "OGN·104/298", "P1", "HAND");
        var game = new Driver(initial); await BeginMain(game);
        await Select(game, "GEAR"); await Pay(game); await game.Top();
        await NextOwnMain(game); await Select(game, "GEAR"); await Pay(game);
        Assert.NotNull(game.State.CardObjects["GEAR"].LegendEquipmentUnit);
        await game.TapRunes("P1", ["RUNE-1"]);
        await game.Act("P1", new PlayCardCommand("RETURN", "OGN·104/298", ["GEAR"])); await game.Top();
        Assert.Contains("GEAR", game.State.PlayerZones["P1"].Hand);
        Assert.Null(game.State.CardObjects["GEAR"].LegendEquipmentUnit);
        await game.Top();
        Assert.Null(game.State.CardObjects["GEAR"].LegendEquipmentUnit);
        Assert.DoesNotContain(CardObjectTags.UnitCard, game.State.CardObjects["GEAR"].Tags);
        await game.Replay();
    }

    [Fact]
    public async Task BecomingAUnitDetachesTheWeaponAndLaterAssemblyPaysButCannotAttachIt()
    {
        var game = new Driver(Position() with { TurnPlayerId = "P1", ActivePlayerId = "P1" });
        await game.Act("P1", new AssembleEquipmentCommand("GEAR", "ALLY", ["ASSEMBLE_RED"]));
        await game.Top();
        Assert.Equal("ALLY", game.State.CardObjects["GEAR"].AttachedToObjectId);
        await NextOwnMain(game); await Select(game, "GEAR"); await Pay(game); await game.Top();
        Assert.Null(game.State.CardObjects["GEAR"].AttachedToObjectId);
        await game.Act("P1", new AssembleEquipmentCommand("GEAR", "ALLY", ["ASSEMBLE_RED", "RECYCLE_RUNE:RED"]));
        Assert.Contains("RED", game.State.PlayerZones["P1"].RuneDeck);
        await game.Top();
        Assert.Null(game.State.CardObjects["GEAR"].AttachedToObjectId);
        Assert.Contains(CardObjectTags.UnitCard, game.State.CardObjects["GEAR"].Tags);
        await game.Replay();
    }

    [Theory]
    [InlineData("SFD·022/221", "ASSEMBLE_RED", "RED")]
    [InlineData("SFD·059/221", "ASSEMBLE_GREEN", "GREEN")]
    public async Task WeaponsAndCopiedTextStayAttachedWhenTheirHostStopsBeingAUnit(string no, string cost, string rune)
    {
        var game = new Driver(Put(Position(), "WEAPON", no, "P1", "BASE"));
        await BeginMain(game); await Select(game, "GEAR"); await Pay(game); await game.Top();
        await game.TapRunes("P1", ["RUNE-1"]);
        await game.Act("P1", new AssembleEquipmentCommand("WEAPON", "GEAR", [cost, "RECYCLE_RUNE:" + rune]));
        await game.Top();
        Assert.Equal("GEAR", game.State.CardObjects["WEAPON"].AttachedToObjectId);
        var copied = game.State.CardObjects["WEAPON"].AttachedRuleText;
        if (no == "SFD·059/221") Assert.NotNull(copied);
        await NextOwnMain(game); await Select(game, "SECOND"); await Pay(game);
        Assert.DoesNotContain(CardObjectTags.UnitCard, game.State.CardObjects["GEAR"].Tags);
        Assert.Equal("GEAR", game.State.CardObjects["WEAPON"].AttachedToObjectId);
        Assert.Equal(copied, game.State.CardObjects["WEAPON"].AttachedRuleText);
        await game.Top(); await game.Replay();
    }

    [Theory]
    [InlineData("RAD·071/167", "坚守2", 0)]
    [InlineData("RAD·123/167", "壁垒", 1)]
    public async Task AttachedKeywordsContinueOnTheFormerUnitUntilTheWeaponActuallyReattaches(string no, string keyword, int bonus)
    {
        var initial = Put(Put(Position(), "WEAPON", no, "P1", "BASE"), "TAKE", "SFD·011/221", "P1", "HAND");
        var game = new Driver(initial);
        await BeginMain(game); await Select(game, "GEAR"); await Pay(game); await game.Top();
        await game.TapRunes("P1", ["RUNE-1"]);
        await game.Act("P1", new AssembleEquipmentCommand("WEAPON", "GEAR", ["ASSEMBLE_1_MANA"]));
        await game.Top();
        Assert.Contains(keyword, game.State.CardObjects["GEAR"].Tags);
        AssertMight(game, 2, 2 + bonus);
        await NextOwnMain(game); await Select(game, "SECOND"); await Pay(game);
        var formerUnit = game.State.CardObjects["GEAR"];
        Assert.DoesNotContain(CardObjectTags.UnitCard, formerUnit.Tags);
        Assert.Contains(keyword, formerUnit.Tags);
        Assert.Contains(keyword, formerUnit.RuleDerivedTags!);
        Assert.Equal("GEAR", game.State.CardObjects["WEAPON"].AttachedToObjectId);
        AssertMight(game, 0, 0);
        await game.Top();
        // The attached weapon's printed assembly text is inactive (CN 718.2).
        // Take Up reattaches it through an actual spell instruction instead.
        await game.TapRunes("P1", ["RUNE-1", "RUNE-2"]);
        await game.Act("P1", new PlayCardCommand("TAKE", "SFD·011/221", ["ALLY", "WEAPON"]));
        // Confirmation alone does not remove the existing lower-box text.
        Assert.Contains(keyword, game.State.CardObjects["GEAR"].Tags);
        await game.Top();
        Assert.DoesNotContain(keyword, game.State.CardObjects["GEAR"].Tags);
        Assert.Null(game.State.CardObjects["GEAR"].RuleDerivedTags);
        Assert.Contains(keyword, game.State.CardObjects["ALLY"].Tags);
        Assert.Equal("ALLY", game.State.CardObjects["WEAPON"].AttachedToObjectId);
        await game.Replay();
    }

    [Fact]
    public async Task TemporaryMightAndBoonComposeWithTheBaseChangeAndDoNotCorruptRecovery()
    {
        var game = new Driver(Position()); await BeginMain(game);
        await Select(game, "GEAR"); await Pay(game); await game.Top();
        // Seed the independent numeric components to check layer composition;
        // the transformation itself comes from the actual main-phase trigger.
        var gear = game.State.CardObjects["GEAR"];
        var modified = game.State with { CardObjects = new Dictionary<string, CardObjectState>(game.State.CardObjects) {
            ["GEAR"] = gear with { Power = gear.Power + 4, UntilEndOfTurnPowerModifier = 3,
                Tags = gear.Tags.Append("增益").Order(StringComparer.Ordinal).ToArray() } } };
        Assert.Equal(6, Might(modified));
        OfficialInsightAndSpellLockTests.Restore(modified);
        ArmamentMightTests.PublicRecovery(modified);
        await game.Replay();
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task TheLaterCharacteristicChangeWinsEvenWhenTheLegendTriggeredEarlier(bool replacementFirst)
    {
        var initial = Put(Position(), "LULU", "RAD·110/167", "P1", "BASE");
        initial = Put(initial, "MOVE", "VEN·034", "P1", "HAND");
        initial = RadUnitEffectTestFixture.Place(initial, "ALLY", "P1", "BATTLEFIELD", "BF");
        // The imported position retains a boon and a weapon from the unit's
        // previous transformation. Neither additive effect replaces base Might.
        initial = initial with { CardObjects = new Dictionary<string, CardObjectState>(initial.CardObjects) {
            ["GEAR"] = initial.CardObjects["GEAR"] with { Power = 1,
                Tags = initial.CardObjects["GEAR"].Tags.Append(CardObjectTags.Boon).Order(StringComparer.Ordinal).ToArray() },
            ["SECOND"] = initial.CardObjects["SECOND"] with { AttachedToObjectId = "GEAR" } } };
        var game = new Driver(initial);
        await BeginMain(game); await Select(game, "GEAR"); await Pay(game); await game.Top();
        AssertMight(game, 2, 4);
        await NextOwnMain(game); await Select(game, "GEAR"); await Pay(game);
        if (!replacementFirst) await game.Top();
        await game.TapRunes("P1", ["RUNE-1", "RUNE-2", "RUNE-3"]);
        // A real reaction moves Lulu while the confirmed legend ability can
        // remain lower in the chain. Her movement skill sets this unit to 4.
        await game.Act("P1", new PlayCardCommand("MOVE", "VEN·034", ["BF", "LULU"],
            OptionalCosts: ["RECYCLE_RUNE:GREEN"]));
        await game.Top();
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["GEAR"]));
        await game.Top();
        AssertMight(game, 4, 6);
        if (replacementFirst) {
            Assert.Single(game.State.StackItems);
            var transformation = game.State.StackItems[0].UnitEvent!;
            Assert.True(transformation.CapturedTick < game.State.Tick);
            await game.Top();
        }
        AssertMight(game, replacementFirst ? 2 : 4, replacementFirst ? 4 : 6);
        Assert.Equal("GEAR", game.State.CardObjects["SECOND"].AttachedToObjectId);
        Assert.Contains(CardObjectTags.Boon, game.State.CardObjects["GEAR"].Tags);
        var gear = game.State.CardObjects["GEAR"];
        foreach (var corruptTransformation in new[] { false, true }) {
            var badGear = corruptTransformation
                ? gear with { LegendEquipmentUnit = gear.LegendEquipmentUnit! with { AppliedTick = gear.LegendEquipmentUnit.CapturedTick } }
                : gear with { UntilEndOfTurnEffects = gear.UntilEndOfTurnEffects.Select(effect =>
                    effect.StartsWith("BASE_MIGHT_APPLIED_TICK_THIS_TURN:", StringComparison.Ordinal)
                        ? "BASE_MIGHT_APPLIED_TICK_THIS_TURN:1" : effect).Order(StringComparer.Ordinal).ToArray() };
            var bad = game.State with { CardObjects = new Dictionary<string, CardObjectState>(game.State.CardObjects) { ["GEAR"] = badGear } };
            var seq = game.Events()[^1].Sequence;
            var snapshots = ResolutionResult.BuildSnapshots(bad); var prompts = ResolutionResult.BuildPrompts(bad);
            var views = bad.Seats.Keys.ToDictionary(player => player, player => new RecoveredPlayerView(player, bad.Tick,
                seq, snapshots[player], bad.Tick, seq, prompts[player]));
            var spectator = MatchReplayRedactor.BuildSpectatorFrame(bad.RoomId, bad.Tick, seq, [], bad);
            Assert.Contains(MatchRecoveryValidator.Validate(bad.RoomId, seq, game.Commands(), game.Events(), views,
                bad, bad.Tick, spectator), error => error.Contains(corruptTransformation
                    ? "legend equipment unit timestamp differs" : "base Might replacement differs"));
        }
        await game.Act("P1", new EndTurnCommand());
        Assert.Empty(game.State.CardObjects["GEAR"].UntilEndOfTurnEffects);
        AssertMight(game, 2, 4);
        await game.Replay();
    }

    [Theory]
    [InlineData("source")] [InlineData("face")] [InlineData("tick")]
    [InlineData("target-generation")] [InlineData("card-no")] [InlineData("source-null")]
    public async Task RecoveryRejectsForgedTransformationProvenance(string change)
    {
        var game = new Driver(Position()); await BeginMain(game);
        await Select(game, "GEAR"); await Pay(game); await game.Top();
        var gear = game.State.CardObjects["GEAR"]; var captured = gear.LegendEquipmentUnit!;
        var forged = captured with {
            SourceLegend = change == "source-null" ? null! : change == "source" ? new("MISSING", 0) : captured.SourceLegend,
            SourceFaceRevision = change == "face" ? 999 : captured.SourceFaceRevision,
            CapturedTick = change == "tick" ? game.State.Tick + 1 : captured.CapturedTick,
            TargetGeneration = change == "target-generation" ? gear.ObjectGeneration + 1 : captured.TargetGeneration,
            SourceCardNo = change == "card-no" ? "OGN·253/298" : captured.SourceCardNo };
        var bad = game.State with { CardObjects = new Dictionary<string, CardObjectState>(game.State.CardObjects) {
            ["GEAR"] = gear with { LegendEquipmentUnit = forged } } };
        Assert.Contains("invalid legend equipment unit state", OfficialInsightAndSpellLockTests.Errors(bad));
        if (change == "source-null") {
            var seq = game.Events()[^1].Sequence;
            var snapshots = ResolutionResult.BuildSnapshots(bad); var prompts = ResolutionResult.BuildPrompts(bad);
            var views = bad.Seats.Keys.ToDictionary(player => player, player => new RecoveredPlayerView(player, bad.Tick,
                seq, snapshots[player], bad.Tick, seq, prompts[player]));
            var spectator = MatchReplayRedactor.BuildSpectatorFrame(bad.RoomId, bad.Tick, seq, [], bad);
            Assert.Contains("invalid legend equipment unit state", MatchRecoveryValidator.Validate(bad.RoomId, seq,
                game.Commands(), game.Events(), views, bad, bad.Tick, spectator));
        }
        await game.Replay();
    }

    // DOC-17: copying an enemy Ball copies its printed equipment face,
    // rather than the legend's continuous unit transformation.
    [Fact]
    public async Task MirrorImageOfAnEnemyAnimatedOrbIsAnEphemeralNonUnitEquipment()
    {
        var initial = Put(Put(Position(), "GEAR", "RAD·146/167", "P1", "BASE"),
            "COPY", "UNL-200/219", "P2", "HAND");
        for (var i = 0; i < 5; i++) initial = Put(initial, "P2-MANA-" + i, "UNL-R03", "P2", "BASE");
        var game = new Driver(initial);
        await BeginMain(game); await Select(game, "GEAR"); await Pay(game); await game.Top();
        await game.Act("P1", new EndTurnCommand());
        await game.TapRunes("P2", ["P2-MANA-0", "P2-MANA-1", "P2-MANA-2"]);
        await game.Act("P2", new RecycleRuneCommand("P2-MANA-3"));
        await game.Act("P2", new RecycleRuneCommand("P2-MANA-4"));
        await game.Act("P2", new PlayCardCommand("COPY", "UNL-200/219", ["GEAR"]));
        await game.Top();
        var image = Assert.Single(game.State.CardObjects.Values,
            card => card.TokenFactoryCardNo == P6TokenFactoryCatalog.ImageTokenCardNo);
        Assert.Contains(CardObjectTags.UnitCard, image.Tags);
        Assert.Equal(0, image.Power);
        await game.Top();
        var copied = game.State.CardObjects[image.ObjectId];
        Assert.Equal("RAD·146/167", copied.CardNo);
        Assert.Contains(CardObjectTags.EquipmentCard, copied.Tags);
        Assert.DoesNotContain(CardObjectTags.UnitCard, copied.Tags);
        Assert.Contains(CardObjectTags.Ephemeral, copied.Tags);
        Assert.Null(copied.LegendEquipmentUnit);
        Assert.Equal(new ObjectLocationState("P2", "BASE"), game.State.ObjectLocations[image.ObjectId]);
        await game.ColdCheckpoint();
        await game.Replay();
    }

    // DOC-17: same-location replay follows the new object's printed type.
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task TimeFissureReplaysTheEquipmentFaceAndRespectsDeployment(bool deployedAtBase, bool rockfall)
    {
        // This FAQ concerns replay at the original location; use equipment
        // without Agile so declaring an attachment is not part of the example.
        var no = deployedAtBase ? "RAD·146/167" : "SFD·016/221";
        var initial = Put(Put(Position(), "GEAR", no, "P1", "BASE"), "FISSURE", "VEN·066", "P1", "HAND");
        if (rockfall) initial = Put(initial, "BF", "SFD·216/221", "P1", "BATTLEFIELD", "BF");
        var game = new Driver(initial);
        await BeginMain(game); await Select(game, "GEAR"); await Pay(game); await game.Top();
        if (!deployedAtBase) {
            await game.Act("P1", new MoveUnitCommand("GEAR", "BASE", "BATTLEFIELD:BF", []));
            if (game.State.SpellDuelState.IsActive) {
                await game.Act("P1", new PassFocusCommand());
                await game.Act("P2", new PassFocusCommand());
            }
            Assert.Equal("BF", game.State.ObjectLocations["GEAR"].BattlefieldObjectId);
        }
        var generation = game.State.CardObjects["GEAR"].ObjectGeneration;
        await game.TapRunes("P1", ["RUNE-1", "RUNE-2"]);
        await game.Act("P1", new RecycleRuneCommand("RUNE-3"));
        await game.Act("P1", new PlayCardCommand("FISSURE", "VEN·066", ["GEAR"]));
        await game.Top();
        Assert.Equal(deployedAtBase ? "BANISHED" : "STACK", game.State.ObjectLocations["GEAR"].Zone);
        Assert.DoesNotContain(CardObjectTags.UnitCard, game.State.CardObjects["GEAR"].Tags);
        Assert.Equal(generation + (deployedAtBase ? 1 : 2), game.State.CardObjects["GEAR"].ObjectGeneration);
        if (deployedAtBase) {
            await Reject(game.State, "P1", new PlayCardCommand("GEAR", no, [], Destination: "BASE"));
            Assert.DoesNotContain(game.PromptFor("P1").Candidates ?? [], candidate => candidate.Action == CommandTypes.PlayCard
                && candidate.Enabled && candidate.Sources?.Any(source => source.Id == "GEAR") == true);
            if (game.State.PendingEffectPlay is { } impossible)
                await game.Act("P1", new ChooseCardsCommand(impossible.ChoiceId, "EFFECT_PLAY", []));
            Assert.Null(game.State.PendingEffectPlay);
        }
        else {
            Assert.NotNull(game.State.PendingEffectPlay);
            var play = new PlayCardCommand("GEAR", no, [], Destination: "BATTLEFIELD:BF");
            var destinations = Assert.Single(game.PromptFor("P1").Candidates!,
                candidate => candidate.Action == CommandTypes.PlayCard).Destinations;
            Assert.NotNull(destinations);
            Assert.Equal(["BATTLEFIELD:BF"], destinations.Select(destination => destination.Id));
            await Reject(game.State, "P1", play with { Destination = "BASE" });
            await Reject(game.State, "P2", play);
            await game.ColdCheckpoint();
            await game.Act("P1", play);
            Assert.DoesNotContain("GEAR", game.State.PlayerZones["P1"].Banished);
            Assert.Equal(generation + 3, game.State.CardObjects["GEAR"].ObjectGeneration);
            // Core 323.6 and 459.1 recall unattached non-unit equipment in
            // the next cleanup after it was played at the original location.
            Assert.Equal("BASE", game.State.ObjectLocations["GEAR"].Zone);
            if (rockfall) Assert.Contains(game.Events(), entry => entry.Event.Kind == "EQUIPMENT_RECALLED_TO_BASE"
                && Equals(entry.Event.Payload.GetValueOrDefault("equipmentObjectId"), "GEAR"));
            else {
                var played = Assert.Single(game.Events(), entry => entry.Event.Kind == "EQUIPMENT_PLAYED_TO_BATTLEFIELD"
                    && Equals(entry.Event.Payload.GetValueOrDefault("equipmentObjectId"), "GEAR"));
                Assert.Equal("BF", played.Event.Payload.GetValueOrDefault("battlefieldObjectId"));
                var recalled = Assert.Single(game.Events(), entry => entry.Event.Kind == "EQUIPMENT_RECALLED_TO_BASE"
                    && Equals(entry.Event.Payload.GetValueOrDefault("equipmentObjectId"), "GEAR"));
                Assert.True(played.Sequence < recalled.Sequence);
            }
        }
        await game.ColdCheckpoint();
        await game.Replay();
    }

    // DOC-17 / 143.5, 435.1.h, 718.6: an animated armament remains
    // a legal Tempered target, but a unit cannot be attached to another object.
    [Fact]
    public async Task TemperedCanChooseAnAnimatedArmamentAndPaysWithoutAttachingIt()
    {
        var initial = Put(Position(), "SMITH", "SFD·008/221", "P1", "HAND");
        var game = new Driver(initial) { RecoverAfterEveryCommand = false };
        await BeginMain(game); await Select(game, "GEAR"); await Pay(game); await game.Top();
        await game.TapRunes("P1", ["RUNE-1", "RUNE-2", "RUNE-3"]);
        await game.Act("P1", new RecycleRuneCommand("RED"));
        await game.Act("P1", new PlayCardCommand("SMITH", "SFD·008/221", []));
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Equal("TEMPERED_CONFIRMATION", choice.ChoiceWindow);
        Assert.Contains("GEAR", choice.LegalObjectIds);
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["GEAR"]));
        var red = game.State.RunePools["P1"].PowerByTrait[RuneTrait.Red];
        await game.Top();
        // Its one red power is what Weaponmaster takes off, so the payment is made and costs nothing.
        Assert.Single(game.Events(), e => e.Event.Kind == "COST_PAID"
            && Equals(e.Event.Payload.GetValueOrDefault("equipmentObjectId"), "GEAR"));
        Assert.Equal(red, game.State.RunePools["P1"].PowerByTrait[RuneTrait.Red]);
        Assert.Contains("SMITH", game.State.PlayerZones["P1"].Base);
        Assert.Contains(CardObjectTags.UnitCard, game.State.CardObjects["GEAR"].Tags);
        Assert.Null(game.State.CardObjects["GEAR"].AttachedToObjectId);
        Assert.DoesNotContain(game.Events(), e => e.Event.Kind == "EQUIPMENT_ATTACHED"
            && Equals(e.Event.Payload.GetValueOrDefault("equipmentObjectId"), "GEAR"));
        await game.ColdCheckpoint();
    }

    private static async Task ResolveOrbMovementTrigger(Driver game)
    {
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Equal("UNIT_EVENT_MODE_CONFIRMATION", choice.ChoiceWindow);
        Assert.Equal("GEAR", choice.SourceObjectId);
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["DRAW"]));
        await game.Top();
    }

    private static async Task<Driver> FormerDeployedOrbAtBase()
    {
        var initial = RadUnitEffectTestFixture.Place(DeployedOrb(Position()), "ALLY", "P1", "BATTLEFIELD", "BF");
        initial = Put(initial, "ORDER", "RAD·033/167", "P1", "HAND");
        var game = new Driver(initial) { RecoverAfterEveryCommand = false };
        await BeginMain(game); await Select(game, "GEAR"); await Pay(game); await game.Top();
        await game.Act("P1", new MoveUnitCommand("GEAR", "BATTLEFIELD", "BASE"));
        await ResolveOrbMovementTrigger(game);
        await NextOwnMain(game); await Select(game, "SECOND"); await Pay(game); await game.Top();
        Assert.Null(game.State.CardObjects["GEAR"].LegendEquipmentUnit);
        Assert.DoesNotContain(CardObjectTags.UnitCard, game.State.CardObjects["GEAR"].Tags);
        Assert.Contains(CardEquipmentKeywordNames.Deploy, game.State.CardObjects["GEAR"].Tags);
        Assert.Equal(new ObjectLocationState("P1", "BASE"), game.State.ObjectLocations["GEAR"]);
        return game;
    }

    // DOC-17 / 137.3.b: Deploy does not relocate the former unit from base.
    [Fact]
    public async Task AFormerDeployedUnitStaysAtBaseAndCannotUseUnitMovement()
    {
        var game = await FormerDeployedOrbAtBase();
        await Reject(game.State, "P1", new MoveUnitCommand("GEAR", "BASE", "BATTLEFIELD:BF"));
        Assert.Contains("GEAR", game.State.PlayerZones["P1"].Base);
        await game.ColdCheckpoint();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AFormerDeployedUnitCanReturnByAttackOrderOrAnotherLegendConversion(bool useLegend)
    {
        var game = await FormerDeployedOrbAtBase();
        var generation = game.State.CardObjects["GEAR"].ObjectGeneration;
        var moves = game.State.CardObjects["GEAR"].MovementCountThisTurn;
        if (useLegend)
        {
            await NextOwnMain(game); await Select(game, "GEAR"); await Pay(game); await game.Top();
            await game.Act("P1", new MoveUnitCommand("GEAR", "BASE", "BATTLEFIELD:BF"));
            Assert.Contains(CardObjectTags.UnitCard, game.State.CardObjects["GEAR"].Tags);
        }
        else
        {
            await game.TapRunes("P1", ["RUNE-1"]);
            await game.Act("P1", new RecycleRuneCommand("GREEN"));
            await game.Act("P1", new PlayCardCommand("ORDER", "RAD·033/167", ["GEAR", "BF"],
                Mode: "MOVE_DEPLOYED_EQUIPMENT", Destination: "BATTLEFIELD:BF"));
            await game.Top();
            Assert.DoesNotContain(CardObjectTags.UnitCard, game.State.CardObjects["GEAR"].Tags);
            Assert.Equal(moves, game.State.CardObjects["GEAR"].MovementCountThisTurn);
        }
        var cardsBeforeTrigger = game.State.PlayerZones["P1"].Hand.Count;
        await ResolveOrbMovementTrigger(game);
        Assert.Equal(cardsBeforeTrigger + 1, game.State.PlayerZones["P1"].Hand.Count);
        Assert.Equal(new ObjectLocationState("P1", "BATTLEFIELD", "BF"), game.State.ObjectLocations["GEAR"]);
        Assert.Equal(generation, game.State.CardObjects["GEAR"].ObjectGeneration);
        await game.ColdCheckpoint();
    }

    // DOC-17: Akshan moves the animated enemy Ball before taking control.
    // Its controller did not move it, so its printed MOVE ability does not fire.
    [Fact]
    public async Task AkshanMovesAnEnemyAnimatedOrbWithoutTriggeringItsControllerMoveAbility()
    {
        var initial = Put(Put(Position(), "GEAR", "RAD·146/167", "P1", "BASE"),
            "AKSHAN", "SFD·109/221", "P2", "HAND");
        initial = initial with { CardObjects = new Dictionary<string, CardObjectState>(initial.CardObjects) {
            ["GEAR"] = initial.CardObjects["GEAR"] with {
                Tags = initial.CardObjects["GEAR"].Tags.Append(CardEquipmentKeywordNames.Deploy).Order(StringComparer.Ordinal).ToArray() } } };
        for (var index = 0; index < 6; index++)
            initial = Put(initial, "P2-ORANGE-" + index, "UNL-R04", "P2", "BASE");
        var game = new Driver(initial);
        await BeginMain(game); await Select(game, "GEAR"); await Pay(game); await game.Top();
        await game.Act("P1", new EndTurnCommand());
        await game.TapRunes("P2", ["P2-ORANGE-0", "P2-ORANGE-1", "P2-ORANGE-2", "P2-ORANGE-3"]);
        await game.Act("P2", new RecycleRuneCommand("P2-ORANGE-4"));
        await game.Act("P2", new RecycleRuneCommand("P2-ORANGE-5"));
        var moves = game.State.CardObjects["GEAR"].MovementCountThisTurn;
        var firstEvent = game.Events().Length;
        await game.Act("P2", new PlayCardCommand("AKSHAN", "SFD·109/221", [],
            OptionalCosts: ["SPEND_POWER:2:ORANGE"]));
        Assert.Equal(2, game.State.TriggerQueue.Count);
        var tempered = Assert.Single(game.State.TriggerQueue, item => item.Tempered is not null);
        var theft = Assert.Single(game.State.TriggerQueue, item => item.PermanentPlayStackItemId is not null);
        // Select the fixture's keyword-first order through the controller's command.
        await game.Act("P2", new OrderTriggersCommand(OrderedTriggerIds: [tempered.TriggerId, theft.TriggerId]));
        Assert.Empty(game.State.TriggerQueue);
        for (var confirmations = 0; game.State.PendingCardChoice is { } choice; confirmations++)
        {
            Assert.True(confirmations < 3);
            Assert.Contains(choice.ChoiceWindow, new[] { "TEMPERED_CONFIRMATION", "TRIGGER_CONFIRMATION" });
            await game.Act("P2", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow,
                choice.ChoiceWindow == "TEMPERED_CONFIRMATION" ? [] : ["GEAR"]));
        }
        await game.Top();
        Assert.Equal(new ObjectLocationState("P2", "BASE"), game.State.ObjectLocations["GEAR"]);
        Assert.Equal("P1", game.State.CardObjects["GEAR"].OwnerId);
        Assert.Equal("P2", game.State.CardObjects["GEAR"].ControllerId);
        Assert.Equal(moves + 1, game.State.CardObjects["GEAR"].MovementCountThisTurn);
        Assert.Contains(CardObjectTags.UnitCard, game.State.CardObjects["GEAR"].Tags);
        var afterPlay = game.Events().Skip(firstEvent).Select(entry => entry.Event).ToArray();
        var move = Assert.Single(afterPlay, entry => entry.Kind == "UNIT_MOVED_TO_BASE"
            && Equals(entry.Payload.GetValueOrDefault("equipmentObjectId"), "GEAR"));
        Assert.Equal("P1", move.Payload["playerId"]);
        Assert.Equal("P2", move.Payload["movingPlayerId"]);
        Assert.Equal("P2", move.Payload["destinationPlayerId"]);
        Assert.True(Array.IndexOf(afterPlay, move) < Array.FindIndex(afterPlay, entry => entry.Kind == "EQUIPMENT_CONTROL_CHANGED"));
        Assert.Null(game.State.PendingCardChoice);
        Assert.Empty(game.State.StackItems);
        Assert.DoesNotContain(game.Events().Skip(firstEvent), entry => entry.Event.Kind == "UNIT_EVENT_TRIGGERED"
            && Equals(entry.Event.Payload.GetValueOrDefault("sourceObjectId"), "GEAR"));
        await game.ColdCheckpoint();
    }

    // DOC-17: an earned boon survives losing the unit type. Its numeric
    // bonus is inactive while the object has no Might characteristic.
    [Fact]
    public async Task AnEquipmentRetainsItsActuallyEarnedBoonAfterItStopsBeingAUnit()
    {
        var game = new Driver(Put(Position(), "COMBO", "RAD·121/167", "P1", "HAND"));
        await BeginMain(game); await Select(game, "GEAR"); await Pay(game); await game.Top();
        await game.TapRunes("P1", ["RUNE-1", "RUNE-2", "RUNE-3"]);
        await game.Act("P1", new PlayCardCommand("COMBO", "RAD·121/167", ["GEAR", "ENEMY"]));
        await game.Top();
        Assert.Contains(CardObjectTags.Boon, game.State.CardObjects["GEAR"].Tags);
        AssertMight(game, 2, 3);
        await NextOwnMain(game); await Select(game, "SECOND"); await Pay(game);
        Assert.DoesNotContain(CardObjectTags.UnitCard, game.State.CardObjects["GEAR"].Tags);
        Assert.Contains(CardObjectTags.Boon, game.State.CardObjects["GEAR"].Tags);
        AssertMight(game, 0, 0);
        await game.Top();
        await game.ColdCheckpoint();
    }

    // DOC-17 permits consuming the retained boon. Shirana's cost does not
    // require a unit, so it can use the equipment after the conversion ends.
    [Fact]
    public async Task ShiranaCanConsumeAnEquipmentsEarnedBoonAfterItStopsBeingAUnit()
    {
        var initial = Put(Put(Position(), "BF", "OGN·282/298", "P1", "BATTLEFIELD", "BF"),
            "COMBO", "RAD·121/167", "P1", "HAND");
        var game = new Driver(initial);
        await BeginMain(game); await Select(game, "GEAR"); await Pay(game); await game.Top();
        await game.TapRunes("P1", ["RUNE-1", "RUNE-2", "RUNE-3"]);
        await game.Act("P1", new PlayCardCommand("COMBO", "RAD·121/167", ["GEAR", "ENEMY"]));
        await game.Top();
        Assert.Contains(CardObjectTags.Boon, game.State.CardObjects["GEAR"].Tags);
        await NextOwnMain(game); await Select(game, "SECOND"); await Pay(game); await game.Top();
        Assert.DoesNotContain(CardObjectTags.UnitCard, game.State.CardObjects["GEAR"].Tags);
        Assert.Contains(CardObjectTags.Boon, game.State.CardObjects["GEAR"].Tags);
        AssertMight(game, 0, 0);
        var generation = game.State.CardObjects["GEAR"].ObjectGeneration;
        var storedPower = game.State.CardObjects["GEAR"].Power;
        await game.Act("P1", new MoveUnitCommand("ALLY", "BASE", "BATTLEFIELD:BF", []));
        await game.Act("P1", new PassFocusCommand());
        await game.Act("P2", new PassFocusCommand());
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Equal(TriggerKinds.BattlefieldConquerConsumeBoonDraw, choice.EffectKind);
        Assert.Contains("GEAR", choice.LegalObjectIds);
        Assert.DoesNotContain("ENEMY-GEAR", choice.LegalObjectIds);
        Assert.DoesNotContain("ALLY", choice.LegalObjectIds);
        var payment = new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["GEAR"]);
        await Reject(game.State, "P2", payment);
        await Reject(game.State, "P1", payment with { ChosenObjectIds = ["ALLY"] });
        await game.ColdCheckpoint();
        var hand = game.State.PlayerZones["P1"].Hand.Count;
        await game.Act("P1", payment);
        Assert.DoesNotContain(CardObjectTags.Boon, game.State.CardObjects["GEAR"].Tags);
        Assert.Equal(storedPower - 1, game.State.CardObjects["GEAR"].Power);
        Assert.Equal(generation, game.State.CardObjects["GEAR"].ObjectGeneration);
        AssertMight(game, 0, 0);
        var skill = Assert.Single(game.State.StackItems, item => item.BattlefieldConquestConsumeBoon is not null);
        Assert.Empty(skill.TargetObjectIds);
        Assert.Equal(new ObjectBinding("GEAR", generation), skill.TriggerCost!.ConsumedBoon);
        Assert.Equal(hand, game.State.PlayerZones["P1"].Hand.Count);
        await game.ColdCheckpoint(); await game.Top();
        Assert.Equal(hand + 1, game.State.PlayerZones["P1"].Hand.Count);
        Assert.Single(game.Events(), entry => entry.Event.Kind == "BOON_CONSUMED"
            && Equals(entry.Event.Payload.GetValueOrDefault("targetObjectId"), "GEAR"));
        await game.Replay();
    }

}
