using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

public sealed class EnemyOccupiedBattlefieldTests
{
    private const string Spell = "RAD·007/167";
    private static MatchState Position()
        => RadGearTestPosition.Put(RadGearTestPosition.Create(), "CAST", Spell, "P1", "HAND");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WarRallyPromptRequiresReachableRedPowerAndAcceptsTapBeforeRecycle(bool tapBeforeRecycle)
    {
        var state = RadUnitEffectTestFixture.Place(Position(), "ENEMY", "P2", "BATTLEFIELD", "OTHER");
        state = state with
        {
            RunePools = new Dictionary<string, RunePool>(state.RunePools)
            {
                ["P1"] = new(tapBeforeRecycle ? 2 : 3, 0, new Dictionary<string, int> { [RuneTrait.Orange] = 7 })
            }
        };
        state = RadGearTestPosition.Put(state, "MANA", "RAD·R04", "P1", "BASE");
        var unavailable = new MatchSession(state, new CoreRuleEngine(), NoopMatchJournal.Instance);
        var command = new PlayCardCommand("CAST", Spell, ["OTHER"]);
        var unavailablePrompt = unavailable.PromptFor("P1");
        Assert.DoesNotContain(unavailablePrompt.Candidates!, candidate => candidate.Action == CommandTypes.PlayCard
            && candidate.Sources?.Any(source => source.Id == "CAST") == true);
        var unpaid = await unavailable.PreviewPlayCardAsync("P1",
            new("unpaid", unavailablePrompt.PromptId!, unavailablePrompt.SnapshotTick!.Value, command), default);
        Assert.False(unpaid.CanPay);
        Assert.Equal(1, unpaid.Cost!.MissingPower);

        state = RadGearTestPosition.Put(state, "RED", "RAD·R01", "P1", "BASE");
        var session = new MatchSession(state, new CoreRuleEngine(), NoopMatchJournal.Instance);
        var prompt = session.PromptFor("P1");
        var play = Assert.Single(prompt.Candidates!, candidate => candidate.Action == CommandTypes.PlayCard);
        Assert.Contains(play.Sources!, source => source.Id == "CAST");
        Assert.Contains(play.Targets!, target => target.Id == "OTHER");
        string[] submitted = ["TAP_RUNE:RED", "RECYCLE_RUNE:RED"];
        var quote = await session.PreviewPlayCardAsync("P1",
            new("payable", prompt.PromptId!, prompt.SnapshotTick!.Value,
                command with { OptionalCosts = tapBeforeRecycle ? submitted : ["RECYCLE_RUNE:RED"] }), default);
        Assert.True(quote.IsValid, quote.Message);
        Assert.True(quote.CanPay, quote.Message);
        Assert.Equal(prompt.PromptId, session.PromptFor("P1").PromptId);
        var result = await session.SubmitAsync("P1", "cast-war-rally", command with { OptionalCosts = submitted }, null, default);
        Assert.True(result.Accepted, result.ErrorMessage);
        Assert.Contains("RED", result.State.PlayerZones["P1"].RuneDeck);
    }

    [Theory]
    [InlineData("BF")] [InlineData("OTHER")]
    public async Task EnemyOccupationAllowsEitherPhysicalOwnersBattlefield(string field)
    {
        var s = RadUnitEffectTestFixture.Place(Position(), "ENEMY", "P2", "BATTLEFIELD", field);
        var command = new PlayCardCommand("CAST", Spell, [field]);
        var quote = new CoreRuleEngine().PreviewPlayCard(s, "P1", PlayCostPreviewTests.Request(s, command));
        Assert.True(quote.IsValid, quote.Message); Assert.True(quote.CanPay, quote.Message);
        var prompt = ResolutionResult.BuildPrompts(s)["P1"];
        var candidate = Assert.Single(prompt.Candidates!, c => c.Action == CommandTypes.PlayCard);
        Assert.Contains(candidate.Targets ?? [], target => target.Id == field);
        var game = new Driver(s); await game.Act("P1", command); await game.Top();
        var tokens = game.State.CardObjects.Values.Where(card => TokenObjectRules.IsToken(card)
            && card.Tags.Contains(CardObjectTags.UnitCard)).ToArray();
        Assert.Equal(3, tokens.Length);
        Assert.All(tokens, card => Assert.Equal(field, game.State.ObjectLocations[card.ObjectId].BattlefieldObjectId));
        await game.Replay();
    }

    [Theory]
    [InlineData("empty")] [InlineData("friendly")] [InlineData("unit")]
    public async Task EmptyFriendlyOccupiedAndOrdinaryUnitObjectsCannotSupplyTheBattlefieldTarget(string condition)
    {
        var s = Position();
        if (condition == "friendly") s = RadUnitEffectTestFixture.Place(s, "ALLY", "P1", "BATTLEFIELD", "OTHER");
        if (condition == "unit") s = RadUnitEffectTestFixture.Place(s, "ENEMY", "P2", "BATTLEFIELD", "OTHER");
        var command = new PlayCardCommand("CAST", Spell, [condition == "unit" ? "ENEMY" : "OTHER"]);
        Assert.False(new CoreRuleEngine().PreviewPlayCard(s, "P1", PlayCostPreviewTests.Request(s, command)).IsValid);
        await RadGearTestPosition.Reject(s, "P1", command);
    }
}
