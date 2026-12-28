using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

public sealed class TokenIdentityTests
{
    [Fact]
    public async Task RecastingMirrorImageAfterKaisaConquersKeepsTheEarlierImagesModifier()
    {
        const string mirror = "UNL-200/219";
        const string councilor = "UNL-001/219";
        const string reconsider = "OGN·104/298";
        var state = RadGearTestPosition.Create() with {
            PlayerScores = new Dictionary<string, int> { ["P1"] = 3, ["P2"] = 0 } };
        state = RadGearTestPosition.Put(state, "KAISA", "OGN·112/298", "P1", "BASE");
        state = RadGearTestPosition.Put(state, "COUNCILOR", councilor, "P2", "BASE");
        state = RadGearTestPosition.Put(state, "MIRROR", mirror, "P1", "HAND");
        state = RadGearTestPosition.Put(state, "RETURN1", reconsider, "P1", "HAND");
        state = RadGearTestPosition.Put(state, "RETURN2", reconsider, "P1", "HAND");
        var game = new Driver(state);
        var power = game.State.CardObjects["ALLY"].Power;
        var ability = Assert.Single(P4ActivatedAbilityCatalog.GetAll(), a => a.SourceCardNo == councilor);

        async Task<string> CopyCouncilor()
        {
            await game.Act("P1", new PlayCardCommand("MIRROR", mirror, ["COUNCILOR"]));
            await game.Top();
            if (game.State.PlayerZones["P1"].MainDeck.Contains("MIRROR"))
            {
                foreach (var view in new[] { game.SnapshotFor("P2"), ResolutionResult.BuildSpectatorSnapshot(game.State) })
                {
                    var skill = Assert.IsType<Dictionary<string, object?>>(Assert.Single(view.Stack));
                    Assert.Equal("HIDDEN", skill["sourceObjectId"]);
                    Assert.Equal(mirror, skill["cardNo"]);
                }
            }
            await game.Top();
            var image = Assert.Single(game.State.CardObjects.Values,
                c => c.TokenFactoryCardNo == P6TokenFactoryCatalog.ImageTokenCardNo);
            Assert.Equal(councilor, image.CardNo);
            return image.ObjectId;
        }

        var first = await CopyCouncilor();
        await game.Act("P1", new ActivateAbilityCommand(first, ability.AbilityId, ["ALLY"]));
        await game.Top();
        var modifier = Assert.Single(game.State.CardObjects["ALLY"].UntilEndOfTurnPowerModifiers);
        Assert.Null(modifier.CeasedSource);
        Assert.Equal(game.State.CardObjects[first].ObjectGeneration, modifier.TokenSourceGeneration);
        await game.Act("P1", new PlayCardCommand("RETURN1", reconsider, [first]));
        await game.Top();
        Assert.False(game.State.CardObjects.ContainsKey(first));
        Assert.Equal(power + 3, game.State.CardObjects["ALLY"].Power);
        var receipt = Assert.IsType<CeasedSelfAbilitySource>(
            Assert.Single(game.State.CardObjects["ALLY"].UntilEndOfTurnPowerModifiers).CeasedSource);
        Assert.Equal(first, receipt.Source.ObjectId);
        await game.ColdCheckpoint();

        await game.Act("P1", new MoveUnitCommand("KAISA", "BASE", "BATTLEFIELD:OTHER", []));
        await game.Act("P1", new PassFocusCommand());
        await game.Act("P2", new PassFocusCommand());
        Assert.Equal(4, game.State.PlayerScores["P1"]);
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["MIRROR"]));
        await game.Top();
        Assert.Contains("MIRROR", game.State.PendingEffectPlay!.Sources.Keys);
        var second = await CopyCouncilor();
        Assert.NotEqual(first, second);
        Assert.Contains("MIRROR", game.State.PlayerZones["P1"].MainDeck);
        Assert.DoesNotContain("MIRROR", second);
        Assert.Equal(state.TurnNumber, game.State.TurnNumber);
        await game.ColdCheckpoint();
        await game.Act("P1", new ActivateAbilityCommand(second, ability.AbilityId, ["ALLY"]));
        await game.Top();
        await game.Act("P1", new PlayCardCommand("RETURN2", reconsider, [second]));
        await game.Top();
        Assert.False(game.State.CardObjects.ContainsKey(second));
        var ally = game.State.CardObjects["ALLY"];
        Assert.Equal(power + 6, ally.Power);
        Assert.Collection(ally.UntilEndOfTurnPowerModifiers,
            old => Assert.Equal(receipt, old.CeasedSource),
            current => Assert.Equal(second, current.CeasedSource?.Source.ObjectId));
        await game.ColdCheckpoint();
        await game.Replay();
    }
}
