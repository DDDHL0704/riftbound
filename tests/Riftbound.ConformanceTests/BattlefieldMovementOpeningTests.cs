using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class BattlefieldMovementOpeningTests
{
    [Fact]
    public async Task WindHillGrantsRoamAndTrifarianPowerFollowsTheCurrentLocation()
    {
        const string hillCard = "OGN·297/298";
        const string barracksCard = "OGN·294/298";
        var game = await BattlefieldOpening.Start("hill-to-barracks", barracksCard, hillCard);
        var hill = game.Battlefield("P2", hillCard);
        var barracks = game.Battlefield("P1", barracksCard);
        var unit = await game.PlayUnitToBase();
        Assert.DoesNotContain(game.State.ContinuousEffects, e => e.TargetObjectId == unit && e.SourceObjectId == barracks);
        await game.Round();
        await game.MoveToUncontrolledBattlefield(unit, hill);
        await game.Round();

        var crossing = Assert.IsType<MoveUnitCommand>(MoveFromPrompt(game, unit, $"BATTLEFIELD:{barracks}"));
        Assert.Equal($"BATTLEFIELD:{hill}", crossing.Origin);
        Assert.Contains("ROAM", crossing.OptionalCosts!);
        await game.Act("P1", crossing);
        while (game.State.FocusPlayerId is { } actor)
            await game.Act(actor, new PassFocusCommand());

        Assert.Equal(barracks, game.State.ObjectLocations[unit].BattlefieldObjectId);
        var boost = Assert.Single(game.State.ContinuousEffects, e => e.TargetObjectId == unit && e.SourceObjectId == barracks);
        Assert.Equal(1, boost.PowerDelta);
        Assert.DoesNotContain(game.State.ContinuousEffects, e => e.TargetObjectId == unit && e.SourceObjectId == hill);
        await game.Round();
        Assert.Null(MoveFromPrompt(game, unit, $"BATTLEFIELD:{hill}"));
        await game.Act("P1", Assert.IsType<MoveUnitCommand>(MoveFromPrompt(game, unit, "BASE")));
        Assert.DoesNotContain(game.State.ContinuousEffects, e => e.TargetObjectId == unit && e.SourceObjectId == barracks);
        await game.ReplayWithColdRestarts();
    }

    [Theory]
    [InlineData("OGN·295/298", false)]
    [InlineData("OGN·277/298", true)]
    public async Task LeavingABattlefieldUsesTheActualOrigin(string cardNo, bool canReturn)
    {
        var game = await BattlefieldOpening.Start($"leave-{cardNo}", "OGN·294/298", cardNo);
        var field = game.Battlefield("P2", cardNo);
        var unit = await game.PlayUnitToBase();
        await game.Round();
        await game.MoveToUncontrolledBattlefield(unit, field);
        var before = game.State.CardObjects[unit].Power;
        Assert.DoesNotContain(game.LatestEvents, e => e.Kind == "POWER_MODIFIED_UNTIL_END_OF_TURN");
        await game.Round();

        var returnMove = MoveFromPrompt(game, unit, "BASE");
        Assert.Equal(canReturn, returnMove is not null);
        if (canReturn)
        {
            await game.Act("P1", returnMove!);
            Assert.Equal(before, game.State.CardObjects[unit].Power);
            Assert.Single(game.State.StackItems, item => item.SourceObjectId == field);
            await game.PassResponses();
            Assert.Contains(unit, game.State.PlayerZones["P1"].Base);
            Assert.Equal(before + 1, game.State.CardObjects[unit].Power);
            Assert.Contains(game.LatestEvents, e => e.Kind == "POWER_MODIFIED_UNTIL_END_OF_TURN"
                && Equals(e.Payload.GetValueOrDefault("sourceObjectId"), field)
                && Equals(e.Payload.GetValueOrDefault("targetObjectId"), unit));
            await game.Act("P1", new EndTurnCommand());
            Assert.Equal(before, game.State.CardObjects[unit].Power);
        }
        else
        {
            Assert.Equal(field, game.State.ObjectLocations[unit].BattlefieldObjectId);
        }
        await game.ReplayWithColdRestarts();
    }

    [Fact]
    public async Task FallingRocksAllowsMovementAndRejectsAQuoteForPlayingThere()
    {
        const string rocksCard = "SFD·216/221";
        var game = await BattlefieldOpening.Start("falling-rocks-opening", "OGN·294/298", rocksCard);
        var rocks = game.Battlefield("P2", rocksCard);
        var unit = await game.PlayUnitToBase();
        await game.Round();
        await game.MoveToUncontrolledBattlefield(unit, rocks);
        Assert.Equal("P1", game.State.BattlefieldStates[rocks].ControllerId);

        var handUnit = game.State.PlayerZones["P1"].Hand.Select(id => game.State.CardObjects[id])
            .First(card => card.Tags.Contains(CardObjectTags.UnitCard));
        var play = new PlayCardCommand(handUnit.ObjectId, handUnit.CardNo!, [], Destination: "BASE");
        Assert.True((await game.Quote("P1", play)).IsValid);
        Assert.False((await game.Quote("P1", play with { Destination = $"BATTLEFIELD:{rocks}" })).IsValid);
        await game.PlayUnitToBase();
        await game.ReplayWithColdRestarts();
    }

    [Fact]
    public async Task MutationGardenGrantsExperienceOnlyToItsOccupants()
    {
        const string gardenCard = "UNL-213/219";
        const string ability = "BORROWED:BATTLEFIELD_UNIT_EXHAUST_GAIN_EXPERIENCE";
        var game = await BattlefieldOpening.Start("mutation-garden-opening", "OGN·294/298", gardenCard);
        var garden = game.Battlefield("P2", gardenCard);
        var unit = await game.PlayUnitToBase();
        await game.Round();
        Assert.DoesNotContain(ability, JsonSerializer.Serialize(game.PromptFor("P1")), StringComparison.Ordinal);
        await game.MoveToUncontrolledBattlefield(unit, garden);
        await game.Round();

        var options = Assert.Single(game.PromptFor("P1").Candidates!, c =>
            c.Action == CommandTypes.ActivateAbility && c.Enabled);
        var requirements = JsonSerializer.SerializeToElement(options.Metadata).GetProperty("sourceRequirements");
        Assert.Contains(requirements.EnumerateArray(), requirement =>
            requirement.GetProperty("sourceObjectId").GetString() == unit &&
            requirement.GetProperty("abilityId").GetString() == ability);
        var experience = game.State.PlayerExperience.GetValueOrDefault("P1");
        await game.Act("P1", new ActivateAbilityCommand(unit, ability, []));
        await game.PassResponses();
        Assert.True(game.State.CardObjects[unit].IsExhausted);
        Assert.Equal(experience + 1, game.State.PlayerExperience["P1"]);
        await game.Round();
        await game.Act("P1", Assert.IsType<MoveUnitCommand>(MoveFromPrompt(game, unit, "BASE")));
        await game.Round();
        Assert.DoesNotContain(ability, JsonSerializer.Serialize(game.PromptFor("P1")), StringComparison.Ordinal);
        await game.ReplayWithColdRestarts();
    }

    private static MoveUnitCommand? MoveFromPrompt(BattlefieldOpening game, string unit, string destination)
    {
        foreach (var candidate in game.PromptFor("P1").Candidates ?? [])
        {
            if (candidate.Action != CommandTypes.MoveUnit || !candidate.Enabled)
                continue;

            var metadata = JsonSerializer.SerializeToElement(candidate.Metadata, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            foreach (var requirement in metadata.GetProperty("sourceRequirements").EnumerateArray())
            {
                if (requirement.GetProperty("sourceObjectId").GetString() != unit ||
                    !requirement.GetProperty("destinationChoices").EnumerateArray().Any(choice => choice.GetProperty("id").GetString() == destination))
                    continue;

                var origin = Assert.IsType<string>(requirement.GetProperty("origin").GetString());
                var costs = requirement.GetProperty("requiredOptionalCosts").Deserialize<string[]>();
                return new MoveUnitCommand(unit, origin, destination, costs);
            }
        }
        return null;
    }
}
