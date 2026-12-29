using System.Text.Json;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

public sealed class LegacyWandererSigilTests
{
    private const string No = P4ActivatedAbilityCatalog.WandererSigilCardNo;
    private const string Ability = P4ActivatedAbilityCatalog.WandererSigilAbilityId;

    private static async Task<OfficialCard> Print()
    {
        var catalog = await OfficialCardCatalogLoader.LoadFromFileAsync(
            Path.Combine(AppContext.BaseDirectory, "Fixtures", "lgc.json"));
        return Assert.Single(catalog.Cards, card => card.CardNo == No);
    }

    private static PreviewCardScope Open(OfficialCard print) => new(print,
        new(No, print.CardName, print.Energy!.Value, "PLAY_WANDERER_SIGIL", 0, 0, PlaysSourceToBaseAsEquipment: true));

    [Fact]
    public async Task PayOneManaAndOnePowerThenTapForOneUnrestrictedPowerWithoutPassing()
    {
        var print = await Print();
        Assert.Equal("漫游者之印", print.CardName);
        Assert.Equal("{{反应}}{{横置}}：{{获得}}{{A}}。（获得资源的技能无法被反应。）", print.CardEffect);
        Assert.False(P4ActivatedAbilityCatalog.TryGetByAbilityId(Ability, out _));
        var initial = VenUnitEntryBasicTests.Position("OGN·219/298");
        using (Open(print))
        {
            Assert.DoesNotContain(P4ActivatedAbilityCatalog.GetAll(), a => a.AbilityId == Ability);
            var game = new Driver(initial with {
                CardObjects = new Dictionary<string, CardObjectState>(initial.CardObjects) {
                    ["UNIT"] = PrintedCardFactory.Create("UNIT", "P1", print) },
                RunePools = new Dictionary<string, RunePool>(initial.RunePools) { ["P1"] = new(1, 1) } });
            await game.PlayQuoted("P1", new PlayCardCommand("UNIT", No, []));
            Assert.Equal(0, game.State.RunePools["P1"].Mana);
            Assert.Equal(0, game.State.RunePools["P1"].TotalPower);
            var candidate = Assert.Single(game.PromptFor("P1").Candidates!, c => c.Action == CommandTypes.ActivateAbility);
            var rows = JsonSerializer.SerializeToElement(candidate.Metadata!["sourceRequirements"]);
            var row = Assert.Single(rows.EnumerateArray(), r => r.GetProperty("sourceObjectId").GetString() == "UNIT");
            Assert.Equal("漫游者之印：反应，横置，获得 1 点任意符能", row.GetProperty("abilityLabel").GetString());
            Assert.True(row.GetProperty("reactionSpeed").GetBoolean());
            Assert.True(row.GetProperty("resourceSkill").GetBoolean());
            Assert.Equal(1, row.GetProperty("generatedPower").GetInt32());
            Assert.False(row.GetProperty("usesSourceAsDestroyCost").GetBoolean());
            var command = new ActivateAbilityCommand("UNIT", Ability, []);
            await RadGearTestPosition.Reject(game.State, "P2", command);
            var before = game.Events().Length;
            var player = game.State.ActivePlayerId;
            await game.Act("P1", command);
            Assert.Equal(player, game.State.ActivePlayerId);
            Assert.True(game.State.CardObjects["UNIT"].IsExhausted);
            Assert.Contains("UNIT", game.State.PlayerZones["P1"].Base);
            Assert.Equal(0, game.State.RunePools["P1"].Mana);
            Assert.Equal(1, game.State.RunePools["P1"].Power);
            Assert.Equal(1, game.State.RunePools["P1"].TotalPower);
            Assert.Empty(game.State.StackItems);
            var events = game.Events().Skip(before).ToArray();
            Assert.Single(events, e => e.Event.Kind == "POWER_GAINED");
            Assert.Single(events, e => e.Event.Kind == "RESOURCE_SKILL_RESOLVED");
            Assert.DoesNotContain(events, e => e.Event.Kind == "STACK_ITEM_ADDED");
            await game.ColdCheckpoint();
            await RadGearTestPosition.Reject(game.State, "P1", command);
            await game.Replay();
        }
        Assert.False(P4ActivatedAbilityCatalog.TryGetByAbilityId(Ability, out _));
    }

    [Fact]
    public async Task ReactionKeepsPriorityAndThePendingSpellIntact()
    {
        using var preview = Open(await Print());
        var game = new Driver(ReplacementResourceTests.AddResource(VenUnitEntryBasicTests.Position("OGN·048/298"), No));
        await game.Act("P1", new PlayCardCommand("UNIT", "OGN·048/298", []));
        await game.Act("P1", new PassPriorityCommand());
        var before = game.State;
        Assert.Equal("P2", before.PriorityPlayerId);
        await game.Act("P2", new ActivateAbilityCommand("RESOURCE", Ability, []));
        Assert.Equal(before.RunePools["P2"].Power + 1, game.State.RunePools["P2"].Power);
        Assert.True(game.State.CardObjects["RESOURCE"].IsExhausted);
        Assert.Equal(before.PriorityPlayerId, game.State.PriorityPlayerId);
        Assert.Equal(before.PassedPriorityPlayerIds, game.State.PassedPriorityPlayerIds);
        Assert.Equal(Assert.Single(before.StackItems).StackItemId, Assert.Single(game.State.StackItems).StackItemId);
        await game.ColdCheckpoint();
        await game.Top();
        await game.Replay();
    }

    [Fact]
    public async Task TapDuringSettPaymentCommitsOnceAndLeavesTheChoiceOpen()
    {
        var print = await Print();
        using var preview = Open(print);
        var state = RadGearTestPosition.Put(RadGearTestPosition.Create(), "LEGEND", "OGN·269/298", "P1", "LEGEND");
        state = RadGearTestPosition.Put(state, "REVENGE", "OGN·229/298", "P1", "HAND");
        state = state with {
            RunePools = new Dictionary<string, RunePool>(state.RunePools) { ["P1"] = new(20, 2) },
            CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
                ["ALLY"] = state.CardObjects["ALLY"] with { Tags = [..state.CardObjects["ALLY"].Tags, CardObjectTags.Boon] },
                ["SIGIL"] = PrintedCardFactory.Create("SIGIL", "P1", print) } };
        var game = new Driver(RadUnitEffectTestFixture.Place(state, "SIGIL", "P1", "BASE"));
        await game.Act("P1", new PlayCardCommand("REVENGE", "OGN·229/298", ["ALLY"]));
        await game.Top();
        var choice = game.State.PendingRuleChoice!.Request;
        var resource = Assert.Single(choice.Options, o => o.Id.Contains(Ability));
        Assert.Contains("漫游者之印：横置：获得 1 点任意符能", resource.Label);
        await game.Act("P1", new PayCostCommand(choice.Id, "RULE_REPLACEMENT", [resource.Id]));
        await game.ColdCheckpoint();
        var resumed = game.State.PendingRuleChoice!.Request;
        Assert.DoesNotContain(resumed.Options, o => o.Id == resource.Id);
        await game.Act("P1", new PayCostCommand(resumed.Id, "RULE_REPLACEMENT", ["SETT:ALLY:LEGEND:ANY"]));
        Assert.Single(game.Events(), e => e.Event.Kind == "POWER_GAINED");
        Assert.True(game.State.CardObjects["SIGIL"].IsExhausted);
        Assert.Contains("ALLY", game.State.PlayerZones["P1"].Base);
        Assert.Equal(0, game.State.RunePools["P1"].TotalPower);
        await game.Replay();
    }
}
