using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;
using static Riftbound.ConformanceTests.RadGearTestPosition;

namespace Riftbound.ConformanceTests;

public sealed class AnimatedEquipmentResponseTests
{
    internal static async Task<Driver> Position(string equipment, string? field = null, bool extraGlasses = false, MatchState? initial = null)
    {
        var state = initial ?? await OriannaBoundLegendIntegrationTests.Initial("UNL-183/219");
        state = Put(state, "LEGEND", "RAD·145/167", "P1", "LEGEND");
        state = Put(state, "GLASSES", "VEN·137", "P1", "BASE");
        state = Put(state, "YELLOW", "UNL-R06", "P1", "BASE");
        state = Put(state, "FOE", "OGN·219/298", "P2", "BATTLEFIELD", "OTHER");
        if (extraGlasses) state = Put(state, "OTHER-GLASSES", "VEN·137", "P1", "BASE");
        if (field is not null)
        {
            state = Put(state, "BF", field, "P1", "BATTLEFIELD", "BF");
            state = Put(state, "EXTRA1", "UNL-R03", "P1", "BASE");
            state = Put(state, "EXTRA2", "UNL-R03", "P1", "BASE");
        }
        state = Put(state, "REATTACH", "SFD·011/221", "P1", "HAND");
        if (equipment == "BOOK") state = Put(state, "BOOK", "VEN·054", "P1", "BASE");
        if (equipment is "EQUATION" or "BOOK") state = Put(state, "PROGRESS", "SFD·075/221", "P1", "BASE");
        if (equipment == "HEART")
        {
            state = Put(state, "HEART", "SFD·052/221", "P1", "BASE");
            state = Put(state, "AHRI", "RAD·038/167", "P1", "BASE");
            state = Put(state, "SONG", "SFD·059/221", "P1", "BASE");
            state = Put(state, "GREEN", "UNL-R02", "P1", "BASE");
            state = Put(state, "YELLOW2", "UNL-R06", "P1", "BASE");
            state = Put(state, "SALVAGE", "OGN·224/298", "P1", "HAND");
        }
        else
        {
            state = Put(state, "GYRO", "RAD·022/167", "P1", "BASE");
            state = Put(state, "ROBOT", "VEN·051", "P1", "HAND");
            state = Put(state, "ATTACH", "SFD·011/221", "P1", "HAND");
            state = Put(state, "STORM", "OGN·133/298", "P1", "HAND");
            state = Put(state, "EQUATION", "VEN·062", "P1", "BASE");
        }
        var game = new Driver(state) { RecoverAfterEveryCommand = false };
        if (equipment == "GOLD")
        {
            await game.Act("P1", new ActivateAbilityCommand("GYRO", "RAD_022_EXHAUST_CREATE_GOLD", []));
            await game.Top();
            equipment = Assert.Single(game.State.CardObjects.Values, c => c.TokenFactoryCardNo is not null).ObjectId;
        }
        if (equipment != "HEART")
        {
            await game.Act("P1", new PlayCardCommand("ROBOT", "VEN·051", []));
            await game.Top();
            await game.PlaceTokensInBase();
        }
        await game.Act("P1", new EndTurnCommand());
        await game.Act("P2", new EndTurnCommand());
        await OriannaBoundLegendIntegrationTests.Confirm(game, equipment);
        await game.Top();
        await game.Act("P1", new RecycleRuneCommand("YELLOW"));
        return game;
    }

    [Fact]
    public async Task AnAnimatedHeartCanDisarmAfterTheGlassesLeave()
    {
        var game = await Position("HEART");
        await TokenDepartureTests.CopyWithGlasses(game, "HEART", "AHRI");
        await game.Act("P1", new RecycleRuneCommand("GREEN"));
        await game.Act("P1", new AssembleEquipmentCommand("SONG", "HEART", ["ASSEMBLE_GREEN"]));
        await game.Top();
        await game.Act("P1", new RecycleRuneCommand("YELLOW2"));
        await game.Act("P1", new PlayCardCommand("SALVAGE", "OGN·224/298", ["GLASSES"]));
        await game.Top();
        Assert.Equal("SFD·052/221", game.State.CardObjects["HEART"].CardNo);
        await game.Act("P1", new MoveUnitCommand("HEART", "BASE", "BATTLEFIELD:OTHER", []));
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Contains("FOE", choice.LegalObjectIds);
        await game.ColdCheckpoint();
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["FOE"]));
        await game.ColdCheckpoint();
        var power = game.State.CardObjects["FOE"].Power;
        await game.Top();
        Assert.Equal(power - 1, game.State.CardObjects["FOE"].Power);
        await game.ColdCheckpoint();
    }

    [Theory]
    [InlineData("GOLD", true, false)]
    [InlineData("GOLD", true, true)]
    [InlineData("GOLD", false, false)]
    [InlineData("GEAR", false, false)]
    public async Task AResponseChangesTheRobotsTypeWithoutChangingItsIdentity(string equipment, bool attack, bool damaged)
    {
        var game = await Position(equipment);
        var animated = Assert.Single(game.State.CardObjects.Values, c => c.LegendEquipmentUnit is not null).ObjectId;
        var robot = Assert.Single(game.State.CardObjects.Values, c => c.TokenFactoryCardNo is not null && c.ObjectId != animated);
        var id = robot.ObjectId;
        if (attack)
        {
            await game.Act("P1", new MoveUnitCommand(id, "BASE", "BATTLEFIELD:OTHER", []));
            Assert.Contains(id, game.State.BattleState.AttackerObjectIds);
            if (damaged)
            {
                await game.Act("P1", new PlayCardCommand("STORM", "OGN·133/298", []));
                await game.Top();
                Assert.Equal(2, game.State.CardObjects[id].Damage); // Void Gate adds one.
                if (game.State.FocusPlayerId == "P2") await game.Act("P2", new PassFocusCommand());
            }
        }
        else
        {
            await TokenDepartureTests.CopyWithGlasses(game, id, animated);
            Assert.Contains(CardObjectTags.EquipmentCard, game.State.CardObjects[id].Tags);
            await game.Act("P1", new ActivateAbilityCommand("EQUATION", "HEXTECH_EQUATION_EMPOWER_EQUIPMENT", [id]));
        }
        await game.ColdCheckpoint();
        await game.Act("P1", new PlayCardCommand("ATTACH", "SFD·011/221", [attack ? id : "ALLY", "GLASSES"]));
        await game.Top();
        var choice = Assert.IsType<RuleChoiceContinuation>(game.State.PendingRuleChoice);
        await game.Act("P1", new PayCostCommand(choice.Request.Id, "RULE_REPLACEMENT", ["COPY:" + animated]));
        var changed = game.State.CardObjects[id];
        Assert.Equal(robot.ObjectGeneration, changed.ObjectGeneration);
        Assert.Equal(attack, changed.Tags.Contains(CardObjectTags.EquipmentCard));
        Assert.NotEqual(attack, changed.Tags.Contains(CardObjectTags.UnitCard));
        await game.ColdCheckpoint();
        if (attack)
        {
            Assert.False(changed.IsAttacking);
            Assert.DoesNotContain(id, game.State.BattleState.AttackerObjectIds);
            await HostileTakeoverDelayedControlTests.ToMain(game);
            Assert.False(game.State.BattleState.IsActive);
            Assert.DoesNotContain(game.Events(), entry => entry.Event.Kind == "DAMAGE_APPLIED"
                && entry.Event.Payload.ContainsKey("combatRole"));
        }
        else
        {
            await game.Top();
            Assert.False(game.State.CardObjects[id].IsEmpowered);
        }
        await game.ColdCheckpoint();
    }
}
