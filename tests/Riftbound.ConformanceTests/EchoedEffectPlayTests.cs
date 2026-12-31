using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;
using static Riftbound.ConformanceTests.RadGearTestPosition;

namespace Riftbound.ConformanceTests;

// CN 820.1.d.1 / 820.2.a / 820.3.a: a spell whose effect plays a card repeats like any other spell. The Echo here is
// the one 预时之门 really gives, and the driver recovers after every command: once the spell is confirmed, while it
// waits for either play, and after it left the chain.
public sealed class EchoedEffectPlayTests
{

    // CN 354.2–4: the whole instruction, including its Echo, precedes the first destination or payment.
    [Fact]
    public async Task NamedPermanentsWaitInDeclarationOrderAfterBothExecutions()
    {
        string[] order = ["G2", "G0", "G1", "G4", "G3"];
        var game = await Open(Immortal, state => order.Aggregate(state,
            (current, id) => Put(current, id, Rearguard, "P1", "GRAVEYARD")));
        await Cast(game, Immortal, order[..3], order[3..]);
        Assert.Contains("SPELL", game.State.PlayerZones["P1"].Graveyard);
        for (var index = 0; index < order.Length; index++)
        {
            await AssertQueued(game, order[index..]);
            var turn = game.State.PendingEffectPlay!;
            Assert.True(turn.IgnoreBaseMana && turn.IgnoreBasePower);
            if (index == 0)
                await Reject(game.State, "P1", new PlayCardCommand(order[1], Rearguard, [], Destination: "BASE"));
            await Play(game, "P1", order[index]);
            Assert.Contains(order[index], game.State.PlayerZones["P1"].Base);
        }
        await Finished(game);
    }

    [Fact]
    public async Task ShiftDealsDamageAndExilesItselfBeforeTheOnlyUnitNeedsALocation()
    {
        const string shift = "SFD·200/221";
        var game = await Open(shift, state => Put(state, "THEIRS", Dragon, "P2", "BATTLEFIELD", "OTHER"));
        await Cast(game, shift, ["ALLY", "THEIRS"], ["GUARD", "THEIRS"]);
        await AssertQueued(game, "ALLY");
        Assert.Contains("SPELL", game.State.PlayerZones["P1"].Banished);
        Assert.Equal(4, game.State.CardObjects["THEIRS"].Damage);
        await Play(game, "P1", "ALLY");
        Assert.Contains("ALLY", game.State.PlayerZones["P1"].Base);
        var order = game.Events().Select(e => e.Event.Kind).ToArray();
        Assert.Contains("DAMAGE_APPLIED", order);
        Assert.True(Array.IndexOf(order, "DAMAGE_APPLIED") < Array.IndexOf(order, "UNIT_PLAYED_TO_BASE"));
        await Finished(game, "BANISHED");
    }

    [Fact]
    public async Task BothRescuesArePublicBeforeTheFirstIsConfirmed()
    {
        var game = await Open(Rescue, state =>
        {
            state = Put(state, "GAREN", "OGS·013/024", "P1", "BATTLEFIELD", "BF");
            var guard = state.CardObjects["GUARD"];
            return state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects)
                { ["GUARD"] = guard with { Damage = guard.Power } } };
        });
        await Cast(game, Rescue, ["GAREN"], ["GUARD"]);
        Assert.Contains("SPELL", game.State.PlayerZones["P1"].Graveyard);
        await AssertQueued(game, "GAREN", "GUARD");
        await Play(game, "P1", "GAREN");
        Assert.Contains("GAREN", game.State.PlayerZones["P1"].Base);
        await AssertQueued(game, "GUARD");
        await Play(game, "P1", "GUARD");
        Assert.Contains("GUARD", game.State.PlayerZones["P1"].Base);
        Assert.DoesNotContain(game.Events(), e => e.Event.Kind == "UNIT_DESTROYED");
        await Finished(game);
    }

    private static async Task AssertQueued(Driver game, params string[] remaining)
    {
        await game.ColdCheckpoint();
        var pending = Assert.IsType<PendingEffectPlayState>(game.State.PendingEffectPlay);
        Assert.True(pending.Parent.EffectPlayCompleted);
        Assert.Equal("STACK", pending.SourceZone);
        Assert.Equal(remaining[0], Assert.Single(pending.Sources).Key);
        Assert.Null(game.State.PriorityPlayerId);
        Assert.Equal(remaining, game.State.StackItems.Where(s => s.DeckPlayPendingCard is not null).Select(s => s.SourceObjectId));
        foreach (var id in remaining)
        {
            var slot = Assert.Single(game.State.StackItems, item => item.SourceObjectId == id);
            Assert.Equal(game.State.CardObjects[id].ObjectGeneration, slot.DeckPlayPendingCard!.Card.Generation);
            Assert.Equal("STACK", game.State.ObjectLocations[id].Zone);
            Assert.DoesNotContain(id, game.State.PlayerZones["P1"].Base);
            Assert.Contains(game.SnapshotFor("P2").Stack.Cast<IReadOnlyDictionary<string, object?>>(),
                item => Equals(item["sourceObjectId"], id) && Equals(item["cardNo"], slot.CardNo));
        }
        var prompt = Assert.Single(game.PromptFor("P1").Candidates!, c => c.Action == CommandTypes.PlayCard && c.Enabled);
        Assert.Equal(remaining[0], Assert.Single(prompt.Sources!).Id);
        Assert.Null(game.SnapshotFor("P2").Timing.GetValueOrDefault("resolvingSpell"));
    }

    private static async Task<Driver> RaisePair(string first, string second, string? equipment = null)
    {
        var state = Put(Create(), "SPELL", Immortal, "P1", "HAND");
        state = Put(Put(state, "FIRST", first, "P1", "GRAVEYARD"), "SECOND", second, "P1", "GRAVEYARD");
        if (equipment is not null) state = Put(state, "SWORD", equipment, "P1", "BASE");
        var game = new Driver(TriggerPowerRecyclePaymentTests.Pool(state,
            new(9, 0, new Dictionary<string, int> { [RuneTrait.Yellow] = 2, [RuneTrait.Red] = 1 })));
        await game.PlayQuoted("P1", new("SPELL", Immortal, ["FIRST", "SECOND"]));
        await game.Top();
        await AssertQueued(game, "FIRST", "SECOND");
        Assert.Equal((1, 1), (game.State.RunePools["P1"].Mana, game.State.RunePools["P1"].PowerByTrait[RuneTrait.Red]));
        return game;
    }

    private static PlayCardCommand WithHaste(string id, string card)
        => new(id, card, [], Destination: "BASE", OptionalCosts: [HasteOptionalCostNames.HasteReady]);

    [Fact]
    public async Task OnlyTheFirstRearguardCanSpendTheLastManaAndRedPower()
    {
        var game = await RaisePair(Rearguard, Rearguard);
        await game.PlayQuoted("P1", WithHaste("FIRST", Rearguard));
        Assert.False(game.State.CardObjects["FIRST"].IsExhausted);
        Assert.Equal((0, 0), (game.State.RunePools["P1"].Mana, game.State.RunePools["P1"].TotalPower));
        await AssertQueued(game, "SECOND");
        await Reject(game.State, "P1", WithHaste("SECOND", Rearguard));
        var resumed = new Driver(Assert.IsType<MatchState>(ResumedMatchState.In("RESUME-QUEUE", game.State)));
        await Play(resumed, "P1", "SECOND");
        await resumed.ColdCheckpoint();
        await Play(game, "P1", "SECOND");
        Assert.Equal(game.State.PlayerZones["P1"].Base.ToArray(), resumed.State.PlayerZones["P1"].Base.ToArray());
        Assert.True(resumed.State.CardObjects["SECOND"].IsExhausted);
        Assert.True(game.State.CardObjects["SECOND"].IsExhausted);
        await Finished(game);
        await game.Act("P1", new EndTurnCommand());
        await game.Replay();
    }

    [Fact]
    public async Task ReksaiGrantsHasteToTheNextQueuedChompers()
    {
        const string chompers = "OGN·006/298";
        var game = await RaisePair("SFD·029/221", chompers);
        await Play(game, "P1", "FIRST");
        await AssertQueued(game, "SECOND");
        await game.PlayQuoted("P1", WithHaste("SECOND", chompers));
        Assert.False(game.State.CardObjects["SECOND"].IsExhausted);
        Assert.Equal((0, 0), (game.State.RunePools["P1"].Mana, game.State.RunePools["P1"].TotalPower));
        await Finished(game);
    }

    [Fact]
    public async Task TwoWeaponmastersConfirmInEntryOrderWithoutOrderingSimultaneousTriggers()
    {
        var game = await RaisePair("SFD·008/221", "SFD·008/221", "SFD·022/221");
        await Play(game, "P1", "FIRST");
        await AssertQueued(game, "SECOND");
        await Play(game, "P1", "SECOND");
        foreach (var id in new[] { "FIRST", "SECOND" })
        {
            Assert.DoesNotContain(CommandTypes.OrderTriggers, game.PromptFor("P1").EnabledActions());
            var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
            Assert.Equal("TEMPERED_CONFIRMATION", choice.ChoiceWindow);
            Assert.Equal(id, Assert.Single(game.State.StackItems, item => item.StackItemId == choice.ResolvingStackItemId).SourceObjectId);
            await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["SWORD"]));
        }
        // CN 337.1.b, 340.1: confirm oldest first, then resolve the newest confirmed trigger first.
        await game.Top();
        Assert.Equal("SECOND", game.State.CardObjects["SWORD"].AttachedToObjectId);
        await game.Top();
        Assert.Equal("FIRST", game.State.CardObjects["SWORD"].AttachedToObjectId);
        await Finished(game);
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task HelpAsksOncePerExecutionWhenOnlyEquipmentIsInHand(bool echo)
    {
        const string help = "SFD·111/221";
        static MatchState Hand(MatchState state) => Put(state, "GEAR", "SFD·033/221", "P1", "HAND");
        var game = echo ? await Open(help, Hand)
            : new Driver(Hand(Put(Put(Create(), "SPELL", help, "P1", "HAND"), "GUARD", Sergeant, "P1", "BATTLEFIELD", "BF")));
        if (echo) await Cast(game, help, [], []);
        else
        {
            await game.Act("P1", new PlayCardCommand("SPELL", help, []));
            await game.Top();
        }
        for (var i = 0; i < (echo ? 2 : 1); i++)
        {
            var choice = Waiting(game, "P1");
            Assert.Contains(CommandTypes.ChooseCards, game.PromptFor("P1").EnabledActions());
            await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, "EFFECT_PLAY", []));
        }
        Assert.Contains("GEAR", game.State.PlayerZones["P1"].Hand);
        await Finished(game);
    }

    [Fact]
    public async Task EchoedHelpChoosesBothHandCardsBeforeTheFirstEnters()
    {
        const string help = "SFD·111/221";
        var game = await Open(help, state => OfficialHoldSequenceTests.AddLegend(
            Put(Put(state, "FIRST", Sergeant, "P1", "HAND"), "SECOND", Sergeant, "P1", "HAND"), "VEN·155"));
        await Cast(game, help, [], []);
        await Select("FIRST");
        Assert.Equal("STACK", game.State.ObjectLocations["FIRST"].Zone);
        Assert.DoesNotContain("FIRST", game.State.PlayerZones["P1"].Battlefields);
        Assert.DoesNotContain("SECOND", CanonicalJson.Serialize(game.SnapshotFor("P2")));
        await Select("SECOND");
        await AssertQueued(game, "FIRST", "SECOND");
        await Play(game, "P1", "FIRST", "BATTLEFIELD:BF");
        Assert.False(Assert.Single(game.State.CardPlays.Finalized, p => p.Source.ObjectId == "FIRST").OriginOutsideHands);
        await AssertQueued(game, "SECOND");
        await Play(game, "P1", "SECOND", "BATTLEFIELD:BF");
        await Finished(game);

        Task Select(string id)
        {
            var choose = Assert.Single(game.PromptFor("P1").Candidates!, c => c.Enabled && c.Action == CommandTypes.ChooseCards);
            Assert.Equal(0, choose.Metadata!["requiredCount"]);
            Assert.Equal(1, choose.Metadata["maxCount"]);
            Assert.Contains(choose.SelectionSteps!.SelectMany(step => step.Choices), c => c.Id == id);
            return game.Act("P1", new ChooseCardsCommand(Assert.IsType<string>(choose.Metadata["choiceId"]),
                Assert.IsType<string>(choose.Metadata["choiceWindow"]), [id]));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task QueuedHelpCanUseAResourceAbilityBeforePaying(bool pay)
    {
        const string help = "SFD·111/221";
        var game = await Open(help, state => TriggerPowerRecyclePaymentTests.Pool(
            Put(Put(state, "FIRST", Sergeant, "P1", "HAND"), "SAGE", "UNL-093/219", "P1", "BASE"), new(4, 3)));
        var original = game.State.CardObjects["FIRST"];
        await Cast(game, help, [], []);
        await game.Act("P1", new ChooseCardsCommand(game.State.PendingEffectPlay!.ChoiceId, "EFFECT_PLAY", ["FIRST"]));
        Assert.Equal(0, game.State.RunePools["P1"].Mana);
        await AssertQueued(game, "FIRST");
        Assert.Contains(CommandTypes.RefusePlayPayment, game.PromptFor("P1").EnabledActions());
        if (!pay)
        {
            await game.Act("P1", new RefusePlayPaymentCommand("FIRST", Sergeant, [], Destination: "BATTLEFIELD:BF"));
            Assert.Contains("FIRST", game.State.PlayerZones["P1"].Hand);
            Assert.Equal(original.ControllerId, game.State.CardObjects["FIRST"].ControllerId);
            Assert.Equal(original.ObjectGeneration, game.State.CardObjects["FIRST"].ObjectGeneration);
            await Finished(game);
            return;
        }
        await game.Act("P1", new ActivateAbilityCommand("SAGE", P4ActivatedAbilityCatalog.DragonSoulSageResourceAbilityId, []));
        await Play(game, "P1", "FIRST", "BATTLEFIELD:BF");
        Assert.Contains("FIRST", game.State.PlayerZones["P1"].Battlefields);
        await Finished(game);
    }

    [Fact]
    public async Task SingleHelpFinishesTheSpellBeforeTheUnitEntersInTheSameCommand()
    {
        const string help = "SFD·111/221";
        var state = Put(Put(Create(), "SPELL", help, "P1", "HAND"), "GUARD", Sergeant, "P1", "BATTLEFIELD", "BF");
        var game = new Driver(Put(state, "FIRST", Sergeant, "P1", "HAND"));
        await game.PlayQuoted("P1", new("SPELL", help, []));
        await game.Top();
        await Play(game, "P1", "FIRST", "BATTLEFIELD:BF");
        var events = game.Events().Select(e => e.Event.Kind).ToList();
        Assert.InRange(events.IndexOf("STACK_ITEM_RESOLVED"), 0, events.IndexOf("UNIT_PLAYED_TO_BATTLEFIELD") - 1);
        await Finished(game);
    }

    [Fact]
    public async Task SecondHelpUnitReturnsToHandWhenTheFirstSpentTheOnlyRemainingMana()
    {
        const string help = "SFD·111/221";
        var game = await Open(help, state => TriggerPowerRecyclePaymentTests.Pool(
            Put(Put(state, "FIRST", Sergeant, "P1", "HAND"), "SECOND", Sergeant, "P1", "HAND"), new(5, 3)));
        var second = game.State.CardObjects["SECOND"];
        await Cast(game, help, [], []);
        Assert.Equal(1, game.State.RunePools["P1"].Mana);
        foreach (var id in new[] { "FIRST", "SECOND" })
            await game.Act("P1", new ChooseCardsCommand(game.State.PendingEffectPlay!.ChoiceId, "EFFECT_PLAY", [id]));
        await AssertQueued(game, "FIRST", "SECOND");
        await Play(game, "P1", "FIRST", "BATTLEFIELD:BF");
        Assert.Contains("FIRST", game.State.PlayerZones["P1"].Battlefields);
        Assert.Contains("SECOND", game.State.PlayerZones["P1"].Hand);
        Assert.Equal(second.ObjectGeneration, game.State.CardObjects["SECOND"].ObjectGeneration);
        Assert.DoesNotContain(game.State.CardPlays.Resolved, play => play.Source.ObjectId == "SECOND");
        Assert.Single(game.Events(), e => e.Event.Kind == "EFFECT_PLAY_RETURNED"
            && Equals(e.Event.Payload.GetValueOrDefault("sourceObjectId"), "SECOND"));
        Assert.Null(game.State.PriorityPlayerId);
        Assert.Equal(TimingStates.NeutralOpen, game.State.TimingState);
        await Finished(game);
        await game.Act("P1", new EndTurnCommand());
        await game.Replay();
    }

    private const string Cruel = "UNL-142/219";
    private const string Rescue = "OGN·102/298";
    private const string Immortal = "RAD·135/167";
    private const string Sergeant = "OGN·219/298"; // 4 mana, no ability
    private const string Lurker = "OGN·175/298"; // 3 mana, no ability
    private const string Rearguard = "OGN·010/298"; // 2 mana, only an optional cost
    private const string Dragon = "OGN·192/298"; // 7 mana, 2 power, 7 might

    private static async Task<Driver> Open(string card, Func<MatchState, MatchState>? change = null)
    {
        var state = Put(Put(Create(), "SPELL", card, "P1", "HAND"), "GATE", "SFD·078/221", "P1", "BASE");
        state = Put(state, "GUARD", Sergeant, "P1", "BATTLEFIELD", "BF");
        state = Put(state, "THEIRS", Sergeant, "P2", "BATTLEFIELD", "OTHER");
        var game = new Driver(change?.Invoke(state) ?? state);
        await game.Act("P1", new ActivateAbilityCommand("GATE", P4ActivatedAbilityCatalog.NextSpellEchoAbilityId, []));
        await game.Top();
        Assert.Equal(["ECHO"], Assert.IsAssignableFrom<IReadOnlyList<string>>(Assert.Single(
            CommonCostTests.Requirements(game, CommandTypes.PlayCard), row => Equals(row["sourceObjectId"], "SPELL"))["repeatCostChoiceIds"]));
        return game;
    }

    private static async Task Cast(Driver game, string card, string[] first, string[] second, params string[] costs)
    {
        await game.PlayQuoted("P1", new("SPELL", card, first, OptionalCosts: [..costs, "ECHO"], RepeatChoices: [new("", second)]));
        await game.Top();
    }

    // What the execution under way lets this player play. The spell has not left the chain yet.
    private static PendingEffectPlayState Waiting(Driver game, string player, params string[] sources)
    {
        var pending = Assert.IsType<PendingEffectPlayState>(game.State.PendingEffectPlay);
        Assert.Equal(player, pending.PlayerId);
        Assert.Equal(sources.Order(), pending.Sources.Keys.Order());
        if (pending.Parent.EffectPlayCompleted)
            Assert.Contains("SPELL", game.State.PlayerZones["P1"].Graveyard.Concat(game.State.PlayerZones["P1"].Banished));
        else Assert.All(game.State.PlayerZones.Values, zones => Assert.DoesNotContain("SPELL", zones.Graveyard.Concat(zones.Banished)));
        return pending;
    }

    private static Task Play(Driver game, string player, string id, string destination = "BASE", params string[] targets)
        => game.PlayQuoted(player, new(id, game.State.CardObjects[id].CardNo!, targets, Destination: destination));

    private static async Task Finished(Driver game, string zone = "GRAVEYARD")
    {
        Assert.Null(game.State.PendingEffectPlay);
        Assert.Empty(game.State.StackItems);
        var own = game.State.PlayerZones["P1"];
        Assert.Single(own.Graveyard.Concat(own.Banished), id => id == "SPELL");
        Assert.Contains("SPELL", zone == "BANISHED" ? own.Banished : own.Graveyard);
        Assert.Single(game.State.CardPlays.Resolved, play => play.Source.ObjectId == "SPELL");
        await game.Replay();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AQueuedUnitCannotBePreselectedButCanBeChosenAfterItReenters(bool replayTarget)
    {
        const string fissure = "VEN·066";
        var game = await Open(fissure, state => Put(state, "HUNTER", "RAD·003/167", "P1", "BASE"));
        var generation = game.State.CardObjects["ALLY"].ObjectGeneration;
        var second = replayTarget ? "ALLY" : "GUARD";
        await Cast(game, fissure, ["HUNTER"], [second]);
        await AssertQueued(game, "HUNTER", second);
        if (replayTarget)
        {
            // CN 354.3: both cards left the field before the first play can name its targets.
            await Reject(game.State, "P1", new PlayCardCommand("HUNTER", "RAD·003/167", ["ALLY", "THEIRS"], Destination: "BASE"));
            await Play(game, "P1", "HUNTER");
        }
        else await Play(game, "P1", "HUNTER", "BASE", "ALLY", "THEIRS");
        Waiting(game, "P1", second);
        var hunter = Assert.Single(game.State.StackItems, i => i.SourceObjectId == "HUNTER");
        if (replayTarget) Assert.Empty(hunter.TargetObjectIds);
        else Assert.Equal(generation, hunter.TargetGenerations!["ALLY"]);
        await game.ColdCheckpoint();
        await Play(game, "P1", second, replayTarget ? "BASE" : "BATTLEFIELD:BF");
        if (replayTarget)
        {
            Assert.NotEqual(generation, game.State.CardObjects["ALLY"].ObjectGeneration);
            var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
            Assert.Equal("TRIGGER_CONFIRMATION", choice.ChoiceWindow);
            Assert.Contains("ALLY", choice.LegalObjectIds);
            Assert.Empty(Assert.Single(game.State.StackItems, i => i.SourceObjectId == "HUNTER").TargetObjectIds);
            await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["THEIRS"]));
        }
        else
        {
            Assert.Null(game.State.PendingCardChoice);
            Assert.Equal(new[] { "ALLY", "THEIRS" }, Assert.Single(game.State.StackItems, i => i.SourceObjectId == "HUNTER").TargetObjectIds);
        }
        await game.Top();
        Assert.Equal(replayTarget ? 0 : 1, game.State.CardObjects["ALLY"].Damage);
        Assert.True(game.State.CardObjects["THEIRS"].Damage > 0);
        await Finished(game);
    }

    [Theory]
    [InlineData("RAD·003/167", "ALLY", true)]
    [InlineData("RAD·003/167", "GUARD", true)]
    [InlineData("RAD·107/167", "GUARD", false)]
    public async Task AResumedPreselectionNeedsTheOriginalGenerations(string card, string second, bool legacy)
    {
        const string fissure = "VEN·066";
        var game = await Open(fissure, s => Put(s, "FIRST", card, "P1", "BASE"));
        await Cast(game, fissure, ["FIRST"], [second]);
        string[] targets = card == "RAD·107/167" ? ["OTHER", "THEIRS"] : [second == "ALLY" ? "GUARD" : "ALLY", "THEIRS"];
        await Play(game, "P1", "FIRST", "BASE", targets);
        Waiting(game, "P1", second);
        await game.ColdCheckpoint();
        var first = Assert.Single(game.State.StackItems, i => i.SourceObjectId == "FIRST");
        Assert.Equal(targets, first.TargetObjectIds);
        Assert.NotNull(first.TargetGenerations);
        if (legacy)
        {
            // The old room kept the selected IDs but not their generations.
            game = new Driver(game.State with { RoomId = "OLD-ROOM-RESUMED",
                StackItems = game.State.StackItems.Select(i => i == first ? i with { TargetGenerations = null } : i).ToArray() });
            await game.ColdCheckpoint();
        }
        await Play(game, "P1", second, second == "ALLY" ? "BASE" : "BATTLEFIELD:BF");
        if (legacy)
        {
            var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
            Assert.Empty(Assert.Single(game.State.StackItems, i => i.SourceObjectId == "FIRST").TargetObjectIds);
            await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["THEIRS"]));
        }
        else
        {
            Assert.Null(game.State.PendingCardChoice);
            Assert.Equal(targets, Assert.Single(game.State.StackItems, i => i.SourceObjectId == "FIRST").TargetObjectIds);
        }
        await game.Top();
        Assert.Equal(0, game.State.CardObjects["ALLY"].Damage);
        await Finished(game);
    }

    [Fact]
    public async Task TheOtherOwnersReplayCompletesTheFirstOwnersAgilePreselection()
    {
        const string fissure = "VEN·066";
        var state = Put(Put(OriannaLegendEquipmentUnitTests.Position(), "SPELL", fissure, "P1", "HAND"),
            "GATE", "SFD·078/221", "P1", "BASE");
        for (var i = 4; i < 8; ++i) state = Put(state, "RUNE-" + i, "UNL-R03", "P1", "BASE");
        var game = new Driver(state);
        await OriannaLegendEquipmentUnitTests.BeginMain(game);
        await OriannaLegendEquipmentUnitTests.Select(game, "GEAR");
        await OriannaLegendEquipmentUnitTests.Pay(game);
        await game.Top();
        await game.Act("P1", new RecycleRuneCommand("RUNE-1"));
        await game.Act("P1", new ActivateAbilityCommand("GATE", P4ActivatedAbilityCatalog.NextSpellEchoAbilityId, []));
        await game.Top();
        await game.TapRunes("P1", ["RUNE-2", "RUNE-3", "RUNE-4", "RUNE-5"]);
        await game.Act("P1", new RecycleRuneCommand("RUNE-6"));
        await game.Act("P1", new RecycleRuneCommand("RUNE-7"));
        await Cast(game, fissure, ["GEAR"], ["ENEMY"]);
        await Play(game, "P1", "GEAR", "BASE", "ALLY");
        Waiting(game, "P2", "ENEMY");
        Assert.True(Assert.Single(game.State.StackItems, i => i.SourceObjectId == "GEAR").PermanentPlayTargetsPending);
        await Play(game, "P2", "ENEMY");
        var skill = Assert.Single(game.State.StackItems);
        Assert.False(skill.PermanentPlayTargetsPending);
        Assert.Equal(["ALLY"], skill.TargetObjectIds);
        await game.ColdCheckpoint();
        await game.Top();
        Assert.Equal("ALLY", game.State.CardObjects["GEAR"].AttachedToObjectId);
        await Finished(game);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheOtherOwnersReplayAdmitsTheGemDragonWhenThereAreNoRunesToChoose(bool replacement)
    {
        const string fissure = "VEN·066";
        var game = await Open(fissure, state =>
        {
            state = Put(state, "GEM", "UNL-104/219", "P1", "BASE");
            if (!replacement) return state;
            state = Put(state, "ENEMY", "UNL-166/219", "P2", "BASE");
            state = Put(state, "DOG", "UNL-075/219", "P2", "BASE");
            state = Put(state, "GLASS", "OGN·077/298", "P2", "BASE");
            return Put(state, "SPARE", "OGN·077/298", "P2", "BASE");
        });
        await Cast(game, fissure, ["GEM"], ["ENEMY"]);
        await Play(game, "P1", "GEM");
        Waiting(game, "P2", "ENEMY");
        Assert.Single(game.State.TriggerQueue, t => t.SourceObjectId == "GEM");
        if (replacement)
        {
            await game.Act("P2", new PlayCardCommand("ENEMY", "UNL-166/219", [],
                OptionalCosts: ["DESTROY_FRIENDLY_TRAIT_UNIT:DOG"], Destination: "BASE"));
            var request = game.State.PendingRuleChoice!.Request;
            Assert.Contains(request.Options, o => o.Id == "GEAR:DOG:GLASS");
            await game.Act("P2", new PayCostCommand(request.Id, "RULE_REPLACEMENT", ["GEAR:DOG:GLASS"]));
            Assert.Contains("GLASS", game.State.PlayerZones["P2"].Graveyard);
        }
        else await Play(game, "P2", "ENEMY");
        var skill = Assert.Single(game.State.StackItems);
        Assert.Equal("GEM", skill.SourceObjectId);
        Assert.Empty(skill.TargetObjectIds);
        Assert.NotNull(skill.TargetGenerations);
        await game.ColdCheckpoint();
        await game.Top();
        await Finished(game);
    }

    [Fact]
    public async Task AMinionSacrificedForTheNextPlayIsForgottenWhenTheHunterChoosesAgain()
    {
        const string fissure = "VEN·066";
        var game = await Open(fissure, s => Put(Put(RadUnitEffectTestFixture.Place(s with {
            CardObjects = new Dictionary<string, CardObjectState>(s.CardObjects) {
                ["TOKEN"] = P6TokenFactoryCatalog.GetAll().First(t => t.Tags.Contains(CardObjectTags.MinionTokenFamily))
                    .CreateObject("TOKEN", "P1", "P1") } }, "TOKEN", "P1", "BASE"), "HUNTER", "RAD·003/167", "P1", "BASE"),
            "NOBLE", "OGN·208/298", "P1", "BASE"));
        await Cast(game, fissure, ["HUNTER"], ["NOBLE"]);
        Waiting(game, "P1", "HUNTER");
        await game.ColdCheckpoint();
        await Play(game, "P1", "HUNTER", "BASE", "TOKEN", "THEIRS");
        Waiting(game, "P1", "NOBLE");
        var hunter = Assert.Single(game.State.StackItems, i => i.SourceObjectId == "HUNTER");
        Assert.Equal(game.State.CardObjects["TOKEN"].ObjectGeneration, hunter.TargetGenerations!["TOKEN"]);
        await game.PlayQuoted("P1", new("NOBLE", "OGN·208/298", [], OptionalCosts: ["DESTROY_FRIENDLY_UNIT:TOKEN"], Destination: "BASE"));
        Assert.DoesNotContain("TOKEN", game.State.CardObjects.Keys);
        await Reselect(game, "HUNTER", "THEIRS");
        Assert.True(game.State.CardObjects["THEIRS"].Damage > 0);
        await Finished(game);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GoldSpentBetweenPlaysIsAValidDepartureUntilJayceChoosesAgain(bool legacy)
    {
        const string fissure = "VEN·066";
        Assert.True(P6TokenFactoryCatalog.TryGetByCardNo(P4ActivatedAbilityCatalog.GoldTokenUnlCardNo, out var gold));
        var game = await Open(fissure, s => Put(RadUnitEffectTestFixture.Place(s with {
            CardObjects = new Dictionary<string, CardObjectState>(s.CardObjects) {
                ["GOLD"] = gold.CreateObject("GOLD", "P1", "P1") with { IsExhausted = false } } }, "GOLD", "P1", "BASE"),
            "JAYCE", "VEN·175", "P1", "BASE"));
        await Cast(game, fissure, ["JAYCE"], ["ALLY"]);
        await Play(game, "P1", "JAYCE", "BASE", "GOLD");
        Waiting(game, "P1", "ALLY");
        if (legacy)
        {
            var old = game.State with { StackItems = game.State.StackItems.Select(i => i.SourceObjectId == "JAYCE"
                ? i with { TargetGenerations = null } : i).ToArray() };
            var imported = Assert.IsType<MatchState>(ResumedMatchState.In("JAYCE-RESUMED", old));
            Assert.Empty(Assert.Single(imported.StackItems, i => i.SourceObjectId == "JAYCE").TargetObjectIds);
            game = new Driver(imported);
            await game.ColdCheckpoint();
        }
        await game.Act("P1", new ActivateAbilityCommand("GOLD", P4ActivatedAbilityCatalog.GoldTokenUnlResourceAbilityId, []));
        var skill = Assert.Single(game.State.StackItems, i => i.SourceObjectId == "JAYCE");
        if (legacy) Assert.Null(skill.DepartedTokenTargets);
        else
        {
            var departure = Assert.Single(skill.DepartedTokenTargets!);
            Assert.Equal("GOLD", departure.Target.ObjectId);
            Assert.Equal(skill.TargetGenerations!["GOLD"], departure.Target.Generation);
        }
        await game.ColdCheckpoint();
        await Play(game, "P1", "ALLY");
        await Reselect(game, "JAYCE", "GATE");
        Assert.Contains("GATE", game.State.PlayerZones["P1"].Graveyard);
        await Finished(game);
    }

    private static async Task Reselect(Driver game, string source, string target)
    {
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Equal("TRIGGER_CONFIRMATION", choice.ChoiceWindow);
        var skill = Assert.Single(game.State.StackItems, i => i.SourceObjectId == source);
        Assert.Empty(skill.TargetObjectIds);
        Assert.Null(skill.TargetGenerations);
        Assert.Null(skill.DepartedTokenTargets);
        await game.ColdCheckpoint();
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, [target]));
        await game.Top();
    }

    // CN 358.5: the earlier spell must still find the same graveyard object after a refused response.
    [Fact]
    public async Task RefusingCruelRevivalKeepsTheTargetOfTheSpellBelowIt()
    {
        const string revive = "OGN·170/298";
        var state = Put(Put(Create(), "REVIVE", revive, "P1", "HAND"), "SPELL", Cruel, "P1", "HAND");
        var game = new Driver(Put(state, "FAST", Rearguard, "P1", "GRAVEYARD"));
        var original = game.State.CardObjects["FAST"];
        await game.PlayQuoted("P1", new("REVIVE", revive, ["FAST"]));
        await game.PlayQuoted("P1", new("SPELL", Cruel, ["FAST"], OptionalCosts: ["DESTROY_FRIENDLY_UNIT:ALLY"]));
        await game.Top();
        await AssertQueued(game, "FAST");
        await game.Act("P1", new RefusePlayPaymentCommand("FAST", Rearguard, [], Destination: "BASE",
            OptionalCosts: [HasteOptionalCostNames.HasteReady]));
        Assert.Contains("FAST", game.State.PlayerZones["P1"].Graveyard);
        Assert.Equal(original.ControllerId, game.State.CardObjects["FAST"].ControllerId);
        Assert.Equal(original.ObjectGeneration, game.State.CardObjects["FAST"].ObjectGeneration);
        Assert.Equal(original.ObjectGeneration, Assert.Single(game.State.StackItems).TargetGenerations!["FAST"]);
        await game.Top();
        Assert.Contains("FAST", game.State.PlayerZones["P1"].Hand);
        Assert.Equal(original.ObjectGeneration + 1, game.State.CardObjects["FAST"].ObjectGeneration);
        await Finished(game);
    }

    [Fact]
    public async Task CruelRevivalDestroysOneUnitAndPlaysOneForEachExecution()
    {
        var game = await Open(Cruel, state => Put(Put(Put(state, "FIRST", Sergeant, "P1", "GRAVEYARD"),
            "SECOND", Lurker, "P1", "GRAVEYARD"), "DEAR", Dragon, "P1", "GRAVEYARD"));
        // Every execution is held to the costs of the unit that was destroyed, and cannot name that unit.
        foreach (var second in new[] { "DEAR", "ALLY" })
            await Reject(game.State, "P1", new PlayCardCommand("SPELL", Cruel, ["FIRST"],
                OptionalCosts: ["DESTROY_FRIENDLY_UNIT:ALLY", "ECHO"], RepeatChoices: [new("", [second])]));
        var pool = game.State.RunePools["P1"];
        await Cast(game, Cruel, ["FIRST"], ["SECOND"], "DESTROY_FRIENDLY_UNIT:ALLY");
        Assert.Equal(pool.Mana - 4, game.State.RunePools["P1"].Mana);
        Assert.Equal(pool.TotalPower - 2, game.State.RunePools["P1"].TotalPower);
        Waiting(game, "P1", "FIRST");
        await Play(game, "P1", "FIRST");
        Waiting(game, "P1", "SECOND");
        await Play(game, "P1", "SECOND");
        Assert.Equal("ALLY", Assert.Single(game.Events(), e => e.Event.Kind == "UNIT_DESTROYED").Event.Payload["targetObjectId"]);
        Assert.Subset(game.State.PlayerZones["P1"].Base.ToHashSet(), new HashSet<string> { "FIRST", "SECOND" });
        Assert.Equal(pool.Mana - 4, game.State.RunePools["P1"].Mana);
        await Finished(game);
    }

    [Fact]
    public async Task TheSameUnitIsPlayedOnceWhenBothExecutionsNameIt()
    {
        var game = await Open(Cruel, state => Put(state, "FIRST", Sergeant, "P1", "GRAVEYARD"));
        await Cast(game, Cruel, ["FIRST"], ["FIRST"], "DESTROY_FRIENDLY_UNIT:ALLY");
        await Play(game, "P1", "FIRST");
        Assert.Single(game.State.CardPlays.Resolved, play => play.Source.ObjectId == "FIRST");
        await Finished(game);
    }

    [Fact]
    public async Task AnExecutionWithNothingLeftToPlayDoesNotEndTheSpell()
    {
        var game = await Open(Cruel, state => Put(Put(Put(state, "FIRST", Sergeant, "P1", "GRAVEYARD"),
            "SECOND", Lurker, "P1", "GRAVEYARD"), "RECYCLE", "UNL-103/219", "P2", "HAND"));
        await game.PlayQuoted("P1", new("SPELL", Cruel, ["FIRST"],
            OptionalCosts: ["DESTROY_FRIENDLY_UNIT:ALLY", "ECHO"], RepeatChoices: [new("", ["SECOND"])]));
        await game.Act("P1", new PassPriorityCommand());
        await game.Act("P2", new PlayCardCommand("RECYCLE", "UNL-103/219", ["FIRST"], "RECYCLE_OPPONENT_GRAVEYARD_UP_TO_3"));
        await game.Top();
        await game.Top();
        Waiting(game, "P1", "SECOND");
        await Play(game, "P1", "SECOND");
        Assert.Contains("FIRST", game.State.PlayerZones["P1"].MainDeck);
        await Finished(game);
    }

    [Fact]
    public async Task ASavedSacrificeLeavesNeitherExecutionAnythingToPlay()
    {
        var game = await Open(Cruel, state => Put(Put(Put(state, "FIRST", Sergeant, "P1", "GRAVEYARD"),
            "SECOND", Lurker, "P1", "GRAVEYARD"), "HOURGLASS", "OGN·077/298", "P1", "BASE"));
        await Cast(game, Cruel, ["FIRST"], ["SECOND"], "DESTROY_FRIENDLY_UNIT:ALLY");
        Assert.Contains("ALLY", game.State.PlayerZones["P1"].Base);
        Assert.Subset(game.State.PlayerZones["P1"].Graveyard.ToHashSet(), new HashSet<string> { "FIRST", "SECOND", "HOURGLASS" });
        await Finished(game);
    }

    [Fact]
    public async Task AUnitsOwnPlaySkillWaitsUntilBothExecutionsAreDone()
    {
        const string bubbles = "SFD·062/221";
        var game = await Open(Cruel, state =>
        {
            state = Put(Put(Put(state, "FIRST", bubbles, "P1", "GRAVEYARD"), "SECOND", Lurker, "P1", "GRAVEYARD"), "MECH", "SFD·075/221", "P1", "BASE");
            return state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
                ["MECH"] = state.CardObjects["MECH"] with { IsExhausted = true } } };
        });
        // Using the gate set off MECH, so something is still waiting on the chain below the spell.
        Assert.Equal("MECH", Assert.Single(game.State.StackItems).SourceObjectId);
        await Cast(game, Cruel, ["FIRST"], ["SECOND"], "DESTROY_FRIENDLY_UNIT:ALLY");
        await Play(game, "P1", "FIRST", "BASE", "MECH");
        Waiting(game, "P1", "SECOND");
        await Play(game, "P1", "SECOND");
        Assert.True(game.State.CardObjects["MECH"].IsExhausted);
        Assert.Contains("SPELL", game.State.PlayerZones["P1"].Graveyard);
        await game.Top();
        Assert.False(game.State.CardObjects["MECH"].IsExhausted);
        await game.Top();
        await Finished(game);
    }

    [Theory]
    [InlineData("OGN·198/298", 12, 4)]
    [InlineData("UNL-168/219", 2, 2)] // One of the two units is a poro, which takes 2 off the whole spell.
    public async Task OtherGraveyardSpellsPlayTheUnitEachExecutionNamed(string card, int mana, int power)
    {
        var game = await Open(card, state => Put(Put(state, "FIRST", Rearguard, "P1", "GRAVEYARD"), "SECOND", "SFD·069/221", "P1", "GRAVEYARD"));
        var pool = game.State.RunePools["P1"];
        await Cast(game, card, ["FIRST"], ["SECOND"]);
        Assert.Equal((pool.Mana - mana, pool.TotalPower - power), (game.State.RunePools["P1"].Mana, game.State.RunePools["P1"].TotalPower));
        Waiting(game, "P1", "FIRST");
        await Play(game, "P1", "FIRST");
        Waiting(game, "P1", "SECOND");
        await Play(game, "P1", "SECOND");
        Assert.Subset(game.State.PlayerZones["P1"].Base.ToHashSet(), new HashSet<string> { "FIRST", "SECOND" });
        await Finished(game);
    }

    // CN 055, 355.13, 355.15: "up to three" is settled when the spell is played. Every card named then is played.
    [Fact]
    public async Task ImmortalMemoryCountsUpToThreeCardsForEachExecution()
    {
        string[] first = ["G0", "G1", "G2"], second = ["G3", "G4"];
        var game = await Open(Immortal, state => first.Concat(second).Append("G5").Aggregate(state, (current, id) => Put(current, id, Rearguard, "P1", "GRAVEYARD")));
        await Cast(game, Immortal, first, second);
        foreach (var named in new[] { first, second })
            for (var i = 0; i < named.Length; i++)
            {
                var pending = Waiting(game, "P1", named[i]);
                await Reject(game.State, "P1", new ChooseCardsCommand(pending.ChoiceId, "EFFECT_PLAY", []));
                await Play(game, "P1", named[i]);
            }
        Assert.Subset(game.State.PlayerZones["P1"].Base.ToHashSet(), first.Concat(second).ToHashSet());
        Assert.Contains("G5", game.State.PlayerZones["P1"].Graveyard);
        await Finished(game);
    }

    // Two refused fees leave two empty places among the three cards, and the third card is still played.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RefusingTwoFeesStillPlaysTheThirdCard(bool echoed)
    {
        var game = await Open(Immortal, state => Put(new[] { "FAST1", "FAST2" }.Aggregate(state, (current, id) =>
            Put(current, id, Rearguard, "P1", "GRAVEYARD")), "FREE", Lurker, "P1", "GRAVEYARD"));
        if (echoed) await Cast(game, Immortal, ["FAST1", "FAST2", "FREE"], ["FAST2", "FAST1"]);
        else
        {
            await game.PlayQuoted("P1", new("SPELL", Immortal, ["FAST1", "FAST2", "FREE"]));
            await game.Top();
        }
        await Refuse("FAST1"); await Refuse("FAST2");
        Waiting(game, "P1", "FREE");
        await Play(game, "P1", "FREE");
        // Both cards were already on the chain when Echo executed. Refusal cannot replay the spell.
        Assert.Equal(3, game.Events().Count(e => e.Event.Kind == "STACK_ITEM_PENDING"));
        Assert.Contains("FREE", game.State.PlayerZones["P1"].Base);
        Assert.Subset(game.State.PlayerZones["P1"].Graveyard.ToHashSet(), new HashSet<string> { "FAST1", "FAST2" });
        await Finished(game);

        Task Refuse(string id) => game.Act("P1",
            new RefusePlayPaymentCommand(id, Rearguard, [], Destination: "BASE", OptionalCosts: [HasteOptionalCostNames.HasteReady]));
    }

    // CN 445.2.a: refusing a fee takes back that play alone. The other cards the execution named are still played.
    [Fact]
    public async Task RefusingTheFeeOfOneNamedUnitStillPlaysTheOthers()
    {
        var game = await Open(Immortal, state => new[] { "G0", "G1", "FAST" }.Aggregate(state, (current, id) => Put(current, id, Rearguard, "P1", "GRAVEYARD")));
        await Cast(game, Immortal, ["FAST", "G0"], ["G1", "FAST"]);
        Waiting(game, "P1", "FAST");
        await Reject(game.State, "P1", new RefusePlayPaymentCommand("FAST", Rearguard, [], Destination: "BASE"));
        var pool = game.State.RunePools["P1"];
        await game.Act("P1", new RefusePlayPaymentCommand("FAST", Rearguard, [], Destination: "BASE", OptionalCosts: [HasteOptionalCostNames.HasteReady]));
        Assert.Equal(pool, game.State.RunePools["P1"]);
        var pending = Waiting(game, "P1", "G0");
        await Reject(game.State, "P1", new ChooseCardsCommand(pending.ChoiceId, "EFFECT_PLAY", []));
        await Play(game, "P1", "G0");
        Waiting(game, "P1", "G1");
        await Play(game, "P1", "G1");
        Assert.Contains("FAST", game.State.PlayerZones["P1"].Graveyard);
        Assert.Subset(game.State.PlayerZones["P1"].Base.ToHashSet(), new HashSet<string> { "G0", "G1" });
        await Finished(game);
    }

    [Theory]
    [InlineData(Rescue, "BASE", "BASE")]
    [InlineData("VEN·066", "BASE", "BATTLEFIELD:BF")]
    [InlineData("UNL-184/219", "BATTLEFIELD:BF", "BATTLEFIELD:BF")]
    public async Task EachExecutionBanishesItsUnitAndHasItPlayedAgain(string card, string first, string second)
    {
        var game = await Open(card);
        await Cast(game, card, ["ALLY"], ["GUARD"]);
        Waiting(game, "P1", "ALLY");
        Assert.Equal("STACK", game.State.ObjectLocations["GUARD"].Zone);
        await Play(game, "P1", "ALLY", first);
        Waiting(game, "P1", "GUARD");
        await Play(game, "P1", "GUARD", second);
        foreach (var (id, place) in new[] { ("ALLY", first), ("GUARD", second) })
        {
            Assert.Equal(place == "BASE" ? null : "BF", game.State.ObjectLocations[id].BattlefieldObjectId);
            Assert.Equal(3, game.State.CardObjects[id].ObjectGeneration);
        }
        await Finished(game);
    }

    // CN 124: the unit that came back is a new object, so the second execution no longer finds the one it named.
    [Fact]
    public async Task TheUnitThatCameBackIsNotBanishedAgain()
    {
        var game = await Open(Rescue);
        await Cast(game, Rescue, ["ALLY"], ["ALLY"]);
        await Play(game, "P1", "ALLY");
        Assert.Single(game.Events(), e => e.Event.Kind == "UNIT_BANISHED");
        await Finished(game);
    }

    // CN 186.1: the token is gone for good, and the spell still waiting for its second play has to remember it.
    [Fact]
    public async Task ABanishedTokenDoesNotStopTheSecondExecution()
    {
        var game = await Open(Rescue, state => RadUnitEffectTestFixture.Place(state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            ["TOKEN"] = P6TokenFactoryCatalog.GetAll().First(token => token.Tags.Contains(CardObjectTags.MinionTokenFamily)).CreateObject("TOKEN", "P1", "P1") } },
            "TOKEN", "P1", "BASE"));
        await Cast(game, Rescue, ["TOKEN"], ["ALLY"]);
        Assert.DoesNotContain("TOKEN", game.State.CardObjects.Keys);
        Waiting(game, "P1", "ALLY");
        await Play(game, "P1", "ALLY");
        await Finished(game);
    }

    // CN 158.3: the monk's own skill, price and all, waits until the spell has played its second unit too.
    [Fact]
    public async Task APaidEntrySkillWaitsForTheSecondExecution()
    {
        const string monk = "VEN·101";
        var game = await Open(Rescue, state => Put(Put(state, "MONK", monk, "P1", "BASE"), "OLD", Sergeant, "P1", "GRAVEYARD"));
        await Cast(game, Rescue, ["MONK"], ["ALLY"]);
        Waiting(game, "P1", "MONK");
        await game.PlayQuoted("P1", new("MONK", monk, [], Destination: "BASE", OptionalCosts: ["SPEND_MANA:1"]));
        Waiting(game, "P1", "ALLY");
        await Play(game, "P1", "ALLY");
        foreach (var chosen in new[] { "GUARD", "OLD" }) // whom it is for, then what pays for it
        {
            var choice = game.State.PendingCardChoice!;
            await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, [chosen]));
        }
        await game.Top();
        Assert.Contains("OLD", game.State.PlayerZones["P1"].Banished);
        Assert.Contains("COMBAT_KEYWORD:强攻2:1", game.State.CardObjects["GUARD"].UntilEndOfTurnEffects);
        await Finished(game);
    }

    // CN 359.3.e.15, 820.1.d.2: “放逐此牌” takes the spell off the chain, so what it was paid to do again never happens.
    [Fact]
    public async Task ArcaneShiftIsOverOnceItHasBanishedItself()
    {
        const string shift = "SFD·200/221";
        var game = await Open(shift, state => Put(state, "THEIRS", Dragon, "P2", "BATTLEFIELD", "OTHER"));
        await Cast(game, shift, ["ALLY", "THEIRS"], ["GUARD", "THEIRS"]);
        Waiting(game, "P1", "ALLY");
        await Play(game, "P1", "ALLY");
        Assert.Equal(4, game.State.CardObjects["THEIRS"].Damage); // 3, and 1 more from 虚空之门
        Assert.Equal("BF", game.State.ObjectLocations["GUARD"].BattlefieldObjectId);
        Assert.Single(game.Events(), e => e.Event.Kind == "UNIT_BANISHED");
        await Finished(game, "BANISHED");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HelpArrivesMayPlayAHandUnitInEachExecution(bool declineFirst)
    {
        const string help = "SFD·111/221";
        var game = await Open(help, state => Put(Put(state, "FIRST", Sergeant, "P1", "HAND"), "SECOND", Sergeant, "P1", "HAND"));
        await Cast(game, help, [], []);
        var pool = game.State.RunePools["P1"];
        var pending = Waiting(game, "P1", "FIRST", "SECOND");
        await game.Act("P1", new ChooseCardsCommand(pending.ChoiceId, "EFFECT_PLAY", declineFirst ? [] : ["FIRST"]));
        var second = Waiting(game, "P1", declineFirst ? ["FIRST", "SECOND"] : ["SECOND"]);
        await game.Act("P1", new ChooseCardsCommand(second.ChoiceId, "EFFECT_PLAY", ["SECOND"]));
        if (!declineFirst) await Play(game, "P1", "FIRST", "BATTLEFIELD:BF");
        await Play(game, "P1", "SECOND", "BATTLEFIELD:BF");
        // The reduction of 3 applies in both executions.
        Assert.Equal(pool.Mana - (declineFirst ? 1 : 2), game.State.RunePools["P1"].Mana);
        Assert.Equal(declineFirst, game.State.PlayerZones["P1"].Hand.Contains("FIRST"));
        Assert.Contains("SECOND", game.State.PlayerZones["P1"].Battlefields);
        await Finished(game);
    }

    [Fact]
    public async Task BoneSkewerPicksAUnitAndStunsItInEachExecution()
    {
        const string skewer = "UNL-139/219";
        var game = await Open(skewer, state => Put(Put(state, "FIRST", Sergeant, "P2", "HAND"), "SECOND", Sergeant, "P2", "HAND"));
        await Cast(game, skewer, ["OTHER"], ["OTHER"]);
        foreach (var id in new[] { "FIRST", "SECOND" })
        {
            var pending = Waiting(game, "P1", id == "FIRST" ? ["FIRST", "SECOND"] : ["SECOND"]);
            await game.Act("P1", new ChooseCardsCommand(pending.ChoiceId, "REVEALED_HAND_PLAY", [id]));
            Assert.Equal("STACK", game.State.ObjectLocations[id].Zone);
            Assert.DoesNotContain(id, game.State.PlayerZones["P2"].Battlefields);
            await game.ColdCheckpoint();
        }
        foreach (var id in new[] { "FIRST", "SECOND" })
        {
            Waiting(game, "P2", id);
            await Play(game, "P2", id, "BATTLEFIELD:OTHER");
        }
        Assert.Contains("SPELL", game.State.PlayerZones["P1"].Graveyard);
        while (game.State.TriggerQueue.Count > 0)
            await game.Act(ResolutionResult.OrderTriggersOrderingPlayerId(game.State)!,
                new OrderTriggersCommand(OrderedTriggerIds: game.State.TriggerQueue.Select(trigger => trigger.TriggerId).ToArray()));
        await game.Top();
        await game.Top();
        foreach (var id in new[] { "FIRST", "SECOND" })
            Assert.Contains("STUNNED", game.State.CardObjects[id].UntilEndOfTurnEffects);
        await Finished(game);
    }
}
