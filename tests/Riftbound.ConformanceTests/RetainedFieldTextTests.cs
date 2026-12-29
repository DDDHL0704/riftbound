using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using static Riftbound.ConformanceTests.RadGearTestPosition;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

public sealed class RetainedFieldTextTests
{
    private static async Task<Driver> Changed(string no, bool detach)
    {
        var state = Put(Create(), "PROVIDER", no, "P1", "BASE");
        state = Put(Put(state, "SONG", "SFD·059/221", "P1", "BASE"), "GLASSES", "VEN·137", "P1", "BASE");
        state = Put(Put(state, "DETACH", "SFD·135/221", "P1", "HAND"), "RETURN", "OGN·104/298", "P1", "HAND");
        state = Put(Put(state, "SOLDIER", "SFD·031/221", "P1", "HAND"), "UNIT", "OGN·219/298", "P1", "HAND");
        if (no == "RAD·040/167")
            state = Put(Put(state, "LEGEND", "OGN·255/298", "P1", "LEGEND"), "HEIMER", "OGN·111/298", "P1", "BASE");
        var game = new Driver(state);
        await game.Act("P1", new AssembleEquipmentCommand("SONG", "PROVIDER", ["ASSEMBLE_GREEN"]));
        await game.Top();
        await game.Act("P1", new AssembleEquipmentCommand("GLASSES", "PROVIDER", ["ASSEMBLE_YELLOW"]));
        await game.Top();
        await game.Act("P1", new PayCostCommand(game.State.PendingRuleChoice!.Request.Id, "RULE_REPLACEMENT", ["COPY:ALLY"]));
        Assert.Equal("OGN·219/298", game.State.CardObjects["PROVIDER"].CardNo);
        Assert.Equal(no, game.State.CardObjects["SONG"].AttachedRuleText!.CardNo);
        if (detach)
        {
            await game.Act("P1", new PlayCardCommand("DETACH", "SFD·135/221", ["SONG"]));
            await game.Top();
            Assert.Contains("SONG", game.State.PlayerZones["P1"].Hand);
        }
        return game;
    }

    [Theory]
    [InlineData("OGN·011/298", true)]
    [InlineData("OGN·011/298", false)]
    [InlineData("RAD·019/167", true)]
    [InlineData("RAD·019/167", false)]
    public async Task EntryAndTheNextWakeStepReadTheTextStillOnTheField(string no, bool detach)
    {
        var game = await Changed(no, detach);
        await game.Act("P1", new PlayCardCommand("UNIT", "OGN·219/298", [], Destination: "BASE"));
        await game.Top();
        Assert.Equal(detach, game.State.CardObjects["UNIT"].IsExhausted);
        if (no == "OGN·011/298" && !detach)
        {
            var played = Assert.Single(game.Events(), e => e.Event.Kind == "UNIT_PLAYED_TO_BASE");
            Assert.Equal(no, played.Event.Payload["entryStaticAbilitySourceCardNo"]);
            Assert.Equal("PROVIDER", played.Event.Payload["entryStaticAbilitySourceObjectId"]);
        }
        await game.Act("P1", new MoveUnitCommand("ALLY", "BASE", "BATTLEFIELD:BF", []));
        for (var passes = 0; game.State.FocusPlayerId is { } focus; passes++)
        {
            Assert.True(passes < 4);
            await game.Act(focus, new PassFocusCommand());
        }
        Assert.True(game.State.CardObjects["ALLY"].IsExhausted);
        await game.Act("P1", new EndTurnCommand());
        await game.Act("P2", new EndTurnCommand());
        Assert.Equal(no == "RAD·019/167" && !detach, game.State.CardObjects["ALLY"].IsExhausted);
        await game.Replay();
    }

    [Theory]
    [InlineData("SFD·171/221", true)]
    [InlineData("SFD·171/221", false)]
    [InlineData("SFD·029/221", true)]
    [InlineData("SFD·029/221", false)]
    public async Task ATokenCanEnterReadyOrBuyHasteOnlyWhileTheGrantRemains(string no, bool detach)
    {
        var game = await Changed(no, detach);
        await game.Act("P1", new PlayCardCommand("SOLDIER", "SFD·031/221", []));
        var pool = game.State.RunePools["P1"];
        await game.Top();
        if (no == "SFD·029/221" && !detach)
        {
            var request = game.State.PendingRuleChoice!.Request;
            Assert.Equal("TOKEN_HASTE_PAYMENT", request.Kind);
            await game.Act("P1", new PayCostCommand(request.Id, "RULE_REPLACEMENT", ["PAY:ANY"]));
            Assert.Equal(pool.Mana - 1, game.State.RunePools["P1"].Mana);
            Assert.Equal(pool.TotalPower - 1, game.State.RunePools["P1"].TotalPower);
        }
        await game.PlaceTokensInBase();
        var token = Assert.Single(game.State.CardObjects.Values, c => c.Tags.Contains(CardObjectTags.SandSoldier));
        Assert.Equal(detach, token.IsExhausted);
        if (no == "SFD·171/221" && !detach)
            Assert.Equal(no, Assert.Single(game.Events(), e => e.Event.Kind == "UNIT_TOKEN_CREATED")
                .Event.Payload["entryStaticAbilitySourceCardNo"]);
        await game.Replay();
    }

    [Fact]
    public async Task RemovingTheTextBeforeActivationLeavesNoLegendGrant()
    {
        var game = await Changed("RAD·040/167", true);
        Assert.DoesNotContain(game.PromptFor("P1").Candidates!, c => c.Enabled && c.Action == CommandTypes.ActivateAbility
            && c.Sources?.Any(s => s.Id == "LEGEND") == true);
        await Reject(game.State, "P1", new ActivateAbilityCommand("LEGEND",
            P4ActivatedAbilityCatalog.SoulOfInspirationAbilityId, ["ALLY"]));
        await game.Replay();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AGrantedLegendSkillKeepsTheOriginalTextAfterTheProviderReturns(bool borrow)
    {
        var game = await Changed("RAD·040/167", false);
        var source = borrow ? "HEIMER" : "LEGEND";
        var id = borrow ? VenBorrowedDependentAbilityFaqTests.TemplateId(game.State, "战力", source) : P4ActivatedAbilityCatalog.SoulOfInspirationAbilityId;
        Assert.Contains(game.PromptFor("P1").Candidates!, c => c.Action == CommandTypes.ActivateAbility
            && c.Sources?.Any(s => s.Id == source) == true);
        var power = CoreRuleEngine.ResolveCurrentFieldUnitPower(game.State, game.State.CardObjects["ALLY"]);
        await game.Act("P1", new ActivateAbilityCommand(source, id, ["ALLY"]));
        var skill = Assert.Single(game.State.StackItems);
        var origin = borrow ? skill.BorrowedExhaust!.GrantOrigin : skill.TargetedPowerAbility!.Grant!.Origin;
        Assert.Equal("SONG", origin!.Equipment.ObjectId);
        if (game.State.PriorityPlayerId == "P2") await game.Act("P2", new PassPriorityCommand());
        await game.Act("P1", new PlayCardCommand("RETURN", "OGN·104/298", ["PROVIDER"]));
        await game.Top();
        Assert.Contains("PROVIDER", game.State.PlayerZones["P1"].Hand);
        await game.Top();
        Assert.Equal(power + 3, CoreRuleEngine.ResolveCurrentFieldUnitPower(game.State, game.State.CardObjects["ALLY"]));
        await game.Replay();
    }
}
