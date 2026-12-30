using System.Diagnostics;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Xunit.Abstractions;
using static Riftbound.ConformanceTests.RadGearTestPosition;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

public sealed class BladeCostRollbackTests(ITestOutputHelper output)
{
    [Fact]
    public async Task TheCostUnitCanWearTheBladeIfItsDestructionIsReplaced()
    {
        var state = Put(Put(Create(), "BLADE", "SFD·178/221", "P1", "BASE"), "GLASS", "OGN·077/298", "P1", "BASE");
        var game = new Driver(state);
        Assert.Equal(["DESTROY_FRIENDLY_UNIT:ALLY"], BladePairs(game)["ALLY"]);
        await game.Act("P1", new AssembleEquipmentCommand("BLADE", "ALLY", ["ASSEMBLE_YELLOW", "DESTROY_FRIENDLY_UNIT:ALLY"]));
        Assert.Contains("GLASS", game.State.PlayerZones["P1"].Graveyard);
        Assert.True(game.State.CardObjects["ALLY"].IsExhausted);
        await game.Top();
        Assert.Equal("ALLY", game.State.CardObjects["BLADE"].AttachedToObjectId);
    }

    private static IReadOnlyDictionary<string, object?> BladeRequirement(Driver game, string player = "P1")
    {
        var candidate = Assert.Single(game.PromptFor(player).Candidates!, c => c.Enabled && c.Action == CommandTypes.AssembleEquipment);
        var requirements = Assert.IsAssignableFrom<IEnumerable<IReadOnlyDictionary<string, object?>>>(candidate.Metadata!["sourceRequirements"]);
        return Assert.Single(requirements, r => Equals(r["sourceObjectId"], "BLADE"));
    }

    private static IReadOnlyDictionary<string, string[]> BladePairs(Driver game)
        => Assert.IsAssignableFrom<IReadOnlyDictionary<string, string[]>>(BladeRequirement(game)["additionalCostChoiceIdsByTargetObjectId"]);

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task ChangedEquipmentReplacesDestructionOnlyWithTheRetainedText(bool retain, bool reassign)
    {
        var state = Put(OriannaLegendEquipmentUnitTests.Position(), "GLASS", "OGN·077/298", "P1", "BASE");
        state = Put(Put(state, "BLADE", "SFD·178/221", "P1", "BASE"), "SPECTACLES", "VEN·137", "P1", "BASE");
        state = Put(Put(state, "YELLOW-A", "UNL-R06", "P1", "BASE"), "YELLOW-B", "UNL-R06", "P1", "BASE");
        if (retain) state = Put(state, "SONG", "SFD·059/221", "P1", "BASE");
        var game = new Driver(state);
        await OriannaLegendEquipmentUnitTests.BeginMain(game);
        await OriannaLegendEquipmentUnitTests.Select(game, "GLASS");
        await OriannaLegendEquipmentUnitTests.Pay(game);
        await game.Top();
        if (retain)
        {
            await game.TapRunes("P1", ["RUNE-1"]);
            await game.Act("P1", new AssembleEquipmentCommand("SONG", "GLASS", ["ASSEMBLE_GREEN", "RECYCLE_RUNE:GREEN"]));
            await game.Top();
        }
        await game.TapRunes("P1", ["RUNE-2"]);
        await game.Act("P1", new AssembleEquipmentCommand("SPECTACLES", "GLASS", ["ASSEMBLE_YELLOW", "RECYCLE_RUNE:YELLOW-A"]));
        await game.Top();
        await game.Act("P1", new PayCostCommand(game.State.PendingRuleChoice!.Request.Id, "RULE_REPLACEMENT", ["COPY:ALLY"]));
        Assert.Equal("OGN·219/298", game.State.CardObjects["GLASS"].CardNo);
        if (reassign)
        {
            await OriannaLegendEquipmentUnitTests.NextOwnMain(game);
            await OriannaLegendEquipmentUnitTests.Select(game, "SECOND");
            await OriannaLegendEquipmentUnitTests.Pay(game);
            await game.Top();
            Assert.DoesNotContain(CardObjectTags.EquipmentCard, game.State.CardObjects["GLASS"].Tags);
            Assert.Equal("GLASS", game.State.CardObjects["SONG"].AttachedToObjectId);
            await game.ColdCheckpoint();
        }

        const string cost = "DESTROY_FRIENDLY_UNIT:ALLY";
        var survivor = retain ? "ALLY" : "GLASS";
        var destroyed = retain ? "GLASS" : "ALLY";
        var pairs = BladePairs(game);
        Assert.Contains(cost, pairs[survivor]);
        Assert.DoesNotContain(cost, pairs.GetValueOrDefault(destroyed) ?? []);
        await game.Act("P1", new AssembleEquipmentCommand("BLADE", survivor,
            ["ASSEMBLE_YELLOW", "RECYCLE_RUNE:YELLOW-B", cost]));
        Assert.Contains(destroyed, game.State.PlayerZones["P1"].Graveyard);
        if (retain) Assert.True(game.State.CardObjects["ALLY"].IsExhausted);
        await game.Top();
        Assert.Equal(survivor, game.State.CardObjects["BLADE"].AttachedToObjectId);
        await game.Replay();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("BANISH:GLASS:0")]
    [InlineData("GEAR:GLASS:GLASS")]
    public async Task LosingTheAnimatedHourglassLeavesTheBladeUnassembled(string? replacement)
    {
        var state = Put(OriannaLegendEquipmentUnitTests.Position(), "GLASS", "OGN·077/298", "P1", "BASE");
        state = Put(Put(state, "BLADE", "SFD·178/221", "P1", "BASE"), "YELLOW", "UNL-R06", "P1", "BASE");
        state = Put(Put(state, "BOOST", "UNL-095/219", "P1", "HAND"), "SMITE", "UNL-007/219", "P1", "HAND");
        var game = new Driver(state);
        await OriannaLegendEquipmentUnitTests.BeginMain(game);
        await OriannaLegendEquipmentUnitTests.Select(game, "GLASS");
        await OriannaLegendEquipmentUnitTests.Pay(game);
        await game.Top();
        Assert.False(BladePairs(game).ContainsKey("GLASS"));
        if (replacement is not null)
        {
            await game.Act("P1", new MoveUnitCommand("GLASS", "BASE", "BATTLEFIELD:BF"));
            while (game.State.FocusPlayerId is { } focus) await game.Act(focus, new PassFocusCommand());
            await game.TapRunes("P1", ["RUNE-1", "RUNE-2", "RUNE-3", "RED", "GREEN"]);
            await game.Act("P1", new PlayCardCommand("BOOST", "UNL-095/219", ["GLASS"]));
            await game.Top();
            await game.Act("P1", new PlayCardCommand("SMITE", "UNL-007/219", ["GLASS"], OptionalCosts: ["RECYCLE_RUNE:RED"]));
            await game.Top();
            Assert.Equal(4, game.State.CardObjects["GLASS"].Damage); // 虚空之门让惩戒多造成 1 点伤害。
            Assert.Contains("BANISH_IF_DESTROYED_THIS_TURN", game.State.CardObjects["GLASS"].UntilEndOfTurnEffects);
        }
        var before = game.State;
        var fee = replacement is null ? "ALLY" : "GLASS";
        Assert.DoesNotContain("DESTROY_FRIENDLY_UNIT:GLASS", BladePairs(game).GetValueOrDefault("GLASS") ?? []);
        // 旧客户端仍可提交原先列出的组合，已打开的替换窗口也必须能继续结算和撤回。
        var assemble = new AssembleEquipmentCommand("BLADE", "GLASS",
            ["ASSEMBLE_YELLOW", "RECYCLE_RUNE:YELLOW", "DESTROY_FRIENDLY_UNIT:" + fee]);
        if (replacement is null)
        {
            await Reject(before, "P1", assemble);
            var rejected = await game.TryAct("P1", assemble);
            Assert.False(rejected.Accepted);
            Assert.Empty(rejected.Events);
            Assert.Equal(ErrorCodes.InvalidTarget, rejected.ErrorCode);
            Assert.Equal(MatchStateHasher.Hash(before), MatchStateHasher.Hash(rejected.State));
            Assert.False(game.SnapshotFor("P1").RewindAllowed);
            var original = game.Commands()[^1];
            Assert.False(original.Accepted);
            game = game.Fork();
            await game.ColdCheckpoint();
            await game.Act("P1", new TapRuneCommand("RUNE-1"));
            Assert.True(game.State.Tick > rejected.ServerTick);
            var count = game.Commands().Length;
            var restored = MatchSession.Restore(game.Frame(), new CoreRuleEngine(), game);
            var retry = await restored.SubmitAsync("P1", original.ClientIntentId, assemble, original.RawCommand, default);
            Assert.True(retry.IsDuplicate);
            Assert.False(retry.Accepted);
            Assert.Equal((rejected.ServerTick, rejected.ErrorCode, rejected.ErrorMessage),
                (retry.ServerTick, retry.ErrorCode, retry.ErrorMessage));
            Assert.Equal(MatchStateHasher.Hash(game.State), MatchStateHasher.Hash(retry.State));
            Assert.Equal(count, game.Commands().Length);
            await game.Replay();
            return;
        }
        await game.Act("P1", assemble);
        await Choose(game, replacement);
        Cancelled(game, before);
    }

    [Fact]
    public async Task AnimatedBladeCanPayItsOwnAssemblyWithoutReturningToPlay()
    {
        var state = Put(OriannaLegendEquipmentUnitTests.Position(), "BLADE", "SFD·178/221", "P1", "BASE");
        var game = new Driver(Put(state, "YELLOW", "UNL-R06", "P1", "BASE"));
        await OriannaLegendEquipmentUnitTests.BeginMain(game);
        await OriannaLegendEquipmentUnitTests.Select(game, "BLADE");
        await OriannaLegendEquipmentUnitTests.Pay(game);
        await game.Top();
        Assert.Contains("DESTROY_FRIENDLY_UNIT:BLADE", BladePairs(game)["ALLY"]);
        await game.Act("P1", new AssembleEquipmentCommand("BLADE", "ALLY",
            ["ASSEMBLE_YELLOW", "RECYCLE_RUNE:YELLOW", "DESTROY_FRIENDLY_UNIT:BLADE"]));
        Assert.Contains("BLADE", game.State.PlayerZones["P1"].Graveyard);
        Assert.Equal("BLADE", Assert.Single(game.State.StackItems).SourceObjectId);
        await game.Top();
        Assert.Null(game.State.CardObjects["BLADE"].AttachedToObjectId);
        Assert.Contains("BLADE", game.State.PlayerZones["P1"].Graveyard);
        Assert.Equal(1, game.State.RunePools["P1"].PaidPowerThisTurn);
    }

    private static MatchState AnimatedGoldSetup(bool grantBoon)
    {
        var state = AttachedEquipmentControlTests.WithAkshan(OriannaLegendEquipmentUnitTests.Position())
            with { TurnPlayerId = "P1", ActivePlayerId = "P1" };
        state = Put(state, "GYRO", "RAD·022/167", "P1", "BASE");
        state = Put(state, "SETT", "OGN·269/298", "P2", "LEGEND");
        state = Put(state, "SHEARS", "SFD·172/221", "P2", "BASE");
        state = Put(state, "BLADE", "SFD·178/221", "P2", "BASE");
        for (var i = 0; i < 3; i++) state = Put(state, "Y" + i, "UNL-R06", "P2", "BASE");
        if (grantBoon) state = Put(state, "COMBO", "RAD·121/167", "P1", "HAND");
        return Boon(state, "ENEMY");
    }

    private static async Task<(Driver Game, string Gold)> StealAnimatedGold(MatchState initial)
    {
        var game = new Driver(initial);
        await game.Act("P1", new ActivateAbilityCommand("GYRO", "RAD_022_EXHAUST_CREATE_GOLD", []));
        await game.Top();
        var gold = Assert.Single(game.State.CardObjects.Values, c => c.TokenFactoryCardNo is { } no
            && P6TokenFactoryCatalog.TryGetByCardNo(no, out var token) && token.TokenFamilyName == "金币").ObjectId;
        await game.Act("P1", new EndTurnCommand());
        await OriannaLegendEquipmentUnitTests.BeginMain(game);
        await OriannaLegendEquipmentUnitTests.Select(game, gold);
        await OriannaLegendEquipmentUnitTests.Pay(game);
        await game.Top();
        if (game.State.PlayerZones["P1"].Hand.Contains("COMBO"))
        {
            await game.TapRunes("P1", ["RUNE-1", "RUNE-2", "RUNE-3"]);
            await game.Act("P1", new PlayCardCommand("COMBO", "RAD·121/167", [gold, "ENEMY"]));
            await game.Top();
            Assert.Contains(CardObjectTags.Boon, game.State.CardObjects[gold].Tags);
        }
        await game.Act("P1", new EndTurnCommand());
        await AttachedEquipmentControlTests.Steal(game, gold);
        return (game, gold);
    }

    [Fact]
    public async Task NestedGoldKeepsTheShearsTriggerWhileTheOuterReplacementWaits()
    {
        var state = Put(AnimatedGoldSetup(true), "OTHER-LEGEND", "RAD·145/167", "P2", "LEGEND");
        var game = new Driver(Put(state, "OTHER-GYRO", "RAD·022/167", "P2", "BASE"));
        async Task<string> MakeGold(string player, string gyro)
        {
            await game.Act(player, new ActivateAbilityCommand(gyro, "RAD_022_EXHAUST_CREATE_GOLD", []));
            await game.Top();
            return Assert.Single(game.State.CardObjects.Values, c => c.OwnerId == player && c.TokenFactoryCardNo is { } no
                && P6TokenFactoryCatalog.TryGetByCardNo(no, out var token) && token.TokenFamilyName == "金币").ObjectId;
        }

        var outer = await MakeGold("P1", "GYRO");
        await game.Act("P1", new EndTurnCommand());
        var skip = game.State.PendingCardChoice!;
        await game.Act("P2", new ChooseCardsCommand(skip.ChoiceId, skip.ChoiceWindow, []));
        var inner = await MakeGold("P2", "OTHER-GYRO");
        await OriannaLegendEquipmentUnitTests.BeginMain(game);
        await OriannaLegendEquipmentUnitTests.Select(game, outer);
        await OriannaLegendEquipmentUnitTests.Pay(game);
        await game.Top();
        await game.TapRunes("P1", ["RUNE-1", "RUNE-2", "RUNE-3"]);
        await game.Act("P1", new PlayCardCommand("COMBO", "RAD·121/167", [outer, "ENEMY"]));
        await game.Top();
        await game.Act("P1", new EndTurnCommand());
        var animate = game.State.PendingCardChoice!;
        await game.Act("P2", new ChooseCardsCommand(animate.ChoiceId, animate.ChoiceWindow, [inner]));
        await game.TapRunes("P2", ["Y2"]);
        var payment = game.State.PendingPayment!;
        await game.Act("P2", new PayCostCommand(payment.PaymentId, payment.PaymentWindow, ["PAY"]));
        await game.Top();
        await AttachedEquipmentControlTests.Steal(game, outer);
        await game.Act("P2", new AssembleEquipmentCommand("SHEARS", inner, ["ASSEMBLE_YELLOW", "RECYCLE_RUNE:Y0"]));
        await game.Top();
        await game.Act("P2", new AssembleEquipmentCommand("BLADE", "AKSHAN",
            ["ASSEMBLE_YELLOW", "RECYCLE_RUNE:Y1", "DESTROY_FRIENDLY_UNIT:ENEMY"]));
        foreach (var id in new[] { outer, inner })
            await Choose(game, Assert.Single(game.State.PendingRuleChoice!.Request.Options,
                o => o.Id.StartsWith("RESOURCE:" + id + ":", StringComparison.Ordinal)).Id);
        await Choose(game, "DECLINE");
        Assert.NotNull(game.State.PendingRuleChoice);
        var trigger = Assert.Single(game.State.TriggerQueue, t => t.SourceObjectId == inner);
        Assert.Equal("SFD·172/221", trigger.UnitEvent!.CardNo);
        await game.ColdCheckpoint();
        await Choose(game, "DECLINE");
        Assert.Single(game.Events(), e => e.Event.Kind == "TRIGGER_QUEUED"
            && Equals(e.Event.Payload.GetValueOrDefault("triggerId"), trigger.TriggerId));
        Assert.Equal(2, game.State.RunePools["P2"].TotalPower);
        await game.Replay();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NestedTapBelongsOnlyToTheInnerRecallWhileGoldFundsTheOuterOne(bool rescue)
    {
        var (game, gold) = await StealAnimatedGold(AnimatedGoldSetup(true));
        var first = game.Events().Length;
        var mana = game.State.RunePools["P2"].Mana;
        await game.Act("P2", new AssembleEquipmentCommand("BLADE", "AKSHAN",
            ["ASSEMBLE_YELLOW", "RECYCLE_RUNE:Y1", "DESTROY_FRIENDLY_UNIT:ENEMY"]));
        await Choose(game, Assert.Single(game.State.PendingRuleChoice!.Request.Options,
            o => o.Id.StartsWith("RESOURCE:" + gold + ":", StringComparison.Ordinal)).Id);
        Assert.Contains(game.State.PendingRuleChoice!.Request.Options, o => o.Id.StartsWith("SETT:" + gold + ":", StringComparison.Ordinal));
        await Choose(game, "TAP_RUNE:Y2");
        Assert.Equal(mana + 1, game.State.RunePools["P2"].Mana);
        await Choose(game, "DECLINE");
        Assert.Equal(mana + 1, game.State.RunePools["P2"].Mana);
        Assert.True(game.State.CardObjects["Y2"].IsExhausted);
        Assert.DoesNotContain(gold, game.State.CardObjects.Keys);
        await Choose(game, rescue ? "SETT:ENEMY:SETT:ANY" : "DECLINE");
        Assert.Null(game.State.PendingRuleChoice);
        Assert.Equal(mana + 1, game.State.RunePools["P2"].Mana);
        Assert.Equal(rescue ? 0 : 1, game.State.RunePools["P2"].TotalPower);
        Assert.Equal(rescue, game.State.PlayerZones["P2"].Base.Contains("ENEMY"));
        Assert.Single(game.Events().Skip(first), e => e.Event.Kind == "RUNE_TAPPED");
        Assert.Single(game.Events().Skip(first), e => e.Event.Kind == "POWER_GAINED"
            && Equals(e.Event.Payload.GetValueOrDefault("sourceObjectId"), gold));
        await game.Top();
        Assert.Equal("AKSHAN", game.State.CardObjects["BLADE"].AttachedToObjectId);
        await game.Replay();
    }

    [Fact]
    public async Task BanishingAkshanAlsoReturnsTheStolenWearerBeforeAssembly()
    {
        var state = Put(AnimatedGoldSetup(false), "SPARE", "OGN·219/298", "P2", "BASE");
        state = Put(state, "READY", "UNL-009/219", "P2", "HAND");
        state = Put(state, "BOOST", "UNL-095/219", "P2", "HAND");
        state = Put(state, "SMITE", "UNL-007/219", "P2", "HAND");
        for (var i = 0; i < 3; i++) state = Put(state, "P2-RED-" + i, "UNL-R01", "P2", "BASE");
        var (game, gold) = await StealAnimatedGold(state);
        await game.TapRunes("P2", ["Y1", "Y2"]);
        await game.Act("P2", new PlayCardCommand("READY", "UNL-009/219", ["AKSHAN"]));
        await game.Top();
        await game.Act("P2", new MoveUnitCommand("AKSHAN", "BASE", "BATTLEFIELD:OTHER"));
        await HostileTakeoverDelayedControlTests.ToMain(game);
        await game.TapRunes("P2", ["Y0", "P2-RED-0", "P2-RED-1", "P2-RED-2"]);
        await game.Act("P2", new PlayCardCommand("BOOST", "UNL-095/219", ["AKSHAN"]));
        await game.Top();
        await game.Act("P2", new PlayCardCommand("SMITE", "UNL-007/219", ["AKSHAN"], OptionalCosts: ["RECYCLE_RUNE:P2-RED-0"]));
        await game.Top();
        Assert.Contains("BANISH_IF_DESTROYED_THIS_TURN", game.State.CardObjects["AKSHAN"].UntilEndOfTurnEffects);
        var pairs = Assert.IsAssignableFrom<IReadOnlyDictionary<string, string[]>>(
            BladeRequirement(game, "P2")["additionalCostChoiceIdsByTargetObjectId"]);
        Assert.DoesNotContain("DESTROY_FRIENDLY_UNIT:AKSHAN", pairs[gold]);
        Assert.Contains("DESTROY_FRIENDLY_UNIT:SPARE", pairs[gold]);
        await game.Act("P2", new AssembleEquipmentCommand("BLADE", gold,
            ["ASSEMBLE_YELLOW", "RECYCLE_RUNE:Y0", "DESTROY_FRIENDLY_UNIT:SPARE"]));
        Assert.Contains("SPARE", game.State.PlayerZones["P2"].Graveyard);
        await game.Top();
        Assert.Equal(gold, game.State.CardObjects["BLADE"].AttachedToObjectId);
        await game.Replay();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StolenGoldRemainsActiveAfterTheEntirePaymentIsUndone(bool spendGold)
    {
        var (game, gold) = await StealAnimatedGold(AnimatedGoldSetup(false));
        await game.Act("P2", new AssembleEquipmentCommand("SHEARS", gold, ["ASSEMBLE_YELLOW", "RECYCLE_RUNE:Y0"]));
        await game.Top();
        var before = game.State;
        Assert.False(before.CardObjects[gold].IsExhausted);
        Assert.Equal(gold, before.CardObjects["SHEARS"].AttachedToObjectId);
        var assemble = new AssembleEquipmentCommand("BLADE", gold, ["ASSEMBLE_YELLOW", "RECYCLE_RUNE:Y1",
            "DESTROY_FRIENDLY_UNIT:" + (spendGold ? "ENEMY" : "AKSHAN")]);
        if (!spendGold)
        {
            var pairs = Assert.IsAssignableFrom<IReadOnlyDictionary<string, string[]>>(
                BladeRequirement(game, "P2")["additionalCostChoiceIdsByTargetObjectId"]);
            Assert.DoesNotContain("DESTROY_FRIENDLY_UNIT:AKSHAN", pairs[gold]);
            Assert.Contains("DESTROY_FRIENDLY_UNIT:ENEMY", pairs[gold]);
            await Reject(before, "P2", assemble);
            await game.ColdCheckpoint();
            return;
        }
        await game.Act("P2", assemble);
        var resource = Assert.Single(game.State.PendingRuleChoice!.Request.Options,
                o => o.Id.StartsWith("RESOURCE:" + gold + ":", StringComparison.Ordinal));
        await Choose(game, resource.Id);
        await Choose(game, "SETT:ENEMY:SETT:ANY");
        var cancelled = game.Events()[^1].Event;
        Assert.Equal("ASSEMBLY_CANCELLED", cancelled.Kind);
        Assert.Equal("装配取消：目标已离场", cancelled.Description);
        Assert.Equal(MatchStateHasher.Hash(before with { Tick = game.State.Tick }), MatchStateHasher.Hash(game.State));
        await game.ColdCheckpoint();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RankedAssemblyAnswersResetIdleButKeepChargingTotalTime(bool cancel)
    {
        var time = new MatchClockTests.TestClock();
        var journal = new MatchClockTests.Journal();
        var options = MatchSessionOptions.ForRanked("P1", "P2");
        var state = Put(Blade(), "MORDE", "RAD·020/167", "P1", "BASE");
        state = Put(Boon(state, "MORDE"), "SETT", "OGN·269/298", "P1", "LEGEND");
        state = Put(Put(state, "R1", "UNL-R01", "P1", "BASE"), "R2", "UNL-R01", "P1", "BASE");
        var initial = Put(state, "YELLOW", "UNL-R06", "P1", "BASE") with {
            Phase = MatchPhases.Mulligan, OpeningSecondActionPlayerId = "P2", SessionOptions = options };
        var engine = new CoreRuleEngine();
        var room = new MatchSession(initial, engine, journal, NoopMatchPlayerStore.Instance, options, time);
        async Task<ResolutionResult> Step(string player, string id, GameCommand command)
        {
            var result = await room.SubmitAsync(player, id, command, null, default);
            Assert.True(result.Accepted, result.ErrorMessage);
            var frame = MatchClockTests.Frame(journal, result.State) with { ReplayInitialState = initial };
            var replay = await MatchActionLogReplayer.VerifyFinalStateAsync(initial, frame.Commands, result.State, engine, default, frame.Events);
            Assert.True(replay.IsMatch, string.Join("; ", replay.Errors));
            var cold = MatchSession.Restore(frame, engine, NoopMatchJournal.Instance, NoopMatchPlayerStore.Instance, options, time);
            var duplicate = await cold.SubmitAsync(player, id, command, null, default);
            Assert.True(duplicate.Accepted, duplicate.ErrorMessage);
            Assert.Equal(MatchStateHasher.Hash(result.State), MatchStateHasher.Hash(duplicate.State));
            return result;
        }

        await Step("P1", "first", new MulliganCommand([]));
        await Step("P2", "second", new MulliganCommand([]));
        time.Advance(3000);
        var waiting = await Step("P1", "assemble", new AssembleEquipmentCommand("BLADE", "ALLY",
            ["ASSEMBLE_YELLOW", "RECYCLE_RUNE:YELLOW", "DESTROY_FRIENDLY_UNIT:MORDE"]));
        foreach (var rune in new[] { "R1", "R2" })
        {
            var question = Assert.IsType<RuleChoiceContinuation>(waiting.State.PendingRuleChoice).Request;
            time.Advance(2000);
            waiting = await Step("P1", rune, new PayCostCommand(question.Id, "RULE_REPLACEMENT", ["TAP_RUNE:" + rune]));
        }
        Assert.Equal(0, room.ReadRankedClock()!.IdleElapsedTicks["P1"]);
        Assert.Equal(TimeSpan.FromSeconds(7).Ticks, room.ReadRankedClock()!.PlayerElapsedTicks["P1"]);
        time.Advance(5000);
        var request = Assert.IsType<RuleChoiceContinuation>(waiting.State.PendingRuleChoice).Request;
        var done = await Step("P1", "finish", new PayCostCommand(request.Id, "RULE_REPLACEMENT",
            [cancel ? "SACRIFICE_RECALL:MORDE:ALLY" : "DECLINE"]));
        Assert.Equal(cancel, done.Events.Any(e => e.Kind == "ASSEMBLY_CANCELLED"));
        Assert.Equal(0, room.ReadRankedClock()!.IdleElapsedTicks["P1"]);
        Assert.Equal(TimeSpan.FromSeconds(12).Ticks, room.ReadRankedClock()!.PlayerElapsedTicks["P1"]);
    }

    [Fact]
    public async Task TwoCancellationsInOneTurnLeaveOnlyTheSubsequentSuccessfulAssembly()
    {
        var game = new Driver(Put(Blade(), "MORDE", "RAD·020/167", "P1", "BASE"));
        var assemble = new AssembleEquipmentCommand("BLADE", "ALLY", ["ASSEMBLE_YELLOW", "DESTROY_FRIENDLY_UNIT:MORDE"]);
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var before = game.State;
            await game.Act("P1", assemble);
            await Choose(game, "SACRIFICE_RECALL:MORDE:ALLY");
            Cancelled(game, before);
        }
        await game.Act("P1", assemble);
        await Choose(game, "DECLINE");
        var errors = new List<string>();
        var branch = RewindRecoveryHistory.RetainedBranch(game.Commands(), game.Events(), errors);
        Assert.Empty(errors);
        Assert.Equal(game.Commands().TakeLast(2), branch.Commands);
        Assert.Equal(game.Events().Where(e => e.Tick > 4), branch.Events);

        var wrongActor = game.Commands();
        wrongActor[1] = wrongActor[1] with { PlayerId = "P2" };
        RewindRecoveryHistory.RetainedBranch(wrongActor, game.Events(), errors);
        Assert.Contains("cancelled assembly lacks its original command and replacement answers", errors);
        await game.Top();
        Assert.Equal("ALLY", game.State.CardObjects["BLADE"].AttachedToObjectId);
    }

    private static void Cancelled(Driver game, MatchState before)
    {
        Assert.Null(game.State.PendingRuleChoice);
        var cancelled = Assert.Single(game.Events(), e => e.Tick == game.State.Tick).Event;
        Assert.Equal("ASSEMBLY_CANCELLED", cancelled.Kind);
        Assert.Equal("装配取消：目标已离场", cancelled.Description);
        var view = ResolutionResult.BuildViewingFrame(game.State, [cancelled], 1, game.State.Tick);
        var shown = Assert.Single(view.Events);
        Assert.Equal(cancelled.Kind, shown.Kind);
        Assert.Contains("装配取消", shown.Description);
        Assert.Equal(new[] { "playerId", "sourceObjectId", "targetObjectId" }, shown.Payload.Keys.Order());
        Assert.Equal(new[] { "BLADE", (string)cancelled.Payload["targetObjectId"]! }.Order(),
            shown.ObjectRefs!.Select(r => r.ObjectId).Order());
        Assert.Equal(MatchStateHasher.Hash(before with { Tick = game.State.Tick }), MatchStateHasher.Hash(game.State));
        Assert.NotEmpty(BladePairs(game));
    }

    private static Task Choose(Driver game, string id)
    {
        var request = Assert.IsType<RuleChoiceContinuation>(game.State.PendingRuleChoice).Request;
        Assert.Contains(request.Options, o => o.Id == id);
        return game.Act(request.PlayerId, new PayCostCommand(request.Id, "RULE_REPLACEMENT", [id]));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task TheRuneUsedToEquipCannotAlsoPayForTheRecall(int spare)
    {
        var state = Put(Put(Boon(Blade(), "ALLY"), "SETT", "OGN·269/298", "P1", "LEGEND"),
            "YELLOW", "UNL-R06", "P1", "BASE");
        state = state with { RunePools = new Dictionary<string, RunePool>(state.RunePools) { ["P1"] = new(0, spare) } };
        var game = new Driver(state);
        await game.Act("P1", new TapRuneCommand("YELLOW"));
        var assemble = new AssembleEquipmentCommand("BLADE", "ALLY",
            ["ASSEMBLE_YELLOW", "RECYCLE_RUNE:YELLOW", "DESTROY_FRIENDLY_UNIT:ALLY"]);
        if (spare == 0)
        {
            Assert.DoesNotContain(CommandTypes.AssembleEquipment, game.PromptFor("P1").EnabledActions());
            await Reject(game.State, "P1", assemble);
            await game.ColdCheckpoint();
            return;
        }
        Assert.Contains("DESTROY_FRIENDLY_UNIT:ALLY", BladePairs(game)["ALLY"]);
        await game.Act("P1", assemble);
        await Choose(game, "SETT:ALLY:SETT:ANY");
        await game.Top();
        Assert.Equal("ALLY", game.State.CardObjects["BLADE"].AttachedToObjectId);
        Assert.Equal(2, game.State.RunePools["P1"].PaidPowerThisTurn);
        await game.Replay();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PayingTheSecondPowerChangesMightBeforeDestruction(bool revival)
    {
        var state = Put(Boon(Put(Blade(), "SORAKA", "SFD·173/221", "P1", "BASE"), "SORAKA"),
            "HOST", "SFD·143/221", "P1", "BASE");
        state = Put(state, "CONVERT", P4ActivatedAbilityCatalog.HextechAnomalyCardNo, "P1", "BASE");
        state = Put(state, "CAST", "UNL-142/219", "P1", "HAND");
        var game = new Driver(Put(state, "REVIVE", "OGN·010/298", "P1", "GRAVEYARD"));
        await game.Act("P1", new ActivateAbilityCommand("CONVERT", P4ActivatedAbilityCatalog.HextechAnomalyResourceAbilityId,
            [], [P4ActivatedAbilityCatalog.HextechAnomalyConversionOptionalCostPrefix + "1"]));
        Assert.Equal(1, game.State.RunePools["P1"].PaidPowerThisTurn);
        Assert.Equal(4, ArmamentMightTests.Might(game.State));
        const string self = "DESTROY_FRIENDLY_UNIT:HOST";
        Assert.DoesNotContain(self, BladePairs(game)["HOST"]);
        if (!revival)
        {
            await Reject(game.State, "P1", new AssembleEquipmentCommand("BLADE", "HOST", ["ASSEMBLE_YELLOW", self]));
            await game.ColdCheckpoint();
            return;
        }
        await game.PlayQuoted("P1", new("CAST", "UNL-142/219", ["REVIVE"], OptionalCosts: [self]));
        Assert.Equal(2, game.State.RunePools["P1"].PaidPowerThisTurn);
        Assert.Contains("HOST", game.State.PlayerZones["P1"].Graveyard);
        await game.Top();
        await game.PlayQuoted("P1", new("REVIVE", "OGN·010/298", [], Destination: "BASE"));
        Assert.Contains("REVIVE", game.State.PlayerZones["P1"].Base);
        await game.Replay();
    }

    [Fact]
    public async Task RecyclingYellowCanSaveTheWildcardForRedRecall()
    {
        var state = Put(Blade(), "WEAPON", "OGN·023/298", "P1", "BASE");
        state = Put(state, "DISCARD", "OGN·048/298", "P1", "HAND");
        state = Put(state, "YELLOW", "UNL-R06", "P1", "BASE");
        var game = new Driver(state with { RunePools = new Dictionary<string, RunePool>(state.RunePools) { ["P1"] = new(0, 1) } });
        await game.Act("P1", new ActivateAbilityCommand("WEAPON", P4ActivatedAbilityCatalog.MysteriousWeaponRecallAbilityId,
            ["ALLY"], ["DISCARD_HAND_CARD:DISCARD"]));
        await game.Top();
        const string self = "DESTROY_FRIENDLY_UNIT:ALLY";
        Assert.Contains(self, BladePairs(game)["ALLY"]);
        await game.Act("P1", new AssembleEquipmentCommand("BLADE", "ALLY", ["ASSEMBLE_YELLOW", "RECYCLE_RUNE:YELLOW", self]));
        await Choose(game, Assert.Single(game.State.PendingRuleChoice!.Request.Options,
            o => o.Id.StartsWith("PAID_RECALL:ALLY:", StringComparison.Ordinal)).Id);
        Assert.Equal(2, game.State.RunePools["P1"].PaidPowerThisTurn);
        await game.Top();
        Assert.Equal("ALLY", game.State.CardObjects["BLADE"].AttachedToObjectId);
        await game.Replay();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SteleCanConvertTheSameRunesTapButNotSpellOnlyMana(bool tap)
    {
        var state = Put(Boon(Blade(), "ALLY"), "SETT", "OGN·269/298", "P1", "LEGEND");
        state = Put(state, "STELE", P4ActivatedAbilityCatalog.AncientSteleCardNo, "P1", "BASE");
        state = tap ? Put(state, "YELLOW", "UNL-R06", "P1", "BASE")
            : Put(state, "LUX", P4ActivatedAbilityCatalog.LuxCardNo, "P1", "BASE");
        var game = new Driver(state with { RunePools = new Dictionary<string, RunePool>(state.RunePools) { ["P1"] = new(0, tap ? 0 : 1) } });
        const string self = "DESTROY_FRIENDLY_UNIT:ALLY";
        if (!tap)
        {
            await game.Act("P1", new ActivateAbilityCommand("LUX", P4ActivatedAbilityCatalog.LuxResourceAbilityId, []));
            Assert.Equal(2, game.State.RunePools["P1"].SpellOnlyMana);
            Assert.DoesNotContain(self, BladePairs(game)["ALLY"]);
            await Reject(game.State, "P1", new AssembleEquipmentCommand("BLADE", "ALLY", ["ASSEMBLE_YELLOW", self]));
            await game.ColdCheckpoint();
            return;
        }
        Assert.Contains(self, BladePairs(game)["ALLY"]);
        var row = BladeRequirement(game);
        Assert.Contains(Assert.IsAssignableFrom<IEnumerable<ActionPromptChoiceDto>>(row["paymentResourceChoices"]),
            choice => choice.Id == "TAP_RUNE:YELLOW");
        var before = game.State;
        await game.Act("P1", new AssembleEquipmentCommand("BLADE", "ALLY",
            ["ASSEMBLE_YELLOW", "TAP_RUNE:YELLOW", "RECYCLE_RUNE:YELLOW", self]));
        await Choose(game, Assert.Single(game.State.PendingRuleChoice!.Request.Options,
            o => o.Id.StartsWith("RESOURCE:STELE:", StringComparison.Ordinal)
                && o.Id.EndsWith(P4ActivatedAbilityCatalog.AncientSteleConversionOptionalCostPrefix + "1", StringComparison.Ordinal)).Id);
        Assert.Equal(0, game.State.RunePools["P1"].Mana);
        Assert.Equal(1, game.State.PendingRuleChoice!.Request.Preview!.RunePools["P1"].Power);
        await game.ColdCheckpoint();
        var cancel = game.Fork();
        await Choose(cancel, "DECLINE");
        Cancelled(cancel, before);
        await cancel.ColdCheckpoint();
        await Choose(game, "SETT:ALLY:SETT:ANY");
        Assert.Equal(2, game.State.RunePools["P1"].PaidPowerThisTurn);
        Assert.Equal(0, game.State.RunePools["P1"].TotalPower);
        Assert.True(game.State.CardObjects["STELE"].IsExhausted);
        Assert.Single(game.Events(), e => e.Event.Kind == "RUNE_TAPPED");
        await game.Top();
        Assert.Equal("ALLY", game.State.CardObjects["BLADE"].AttachedToObjectId);
        await game.Replay();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConvertingOrangeForRedRecallNeedsTwoReadySources(bool anomalyReady)
    {
        var state = Put(Blade(), "WEAPON", "OGN·023/298", "P1", "BASE");
        state = Put(state, "DISCARD", "OGN·048/298", "P1", "HAND");
        state = Put(state, "STELE", P4ActivatedAbilityCatalog.AncientSteleCardNo, "P1", "BASE");
        state = Put(state, "ANOMALY", P4ActivatedAbilityCatalog.HextechAnomalyCardNo, "P1", "BASE");
        state = Put(state, "HEIMER", "OGN·111/298", "P1", "BASE");
        state = Put(state, "SPARE", "OGN·219/298", "P1", "BASE");
        var game = new Driver(state with { RunePools = new Dictionary<string, RunePool>(state.RunePools) {
            ["P1"] = new(0, 0, new Dictionary<string, int> { [RuneTrait.Yellow] = 1, [RuneTrait.Orange] = 1 }) } });
        await game.Act("P1", new ActivateAbilityCommand("STELE", P4ActivatedAbilityCatalog.AncientSteleResourceAbilityId,
            [], [P4ActivatedAbilityCatalog.AncientSteleConversionOptionalCostPrefix + "0"]));
        if (!anomalyReady)
            await game.Act("P1", new ActivateAbilityCommand("ANOMALY", P4ActivatedAbilityCatalog.HextechAnomalyResourceAbilityId,
                [], [P4ActivatedAbilityCatalog.HextechAnomalyConversionOptionalCostPrefix + "0"]));
        await game.Act("P1", new ActivateAbilityCommand("WEAPON", P4ActivatedAbilityCatalog.MysteriousWeaponRecallAbilityId,
            ["ALLY"], ["DISCARD_HAND_CARD:DISCARD"]));
        await game.Top();
        var costs = BladePairs(game)["ALLY"];
        Assert.Contains("DESTROY_FRIENDLY_UNIT:SPARE", costs);
        Assert.Equal(anomalyReady, costs.Contains("DESTROY_FRIENDLY_UNIT:ALLY"));
        if (!anomalyReady)
        {
            // 旧客户端已提交的装配仍要能恢复原来的替换窗口并撤回。
            var previous = game.Fork();
            await previous.Act("P1", new AssembleEquipmentCommand("BLADE", "ALLY",
                ["ASSEMBLE_YELLOW", "DESTROY_FRIENDLY_UNIT:ALLY"]));
            await previous.ColdCheckpoint();
            await Choose(previous, "DECLINE");
            Cancelled(previous, game.State);
            await previous.Replay();
        }
        await game.Act("P1", new AssembleEquipmentCommand("BLADE", "ALLY",
            ["ASSEMBLE_YELLOW", anomalyReady ? "DESTROY_FRIENDLY_UNIT:ALLY" : "DESTROY_FRIENDLY_UNIT:SPARE"]));
        if (anomalyReady)
        {
            await ConvertOne(game, "ANOMALY", P4ActivatedAbilityCatalog.HextechAnomalyConversionOptionalCostPrefix);
            await ConvertOne(game, "HEIMER", "BORROWED_CONVERSION:");
            await Choose(game, Assert.Single(game.State.PendingRuleChoice!.Request.Options,
                o => o.Id.StartsWith("PAID_RECALL:ALLY:", StringComparison.Ordinal)).Id);
            Assert.True(game.State.CardObjects["HEIMER"].IsExhausted);
        }
        else Assert.Contains("SPARE", game.State.PlayerZones["P1"].Graveyard);
        Assert.Equal(anomalyReady ? 0 : 1, game.State.RunePools["P1"].TotalPower);
        await game.ColdCheckpoint();
        await game.Top();
        Assert.Equal("ALLY", game.State.CardObjects["BLADE"].AttachedToObjectId);
        await game.Replay();
    }

    [Fact]
    public async Task PayingOrangeCanEnableAnotherRecallEvenWhenHeimerCannotMakeRed()
    {
        var state = Put(Boon(Blade(), "ALLY"), "HOST", "SFD·173/221", "P1", "BASE");
        state = Put(state, "SIVIR", "SFD·143/221", "P1", "BASE");
        state = Put(state, "SONG", "SFD·059/221", "P1", "BASE");
        state = Put(state, "GLASSES", "VEN·137", "P1", "BASE");
        state = Put(state, "ANOMALY", P4ActivatedAbilityCatalog.HextechAnomalyCardNo, "P1", "BASE");
        state = Put(state, "STELE", P4ActivatedAbilityCatalog.AncientSteleCardNo, "P1", "BASE");
        state = Put(state, "HEIMER", "OGN·111/298", "P1", "BASE");
        state = Put(state, "WEAPON", "OGN·023/298", "P1", "BASE");
        state = Put(state, "DISCARD", "OGN·048/298", "P1", "HAND");
        state = Put(state, "YELLOW", "UNL-R06", "P1", "BASE");
        state = Put(state, "ORANGE", "UNL-R04", "P1", "BASE");
        var game = new Driver(state);
        await game.Act("P1", new AssembleEquipmentCommand("SONG", "HOST", ["ASSEMBLE_GREEN"]));
        await game.Top();
        await game.Act("P1", new AssembleEquipmentCommand("GLASSES", "HOST", ["ASSEMBLE_YELLOW"]));
        await game.Top();
        await Choose(game, "COPY:SIVIR");
        await game.Act("P1", new EndTurnCommand());
        await game.Act("P2", new EndTurnCommand());
        await game.Act("P1", new RecycleRuneCommand("YELLOW"));
        await game.Act("P1", new RecycleRuneCommand("ORANGE"));
        await game.Act("P1", new ActivateAbilityCommand("STELE", P4ActivatedAbilityCatalog.AncientSteleResourceAbilityId,
            [], [P4ActivatedAbilityCatalog.AncientSteleConversionOptionalCostPrefix + "0"]));
        await game.Act("P1", new ActivateAbilityCommand("ANOMALY", P4ActivatedAbilityCatalog.HextechAnomalyResourceAbilityId,
            [], [P4ActivatedAbilityCatalog.HextechAnomalyConversionOptionalCostPrefix + "0"]));
        await game.Act("P1", new ActivateAbilityCommand("WEAPON", P4ActivatedAbilityCatalog.MysteriousWeaponRecallAbilityId,
            ["ALLY"], ["DISCARD_HAND_CARD:DISCARD"]));
        await game.Top();
        const string self = "DESTROY_FRIENDLY_UNIT:ALLY";
        Assert.Equal(0, game.State.RunePools["P1"].PaidPowerThisTurn);
        Assert.Contains(self, BladePairs(game)["ALLY"]);
        await game.Act("P1", new AssembleEquipmentCommand("BLADE", "ALLY", ["ASSEMBLE_YELLOW", self]));
        await game.ColdCheckpoint();
        await ConvertOne(game, "HEIMER", "BORROWED_CONVERSION:");
        Assert.Equal(2, game.State.RunePools["P1"].PaidPowerThisTurn);
        Assert.Equal(6, ArmamentMightTests.Might(game.State));
        Assert.True(game.State.CardObjects["ALLY"].IsExhausted);
        await game.Top();
        Assert.Equal("ALLY", game.State.CardObjects["BLADE"].AttachedToObjectId);
        await game.Replay();
    }

    private static Task ConvertOne(Driver game, string source, string prefix) =>
        Choose(game, Assert.Single(game.State.PendingRuleChoice!.Request.Options,
            o => o.Id.StartsWith($"RESOURCE:{source}:", StringComparison.Ordinal)
                && o.Id.EndsWith(prefix + "1", StringComparison.Ordinal)).Id);

    [Fact]
    public async Task ConversionUsingUncommittedYellowWaitsForTheNextSettAnswer()
    {
        var state = Put(Boon(Blade(), "ALLY"), "SETT", "OGN·269/298", "P1", "LEGEND");
        state = Put(state, "ANOMALY", P4ActivatedAbilityCatalog.HextechAnomalyCardNo, "P1", "BASE");
        for (var i = 1; i <= 3; i++) state = Put(state, "YELLOW-" + i, "UNL-R06", "P1", "BASE");
        var game = new Driver(state with { RunePools = new Dictionary<string, RunePool>(state.RunePools) { ["P1"] = RunePool.Empty } });
        var before = game.State;
        await game.Act("P1", new AssembleEquipmentCommand("BLADE", "ALLY",
            ["ASSEMBLE_YELLOW", "RECYCLE_RUNE:YELLOW-1", "RECYCLE_RUNE:YELLOW-2", "DESTROY_FRIENDLY_UNIT:ALLY"]));
        await ConvertOne(game, "ANOMALY", P4ActivatedAbilityCatalog.HextechAnomalyConversionOptionalCostPrefix);
        Assert.Equal(RunePool.Empty, game.State.RunePools["P1"]);
        Assert.Equal(0, game.State.RunePools["P1"].PaidPowerThisTurn);
        var preview = game.State.PendingRuleChoice!.Request.Preview!.RunePools["P1"];
        Assert.Equal((1, 0, 2L), (preview.Mana, preview.TotalPower, preview.PaidPowerThisTurn));
        await game.ColdCheckpoint();
        var cancel = game.Fork();
        await Choose(cancel, "DECLINE");
        Cancelled(cancel, before);
        await cancel.ColdCheckpoint();
        await Choose(game, "SETT:ALLY:SETT:RUNE:YELLOW-3");
        Assert.Equal(3, game.State.RunePools["P1"].PaidPowerThisTurn);
        Assert.Equal(1, game.State.RunePools["P1"].Mana);
        Assert.True(game.State.CardObjects["ANOMALY"].IsExhausted);
        await game.Top();
        Assert.Equal("ALLY", game.State.CardObjects["BLADE"].AttachedToObjectId);
        await game.Replay();
    }

    [Fact]
    public async Task PayingInsideTheReplacementWindowMakesSivirTooStrongForSoraka()
    {
        var state = Put(Blade(), "SORAKA", "SFD·173/221", "P1", "BASE");
        state = Put(state, "SWORD", "SFD·022/221", "P1", "BASE");
        state = Put(state, "SETT", "OGN·269/298", "P1", "LEGEND");
        state = Put(state, "ANOMALY", P4ActivatedAbilityCatalog.HextechAnomalyCardNo, "P1", "BASE");
        state = Boon(Put(state, "HOST", "SFD·143/221", "P1", "BASE"), "HOST");
        var game = new Driver(CoreRuleEngine.RecomputeRuleDerivedKeywords(state with {
            CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
                ["SWORD"] = state.CardObjects["SWORD"] with { AttachedToObjectId = "SORAKA" } } }));
        var before = game.State;
        await game.Act("P1", new AssembleEquipmentCommand("BLADE", "HOST", ["ASSEMBLE_YELLOW", "DESTROY_FRIENDLY_UNIT:HOST"]));
        const string recall = "LOCAL_RECALL:HOST:SORAKA";
        Assert.Contains(game.State.PendingRuleChoice!.Request.Options, o => o.Id == recall);
        await ConvertOne(game, "ANOMALY", P4ActivatedAbilityCatalog.HextechAnomalyConversionOptionalCostPrefix);
        var next = game.State.PendingRuleChoice!.Request;
        Assert.Equal(2, next.Preview!.RunePools["P1"].PaidPowerThisTurn);
        Assert.Equal(7, ArmamentMightTests.Might(next.Preview));
        Assert.DoesNotContain(next.Options, o => o.Id == recall);
        await Choose(game, "DECLINE");
        Cancelled(game, before);
        await game.Replay();
    }

    [Fact]
    public async Task CopiedSivirCanUseTheCapturedSorakaTextAfterTheBladePaysTheSecondPower()
    {
        var state = Put(Boon(Blade(), "ALLY"), "HOST", "SFD·173/221", "P1", "BASE");
        state = Put(state, "SIVIR", "SFD·143/221", "P1", "BASE");
        state = Put(state, "SONG", "SFD·059/221", "P1", "BASE");
        state = Put(state, "GLASSES", "VEN·137", "P1", "BASE");
        state = Put(state, "ANOMALY", P4ActivatedAbilityCatalog.HextechAnomalyCardNo, "P1", "BASE");
        for (var i = 1; i <= 2; i++) state = Put(state, "YELLOW-" + i, "UNL-R06", "P1", "BASE");
        var game = new Driver(state);
        await game.Act("P1", new AssembleEquipmentCommand("SONG", "HOST", ["ASSEMBLE_GREEN"]));
        await game.Top();
        await game.Act("P1", new AssembleEquipmentCommand("GLASSES", "HOST", ["ASSEMBLE_YELLOW"]));
        await game.Top();
        await Choose(game, "COPY:SIVIR");
        await game.Act("P1", new EndTurnCommand());
        await game.Act("P2", new EndTurnCommand());
        await game.Act("P1", new RecycleRuneCommand("YELLOW-1"));
        await game.Act("P1", new ActivateAbilityCommand("ANOMALY", P4ActivatedAbilityCatalog.HextechAnomalyResourceAbilityId,
            [], [P4ActivatedAbilityCatalog.HextechAnomalyConversionOptionalCostPrefix + "1"]));
        Assert.Equal(1, game.State.RunePools["P1"].PaidPowerThisTurn);
        Assert.Equal(4, ArmamentMightTests.Might(game.State));
        const string self = "DESTROY_FRIENDLY_UNIT:ALLY";
        Assert.Contains(self, BladePairs(game)["ALLY"]);
        await game.Act("P1", new AssembleEquipmentCommand("BLADE", "ALLY", ["ASSEMBLE_YELLOW", "RECYCLE_RUNE:YELLOW-2", self]));
        Assert.Equal(6, ArmamentMightTests.Might(game.State));
        Assert.True(game.State.CardObjects["ALLY"].IsExhausted);
        await game.Top();
        Assert.Equal("ALLY", game.State.CardObjects["BLADE"].AttachedToObjectId);
        await game.Replay();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RedRecallNeedsTheYellowRunesManaWhenOnlyOrangePowerRemains(bool ready)
    {
        var state = Put(Blade(), "WEAPON", "OGN·023/298", "P1", "BASE");
        state = Put(state, "DISCARD", "OGN·048/298", "P1", "HAND");
        state = Put(state, "YELLOW", "UNL-R06", "P1", "BASE");
        state = Put(state, "STELE", P4ActivatedAbilityCatalog.AncientSteleCardNo, "P1", "BASE");
        state = Put(state, "SPARE", "OGN·219/298", "P1", "BASE");
        if (!ready) state = state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            ["YELLOW"] = state.CardObjects["YELLOW"] with { IsExhausted = true } } };
        var game = new Driver(state with { RunePools = new Dictionary<string, RunePool>(state.RunePools) {
            ["P1"] = new(0, 0, new Dictionary<string, int> { [RuneTrait.Orange] = 1 }) } });
        await game.Act("P1", new ActivateAbilityCommand("WEAPON", P4ActivatedAbilityCatalog.MysteriousWeaponRecallAbilityId,
            ["ALLY"], ["DISCARD_HAND_CARD:DISCARD"]));
        await game.Top();
        if (!ready)
        {
            Assert.DoesNotContain("DESTROY_FRIENDLY_UNIT:ALLY", BladePairs(game)["ALLY"]);
            await game.Replay();
            return;
        }
        Assert.Contains(Assert.IsAssignableFrom<IEnumerable<ActionPromptChoiceDto>>(BladeRequirement(game)["paymentResourceChoices"]),
            choice => choice.Id == "TAP_RUNE:YELLOW");
        await game.Act("P1", new AssembleEquipmentCommand("BLADE", "ALLY",
            ["ASSEMBLE_YELLOW", "TAP_RUNE:YELLOW", "RECYCLE_RUNE:YELLOW", "DESTROY_FRIENDLY_UNIT:ALLY"]));
        await ConvertOne(game, "STELE", P4ActivatedAbilityCatalog.AncientSteleConversionOptionalCostPrefix);
        await Choose(game, Assert.Single(game.State.PendingRuleChoice!.Request.Options,
            o => o.Id.StartsWith("PAID_RECALL:ALLY:", StringComparison.Ordinal)).Id);
        var pool = game.State.RunePools["P1"];
        Assert.Equal((0, 1, 2L), (pool.Mana, pool.TotalPower, pool.PaidPowerThisTurn));
        Assert.Equal(1, pool.PowerByTrait[RuneTrait.Orange]);
        await game.Top();
        Assert.Equal("ALLY", game.State.CardObjects["BLADE"].AttachedToObjectId);
        await game.Replay();
    }

    [Theory]
    [InlineData(8)]
    [InlineData(9)]
    public async Task TheCopiedRecallUsesTheWearersMightAfterPayingForAssembly(int count)
    {
        var state = Put(Put(Blade(), "HOST", "SFD·173/221", "P1", "BASE"), "YI", "OGS·004/024", "P1", "BASE");
        state = Put(Put(state, "SONG", "SFD·059/221", "P1", "BASE"), "GLASSES", "VEN·137", "P1", "BASE");
        for (var i = 1; i <= count; i++) state = Put(state, "RUNE-" + i, "UNL-R06", "P1", "BASE");
        var game = new Driver(state with {
            RunePools = new Dictionary<string, RunePool>(state.RunePools) { ["P1"] = new(2, 2) } });
        await game.Act("P1", new AssembleEquipmentCommand("SONG", "HOST", ["ASSEMBLE_GREEN"]));
        await game.Top();
        await game.Act("P1", new AssembleEquipmentCommand("GLASSES", "HOST", ["ASSEMBLE_YELLOW"]));
        await game.Top();
        await Choose(game, "COPY:YI");
        Assert.Equal(8, ArmamentMightTests.Might(game.State));
        Assert.Equal(0, game.State.RunePools["P1"].TotalPower);
        const string self = "DESTROY_FRIENDLY_UNIT:ALLY";
        var assemble = new AssembleEquipmentCommand("BLADE", "ALLY", ["ASSEMBLE_YELLOW", "RECYCLE_RUNE:RUNE-8", self]);
        Assert.Equal(count == 9, BladePairs(game)["ALLY"].Contains(self));
        if (count == 8)
        {
            await Reject(game.State, "P1", assemble);
            await game.ColdCheckpoint();
            return;
        }
        await game.Act("P1", assemble);
        await game.Top();
        Assert.Equal("ALLY", game.State.CardObjects["BLADE"].AttachedToObjectId);
        await game.Replay();
    }

    [Fact]
    public async Task SorakaSavesTheCostPoroForItsOwnEquipment()
    {
        var state = Put(Put(Create(), "BLADE", "SFD·178/221", "P1", "BASE"), "PORO", "OGN·210/298", "P1", "BASE");
        var game = new Driver(Put(state, "SORAKA", "SFD·173/221", "P1", "BASE"));
        Assert.Contains("DESTROY_FRIENDLY_UNIT:PORO", BladePairs(game)["PORO"]);
        await game.Act("P1", new AssembleEquipmentCommand("BLADE", "PORO", ["ASSEMBLE_YELLOW", "DESTROY_FRIENDLY_UNIT:PORO"]));
        Assert.True(game.State.CardObjects["PORO"].IsExhausted);
        await game.Top();
        Assert.Equal("PORO", game.State.CardObjects["BLADE"].AttachedToObjectId);
    }


    private static MatchState Boon(MatchState state, string id)
    {
        var unit = state.CardObjects[id];
        return state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            [id] = unit with { Power = unit.Power + 1, Tags = [..unit.Tags, CardObjectTags.Boon] } } };
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConvertBlueToKeepWildcardForWeaponRecall(bool borrowed)
    {
        var state = Put(Blade(), "WEAPON", "OGN·023/298", "P1", "BASE");
        state = Put(state, "DISCARD", "OGN·048/298", "P1", "HAND");
        state = Put(state, "ANOMALY", P4ActivatedAbilityCatalog.HextechAnomalyCardNo, "P1", "BASE");
        if (borrowed) state = Put(state, "HEIMER", "OGN·111/298", "P1", "BASE");
        var game = new Driver(state with { RunePools = new Dictionary<string, RunePool>(state.RunePools) {
            ["P1"] = new(0, 1, new Dictionary<string, int> { [RuneTrait.Blue] = 1, [RuneTrait.Yellow] = 1 }) } });
        await game.Act("P1", new ActivateAbilityCommand("WEAPON", P4ActivatedAbilityCatalog.MysteriousWeaponRecallAbilityId,
            ["ALLY"], ["DISCARD_HAND_CARD:DISCARD"]));
        await game.Top();
        await game.Act("P1", new AssembleEquipmentCommand("BLADE", "ALLY", ["ASSEMBLE_YELLOW", "DESTROY_FRIENDLY_UNIT:ALLY"]));
        var source = borrowed ? "HEIMER" : "ANOMALY";
        var pay = Assert.Single(game.PromptFor("P1").Candidates!, c => c.Enabled && c.Action == CommandTypes.PayCost);
        var choices = Assert.IsAssignableFrom<IEnumerable<ActionPromptChoiceDto>>(pay.Metadata!["paymentChoices"]);
        var conversions = choices.Where(o => o.Id.StartsWith($"RESOURCE:{source}:", StringComparison.Ordinal)).ToArray();
        Assert.Equal(["0", "1", "2", "BY_TRAIT"], conversions.Select(o => o.Id.Split(':')[^1]));
        await Choose(game, conversions[^1].Id);
        await game.ColdCheckpoint();
        await Choose(game, game.State.PendingRuleChoice!.Request.Options.First().Id); // 保留通用符能
        await Choose(game, game.State.PendingRuleChoice!.Request.Options.Last().Id); // 转换蓝色
        var preview = game.State.PendingRuleChoice!.Request.Preview!;
        Assert.Equal(1, preview.RunePools["P1"].Power);
        Assert.Equal(0, preview.RunePools["P1"].PowerByTrait.GetValueOrDefault(RuneTrait.Blue));
        await Choose(game, Assert.Single(game.State.PendingRuleChoice.Request.Options, o => o.Id.StartsWith("PAID_RECALL:ALLY:")).Id);
        Assert.Equal(1, game.State.RunePools["P1"].Mana);
        Assert.Equal(0, game.State.RunePools["P1"].TotalPower);
        await game.Top();
        Assert.Equal("ALLY", game.State.CardObjects["BLADE"].AttachedToObjectId);
        await game.Replay();
    }

    private static MatchState Blade() => Put(Create(), "BLADE", "SFD·178/221", "P1", "BASE");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SelfPaymentNeedsAReplacementThatCanKeepTheWearer(bool morde)
    {
        var state = morde ? Put(Blade(), "ALLY", "RAD·020/167", "P1", "BASE")
            : Put(Blade(), "SORAKA", "SFD·173/221", "P1", "BASE");
        var game = new Driver(Put(state, "RUNE", "UNL-R06", "P1", "BASE"));
        await game.Act("P1", new TapRuneCommand("RUNE"));
        const string cost = "DESTROY_FRIENDLY_UNIT:ALLY";
        if (morde)
            Assert.DoesNotContain(CommandTypes.AssembleEquipment, game.PromptFor("P1").EnabledActions());
        else
            Assert.Equal(["DESTROY_FRIENDLY_UNIT:SORAKA"], BladePairs(game)["ALLY"]);
        var assemble = new AssembleEquipmentCommand("BLADE", "ALLY", ["ASSEMBLE_YELLOW", cost]);
        var hash = MatchStateHasher.Hash(game.State);
        var result = await game.TryAct("P1", assemble);
        Assert.False(result.Accepted);
        Assert.Empty(result.Events);
        Assert.Equal(hash, MatchStateHasher.Hash(result.State));
        await game.Fork().ColdCheckpoint();

        state = morde ? Put(state, "OTHER-UNIT", "OGN·219/298", "P1", "BASE")
            : Put(state, "GLASS", "OGN·077/298", "P1", "BASE");
        game = new Driver(state);
        Assert.Contains(cost, BladePairs(game)["ALLY"]);
        await game.Act("P1", assemble);
        if (morde) await Choose(game, "SACRIFICE_RECALL:ALLY:OTHER-UNIT");
        await game.Top();
        Assert.Equal("ALLY", game.State.CardObjects["BLADE"].AttachedToObjectId);
        await game.Replay();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SacrificingTheTargetRestoresResourcesAndTheAbilityToTryAgain(bool sacrifice)
    {
        var state = Put(Put(Blade(), "MORDE", "RAD·020/167", "P1", "BASE"), "YELLOW", "UNL-R06", "P1", "BASE");
        if (sacrifice)
        {
            state = Put(state, "LEGEND", "VEN·141", "P1", "LEGEND");
            state = Put(state, "WEAPON", "OGN·023/298", "P1", "BASE");
            state = Put(state, "DISCARD", "OGN·048/298", "P1", "HAND");
            state = Put(state, "EXTRA", "UNL-R06", "P1", "BASE");
        }
        var game = new Driver(state);
        if (sacrifice)
        {
            await game.Act("P1", new ActivateAbilityCommand("WEAPON", P4ActivatedAbilityCatalog.MysteriousWeaponRecallAbilityId,
                ["MORDE"], ["DISCARD_HAND_CARD:DISCARD"]));
            await game.Top();
        }
        var start = game.State;
        var action = new AssembleEquipmentCommand("BLADE", "ALLY",
            ["ASSEMBLE_YELLOW", "RECYCLE_RUNE:YELLOW", "DESTROY_FRIENDLY_UNIT:MORDE"]);
        Assert.Contains("DESTROY_FRIENDLY_UNIT:MORDE", BladePairs(game)["ALLY"]);
        if (sacrifice)
        {
            await game.Act("P1", action);
            await Choose(game, "TAP_RUNE:EXTRA");
            Assert.True(game.State.CardObjects["EXTRA"].IsExhausted);
            var resource = Assert.Single(game.State.PendingRuleChoice!.Request.Options,
                o => o.Id.StartsWith("LEGEND_RESOURCE:LEGEND:", StringComparison.Ordinal));
            await Choose(game, resource.Id);
            Assert.Equal(2, game.State.RunePools["P1"].PaidPowerThisTurn);
            await Choose(game, "SACRIFICE_RECALL:MORDE:ALLY");
            Cancelled(game, start);
            var incorrect = game.State with { RunePools = new Dictionary<string, RunePool>(game.State.RunePools) {
                ["P1"] = game.State.RunePools["P1"] with { PaidPowerThisTurn = 2 } } };
            Assert.Contains(ArmamentGrantedCombatTriggerTests.Errors(game, incorrect),
                e => e.Contains("power payment counter differs", StringComparison.Ordinal));
        }
        await game.Act("P1", action);
        await Choose(game, "DECLINE");
        Assert.Contains("MORDE", game.State.PlayerZones["P1"].Graveyard);
        Assert.Equal(1, game.State.RunePools["P1"].PaidPowerThisTurn);
        await game.Top();
        Assert.Equal("ALLY", game.State.CardObjects["BLADE"].AttachedToObjectId);
    }

    [Fact]
    public async Task AnExhaustedSageRaisesSeraphinesPowerBeforeTheNextChoice()
    {
        var state = Put(Put(Blade(), "SORAKA", "SFD·173/221", "P1", "BASE"), "SAGE", "UNL-093/219", "P1", "BASE");
        state = Put(Put(state, "SERAPHINE", "RAD·138/167", "P1", "BASE"), "SETT", "OGN·269/298", "P1", "LEGEND");
        state = state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            ["ALLY"] = state.CardObjects["ALLY"] with { IsExhausted = true } } };
        var game = new Driver(Boon(state, "SERAPHINE"));
        var start = game.State;
        Assert.Contains("DESTROY_FRIENDLY_UNIT:SERAPHINE", BladePairs(game)["SERAPHINE"]);
        await game.Act("P1", new AssembleEquipmentCommand("BLADE", "SERAPHINE", ["ASSEMBLE_YELLOW", "DESTROY_FRIENDLY_UNIT:SERAPHINE"]));
        var options = game.State.PendingRuleChoice!.Request.Options;
        Assert.Contains(options, o => o.Id == "LOCAL_RECALL:SERAPHINE:SORAKA");
        await Choose(game, Assert.Single(options, o => o.Id.StartsWith("RESOURCE:SAGE:", StringComparison.Ordinal)).Id);
        Assert.True(game.State.CardObjects["SAGE"].IsExhausted);
        Assert.DoesNotContain(game.State.PendingRuleChoice!.Request.Options, o => o.Id == "LOCAL_RECALL:SERAPHINE:SORAKA");
        await Choose(game, "DECLINE");
        Cancelled(game, start);
    }

    [Fact]
    public async Task TheEighthRunePaysForTheBladeBeforeSorakaComparesPower()
    {
        var state = Put(Put(Blade(), "SORAKA", "SFD·173/221", "P1", "BASE"), "YI", "OGS·004/024", "P1", "BASE");
        for (var i = 1; i <= 8; i++) state = Put(state, "R" + i, "UNL-R06", "P1", "BASE");
        var game = new Driver(Boon(state, "SORAKA"));
        Assert.Contains("DESTROY_FRIENDLY_UNIT:YI", BladePairs(game)["YI"]);
        await game.Act("P1", new AssembleEquipmentCommand("BLADE", "YI",
            ["ASSEMBLE_YELLOW", "RECYCLE_RUNE:R8", "DESTROY_FRIENDLY_UNIT:YI"]));
        Assert.Contains("R8", game.State.PlayerZones["P1"].RuneDeck);
        Assert.True(game.State.CardObjects["YI"].IsExhausted);
        await game.Top();
        Assert.Equal("YI", game.State.CardObjects["BLADE"].AttachedToObjectId);
    }

    [Fact]
    public async Task ThreeReplacementSourcesAndAFollowerOfferTheCostWithoutPlayingOutBranches()
    {
        var state = Put(Blade(), "SINGER", "RAD·138/167", "P1", "HAND");
        for (var i = 1; i <= 3; i++) state = Put(state, "M" + i, "RAD·020/167", "P1", "BASE");
        var game = new Driver(state);
        await game.Act("P1", new PlayCardCommand("SINGER", "RAD·138/167", [], Destination: "BASE"));
        await game.Top();
        var minion = Assert.Single(game.State.CardObjects.Values, c => c.TokenFactoryCardNo == "OGN·271/298").ObjectId;
        var samples = new double[10];
        for (var i = 0; i < samples.Length; i++)
        {
            var timer = Stopwatch.StartNew();
            var pairs = BladePairs(game);
            samples[i] = timer.Elapsed.TotalMilliseconds;
            Assert.Contains("DESTROY_FRIENDLY_UNIT:M1", pairs[minion]);
            Assert.DoesNotContain("DESTROY_FRIENDLY_UNIT:" + minion, pairs[minion]);
        }
        output.WriteLine($"Assembly prompts (10) mean {samples.Average():F2} ms, max {samples.Max():F2} ms");
        await Reject(game.State, "P1", new AssembleEquipmentCommand("BLADE", minion, ["ASSEMBLE_YELLOW", "DESTROY_FRIENDLY_UNIT:" + minion]));
        await game.Act("P1", new AssembleEquipmentCommand("BLADE", minion, ["ASSEMBLE_YELLOW", "DESTROY_FRIENDLY_UNIT:M1"]));
        await Choose(game, "DECLINE");
        await game.Top();
        Assert.Equal(minion, game.State.CardObjects["BLADE"].AttachedToObjectId);
    }
}
