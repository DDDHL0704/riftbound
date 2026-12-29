using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

public sealed class RadElnukHerdFaqTests
{
    private const string Herd = "RAD·081/167";
    private const string Fissure = "VEN·066";

    [Theory]
    [InlineData("HOST", "SHADOW-INSIDE")]
    [InlineData("SHADOW", "SHADOW")]
    public async Task AReplayedHerdIsNotRecycledByItsOlderStandbySkill(string oldTarget, string newTarget)
    {
        var initial = StandbySourceRulesTests.Position(Herd);
        initial = AttackDamageDistributionTests.Spell(initial, "FISSURE", Fissure, "P1");
        initial = AttackDamageDistributionTests.Spell(initial, "REPLY", "OGN·048/298", "P2");
        initial = initial with { CardObjects = new Dictionary<string, CardObjectState>(initial.CardObjects) {
            ["F"] = OfficialGarenConquestBattlefieldCountTests.Printed("F", "OGN·278/298", "P1") with { ControllerId = "P1" },
            ["SHADOW"] = OfficialGarenConquestBattlefieldCountTests.Printed("SHADOW", Herd, "P1"),
            ["HOST"] = OfficialGarenConquestBattlefieldCountTests.Printed("HOST", initial.CardObjects["HOST"].CardNo!, "P1") } };
        var game = new Driver(initial) { RecoverAfterEveryCommand = false };
        await game.Act("P1", new HideCardCommand("SHADOW", Herd, "BATTLEFIELD:F", ["STANDBY_A"]));
        await game.Act("P1", new HideCardCommand("FISSURE", Fissure, "BATTLEFIELD:F", ["STANDBY_A"]));
        Assert.All(new[] { "SHADOW", "FISSURE" }, id => Assert.True(game.State.CardObjects[id].IsFaceDown));
        await game.ColdCheckpoint();
        await game.Act("P1", new EndTurnCommand());
        await game.TapRunes("P2", ["SHADOW-P2-RUNE-1", "SHADOW-P2-RUNE-2"]);
        await game.Act("P2", new PlayCardCommand("REPLY", "OGN·048/298", []));
        await game.Act("P2", new PassPriorityCommand());

        await game.Act("P1", new PlayCardCommand("SHADOW", Herd, []));
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        await Reject(game.State, "P2", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["HOST"]));
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, [oldTarget]));
        var oldSkill = Assert.Single(game.State.StackItems, item => item.SourceObjectId == "SHADOW");
        Assert.NotNull(oldSkill.PlayedFromStandby);
        var oldGeneration = game.State.CardObjects["SHADOW"].ObjectGeneration;
        var hostPower = game.State.CardObjects["HOST"].Power;
        await game.ColdCheckpoint();

        await game.Act("P1", new PlayCardCommand("FISSURE", Fissure, ["SHADOW"]));
        Assert.NotNull(Assert.Single(game.State.StackItems, item => item.SourceObjectId == "FISSURE").PlayedFromStandby);
        await game.Top();
        Assert.Equal("STACK", game.State.ObjectLocations["SHADOW"].Zone);
        Assert.Equal("BANISHED", Assert.Single(game.State.PendingEffectPlay!.Parent.DeckPlaySequence!.Queue,
                q => q.Card.ObjectId == "SHADOW").OriginZone);
        Assert.Equal(oldGeneration + 2, game.State.CardObjects["SHADOW"].ObjectGeneration);
        Assert.NotNull(game.State.PendingEffectPlay);
        await game.ColdCheckpoint();
        var replay = new PlayCardCommand("SHADOW", Herd, [], Destination: "BATTLEFIELD:F");
        await Reject(game.State, "P2", replay);
        await Reject(game.State, "P1", replay with { Destination = "BASE" });
        await game.Act("P1", replay);
        Assert.Equal(oldGeneration + 3, game.State.CardObjects["SHADOW"].ObjectGeneration);
        choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        var targetPower = game.State.CardObjects[newTarget].Power;
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, [newTarget]));
        var newSkill = Assert.Single(game.State.StackItems, item => item.SourceObjectId == "SHADOW"
            && item.StackItemId != oldSkill.StackItemId);
        Assert.Null(newSkill.PlayedFromStandby);
        Assert.Contains(game.State.StackItems, item => item.StackItemId == oldSkill.StackItemId);
        await game.ColdCheckpoint();

        await game.Top();
        Assert.Equal(targetPower + 3, game.State.CardObjects[newTarget].Power);
        Assert.Equal(oldSkill.StackItemId, game.State.StackItems[^1].StackItemId);
        await game.Top();
        Assert.Equal(targetPower + 3, game.State.CardObjects[newTarget].Power);
        // DOC-17: the older skill does nothing for the unit it chose either. The herd that chose it
        // has left the field, so that target is illegal (CN 811.1.d.3.a).
        Assert.Equal(hostPower, game.State.CardObjects["HOST"].Power);
        Assert.Equal(oldGeneration + 3, game.State.CardObjects["SHADOW"].ObjectGeneration);
        Assert.Equal("BATTLEFIELD", game.State.ObjectLocations["SHADOW"].Zone);
        Assert.Equal("F", game.State.ObjectLocations["SHADOW"].BattlefieldObjectId);
        Assert.Contains("SHADOW", game.State.PlayerZones["P1"].Battlefields);
        Assert.DoesNotContain("SHADOW", game.State.PlayerZones["P1"].MainDeck);
        Assert.DoesNotContain(game.Events(), entry => entry.Event.Kind == "CARDS_RECYCLED"
            && Equals(entry.Event.Payload.GetValueOrDefault("sourceObjectId"), "SHADOW"));
        await game.ColdCheckpoint();
        await game.Top();
        Assert.Empty(game.State.StackItems);
        Assert.Contains("SHADOW", game.State.PlayerZones["P1"].Battlefields);
        await game.ColdCheckpoint();
    }

    private static async Task Reject(MatchState state, string player, GameCommand command)
    {
        var before = MatchStateHasher.Hash(state);
        var result = await new CoreRuleEngine().ResolveAsync(state,
            new("invalid-herd-faq", player, command.CmdType), command, default);
        Assert.False(result.Accepted);
        Assert.Empty(result.Events);
        Assert.Equal(before, MatchStateHasher.Hash(result.State));
    }
}
