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
        Assert.All(game.State.PlayerZones.Values, zones => Assert.DoesNotContain("SPELL", zones.Graveyard.Concat(zones.Banished)));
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
    public async Task APreselectedGroupOnlyConfirmsIfEveryTargetIsStillTheSameObject(bool replayTarget)
    {
        const string fissure = "VEN·066";
        var game = await Open(fissure, state => Put(state, "HUNTER", "RAD·003/167", "P1", "BASE"));
        await Cast(game, fissure, ["HUNTER"], [replayTarget ? "ALLY" : "GUARD"]);
        var generation = game.State.CardObjects["ALLY"].ObjectGeneration;
        await Play(game, "P1", "HUNTER", "BASE", "ALLY", "THEIRS");
        var second = replayTarget ? "ALLY" : "GUARD";
        Waiting(game, "P1", second);
        var hunter = Assert.Single(game.State.StackItems, i => i.SourceObjectId == "HUNTER");
        Assert.Equal(generation, hunter.TargetGenerations!["ALLY"]);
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
        string[] targets = card == "RAD·107/167" ? ["OTHER", "THEIRS"] : ["ALLY", "THEIRS"];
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
    public async Task ABanishedMinionIsForgottenWhenTheHunterChoosesAgain()
    {
        const string fissure = "VEN·066";
        var game = await Open(fissure, s => Put(RadUnitEffectTestFixture.Place(s with {
            CardObjects = new Dictionary<string, CardObjectState>(s.CardObjects) {
                ["TOKEN"] = P6TokenFactoryCatalog.GetAll().First(t => t.Tags.Contains(CardObjectTags.MinionTokenFamily))
                    .CreateObject("TOKEN", "P1", "P1") } }, "TOKEN", "P1", "BASE"), "HUNTER", "RAD·003/167", "P1", "BASE"));
        await Cast(game, fissure, ["HUNTER"], ["TOKEN"]);
        Waiting(game, "P1", "HUNTER");
        await game.ColdCheckpoint();
        await Play(game, "P1", "HUNTER", "BASE", "TOKEN", "THEIRS");
        Assert.DoesNotContain("TOKEN", game.State.CardObjects.Keys);
        await Reselect(game, "HUNTER", "THEIRS");
        Assert.True(game.State.CardObjects["THEIRS"].Damage > 0);
        await Finished(game);
    }

    [Fact]
    public async Task GoldSpentBetweenPlaysIsAValidDepartureUntilJayceChoosesAgain()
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
        await game.Act("P1", new ActivateAbilityCommand("GOLD", P4ActivatedAbilityCatalog.GoldTokenUnlResourceAbilityId, []));
        var skill = Assert.Single(game.State.StackItems, i => i.SourceObjectId == "JAYCE");
        var departure = Assert.Single(skill.DepartedTokenTargets!);
        Assert.Equal("GOLD", departure.Target.ObjectId);
        Assert.Equal(skill.TargetGenerations!["GOLD"], departure.Target.Generation);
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
                var pending = Waiting(game, "P1", named[i..]);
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
        // The other execution named only the two units, and both are refused again.
        if (echoed) { await Refuse("FAST1"); await Refuse("FAST2"); }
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
        Waiting(game, "P1", "FAST", "G0");
        await Reject(game.State, "P1", new RefusePlayPaymentCommand("FAST", Rearguard, [], Destination: "BASE"));
        var pool = game.State.RunePools["P1"];
        await game.Act("P1", new RefusePlayPaymentCommand("FAST", Rearguard, [], Destination: "BASE", OptionalCosts: [HasteOptionalCostNames.HasteReady]));
        Assert.Equal(pool, game.State.RunePools["P1"]);
        var pending = Waiting(game, "P1", "G0");
        await Reject(game.State, "P1", new ChooseCardsCommand(pending.ChoiceId, "EFFECT_PLAY", []));
        await Play(game, "P1", "G0");
        // The other execution named FAST as well, and there nothing was refused.
        Waiting(game, "P1", "G1", "FAST");
        await Play(game, "P1", "G1");
        Waiting(game, "P1", "FAST");
        await Play(game, "P1", "FAST");
        Assert.Subset(game.State.PlayerZones["P1"].Base.ToHashSet(), new HashSet<string> { "G0", "G1", "FAST" });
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
        // The second unit is untouched until its own execution.
        Assert.Contains("GUARD", game.State.PlayerZones["P1"].Battlefields);
        await Play(game, "P1", "ALLY", first);
        Waiting(game, "P1", "GUARD");
        await Play(game, "P1", "GUARD", second);
        foreach (var (id, place) in new[] { ("ALLY", first), ("GUARD", second) })
        {
            Assert.Equal(place == "BASE" ? null : "BF", game.State.ObjectLocations[id].BattlefieldObjectId);
            Assert.Equal(2, game.State.CardObjects[id].ObjectGeneration);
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
        if (declineFirst) await game.Act("P1", new ChooseCardsCommand(pending.ChoiceId, "EFFECT_PLAY", []));
        else await Play(game, "P1", "FIRST", "BATTLEFIELD:BF");
        Waiting(game, "P1", declineFirst ? ["FIRST", "SECOND"] : ["SECOND"]);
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
