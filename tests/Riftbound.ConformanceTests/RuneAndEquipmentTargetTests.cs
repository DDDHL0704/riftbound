using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using static Riftbound.ConformanceTests.RadGearTestPosition;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

public sealed class RuneAndEquipmentTargetTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UnrestrictedReadyChoosesRunesOnEitherSide(bool aphelios)
    {
        var state = Put(Put(Create(), "MINE", "SFD·R02", "P1", "BASE"), "THEIRS", "SFD·R06", "P2", "BASE");
        state = Put(state, "SMOKE", "OGN·093/298", "P1", "HAND");
        state = aphelios
            ? Put(Put(state, "SOURCE", "SFD·049/221", "P1", "BASE"), "SONG", "SFD·059/221", "P1", "BASE")
            : Put(state, "SOURCE", "OGS·017/024", "P1", "LEGEND");
        var game = new Driver(state);
        await game.TapRunes("P1", ["MINE"]);
        await game.Act("P1", new PlayCardCommand("SMOKE", "OGN·093/298", ["ALLY"]));
        if (game.State.PriorityPlayerId != "P2") await game.Act("P1", new PassPriorityCommand());
        await game.TapRunes("P2", ["THEIRS"]);
        await game.Top();
        if (aphelios)
        {
            await game.Act("P1", new AssembleEquipmentCommand("SONG", "SOURCE", ["ASSEMBLE_GREEN"]));
            await game.Top();
            await Choose("READY_RUNES");
            Assert.Contains(game.Events(), e => e.Event.Kind == "TRIGGER_MODE_CONFIRMED"
                && Equals(e.Event.Payload.GetValueOrDefault("mode"), "READY_RUNES"));
        }
        else await game.Act("P1", new EndTurnCommand());
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Contains("THEIRS", choice.LegalObjectIds);
        await Choose("MINE", "THEIRS");
        Assert.True(game.State.CardObjects["THEIRS"].IsExhausted);
        await game.Top();
        Assert.False(game.State.CardObjects["MINE"].IsExhausted);
        Assert.False(game.State.CardObjects["THEIRS"].IsExhausted);
        Assert.Contains(game.Events(), e => e.Event.Kind == "RUNE_READIED"
            && Equals(e.Event.Payload.GetValueOrDefault("sourceObjectId"), "SOURCE")
            && (Equals(e.Event.Payload.GetValueOrDefault("targetObjectId"), "THEIRS")
                || e.Event.Payload.GetValueOrDefault("objectIds") is string[] ids && ids.Contains("THEIRS")));

        async Task Choose(params string[] ids)
        {
            var pending = game.State.PendingCardChoice!;
            await game.Act("P1", new ChooseCardsCommand(pending.ChoiceId, pending.ChoiceWindow, ids));
        }
    }

    [Fact]
    public async Task AReplayedMaduliIsNotMovedByTheOldAbility()
    {
        var state = Put(Put(Create(), "MADULI", "UNL-144/219", "P1", "BASE"),
            "GUARD", "OGN·219/298", "P2", "BATTLEFIELD", "OTHER");
        state = Put(state, "HUNT", "UNL-184/219", "P1", "HAND");
        var game = new Driver(state);
        await game.Act("P1", new ActivateAbilityCommand("MADULI", P4ActivatedAbilityCatalog.GatekeeperMaduliMoveAbilityId, ["OTHER"]));
        await game.Act("P1", new PlayCardCommand("HUNT", "UNL-184/219", ["MADULI"]));
        await game.Top();
        await game.Act("P1", new PlayCardCommand("MADULI", "UNL-144/219", [], Destination: "BATTLEFIELD:BF"));
        await DuelBecomesBattleTests.Until(game, () => game.State.StackItems.Count == 1);
        Assert.True(game.State.CardObjects["MADULI"].ObjectGeneration > 0);
        await game.Top();
        Assert.Equal("BF", game.State.ObjectLocations["MADULI"].BattlefieldObjectId);
    }

    [Fact]
    public async Task TheCostUnitCanWearTheBladeIfItsDestructionIsReplaced()
    {
        var state = Put(Put(Create(), "BLADE", "SFD·178/221", "P1", "BASE"), "GLASS", "OGN·077/298", "P1", "BASE");
        var game = new Driver(state);
        Assert.Contains(game.PromptFor("P1").Candidates!, c => c.Enabled && c.Action == CommandTypes.AssembleEquipment);
        await game.Act("P1", new AssembleEquipmentCommand("BLADE", "ALLY", ["ASSEMBLE_YELLOW", "DESTROY_FRIENDLY_UNIT:ALLY"]));
        Assert.Contains("GLASS", game.State.PlayerZones["P1"].Graveyard);
        Assert.True(game.State.CardObjects["ALLY"].IsExhausted);
        await game.Top();
        Assert.Equal("ALLY", game.State.CardObjects["BLADE"].AttachedToObjectId);
    }
}
