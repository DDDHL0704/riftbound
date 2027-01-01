using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

public sealed class PlayFinalizationTests
{
    private const string Observer = "OGN·219/298";
    private const string Spell = "OGN·048/298";

    private static MatchState Position()
    {
        var initial = VenConditionalPlayCostTests.Place(VenUnitEntryBasicTests.Position("UNL-149/219"),
            "UNIT", "UNL-149/219", "P1", "BASE");
        initial = AttackDamageDistributionTests.Spell(initial, "SPELL", Spell, "P1");
        return AttackDamageDistributionTests.Spell(initial, "COUNTER", "OGN·045/298", "P2");
    }

    private static async Task FinishSpell(Driver game, bool counter)
    {
        if (counter)
        {
            var target = Assert.Single(game.State.StackItems).StackItemId;
            await game.Act("P1", new PassPriorityCommand());
            await game.Act("P2", new PlayCardCommand("COUNTER", "OGN·045/298", [target]));
        }
        await game.Top();
        if (!counter)
        {
            Assert.NotNull(Assert.Single(game.State.StackItems).SpellContext);
            await game.Top();
        }
        Assert.Empty(game.State.StackItems);
        Assert.Empty(game.State.TriggerQueue);
    }

    // Full event streams on main 97d42978c. Only STACK_ITEM_COUNTERED gained the public spell cardNo (#1783).
    [Theory]
    [InlineData(false, "529a4687c26ba0ecbbcb6bbe7b75f4b8b94dd3eb9051c50f012ddf784c927aea")]
    [InlineData(true, "e7ab85a6bbf7e0eaaf0142ce49624ed7ffe9ff11cc0ccda850729da952016e5c")]
    public async Task UnmarkedDianaKeepsHerOriginalEventStream(bool counter, string expected)
    {
        var game = new Driver(Position());
        await game.Act("P1", new PlayCardCommand("SPELL", Spell, []));
        Assert.Equal("SPELL", Assert.Single(game.State.StackItems).SourceObjectId);
        await FinishSpell(game, counter);
        Assert.Equal(expected, MatchStateHasher.HashValue(game.Events()));
    }

    // Only this test scope grants an extra printed-text ability. No preview card
    // or modified behavior definition is loaded into the runtime catalog.
    private static PlayFinalizationScope Observe(string cardNo, string timing = PlayFinalizationScope.Spell)
        => new(new PlayFinalizationAbility(cardNo, "bonus", new(timing, "MIGHT_SELF", 1)));

    private static FinalizedPlayTrigger PendingBonus(Driver game, string source)
    {
        var skill = game.State.StackItems[^1];
        Assert.Equal(source, skill.SourceObjectId);
        Assert.Equal(PlayFinalizationScope.Spell, skill.UnitEvent!.Timing);
        return Assert.IsType<FinalizedPlayTrigger>(skill.UnitEvent.FinalizedPlay);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OnlyMarkedAbilityTriggersOnConfirmationAndSurvivesACounter(bool counter)
    {
        const string listener = "OGN·001/298";
        using var scope = Observe(listener);
        var game = new Driver(VenConditionalPlayCostTests.Place(Position(), "ALLY", listener, "P1", "BASE"));
        var ally = game.State.CardObjects["ALLY"].Power;
        var diana = game.State.CardObjects["UNIT"].Power;
        await game.PlayQuoted("P1", new PlayCardCommand("SPELL", Spell, []));
        var play = Assert.Single(game.State.CardPlays.Finalized);
        Assert.Empty(game.State.CardPlays.Resolved);
        Assert.Equal(2, game.State.StackItems.Count);
        var fact = PendingBonus(game, "ALLY");
        Assert.Equal(play.PlayId, fact.PlayId);
        Assert.Equal(play.PaidMana, fact.PaidMana);
        var queued = Assert.Single(game.Events(), e => e.Event.Kind == "TRIGGER_QUEUED");
        Assert.True(queued.Sequence > Assert.Single(game.Events(), e => e.Event.Kind == "COST_PAID").Sequence);
        Assert.Equal(ally, game.State.CardObjects["ALLY"].Power);
        Assert.Equal(diana, game.State.CardObjects["UNIT"].Power);
        await game.ColdCheckpoint();

        if (counter)
        {
            await game.Act("P1", new PassPriorityCommand());
            await game.Act("P2", new PlayCardCommand("COUNTER", "OGN·045/298", [play.PlayId]));
            await game.Top();
            Assert.Single(game.State.StackItems);
            Assert.Equal(fact, PendingBonus(game, "ALLY"));
        }
        await game.Top();
        Assert.Equal(ally + 1, game.State.CardObjects["ALLY"].Power);
        Assert.Equal(diana, game.State.CardObjects["UNIT"].Power);
        if (!counter) await FinishSpell(game, false);
        Assert.Equal(diana + (counter ? 0 : 2), game.State.CardObjects["UNIT"].Power);
        Assert.Equal(!counter, game.State.CardPlays.Resolved.Any(entry => entry.PlayId == play.PlayId));
        Assert.Single(game.Events(), e => e.Event.Kind == "TRIGGER_QUEUED"
            && Equals(e.Event.Payload.GetValueOrDefault("sourceObjectId"), "ALLY"));
        await game.Replay();
    }

    [Fact]
    public async Task EchoAndTwoExecutionsStillFinalizeOnlyOnePlay()
    {
        using var scope = Observe(Observer);
        const string card = TurnUnitPlayGrantsTests.Confront;
        var initial = AttackDamageDistributionTests.Spell(VenUnitEntryBasicTests.Position(Observer), "C", card, "P1");
        var game = new Driver(initial with { UntilEndOfTurnEffects = [EchoCostRules.GrantPrefix + "P1"] });
        await game.Act("P1", new PlayCardCommand("C", card, [], OptionalCosts: ["ECHO"]));
        var receipt = PendingBonus(game, "ALLY");
        Assert.Equal(Assert.Single(game.State.CardPlays.Finalized).PlayId, receipt.PlayId);
        Assert.True(receipt.PaidMana > receipt.PrintedMana);
        await game.Top();
        await game.Top();
        Assert.Equal(receipt.PlayId, Assert.Single(game.State.CardPlays.Resolved).PlayId);
        Assert.Equal(2, game.Events().Count(e => e.Event.Kind == "SPELL_EXECUTION_COMPLETED"));
        Assert.Single(game.Events(), e => e.Event.Kind == "TRIGGER_QUEUED");
        Assert.Empty(game.State.StackItems);
        await game.Replay();
    }

    [Fact]
    public async Task PermanentUsesCardTimingOnceAndCannotObserveItsOwnEntry()
    {
        using var scope = new PlayFinalizationScope(
            new(Observer, "any", new(PlayFinalizationScope.Card, "MIGHT_SELF", 1)),
            new(Observer, "spell", new(PlayFinalizationScope.Spell, "MIGHT_SELF", 1)));
        var game = new Driver(VenUnitEntryBasicTests.Position(Observer));
        await game.Act("P1", new PlayCardCommand("UNIT", Observer, [], Destination: "BASE"));
        var play = Assert.Single(game.State.CardPlays.Finalized);
        Assert.Equal(StackObjectRules.PermanentPlayId(game.State.Tick, "UNIT"), play.PlayId);
        Assert.Equal(play.PlayId, Assert.Single(game.State.CardPlays.Resolved).PlayId);
        var trigger = Assert.Single(game.State.StackItems);
        Assert.Equal("ALLY", trigger.SourceObjectId);
        var fact = trigger.UnitEvent!.FinalizedPlay!;
        Assert.Equal(play.PlayId, fact.PlayId);
        Assert.Equal("any", fact.AbilityId);
        Assert.Equal(fact.PrintedMana, fact.PaidMana);
        await game.Top();
        Assert.Empty(game.State.StackItems);
        await game.Replay();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PlaySkillCanResolveBeforeItsFinalizationOrEntryObserver(bool entry)
    {
        const string dragon = "OGN·038/298";
        using var observer = entry ? null : Observe(Observer, PlayFinalizationScope.Card);
        using var arrival = entry ? new EntryTimingScope(new EntryDefinition(dragon,
            Trigger: new(EntryTimingScope.WhenEnter, "MIGHT_SELF", 1))) : null;
        var game = new Driver(RadGearTestPosition.Put(RadGearTestPosition.Create(), "DRAGON", dragon, "P1", "HAND"));
        await game.PlayQuoted("P1", new("DRAGON", dragon, []));
        var play = Assert.Single(game.State.CardPlays.Resolved);
        var own = Assert.Single(game.State.TriggerQueue, t => t.PermanentPlayStackItemId == play.PlayId);
        var other = Assert.Single(game.State.TriggerQueue, t => t.UnitEvent is not null);
        var source = entry ? "DRAGON" : "ALLY";
        Assert.Equal(source, other.SourceObjectId);
        Assert.DoesNotContain(source, other.TriggerId);
        if (entry) Assert.Equal(play.Source.Generation, other.UnitEvent!.SourceGeneration);
        else Assert.Equal(play.PlayId, other.UnitEvent!.FinalizedPlay!.PlayId);
        var power = game.State.CardObjects[source].Power;
        await game.ColdCheckpoint();
        await game.Act("P1", new OrderTriggersCommand(OrderedTriggerIds: [own.TriggerId, other.TriggerId]));
        await game.Top();
        Assert.Equal(["P1-D0"], game.State.PlayerZones["P1"].Hand);
        Assert.Equal(power, game.State.CardObjects[source].Power);
        await game.Top();
        Assert.Equal(power + 1, game.State.CardObjects[source].Power);
        await game.Replay();
    }

    [Fact]
    public async Task SacrificedObserverIsGoneBeforeConfirmation()
    {
        const string victim = "SFD·029/221";
        using var scope = Observe(victim, PlayFinalizationScope.Card);
        var result = await OfficialGraveyardRecastTests.Act(OptionalSacrificePlayCostTests.Position(victim),
            "P1", new PlayCardCommand("CARD", "UNL-170/219", [], OptionalCosts: ["DESTROY_FRIENDLY_UNIT:SACRIFICE"]));
        Assert.Contains("SACRIFICE", result.State.PlayerZones["P1"].Graveyard);
        Assert.Single(result.State.CardPlays.Finalized);
        Assert.DoesNotContain(result.Events, e => e.Kind == "TRIGGER_QUEUED"
            && Equals(e.Payload.GetValueOrDefault("sourceObjectId"), "SACRIFICE"));
    }

    [Fact]
    public async Task EachCopyOfAnAbilityTriggersOnceForTheSamePlay()
    {
        using var scope = Observe(Observer);
        var state = AttachedRuleTextTests.Position(Observer, 0);
        var game = new Driver(OfficialCopyIdentityTests.AddSpell(state, "SPELL", Spell));
        await game.Act("P1", new AssembleEquipmentCommand("GEAR", "HOST", ["ASSEMBLE_GREEN"]));
        await game.Top();
        await game.Act("P1", new PlayCardCommand("SPELL", Spell, []));
        var play = Assert.Single(game.State.CardPlays.Finalized);
        var queue = game.State.TriggerQueue;
        Assert.Equal(2, queue.Count);
        Assert.All(queue, t => {
            Assert.Equal(play.PlayId, t.UnitEvent!.FinalizedPlay!.PlayId);
            Assert.StartsWith($"unit-event-{game.State.Tick}-", t.TriggerId);
            Assert.DoesNotContain(t.SourceObjectId, t.TriggerId, StringComparison.Ordinal);
        });
        Assert.Single(queue, t => t.UnitEvent!.Origin is not null);
        await game.Act("P1", new OrderTriggersCommand(OrderedTriggerIds: queue.Select(t => t.TriggerId).Reverse().ToArray()));
        await game.Top();
        await game.Top();
        await game.Top();
        Assert.Empty(game.State.StackItems);
        Assert.Equal(2, game.Events().Count(e => e.Event.Kind == "TRIGGER_QUEUED"));
        await game.Replay();
    }

    [Fact]
    public async Task RejectedPlayDoesNotCreateAnObservation()
    {
        using var scope = Observe("UNL-149/219");
        var initial = Position();
        initial = initial with { RunePools = new Dictionary<string, RunePool>(initial.RunePools) { ["P1"] = new(0, 0) } };
        await RadGearTestPosition.Reject(initial, "P1", new PlayCardCommand("SPELL", Spell, []));
    }

    [Fact]
    public async Task StandbyUnitAndFinalizationObserverShareOnlyTheRevealedPlay()
    {
        const string teemo = "OGN·197/298";
        using var scope = Observe(Observer, PlayFinalizationScope.Card);
        var state = RadGearTestPosition.Put(StandbySourceRulesTests.Position(teemo), "WATCH", Observer, "P1", "BASE");
        var game = new Driver(await StandbySourceRulesTests.ReadyShadow(teemo, state));
        Assert.DoesNotContain(game.State.CardPlays.Finalized, p => p.Source.ObjectId == "SHADOW");
        await game.Act("P1", new PlayCardCommand("SHADOW", teemo, []));
        var self = Assert.Single(game.State.TriggerQueue, t => t.SourceObjectId == "SHADOW");
        var watcher = Assert.Single(game.State.TriggerQueue, t => t.SourceObjectId == "WATCH");
        Assert.Equal(self.PermanentPlayStackItemId, watcher.UnitEvent!.FinalizedPlay!.PlayId);
        Assert.All(game.State.TriggerQueue, t => Assert.DoesNotContain(t.SourceObjectId, t.TriggerId));
        await game.ColdCheckpoint();
        await game.Act("P1", new OrderTriggersCommand(OrderedTriggerIds: [self.TriggerId, watcher.TriggerId]));
        await game.Top();
        Assert.Equal(4, game.State.CardObjects["SHADOW"].Power);
        Assert.Equal(["REPLY", "WATCH"], game.State.StackItems.Select(i => i.SourceObjectId));
        await game.Top();
        Assert.Equal("REPLY", Assert.Single(game.State.StackItems).SourceObjectId);
        await game.Top();
        await game.Replay();
    }

    [Fact]
    public async Task StandbyUsesActualZeroPaymentAndConfirmsOnlyWhenPlayed()
    {
        using var scope = Observe(Observer);
        const string shadow = "OGN·057/298";
        var initial = VenConditionalPlayCostTests.Place(StandbySourceRulesTests.Position(), "WATCH", Observer, "P1", "BASE");
        var ready = await StandbySourceRulesTests.ReadyShadow(shadow, initial);
        Assert.DoesNotContain(ready.CardPlays.Finalized, p => p.Source.ObjectId == "SHADOW");
        var result = await OfficialGraveyardRecastTests.Act(ready, "P1", new PlayCardCommand("SHADOW", shadow, ["HOST"]));
        var play = Assert.Single(result.State.CardPlays.Finalized, p => p.Source.ObjectId == "SHADOW");
        var skill = Assert.Single(result.State.StackItems, i => i.SourceObjectId == "WATCH");
        var fact = skill.UnitEvent!.FinalizedPlay!;
        Assert.Equal(play.PlayId, fact.PlayId);
        Assert.True(fact.PrintedMana > 0);
        Assert.Equal(0, fact.PaidMana);
        Assert.Single(result.Events, e => e.Kind == "TRIGGER_QUEUED");
        OfficialGraveyardRecastTests.Restore(result.State);
    }
}
