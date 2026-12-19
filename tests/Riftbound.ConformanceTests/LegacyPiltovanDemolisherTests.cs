using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;
using static Riftbound.ConformanceTests.RadGearTestPosition;

namespace Riftbound.ConformanceTests;

public sealed class LegacyPiltovanDemolisherTests
{
    private const string No = "LGC·095/239", Effect = "PLAY_UNIT_WITH_GEAR_DEATH_COUNTERS";
    private const string KillGear = "VEN·003", KillUnit = "OGN·229/298", Ride = "OGN·173/298";
    private const string Body = "OGN·219/298", Scrap = "LGC·T06";

    private static async Task<OfficialCard> Print()
    {
        var preview = await OfficialCardCatalogLoader.LoadFromFileAsync(
            Path.Combine(AppContext.BaseDirectory, "Fixtures", "lgc.en-US.json"));
        return Assert.Single(preview.Cards, c => c.CardNo == No);
    }

    // fest-12.jpg. One placement, both printed types. As I enter does not queue a skill.
    private static PreviewCardScope Open(OfficialCard print) => new(print,
        new(No, print.CardName, print.Energy!.Value, Effect, 0, 0,
            PlaysSourceToBaseAsUnit: true, SourceUnitPower: print.Power!.Value, SourceUnitTags: "法盾3")
        { AllowsPlayToAnyBattlefield = true, CannotMoveFromBattlefield = true },
        asIEnter: new(MightCountersPerFriendlyEquipmentDeath: 2));

    private static MatchState Position(OfficialCard print)
    {
        var state = VenUnitEntryBasicTests.Position(Body);
        return state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            ["UNIT"] = PrintedCardFactory.Create("UNIT", "P1", print) } };
    }

    private static void BothTypes(CardObjectState card)
    {
        Assert.Contains(CardObjectTags.UnitCard, card.Tags);
        Assert.Contains(CardObjectTags.EquipmentCard, card.Tags);
    }

    [Fact]
    public async Task ReviewedPrintIsUnavailableOutsideItsScope()
    {
        var print = await Print();
        Assert.Equal("Piltovan Demolisher", print.CardName);
        Assert.Equal(["单位", "装备"], print.CardCategoryNameList);
        Assert.Equal(13, print.Power);
        Assert.Equal(13, print.Energy);
        Assert.Equal("You may play me to any battlefield.\nAs I enter, put two +1 [Might] counters on me for each friendly gear that died this turn.\n"
            + "[Deflect 3] (Opponents must pay [A] [A] [A] to choose me with a spell or ability.)\nI can’t move from battlefields.", print.CardEffect);
        var initial = Position(print);
        var command = new PlayCardCommand("UNIT", No, []);
        await Reject(initial, "P1", command);
        using (Open(print))
        {
            Assert.DoesNotContain((await OfficialCardCatalog.LoadRuntimeAsync()).Cards, c => c.CardNo == No);
            Assert.DoesNotContain(CardBehaviorRegistry.GetAll(), b => b.CardNo == No);
            Assert.False(PrintedCardFactory.TryCreate("UNIT", "P1", No, out _));
            await Reject(initial, "P1", command with { Destination = "BATTLEFIELD:UNKNOWN" });
        }
        Assert.False(CardBehaviorRegistry.TryGetByCardNo(No, out _));
        Assert.False(CardBehaviorRegistry.TryGetByEffectKind(Effect, out _));
        await Reject(initial, "P1", command);
    }

    [Theory]
    [InlineData("BASE", null)]
    [InlineData("BATTLEFIELD:BF", "BF")]
    [InlineData("BATTLEFIELD:OTHER", "OTHER")]
    [InlineData("BATTLEFIELD:OTHER", "OTHER", true)]
    public async Task BothTypesShareOnePlayAndOnePlacement(string destination, string? field, bool uncontrolled = false)
    {
        var print = await Print();
        using var scope = Open(print);
        var initial = Position(print);
        if (uncontrolled)
            initial = initial with { CardObjects = new Dictionary<string, CardObjectState>(initial.CardObjects) {
                ["OTHER"] = initial.CardObjects["OTHER"] with { ControllerId = null } } };
        var game = new Driver(initial);
        BothTypes(game.State.CardObjects["UNIT"]);
        await game.PlayQuoted("P1", new PlayCardCommand("UNIT", No, [], Destination: destination));
        Assert.Equal(7, game.State.RunePools["P1"].Mana);
        Assert.Equal(new ObjectLocationState("P1", field is null ? "BASE" : "BATTLEFIELD", field),
            game.State.ObjectLocations["UNIT"]);
        var unit = game.State.CardObjects["UNIT"];
        BothTypes(unit);
        Assert.True(FieldObjectTypeRules.IsVisibleUnit(unit));
        Assert.False(FieldObjectTypeRules.RequiresUnattachedEquipmentRecall(unit, game.State.ObjectLocations["UNIT"]));
        Assert.Equal(0, unit.MightCounterCount);
        Assert.Equal(13, CoreRuleEngine.ResolveCurrentFieldUnitPower(game.State, unit));
        Assert.Equal(0, CoreRuleEngine.SpellshieldPowerCostForTarget(game.State, "P1", "UNIT"));
        Assert.Equal(3, CoreRuleEngine.SpellshieldPowerCostForTarget(game.State, "P2", "UNIT"));
        var played = Assert.Single(game.State.CardPlays.Finalized);
        var resolved = Assert.Single(game.State.CardPlays.Resolved);
        Assert.Equal(3, played.Types);
        Assert.Equal(played.Types, resolved.Types);
        Assert.Equal(played.PlayId, resolved.PlayId);
        Assert.Single(game.Events(), e => e.Event.Kind.StartsWith("UNIT_PLAYED_TO_"));
        await game.ColdCheckpoint();
        await game.Replay();
    }

    [Fact]
    public async Task ScrapDeathsCountOnceEachByControllerAndOnlyDuringThisTurn()
    {
        var print = await Print();
        using var scope = Open(print);
        using var creation = new TokenCreationScope(new CreateTokenInstruction(Body, CoreRuleEngine.UnitEventEffect, Scrap));
        var initial = LegacyDeathHistoryTests.WithToken(Position(print), "A", Scrap, "P1", "P2");
        initial = LegacyDeathHistoryTests.WithToken(initial, "B", Scrap, "P1");
        initial = Put(initial, "THEIRS", "SFD·033/221", "P2", "BASE");
        initial = Put(initial, "KILL", KillGear, "P1", "HAND");
        var game = new Driver(Put(initial, "VENGEANCE", KillUnit, "P1", "HAND"));
        foreach (var id in new[] { "A", "B" })
            await game.Act("P1", new ActivateAbilityCommand(id, P4ActivatedAbilityCatalog.ScrapResourceAbilityId, []));
        await game.Act("P1", new PlayCardCommand("KILL", KillGear, ["THEIRS"]));
        await game.Top();
        await game.Act("P1", new PlayCardCommand("VENGEANCE", KillUnit, ["ALLY"]));
        await game.Top();
        await game.ColdCheckpoint();
        Assert.Equal(2, CoreRuleEngine.FriendlyEquipmentDeathsThisTurn(game.State, "P1"));
        Assert.Equal(1, CoreRuleEngine.FriendlyEquipmentDeathsThisTurn(game.State, "P2"));
        await game.PlayQuoted("P1", new PlayCardCommand("UNIT", No, [], Destination: "BATTLEFIELD:BF"));
        var placement = Assert.Single(game.Events(), e => e.Event.Kind == "UNIT_PLAYED_TO_BATTLEFIELD");
        Assert.Equal(4, placement.Event.Payload["mightCounterCount"]);
        Assert.Empty(game.State.StackItems);
        Assert.Equal(4, game.State.CardObjects["UNIT"].MightCounterCount);
        Assert.Equal(17, CoreRuleEngine.ResolveCurrentFieldUnitPower(game.State, game.State.CardObjects["UNIT"]));
        await game.ColdCheckpoint();
        if (game.State.SpellDuelState.IsActive)
        {
            await game.Act(game.State.FocusPlayerId!, new PassFocusCommand());
            await game.Act(game.State.FocusPlayerId!, new PassFocusCommand());
        }
        await game.Act("P1", new EndTurnCommand());
        Assert.Equal(0, CoreRuleEngine.FriendlyEquipmentDeathsThisTurn(game.State, "P1"));
        Assert.Equal(4, game.State.CardObjects["UNIT"].MightCounterCount);
        await game.Replay();
    }

    [Fact]
    public async Task DualPermanentDiesOnceAndReturnsToItsPrintedForm()
    {
        var print = await Print();
        using var scope = Open(print);
        var initial = Put(Position(print), "KILL", KillGear, "P1", "HAND");
        initial = initial with {
            RunePools = new Dictionary<string, RunePool>(initial.RunePools) { ["P1"] = new(30, 20) },
            CardObjects = new Dictionary<string, CardObjectState>(initial.CardObjects) {
                ["SECOND"] = PrintedCardFactory.Create("SECOND", "P1", print) } };
        initial = RadUnitEffectTestFixture.Place(initial, "SECOND", "P1", "HAND");
        var game = new Driver(Put(initial, "AGAIN", KillGear, "P1", "HAND"));
        await game.Act("P1", new PlayCardCommand("KILL", KillGear, ["GEAR"]));
        await game.Top();
        await game.Act("P1", new PlayCardCommand("UNIT", No, []));
        Assert.Equal(2, game.State.CardObjects["UNIT"].MightCounterCount);
        await game.Act("P1", new PlayCardCommand("AGAIN", KillGear, ["UNIT"]));
        await game.Top();
        var death = Assert.Single(CoreRuleEngine.FriendlyDeathsThisTurn(game.State, "P1"), d => d.Permanent.ObjectId == "UNIT");
        Assert.True(death.WasUnit && death.WasEquipment);
        Assert.Equal(2, CoreRuleEngine.FriendlyEquipmentDeathsThisTurn(game.State, "P1"));
        Assert.Contains("UNIT", game.State.PlayerZones["P1"].Graveyard);
        BothTypes(game.State.CardObjects["UNIT"]);
        Assert.Equal(0, game.State.CardObjects["UNIT"].MightCounterCount);
        await game.ColdCheckpoint();
        await game.PlayQuoted("P1", new PlayCardCommand("SECOND", No, []));
        Assert.Equal(4, game.State.CardObjects["SECOND"].MightCounterCount);
        await game.Replay();
    }

    [Fact]
    public async Task OpponentPaysDeflectOnceOnAnOccupiedEnemyBattlefield()
    {
        const string ray = "OGN·009/298";
        var print = await Print();
        using var scope = Open(print);
        var initial = LocalDestructionRecallTests.At(Position(print), "ENEMY", "P2", "BATTLEFIELD", "OTHER");
        var game = new Driver(Put(initial, "RAY", ray, "P2", "HAND"));
        await game.PlayQuoted("P1", new PlayCardCommand("UNIT", No, [], Destination: "BATTLEFIELD:OTHER"));
        Assert.Equal("OTHER", game.State.SpellDuelState.BattlefieldObjectId);
        if (game.State.FocusPlayerId == "P1") await game.Act("P1", new PassFocusCommand());
        var before = game.State.RunePools["P2"].TotalStoredPower;
        await game.PlayQuoted("P2", new PlayCardCommand("RAY", ray, ["UNIT"]));
        Assert.Equal(before - PrintedPowerCostRules.ForCard(ray).Amount - 3, game.State.RunePools["P2"].TotalStoredPower);
        await game.Top();
        Assert.Equal(3, game.State.CardObjects["UNIT"].Damage);
        await game.Replay();
    }

    [Theory]
    [InlineData("BASE:P1")]
    [InlineData("BATTLEFIELD:OTHER")]
    public async Task CanLeaveBaseButCannotBeMovedOffABattlefield(string destination)
    {
        var print = await Print();
        using var scope = Open(print);
        var defended = LocalDestructionRecallTests.At(Position(print), "ALLY", "P1", "BATTLEFIELD", "BF");
        var initial = Put(defended, "GO", Ride, "P1", "HAND");
        var game = new Driver(Put(initial, "BACK", Ride, "P1", "HAND"));
        await game.Act("P1", new PlayCardCommand("UNIT", No, []));
        await game.PlayQuoted("P1", new PlayCardCommand("GO", Ride, ["UNIT"], Destination: "BATTLEFIELD:BF"));
        await game.Top();
        var field = new ObjectLocationState("P1", "BATTLEFIELD", "BF");
        Assert.Equal(field, game.State.ObjectLocations["UNIT"]);
        Assert.False(game.State.CardObjects["UNIT"].IsExhausted);
        await game.ColdCheckpoint();
        Assert.DoesNotContain(game.PromptFor("P1").Candidates!.Where(c => c.Action == CommandTypes.MoveUnit)
            .SelectMany(c => c.Sources ?? []), c => c.Id == "UNIT");
        await Reject(game.State, "P1", new MoveUnitCommand("UNIT", "BATTLEFIELD", "BASE"));
        await game.PlayQuoted("P1", new PlayCardCommand("BACK", Ride, ["UNIT"], Destination: destination));
        await game.Top();
        Assert.Equal(field, game.State.ObjectLocations["UNIT"]);
        await game.Replay();
    }

    // Complete RAD·005 stream verified before the changes on 725f2e69d.
    [Fact]
    public async Task ExistingReadyEntryKeepsItsCompleteEventStream()
    {
        using var scope = Open(await Print());
        const string spirit = "RAD·005/167";
        var game = new Driver(Put(VenUnitEntryBasicTests.Position(spirit), "KILL", KillGear, "P1", "HAND"));
        await game.Act("P1", new PlayCardCommand("KILL", KillGear, ["GEAR"]));
        await game.Top();
        await game.Act("P1", new PlayCardCommand("UNIT", spirit, []));
        Assert.False(game.State.CardObjects["UNIT"].IsExhausted);
        Assert.Equal(0, game.State.CardObjects["UNIT"].MightCounterCount);
        Assert.Equal("5c7f64d4573aaf743a412b3d54493f04bcf4cac8327a2731ecdb664a836cc64e",
            MatchStateHasher.HashValue(game.Events()));
        await game.Replay();
    }
}
