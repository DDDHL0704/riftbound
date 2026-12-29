using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;
using static Riftbound.ConformanceTests.RadGearTestPosition;

namespace Riftbound.ConformanceTests;

public sealed class TokenDepartureTimingTests
{
    private static async Task<(Driver Game, string Token)> Position(string face, bool endDamage = false, bool image = false)
    {
        var state = Put(Create(), "MODEL", face, "P1", "BATTLEFIELD", "BF");
        state = Put(state, "GLASSES", "VEN·137", "P1", "BASE");
        state = Put(state, "MAKE", image ? "UNL-081/219" : "VEN·051", "P1", "HAND");
        state = Put(state, "KOG", "OGN·190/298", "P2", "BASE");
        state = Put(state, "MIRROR", "UNL-200/219", "P1", "HAND");
        state = Put(state, "KILL", "SFD·163/221", "P1", "HAND");
        state = Put(state, "R1", "UNL-R03", "P1", "BASE");
        state = Put(state, "R2", "UNL-R03", "P1", "BASE");
        if (endDamage) state = Put(state, "STONE", "VEN·133", "P1", "BASE");
        for (var i = 0; i < 8; i++) state = Put(state, "DECK-" + i, "UNL-R03", "P1", "RUNE_DECK");
        var game = new Driver(state) { RecoverAfterEveryCommand = false };
        string token;
        if (image)
        {
            await game.Act("P1", new PlayCardCommand("MAKE", "UNL-081/219", [], Destination: "BATTLEFIELD:BF"));
            await game.Top();
            await game.Top();
            token = MaskedAttendantTests.Images(game.State).First().ObjectId;
        }
        else
        {
            await game.Act("P1", new PlayCardCommand("MAKE", "VEN·051", []));
            await game.Top();
            var choice = Assert.IsType<RuleChoiceContinuation>(game.State.PendingRuleChoice);
            await game.Act("P1", new PayCostCommand(choice.Request.Id, "RULE_REPLACEMENT", ["BATTLEFIELD:BF"]));
            token = Assert.Single(game.State.CardObjects.Values, c => c.TokenFactoryCardNo is not null).ObjectId;
        }
        await TokenDepartureTests.CopyWithGlasses(game, token, "MODEL");
        await game.ColdCheckpoint();
        return (game, token);
    }

    [Theory]
    [InlineData("end")]
    [InlineData("battle")]
    [InlineData("chain")]
    public async Task LastBreathsSurviveTheLossOfBothRobotAndImage(string cause)
    {
        var (game, robot) = await Position("OGN·216/298", cause == "end");
        await game.Act("P1", new PlayCardCommand("MIRROR", "UNL-200/219", ["KOG"]));
        await game.Top();
        await game.Top();
        var image = Assert.Single(game.State.CardObjects.Values,
            c => c.TokenFactoryCardNo == P6TokenFactoryCatalog.ImageTokenCardNo).ObjectId;
        await game.Act("P1", new MoveUnitCommand(image, "BASE", "BATTLEFIELD:BF", []));
        await HostileTakeoverDelayedControlTests.ToMain(game);
        if (cause == "battle")
        {
            await game.Act("P1", new EndTurnCommand());
            await game.Act("P2", new MoveUnitCommand("ENEMY", "BASE", "BATTLEFIELD:BF", []));
            for (var i = 0; i < 4 && game.State.FocusPlayerId is { } player; ++i)
                await game.Act(player, new PassFocusCommand());
            var battle = game.State.BattleState;
            await game.Act("P2", new DeclareBattleCommand("BF", battle.AttackerObjectIds, battle.DefenderObjectIds, ["COMBAT_ASSIGNMENT"]));
            for (var i = 0; i < 12 && game.State.CardObjects.ContainsKey(image); ++i)
            {
                var prompt = game.State.Seats.Keys.Select(game.PromptFor).Single(p => p.Actionable);
                await game.Act(prompt.PlayerId, prompt.Actions.Contains(CommandTypes.AssignCombatDamage)
                    ? new AssignCombatDamageCommand(battle.BattleId!, "BF", CombatTestDriver.Assignments(prompt))
                    : new PassPriorityCommand());
            }
        }
        else
        {
            if (cause == "end") await game.Act("P1", new EndTurnCommand());
            else await game.Act("P1", new PlayCardCommand("KILL", "SFD·163/221", [image, "ALLY"]));
            await game.Top();
        }
        Assert.False(game.State.CardObjects.ContainsKey(image));
        Assert.Equal(cause == "chain", game.State.CardObjects.ContainsKey(robot));
        await game.ColdCheckpoint();
        var sources = new List<string>();
        for (var i = 0; i < 8 && (game.State.TriggerQueue.Count > 0 || game.State.StackItems.Count > 0); ++i)
        {
            if (game.State.TriggerQueue.Count > 0)
                await game.Act("P1", new OrderTriggersCommand(OrderedTriggerIds: CoreRuleEngine.TriggerResolutionOrderIds(game.State)));
            else
            {
                sources.Add(game.State.StackItems[^1].SourceObjectId);
                await game.Top();
            }
            await game.ColdCheckpoint();
        }
        Assert.Contains(robot, sources);
        Assert.Contains(image, sources);
        Assert.False(game.State.CardObjects.ContainsKey(robot));
        Assert.Contains(game.Events(), e => e.Event.Kind == "RUNES_CALLED"
            && Equals(e.Event.Payload.GetValueOrDefault("sourceObjectId"), robot));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ATokenDestroyedInResponseStillResolvesItsHold(bool image)
    {
        var (game, token) = await Position("RAD·086/167", image: image);
        await game.Act("P1", new EndTurnCommand());
        await game.Act("P2", new EndTurnCommand());
        await game.Act("P1", new OrderTriggersCommand(OrderedTriggerIds: CoreRuleEngine.TriggerResolutionOrderIds(game.State)));
        if (image)
        {
            // The other Image and its original still have Ephemeral and die before scoring.
            await game.Top();
            await game.Top();
            await game.Act("P1", new OrderTriggersCommand(OrderedTriggerIds: CoreRuleEngine.TriggerResolutionOrderIds(game.State)));
        }
        Assert.Contains(game.State.StackItems, i => i.SourceObjectId == token && i.HeldContext is not null);
        await game.TapRunes("P1", ["R1", "R2"]);
        await game.Act("P1", new PlayCardCommand("KILL", "SFD·163/221", [token, "ALLY"]));
        await game.Top();
        Assert.False(game.State.CardObjects.ContainsKey(token));
        await game.ColdCheckpoint();
        await game.Top();
        await game.Top();
        Assert.Contains(game.Events(), e => e.Event.Kind == "RUNES_CALLED"
            && Equals(e.Event.Payload.GetValueOrDefault("sourceObjectId"), token));
        await game.ColdCheckpoint();
    }
}
