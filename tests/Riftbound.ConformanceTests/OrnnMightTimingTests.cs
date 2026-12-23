using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using static Riftbound.ConformanceTests.RadGearTestPosition;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

// SFD·085: 每有一件友方装备，我便获得 S +1. The bonus counts from the moment the unit is Ornn, not from the next command.
public sealed class OrnnMightTimingTests
{
    private const string Imp = "OGN·049/298", Sentinel = "OGN·096/298", Ornn = "SFD·085/221", Fiora = "SFD·180/221";

    // GLASSES is the only equipment, so Ornn has five might while it is on the field.
    private static MatchState Position(string host, int damage = 0)
    {
        var state = Put(Put(Put(Create("OGN·278/298"), "ORNN", Ornn, "P1", "BASE"), "HOST", host, "P1", "BASE"), "GLASSES", "VEN·137", "P1", "BASE");
        return state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            ["ORNN"] = state.CardObjects["ORNN"] with { Power = 5 },
            ["HOST"] = state.CardObjects["HOST"] with { Damage = damage, Power = host == Ornn ? 5 : state.CardObjects["HOST"].Power } } };
    }

    private static async Task<Driver> BecomeOrnn(MatchState state)
    {
        var game = new Driver(state);
        await game.Act("P1", new AssembleEquipmentCommand("GLASSES", "HOST", ["ASSEMBLE_YELLOW"]));
        await game.Top();
        await game.Act("P1", new PayCostCommand(game.State.PendingRuleChoice!.Request.Id, "RULE_REPLACEMENT", ["COPY:ORNN"]));
        return game;
    }

    [Fact]
    public async Task AMightyUnitThatBecomesOrnnWasMightyAllAlong()
    {
        var game = await BecomeOrnn(Put(Position(Imp), "FIORA", Fiora, "P1", "BASE"));
        Assert.Equal(Ornn, game.State.CardObjects["HOST"].CardNo);
        Assert.Equal(5, CurrentPowerTargetTests.Snapshot(game.State).GetProperty("players").GetProperty("P1")
            .GetProperty("objects").GetProperty("HOST").GetProperty("effectivePower").GetInt32());
        Assert.Null(game.State.PendingPayment);
        Assert.Empty(game.State.TriggerQueue); Assert.Empty(game.State.StackItems);
        await game.Replay();
    }

    [Fact]
    public async Task ASmallUnitThatBecomesOrnnTurnsMightyOnceFromItsOwnMight()
    {
        var game = await BecomeOrnn(Put(Position(Sentinel), "FIORA", Fiora, "P1", "BASE"));
        var mighty = Assert.Single(game.State.StackItems).MightySkill!;
        Assert.Equal("HOST", mighty.Unit.ObjectId);
        Assert.Equal(1, mighty.BeforeMight); Assert.Equal(5, mighty.AfterMight);
        Assert.Equal("MIGHTY_SKILL_COST", game.State.PendingPayment!.PaymentWindow);
        await game.Act("P1", new PayCostCommand(game.State.PendingPayment.PaymentId, "MIGHTY_SKILL_COST", ["DECLINE"]));
        Assert.Empty(game.State.TriggerQueue); Assert.Empty(game.State.StackItems);
        await game.Replay();
    }

    // Four damage does not kill a unit that goes from five might to five, whether it was Ornn before or not.
    [Theory]
    [InlineData(Imp)] [InlineData(Ornn)]
    public async Task DamageIsComparedWithTheMightOrnnReallyHas(string before)
    {
        var game = await BecomeOrnn(Position(before, damage: 4));
        Assert.Equal((Ornn, 5), (game.State.CardObjects["HOST"].CardNo, game.State.CardObjects["HOST"].Power));
        Assert.Contains("HOST", game.State.PlayerZones["P1"].Base);
        Assert.Equal("HOST", game.State.CardObjects["GLASSES"].AttachedToObjectId);
        Assert.Equal(4, game.State.CardObjects["HOST"].Damage);
        await game.Replay();
    }

    // 镜花水月 UNL-200: the event tells the might that the image has, bonus included.
    [Fact]
    public async Task AnImageOfOrnnIsReportedWithItsBonus()
    {
        var game = new Driver(Put(Position(Imp), "MIRROR", "UNL-200/219", "P1", "HAND"));
        await game.Act("P1", new PlayCardCommand("MIRROR", "UNL-200/219", ["ORNN"])); await game.Top();
        var image = Assert.Single(OfficialTokenReplacementTests.Tokens(game.State)).ObjectId;
        await game.Top();
        Assert.Equal((Ornn, 5), (game.State.CardObjects[image].CardNo, game.State.CardObjects[image].Power));
        Assert.Equal(5, Assert.Single(game.Events(), e => e.Event.Kind == "UNIT_COPY_RESOLVED").Event.Payload["power"]);
        await game.Replay();
    }

    [Fact]
    public async Task OrnnDiesWithTheEquipmentThatKeptHimAlive()
    {
        var state = Put(Position(Imp), "BREAK", "SFD·005/221", "P1", "HAND");
        var game = new Driver(state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            ["ORNN"] = state.CardObjects["ORNN"] with { Damage = 4 } } });
        await game.PlayQuoted("P1", new("BREAK", "SFD·005/221", ["GLASSES"]));
        Assert.Contains("ORNN", game.State.PlayerZones["P1"].Base);
        await game.Top();
        Assert.Contains("GLASSES", game.State.PlayerZones["P1"].Graveyard);
        Assert.Contains("ORNN", game.State.PlayerZones["P1"].Graveyard);
        Assert.Contains("HOST", game.State.PlayerZones["P1"].Base);
        await game.Replay();
    }
}
