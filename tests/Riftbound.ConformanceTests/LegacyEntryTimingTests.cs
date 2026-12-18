using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

public sealed class LegacyEntryTimingTests
{
    // All accepted events, including payloads and order, on unmodified 5784a8651.
    [Theory]
    [InlineData("UNL-097/219", "BASE", "CARD_DRAWN", "3fcc9d75d1ba297b64b1d9d5afdebb67fef0e3a47d28bb7aa9b4cd30a79ba1ce")]
    [InlineData("UNL-033/219", "BATTLEFIELD:BF", "UNIT_TOKEN_CREATED", "29b71d7397aef5a5a6adb4bef57654128b3f0e66ec453a121430a5138c80b32e")]
    public async Task UnmarkedPlayAbilitiesKeepTheFullEventStream(string card, string destination, string effect, string expected)
    {
        using var scope = new EntryTimingScope(new EntryDefinition(card, Trigger: new("PLAY", "DRAW", 1)));
        var initial = VenUnitEntryBasicTests.Position(card);
        if (card == "UNL-097/219")
            initial = RadGearTestPosition.Put(initial, "SECOND", "OGN·219/298", "P1", "BASE");
        var game = new Driver(initial);
        await game.Act("P1", new PlayCardCommand("UNIT", card, [], Destination: destination));
        Assert.Single(game.State.StackItems);
        await game.Top();
        Assert.Single(game.Events(), e => e.Event.Kind == effect);
        Assert.Empty(game.State.StackItems);
        Assert.Equal(expected, MatchStateHasher.HashValue(game.Events()));
        await game.Replay();
    }

    private const string Unit = "OGN·219/298";
    private const string Gear = "OGN·023/298";
    private const string When = EntryTimingScope.WhenEnter;

    [Fact]
    public async Task AnInitialAdjustmentCreatesNoSkillAndEndsWithItsScope()
    {
        var initial = VenUnitEntryBasicTests.Position(Unit);
        var command = new PlayCardCommand("UNIT", Unit, []);
        using (new EntryTimingScope(new EntryDefinition(Unit, AsIEnter: new(IsExhausted: false))))
        {
            var adjusted = new Driver(initial);
            await adjusted.Act("P1", command);
            Assert.False(adjusted.State.CardObjects["UNIT"].IsExhausted);
            Assert.Empty(adjusted.State.StackItems);
            Assert.DoesNotContain(adjusted.Events(), e => e.Event.Kind == "TRIGGER_QUEUED");
            await adjusted.Replay();
        }
        var ordinary = new Driver(initial);
        await ordinary.Act("P1", command);
        Assert.True(ordinary.State.CardObjects["UNIT"].IsExhausted);
    }

    private static UnitEventContext OnlyEntry(Driver game)
    {
        var skill = Assert.Single(game.State.StackItems);
        var context = Assert.IsType<UnitEventContext>(skill.UnitEvent);
        Assert.Equal(When, context.Timing);
        Assert.Equal("P1", skill.ControllerId);
        Assert.Equal("UNIT", skill.SourceObjectId);
        Assert.Equal(game.State.CardObjects["UNIT"].ObjectGeneration, context.SourceGeneration);
        Assert.Single(game.Events(), e => e.Event.Kind == "TRIGGER_QUEUED");
        return context;
    }

    // A test-only initial value change, not a counter or the full LGC 095 ability.
    [Theory]
    [InlineData("BASE")]
    [InlineData("BATTLEFIELD:BF")]
    public async Task InitialValuesArePublishedBeforeTheRespondableSkill(string destination)
    {
        using var scope = new EntryTimingScope(new EntryDefinition(Unit,
            AsIEnter: new(MightBonus: 2, IsExhausted: false), Trigger: new(When, "DRAW", 1)));
        var initial = AttackDamageDistributionTests.Spell(VenUnitEntryBasicTests.Position(Unit), "MOVE", "OGS·011/024", "P1");
        var game = new Driver(initial);
        await game.PlayQuoted("P1", new PlayCardCommand("UNIT", Unit, [], Destination: destination));
        var entry = Assert.Single(game.Events(), e => e.Event.Kind.StartsWith("UNIT_PLAYED_TO_"));
        Assert.Equal(6, entry.Event.Payload["power"]);
        Assert.NotEqual(true, entry.Event.Payload.GetValueOrDefault("isExhausted"));
        Assert.False(game.State.CardObjects["UNIT"].IsExhausted);
        Assert.Equal(6, game.State.CardObjects["UNIT"].Power);
        Assert.True(entry.Sequence < Assert.Single(game.Events(), e => e.Event.Kind == "TRIGGER_QUEUED").Sequence);
        var earned = OnlyEntry(game);
        Assert.Equal(game.State.ObjectLocations["UNIT"], earned.Here);
        Assert.DoesNotContain(game.Events(), e => e.Event.Kind == "CARD_DRAWN");
        await game.ColdCheckpoint();
        if (destination == "BATTLEFIELD:BF")
        {
            await game.Act("P1", new PlayCardCommand("MOVE", "OGS·011/024", ["UNIT"]));
            await game.Top();
            Assert.Contains("UNIT", game.State.PlayerZones["P1"].Base);
            Assert.Equal(earned, OnlyEntry(game));
            Assert.Equal("BF", earned.Here!.BattlefieldObjectId);
            Assert.Equal(6, game.State.CardObjects["UNIT"].Power);
        }
        await game.Top();
        Assert.Single(game.Events(), e => e.Event.Kind == "CARD_DRAWN");
        Assert.Empty(game.State.StackItems);
        await game.Replay();
    }

    [Fact]
    public async Task EquipmentAlsoPublishesItsInitialStateBeforeQueuingOnce()
    {
        using var scope = new EntryTimingScope(new EntryDefinition(Gear,
            AsIEnter: new(IsExhausted: true), Trigger: new(When, "DRAW", 1)));
        var game = new Driver(VenUnitEntryBasicTests.Position(Gear));
        await game.Act("P1", new PlayCardCommand("UNIT", Gear, []));
        var entered = Assert.Single(game.Events(), e => e.Event.Kind == "EQUIPMENT_PLAYED_TO_BASE");
        Assert.Equal(true, entered.Event.Payload["isExhausted"]);
        Assert.True(game.State.CardObjects["UNIT"].IsExhausted);
        Assert.Equal(new ObjectLocationState("P1", "BASE"), OnlyEntry(game).Here);
        Assert.Empty(game.State.PlayerZones["P1"].Hand);
        await game.Top();
        Assert.Single(game.State.PlayerZones["P1"].Hand);
        await game.Replay();
    }

    [Fact]
    public async Task EffectPlayWaitsForActualPlacementAndCreatesOneSkill()
    {
        using var scope = new EntryTimingScope(new EntryDefinition(Unit, Trigger: new(When, "DRAW", 1)));
        var initial = RadUnitEffectTestFixture.Place(VenUnitEntryBasicTests.Position(Unit), "UNIT", "P1", "GRAVEYARD");
        var game = new Driver(AttackDamageDistributionTests.Spell(initial, "SPELL", "OGN·198/298", "P1"));
        await game.Act("P1", new PlayCardCommand("SPELL", "OGN·198/298", ["UNIT"]));
        await game.Top();
        Assert.NotNull(game.State.PendingEffectPlay);
        Assert.DoesNotContain(game.Events(), e => e.Event.Kind == "TRIGGER_QUEUED");
        await game.Act("P1", new PlayCardCommand("UNIT", Unit, [], Destination: "BASE"));
        Assert.Equal(new ObjectLocationState("P1", "BASE"), OnlyEntry(game).Here);
        await game.Top();
        Assert.Single(game.Events(), e => e.Event.Kind == "CARD_DRAWN");
        await game.Replay();
    }

    // Reviewed preview text on ordinary test bodies. No LGC print is admitted.
    // LGC 041, unit-preview.jpg: "When I enter, you may → Kill a gear."
    [Theory]
    [InlineData(null)]
    [InlineData("GEAR")]
    [InlineData("EXPENSIVE")]
    public async Task ScaledSnapper041MayChooseEitherPlayersGearAfterEntry(string? target)
    {
        using var scope = new EntryTimingScope(new EntryDefinition(Unit,
            Trigger: new(When, "DESTROY_EQUIPMENT", Optional: true)));
        var initial = RadGearTestPosition.Put(VenUnitEntryBasicTests.Position(Unit), "EXPENSIVE", "OGN·160/298", "P2", "BASE");
        var game = new Driver(initial);
        await game.Act("P1", new PlayCardCommand("UNIT", Unit, []));
        Assert.Equal("BASE", OnlyEntry(game).Here!.Zone);
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Equal("TRIGGER_CONFIRMATION", choice.ChoiceWindow);
        Assert.Equal(0, choice.RequiredCount);
        Assert.Equal(1, choice.MaxCount);
        Assert.Equal(["EXPENSIVE", "GEAR"], choice.LegalObjectIds);
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, target is null ? [] : [target]));
        if (target is not null)
        {
            var owner = target == "GEAR" ? "P1" : "P2";
            Assert.Contains(target, game.State.PlayerZones[owner].Base);
            await game.Top();
            Assert.Contains(target, game.State.PlayerZones[owner].Graveyard);
        }
        else
        {
            Assert.Contains("GEAR", game.State.PlayerZones["P1"].Base);
            Assert.Contains("EXPENSIVE", game.State.PlayerZones["P2"].Base);
        }
        Assert.Empty(game.State.StackItems);
        await game.Replay();
    }

    // LGC 056, fest-04.jpg: a Chaos or Order card from your trash, including spells.
    private static EntryTimingScope Ascetic()
        => new(new EntryDefinition(Unit, Trigger: new(When, CoreRuleEngine.UnitEventDomainReturnEffect) {
            GraveyardReturnAnyDomains = [RuneTrait.Purple, RuneTrait.Yellow] }));

    [Fact]
    public async Task NoMatchingTargetLeavesTheUnitInPlayWithoutAnOpenChoice()
    {
        using var scope = Ascetic();
        var initial = RadUnitEffectTestFixture.Place(VenUnitEntryBasicTests.Position(Unit), "GRAVE", "P1", "HAND");
        var game = new Driver(initial);
        await game.Act("P1", new PlayCardCommand("UNIT", Unit, []));
        Assert.Contains("UNIT", game.State.PlayerZones["P1"].Base);
        Assert.Single(game.Events(), e => e.Event.Kind == "TRIGGER_NOT_CONFIRMED");
        Assert.Null(game.State.PendingCardChoice);
        Assert.Empty(game.State.StackItems);
        await game.Replay();
    }

    [Theory]
    [InlineData("GRAVE")]
    [InlineData("CHAOS")]
    public async Task BackwoodsAscetic056TargetsOneMatchingOwnGraveyardCard(string target)
    {
        using var scope = Ascetic();
        var initial = RadGearTestPosition.Put(VenUnitEntryBasicTests.Position(Unit), "CHAOS", "OGN·198/298", "P1", "GRAVEYARD");
        initial = RadGearTestPosition.Put(initial, "GREEN", "OGN·048/298", "P1", "GRAVEYARD");
        initial = RadGearTestPosition.Put(initial, "OPPONENT", Unit, "P2", "GRAVEYARD");
        var game = new Driver(initial);
        await game.Act("P1", new PlayCardCommand("UNIT", Unit, []));
        Assert.Equal("BASE", OnlyEntry(game).Here!.Zone);
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Equal(1, choice.RequiredCount);
        Assert.Equal(1, choice.MaxCount);
        Assert.Equal(["CHAOS", "GRAVE"], choice.LegalObjectIds);
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, [target]));
        Assert.Contains(target, game.State.PlayerZones["P1"].Graveyard);
        await game.ColdCheckpoint();
        await game.Top();
        Assert.Equal([target], game.State.PlayerZones["P1"].Hand);
        Assert.Single(game.Events(), e => e.Event.Kind == "CARD_RETURNED_TO_HAND");
        await game.Replay();
    }
}
