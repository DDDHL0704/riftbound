using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using static Riftbound.ConformanceTests.RadGearTestPosition;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

public sealed class AmbushPaymentRollbackTests
{
    private static MatchState Setup(bool spare)
    {
        var state = Put(OriannaLegendEquipmentUnitTests.Position(), "GLASS", "OGN·077/298", "P1", "BASE");
        if (spare) state = Put(state, "SPARE", "OGN·077/298", "P1", "BASE");
        state = Put(state, "YELLOW", "UNL-R06", "P1", "BASE");
        return Put(state, "DOG", "UNL-075/219", "P1", "BASE");
    }

    private static async Task<Driver> Animate(MatchState state)
    {
        var game = new Driver(state);
        await OriannaLegendEquipmentUnitTests.BeginMain(game);
        await OriannaLegendEquipmentUnitTests.Select(game, "GLASS");
        await OriannaLegendEquipmentUnitTests.Pay(game);
        await game.Top();
        return game;
    }

    private static async Task<Driver> AmbushPosition(bool spare, string attacker = "GLASS")
    {
        var game = await Animate(Put(Setup(spare), "WOLF", "UNL-166/219", "P1", "HAND"));
        await game.Act("P1", new MoveUnitCommand(attacker, "BASE", "BATTLEFIELD:BF"));
        await game.TapRunes("P1", ["RUNE-1", "RUNE-2", "RUNE-3", "RED"]);
        return game;
    }

    private static PlayCardCommand Ambush() => new("WOLF", "UNL-166/219", [], Mode: "AMBUSH",
        OptionalCosts: ["RECYCLE_RUNE:YELLOW", "DESTROY_FRIENDLY_TRAIT_UNIT:DOG"], Destination: "BATTLEFIELD:BF");

    [Fact]
    public async Task AutomaticReplacementCannotAdvanceTheClockWithAnIllegalAmbush()
    {
        var game = await AmbushPosition(false);
        var hash = MatchStateHasher.Hash(game.State);
        var result = await new CoreRuleEngine().ResolveAsync(game.State, new("ambush", "P1", CommandTypes.PlayCard), Ambush(), default);
        Assert.False(result.Accepted);
        Assert.Equal(ErrorCodes.InvalidTarget, result.ErrorCode);
        Assert.Equal("费用支付后伏击的入场位置或反应权限已不合法。", result.ErrorMessage);
        Assert.Empty(result.Events);
        Assert.Equal(hash, MatchStateHasher.Hash(result.State));
        Assert.Equal(hash, MatchStateHasher.Hash(game.State));
        await game.ColdCheckpoint();
    }

    [Fact]
    public async Task TheSacrificesOriginalFieldStillAllowsTheWolfAfterRecall()
    {
        var game = await AmbushPosition(false, "DOG");
        await game.Act("P1", Ambush());
        Assert.Contains("DOG", game.State.PlayerZones["P1"].Base);
        Assert.Contains("GLASS", game.State.PlayerZones["P1"].Graveyard);
        Assert.Equal("BF", game.State.ObjectLocations["WOLF"].BattlefieldObjectId);
        await game.ColdCheckpoint();
    }

    private static async Task<Driver> Shift(bool protectGlass)
    {
        var state = Put(Setup(true), "OTHER", "VEN·160", "P2", "BATTLEFIELD", "OTHER");
        state = RadUnitEffectTestFixture.Place(state, "ENEMY", "P2", "BATTLEFIELD", "OTHER");
        state = Put(Put(state, "SHIFT", "SFD·200/221", "P2", "HAND"), "WOLF", "UNL-166/219", "P2", "BASE");
        state = state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            ["WOLF"] = state.CardObjects["WOLF"] with { OwnerId = "P1" } } };
        foreach (var id in new[] { "BLUE1", "BLUE2", "BLUE3" }) state = Put(state, id, "UNL-R03", "P2", "BASE");
        if (protectGlass) state = Put(state, "BUFF", "OGN·058/298", "P1", "HAND");
        var game = await Animate(state);
        // 354.3 resolves the three damage first. Keep the sole Ambush enabler alive until the sacrifice.
        if (protectGlass)
        {
            await game.TapRunes("P1", ["RUNE-1", "RUNE-2"]);
            await game.Act("P1", new PlayCardCommand("BUFF", "OGN·058/298", ["GLASS"]));
            await game.Top();
        }
        await game.Act("P1", new MoveUnitCommand("GLASS", "BASE", "BATTLEFIELD:OTHER"));
        await game.Act("P1", new PassFocusCommand());
        await game.TapRunes("P2", ["BLUE1", "BLUE2", "BLUE3"]);
        await game.Act("P2", new PlayCardCommand("SHIFT", "SFD·200/221", ["WOLF", "GLASS"], OptionalCosts: ["RECYCLE_RUNE:BLUE1"]));
        await game.Top();
        return game;
    }

    private static PlayCardCommand Recast(string destination) => new("WOLF", "UNL-166/219", [],
        OptionalCosts: ["DESTROY_FRIENDLY_TRAIT_UNIT:DOG"], Destination: destination);

    private static PendingEffectPlayState PlayStep(Driver game)
    {
        var pending = Assert.IsType<PendingEffectPlayState>(game.State.PendingEffectPlay);
        Assert.Equal("P1", pending.PlayerId);
        var view = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(game.SnapshotFor("P1").Timing["pendingEffectPlay"]);
        Assert.Equal(CommandTypes.PlayCard, view["step"]);
        return pending;
    }

    private static DeckPlaySequenceContext Waiting(Driver game, params string[] remaining)
    {
        var pending = PlayStep(game);
        var sequence = Assert.IsType<DeckPlaySequenceContext>(pending.Parent.DeckPlaySequence);
        Assert.True(sequence.ParentCompleted);
        Assert.Equal(remaining, sequence.Queue.Skip(sequence.PlayIndex).Select(q => q.Card.ObjectId));
        Assert.Equal(remaining[0], Assert.Single(pending.Sources).Key);
        Assert.Equal(remaining, game.State.StackItems.Where(s => s.DeckPlayPendingCard != null).Select(s => s.SourceObjectId));
        foreach (var slot in sequence.Queue.Skip(sequence.PlayIndex))
        {
            Assert.Equal("STACK", game.State.ObjectLocations[slot.Card.ObjectId].Zone);
            Assert.Equal(slot.Card.Generation, game.State.CardObjects[slot.Card.ObjectId].ObjectGeneration);
        }
        return sequence;
    }

    private static async Task<DeckPlaySequenceContext> CancelQueuedAmbush(Driver game, params string[] remaining)
    {
        await game.Act("P1", new RecycleRuneCommand("YELLOW"));
        var queue = Waiting(game, remaining);
        await CancelAmbush(game);
        var restored = Waiting(game, remaining);
        Assert.Equal(queue.PlayIndex, restored.PlayIndex);
        Assert.Equal(MatchStateHasher.HashValue(queue), MatchStateHasher.HashValue(restored));
        return restored;
    }

    private static async Task CancelAmbush(Driver game)
    {
        var before = game.State;
        var pending = PlayStep(game);
        Assert.Equal(1, before.RunePools["P1"].TotalPower);
        await game.Act("P1", Recast("BATTLEFIELD:OTHER"));
        await ReplaceWith(game, "GLASS");
        Assert.Equal("AMBUSH_CANCELLED", game.Events()[^1].Event.Kind);
        Assert.Equal(MatchStateHasher.Hash(before with { Tick = game.State.Tick }), MatchStateHasher.Hash(game.State));
        Assert.Equal(pending.ChoiceId, PlayStep(game).ChoiceId);
        Assert.Equal(before.RunePools["P1"].TotalPower, game.State.RunePools["P1"].TotalPower);
        Assert.Contains("YELLOW", game.State.PlayerZones["P1"].RuneDeck);
        await game.ColdCheckpoint();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task APreQueueArcaneShiftSaveKeepsTheWolfBanishedOnRollback(bool decline)
    {
        // Captured on e811a9fc7 after recycling YELLOW in the original #1521 scenario, before the damage instruction.
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "recovery", "arcane-shift-before-queue.json");
        var saved = JsonSerializer.Deserialize<MatchState>(await File.ReadAllTextAsync(path), JsonSerializerOptions.Web)!;
        var game = new Driver(Assert.IsType<MatchState>(ResumedMatchState.In("RESUME-AMBUSH", saved)));
        await CancelAmbush(game);
        Assert.Equal("BANISHED", PlayStep(game).SourceZone);
        Assert.Contains("WOLF", game.State.PlayerZones["P1"].Banished);
        if (decline)
        {
            await game.Act("P1", new ChooseCardsCommand(PlayStep(game).ChoiceId, "EFFECT_PLAY", []));
            await ReplaceWith(game, "SPARE", "GLASS");
            Assert.Contains("GLASS", game.State.PlayerZones["P1"].Base);
            Assert.Contains("WOLF", game.State.PlayerZones["P1"].Banished);
        }
        else
        {
            await game.Act("P1", Recast("BASE"));
            await ReplaceWith(game, "SPARE");
            Assert.Contains("WOLF", game.State.PlayerZones["P1"].Base);
        }
        Assert.Null(game.State.PendingEffectPlay);
        Assert.Contains("SHIFT", game.State.PlayerZones["P2"].Banished);
        await game.ColdCheckpoint();
    }

    [Fact]
    public async Task ArcaneShiftReplacesLethalDamageBeforeConfirmingTheWolf()
    {
        var game = await Shift(protectGlass: false);
        Assert.Contains(game.State.PendingRuleChoice!.Request.Options, o => o.Id == "GEAR:GLASS:GLASS");
        await ReplaceWith(game, "SPARE", "GLASS");
        Assert.Contains("GLASS", game.State.PlayerZones["P1"].Base);
        Waiting(game, "WOLF");
        await game.Act("P1", Recast("BASE"));
        Assert.Contains("WOLF", game.State.PlayerZones["P1"].Base);
        Assert.Contains("SHIFT", game.State.PlayerZones["P2"].Banished);
        await game.ColdCheckpoint();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ArcaneShiftKeepsItsRecastAndPooledPowerWhenTheAmbushLocationIsLost(bool decline)
    {
        var game = await Shift(protectGlass: true);
        Assert.Equal(3, game.State.CardObjects["GLASS"].Damage);
        Assert.Contains("SHIFT", game.State.PlayerZones["P2"].Banished);
        var restored = await CancelQueuedAmbush(game, "WOLF");
        var queued = Assert.Single(restored.Queue);
        // 354: while pending, the card is on the chain. Its return zone is the exile created by the spell.
        Assert.Equal("BANISHED", queued.OriginZone);
        if (decline)
        {
            await game.Act("P1", new ChooseCardsCommand(game.State.PendingEffectPlay!.ChoiceId, "EFFECT_PLAY", []));
            Assert.Contains("WOLF", game.State.PlayerZones["P1"].Banished);
            Assert.Equal(queued.BeforeBanishGeneration + 1, game.State.CardObjects["WOLF"].ObjectGeneration);
        }
        else
        {
            await game.Act("P1", Recast("BASE"));
            await ReplaceWith(game, "SPARE");
            Assert.Contains("WOLF", game.State.PlayerZones["P1"].Base);
            Assert.Single(game.State.CardPlays.Finalized, p => p.Source.ObjectId == "WOLF");
        }
        Assert.Null(game.State.PendingEffectPlay);
        Assert.Equal(3, game.State.CardObjects["GLASS"].Damage);
        Assert.Contains("SHIFT", game.State.PlayerZones["P2"].Banished);
        await game.ColdCheckpoint();
    }

    [Fact]
    public async Task DecliningTheRestoredAmbushAdvancesOnlyToTheEchoedUnit()
    {
        // Arcane Shift exiles itself. Echo Harrowing instead, then recall Kai'Sa so only GLASS allows Ambush.
        var state = RadUnitEffectTestFixture.Place(Setup(true), "ENEMY", "P2", "BATTLEFIELD", "OTHER");
        state = Put(state, "GATE", "SFD·078/221", "P1", "BASE");
        state = Put(state, "KAISA", "RAD·063/167", "P1", "BASE");
        state = Put(state, "RETURN", "OGN·104/298", "P1", "HAND");
        state = Put(state, "REVIVE", "OGN·198/298", "P1", "HAND");
        state = Put(state, "WOLF", "UNL-166/219", "P1", "GRAVEYARD");
        state = Put(state, "NEXT", "OGN·219/298", "P1", "GRAVEYARD");
        string[] purple = ["PURPLE1", "PURPLE2", "PURPLE3", "PURPLE4", "PURPLE5"];
        foreach (var id in purple) state = Put(state, id, "UNL-R05", "P1", "BASE");
        foreach (var id in new[] { "S1", "S2" }) state = Put(state, id, "UNL-093/219", "P1", "BASE");
        var game = await Animate(state);
        await game.Act("P1", new RecycleRuneCommand("RUNE-0"));
        await game.Act("P1", new ActivateAbilityCommand("GATE", P4ActivatedAbilityCatalog.NextSpellEchoAbilityId, []));
        await game.Top();
        await game.Act("P1", new MoveUnitCommand("GLASS", "BASE", "BATTLEFIELD:OTHER", [], ["GLASS", "KAISA"]));
        var disarm = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        await game.Act("P1", new ChooseCardsCommand(disarm.ChoiceId, disarm.ChoiceWindow, ["ENEMY"]));
        await game.Top();
        if (game.State.FocusPlayerId == "P2") await game.Act("P2", new PassFocusCommand());
        await game.TapRunes("P1", ["RUNE-1", "RUNE-2", "RUNE-3", "RED", "GREEN", "YELLOW", .. purple]);
        foreach (var id in new[] { "S1", "S2" })
            await game.Act("P1", new ActivateAbilityCommand(id, P4ActivatedAbilityCatalog.DragonSoulSageResourceAbilityId, []));
        await game.Act("P1", new PlayCardCommand("REVIVE", "OGN·198/298", ["WOLF"], OptionalCosts:
            ["ECHO", "RECYCLE_RUNE:PURPLE1", "RECYCLE_RUNE:PURPLE2", "RECYCLE_RUNE:PURPLE3", "RECYCLE_RUNE:PURPLE4"],
            RepeatChoices: [new("", ["NEXT"])]));
        await game.Act("P1", new PlayCardCommand("RETURN", "OGN·104/298", ["KAISA"]));
        await game.Top();
        await game.Top();
        var queue = await CancelQueuedAmbush(game, "WOLF", "NEXT");
        await game.Act("P1", new ChooseCardsCommand(game.State.PendingEffectPlay!.ChoiceId, "EFFECT_PLAY", []));
        var next = Waiting(game, "NEXT");
        Assert.Equal(1, next.PlayIndex);
        Assert.Equal(queue.Queue[1].Card, next.Queue[next.PlayIndex].Card);
        Assert.Contains("WOLF", game.State.PlayerZones["P1"].Graveyard);
        Assert.Equal(queue.Queue[0].BeforeBanishGeneration, game.State.CardObjects["WOLF"].ObjectGeneration);
        await game.Act("P1", new PlayCardCommand("NEXT", "OGN·219/298", [], Destination: "BASE"));
        Assert.Contains("NEXT", game.State.PlayerZones["P1"].Base);
        Assert.Null(game.State.PendingEffectPlay);
        await game.ColdCheckpoint();
    }

    [Fact]
    public async Task ReplacingTheSacrificeWithTheOnlyOccupantRestoresThePlayAndAllowsAnotherChoice()
    {
        var game = await AmbushPosition(true);
        var before = game.State;
        var ambush = Ambush();
        await game.Act("P1", ambush);
        await ReplaceWith(game, "GLASS");

        Assert.Null(game.State.PendingRuleChoice);
        Assert.Equal(MatchStateHasher.Hash(before with { Tick = game.State.Tick }), MatchStateHasher.Hash(game.State));
        var cancelled = Assert.Single(game.Events(), e => e.Tick == game.State.Tick).Event;
        Assert.Equal("AMBUSH_CANCELLED", cancelled.Kind);
        Assert.Equal(new[] { "destination", "playerId" }, cancelled.Payload.Keys.Order());
        var shown = Assert.Single(ResolutionResult.BuildViewingFrame(game.State, [cancelled], 1, game.State.Tick).Events);
        Assert.Equal(cancelled.Kind, shown.Kind);
        Assert.Contains("伏击取消", shown.Description);
        Assert.Equal("playerId", Assert.Single(shown.Payload).Key);
        await game.ColdCheckpoint();

        await game.Act("P1", ambush);
        await ReplaceWith(game, "SPARE");
        Assert.Equal("BF", game.State.ObjectLocations["WOLF"].BattlefieldObjectId);
        Assert.Contains("SPARE", game.State.PlayerZones["P1"].Graveyard);
        await game.ColdCheckpoint();
    }

    private static async Task ReplaceWith(Driver game, string gear, string victim = "DOG")
    {
        var request = game.State.PendingRuleChoice!.Request;
        var option = $"GEAR:{victim}:{gear}";
        Assert.Contains(request.Options, o => o.Id == option);
        await game.Act("P1", new PayCostCommand(request.Id, "RULE_REPLACEMENT", [option]));
    }
}
