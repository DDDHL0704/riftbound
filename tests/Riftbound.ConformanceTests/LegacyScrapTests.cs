using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

public sealed class LegacyScrapTests
{
    private static MatchState WithRenata(MatchState initial)
    {
        Assert.True(PrintedCardFactory.TryCreate("RENATA", "P1", "SFD·201/221", out var legend));
        return initial with {
            CardObjects = new Dictionary<string, CardObjectState>(initial.CardObjects) { ["RENATA"] = legend },
            ObjectLocations = new Dictionary<string, ObjectLocationState>(initial.ObjectLocations) { ["RENATA"] = new("P1", "LEGEND") },
            PlayerZones = new Dictionary<string, PlayerZones>(initial.PlayerZones) {
                ["P1"] = initial.PlayerZones["P1"] with { LegendZone = ["RENATA"] } },
            PlayerScores = new Dictionary<string, int> { ["P1"] = 5, ["P2"] = 0 } };
    }

    // All accepted events, including payloads and order, on unmodified 1b154bf58.
    [Theory]
    [InlineData("UNL·T05", false, "e0d1f5dbb6b14113cc8ae2ec2019d936b8c8475b74c3d368b3e5771c9829db04")]
    [InlineData("SFD·T03", true, "4d41921a3337fc62e0350812fb34a6df7c9374255391adb0295b4584539bab14")]
    public async Task UnmarkedGoldKeepsTheCompleteEventStream(string print, bool bonus, string expected)
    {
        using var scope = Create(T06);
        var initial = VenUnitEntryBasicTests.Position("OGN·048/298");
        if (bonus) initial = WithRenata(initial);
        Assert.True(P6TokenFactoryCatalog.TryGetByCardNo(print, out var factory));
        var game = new Driver(initial with { CardObjects = new Dictionary<string, CardObjectState>(initial.CardObjects) {
            ["GEAR"] = factory.CreateObject("GEAR", "P1", "P1") } });
        var before = game.State.RunePools["P1"];
        var ability = print == "UNL·T05" ? P4ActivatedAbilityCatalog.GoldTokenUnlResourceAbilityId
            : P4ActivatedAbilityCatalog.GoldTokenSfdResourceAbilityId;
        await game.Act("P1", new ActivateAbilityCommand("GEAR", ability, []));
        Assert.Equal(before.Power + 1, game.State.RunePools["P1"].Power);
        Assert.Equal(before.Mana + (bonus ? 1 : 0), game.State.RunePools["P1"].Mana);
        Assert.Equal(expected, MatchStateHasher.HashValue(game.Events()));
        await game.Replay();
    }

    private const string Source = "OGN·219/298", T06 = "LGC·T06", T07 = "LGC·T07";
    private const string Ability = P4ActivatedAbilityCatalog.ScrapResourceAbilityId;
    private static TokenCreationScope Create(params string[] prints)
        => new(prints.Select(print => new CreateTokenInstruction(Source, CoreRuleEngine.UnitEventEffect,
            print, EntryTimingScope.WhenEnter)).ToArray());

    // Test only the creation instruction from fest-05 (214), on an isolated
    // entry skill. The later transformation is not part of Scrap's own text.
    private static EntryTimingScope Entry(string print, int count, bool ready)
        => new(new EntryDefinition(Source, Trigger: new(EntryTimingScope.WhenEnter, "CREATE_EQUIPMENT_TOKEN",
            count, CreatedTokenFactoryCardNo: print) { CreatedEquipmentTokenEntersReady = ready }));

    private static async Task<Driver> Enter()
    {
        var game = new Driver(WithRenata(VenUnitEntryBasicTests.Position(Source)));
        await game.Act("P1", new PlayCardCommand("UNIT", Source, []));
        Assert.DoesNotContain(game.State.CardObjects.Values, TokenObjectRules.IsToken);
        await game.Top();
        return game;
    }

    private static IEnumerable<IReadOnlyDictionary<string, object?>> Choices(MatchState state, string player)
        => ResolutionResult.BuildPrompts(state)[player].Candidates!
            .Where(c => c.Action == CommandTypes.ActivateAbility && c.Enabled)
            .SelectMany(c => c.Metadata?.GetValueOrDefault("sourceRequirements")
                as IEnumerable<IReadOnlyDictionary<string, object?>> ?? [])
            .Where(c => Equals(c["abilityId"], Ability));

    private static async Task Reject(MatchState state, string player, ActivateAbilityCommand command)
    {
        var hash = MatchStateHasher.Hash(state);
        var result = await new CoreRuleEngine().ResolveAsync(state, new("invalid", player, command.CmdType), command, default);
        Assert.False(result.Accepted);
        Assert.Empty(result.Events);
        Assert.Equal(hash, MatchStateHasher.Hash(state));
        Assert.Equal(hash, MatchStateHasher.Hash(result.State));
    }

    [Theory]
    [InlineData(T06)]
    [InlineData(T07)]
    public async Task TwoReadyScrapRetainTheirPrintAndEachPayOnceWithoutRenataBonus(string print)
    {
        using var creation = Create(T06, T07);
        using var entry = Entry(print, 2, true);
        var game = await Enter();
        var tokens = game.State.CardObjects.Values.Where(TokenObjectRules.IsToken).ToArray();
        Assert.Equal(2, tokens.Length);
        Assert.Equal(2, game.Events().Count(e => e.Event.Kind == "EQUIPMENT_TOKEN_CREATED"
            && Equals(e.Event.Payload.GetValueOrDefault("tokenInstruction"), "CREATE")));
        Assert.Single(game.State.CardPlays.Finalized);
        Assert.True(CoreRuleEngine.RenataGoldBonusActive(game.State, "P1"));
        await game.ColdCheckpoint();
        foreach (var token in tokens)
        {
            var id = token.ObjectId;
            Assert.Equal(print, token.CardNo);
            Assert.Equal(print, token.TokenFactoryCardNo);
            Assert.Contains(CardObjectTags.EquipmentCard, token.Tags);
            Assert.False(token.IsExhausted);
            Assert.Equal(new ObjectLocationState("P1", "BASE"), game.State.ObjectLocations[id]);
            var choice = Assert.Single(Choices(game.State, "P1"), c => Equals(c["sourceObjectId"], id));
            Assert.Equal(true, choice["usesSourceAsDestroyCost"]);
            Assert.Equal(1, choice["generatedMana"]);
            Assert.Equal(0, choice["generatedPower"]);
            Assert.Equal(0, choice["bonusMana"]);
            var pool = game.State.RunePools["P1"];
            var offset = game.Events().Length;
            var command = new ActivateAbilityCommand(id, Ability, []);
            await game.Act("P1", command);
            Assert.Equal(pool.Mana + 1, game.State.RunePools["P1"].Mana);
            Assert.Equal(pool.TotalStoredPower, game.State.RunePools["P1"].TotalStoredPower);
            Assert.Empty(game.State.StackItems);
            Assert.Empty(game.State.TriggerQueue);
            Assert.Equal("P1", game.State.ActivePlayerId);
            Assert.False(game.State.CardObjects.ContainsKey(id));
            Assert.False(game.State.ObjectLocations.ContainsKey(id));
            Assert.DoesNotContain(id, game.State.PlayerZones["P1"].Graveyard);
            var events = game.Events().Skip(offset).ToArray();
            var exhaust = Assert.Single(events, e => e.Event.Kind == "EQUIPMENT_EXHAUSTED");
            var death = Assert.Single(events, e => e.Event.Kind == "EQUIPMENT_DESTROYED");
            Assert.Equal(id, death.Event.Payload["targetObjectId"]);
            Assert.Equal("DESTROY_COST", death.Event.Payload["reason"]);
            var gain = Assert.Single(events, e => e.Event.Kind == "MANA_GAINED");
            Assert.True(exhaust.Sequence < death.Sequence && death.Sequence < gain.Sequence);
            Assert.Single(events, e => e.Event.Kind == "RESOURCE_SKILL_RESOLVED");
            Assert.Single(events, e => e.Event.Kind == "TOKEN_CEASED_TO_EXIST");
            Assert.DoesNotContain(events, e => e.Event.Kind is "POWER_GAINED" or "STACK_ITEM_ADDED");
            Assert.Contains("P1", game.State.DeathLedger.PermanentControllers);
            await Reject(game.State, "P1", command);
        }
        await game.Replay();
    }

    [Fact]
    public async Task TheManaCanPayForAUnitThatChecksFriendlyPermanentDestruction()
    {
        const string spirit = "RAD·005/167";
        using var creation = Create(T06);
        Assert.True(P6TokenFactoryCatalog.TryGetByCardNo(T06, out var factory));
        var initial = VenUnitEntryBasicTests.Position(spirit);
        var game = new Driver(initial with {
            CardObjects = new Dictionary<string, CardObjectState>(initial.CardObjects) {
                ["GEAR"] = factory.CreateObject("GEAR", "P1", "P1") },
            RunePools = new Dictionary<string, RunePool>(initial.RunePools) { ["P1"] = new(1, 0) } });
        await game.Act("P1", new ActivateAbilityCommand("GEAR", Ability, []));
        Assert.Equal(2, game.State.RunePools["P1"].Mana);
        Assert.Equal(0, game.State.DeathLedger.Counts.GetValueOrDefault("P1"));
        await game.ColdCheckpoint();
        await game.Act("P1", new PlayCardCommand("UNIT", spirit, []));
        Assert.Equal(0, game.State.RunePools["P1"].Mana);
        Assert.False(game.State.CardObjects["UNIT"].IsExhausted);
        await game.Replay();
    }

    [Fact]
    public async Task ACreationInstructionCanAlsoSpecifyExhaustedScrap()
    {
        using var creation = Create(T07);
        using var entry = Entry(T07, 1, false);
        var game = await Enter();
        var token = Assert.Single(game.State.CardObjects.Values, TokenObjectRules.IsToken);
        Assert.True(token.IsExhausted);
        Assert.Empty(Choices(game.State, "P1"));
        await Reject(game.State, "P1", new(token.ObjectId, Ability, []));
        await game.Replay();
    }

    [Fact]
    public async Task AFactoryAndItsActivationAreLocalToTheMarkedInstruction()
    {
        using var entry = Entry(T06, 1, true);
        using (Create(T06))
        {
            Assert.True(P6TokenFactoryCatalog.TryGetByCardNo(T06, out _));
            Assert.False(P6TokenFactoryCatalog.TryGetByCardNo(T07, out _));
            Assert.True(P4ActivatedAbilityCatalog.TryGetByAbilityId(Ability, out _));
            Assert.DoesNotContain(P6TokenFactoryCatalog.GetAll(), t => t.CardNo == T06);
            Assert.DoesNotContain(P4ActivatedAbilityCatalog.GetAll(), a => a.AbilityId == Ability);
        }
        Assert.False(P6TokenFactoryCatalog.TryGetByCardNo(T06, out _));
        Assert.False(P4ActivatedAbilityCatalog.TryGetByAbilityId(Ability, out _));
        using var other = new TokenCreationScope(new CreateTokenInstruction(Source, CoreRuleEngine.UnitEventEffect, T06, "PLAY"));
        var game = await Enter();
        Assert.DoesNotContain(game.State.CardObjects.Values, TokenObjectRules.IsToken);
        Assert.Empty(Choices(game.State, "P1"));
        await game.Replay();
    }

    [Fact]
    public async Task ScrapDuringSpellPriorityDoesNotPassOrResolveTheSpell()
    {
        using var creation = Create(T07);
        var game = new Driver(ReplacementResourceTests.AddResource(VenUnitEntryBasicTests.Position("OGN·048/298"), T07));
        var command = new ActivateAbilityCommand("RESOURCE", Ability, []);
        await game.Act("P1", new PlayCardCommand("UNIT", "OGN·048/298", []));
        await Reject(game.State, "P1", command);
        await Reject(game.State, "P2", command);
        await game.Act("P1", new PassPriorityCommand());
        var before = game.State;
        Assert.Equal("P2", before.PriorityPlayerId);
        await game.Act("P2", command);
        Assert.Equal(before.RunePools["P2"].Mana + 1, game.State.RunePools["P2"].Mana);
        Assert.Equal(before.PriorityPlayerId, game.State.PriorityPlayerId);
        Assert.Equal(before.PassedPriorityPlayerIds, game.State.PassedPriorityPlayerIds);
        Assert.Equal(Assert.Single(before.StackItems).StackItemId, Assert.Single(game.State.StackItems).StackItemId);
        await game.Top();
        await game.Replay();
    }

    [Fact]
    public async Task WrongControllerWrongAbilityAndInvalidChoicesCannotPayTheCost()
    {
        using var creation = Create(T06);
        using var entry = Entry(T06, 1, true);
        var game = await Enter();
        var id = Assert.Single(game.State.CardObjects.Values, TokenObjectRules.IsToken).ObjectId;
        await Reject(game.State, "P2", new(id, Ability, []));
        await Reject(game.State, "P1", new(id, P4ActivatedAbilityCatalog.GoldTokenSfdResourceAbilityId, []));
        await Reject(game.State, "P1", new("GEAR", Ability, []));
        await Reject(game.State, "P1", new(id, Ability, ["UNIT"]));
        await Reject(game.State, "P1", new(id, Ability, [], ["EXTRA"]));
        var full = game.State with { RunePools = new Dictionary<string, RunePool>(game.State.RunePools) {
            ["P1"] = new(int.MaxValue, 0) } };
        Assert.Empty(Choices(full, "P1"));
        await Reject(full, "P1", new(id, Ability, []));
    }

    [Fact]
    public async Task ResourceChoiceCommitsOnceAndLeavesTheOuterPaymentPending()
    {
        using var creation = Create(T06);
        var initial = ReplacementResourceTests.AddResource(OfficialSettReplacementTests.Position(), T06);
        var opened = await OfficialSettReplacementTests.Open(initial);
        var option = Assert.Single(opened.State.PendingRuleChoice!.Request.Options, o => o.Id.Contains(Ability));
        Assert.Contains("废料：横置并摧毁，获得 1 点法力", option.Label);
        var before = opened.State.RunePools["P2"];
        var paid = await ReplacementResourceTests.Resource(opened.State);
        Assert.Equal(before.Mana + 1, paid.State.RunePools["P2"].Mana);
        Assert.Equal(before.Power, paid.State.RunePools["P2"].Power);
        Assert.False(paid.State.CardObjects.ContainsKey("RESOURCE"));
        Assert.Single(paid.Events, e => e.Kind == "EQUIPMENT_DESTROYED");
        Assert.Single(paid.Events, e => e.Kind == "MANA_GAINED");
        Assert.DoesNotContain(paid.State.PendingRuleChoice!.Request.Options, o => o.Id.Contains(Ability));
        var restored = OfficialInsightAndSpellLockTests.Restore(paid.State);
        var done = await OfficialSettReplacementTests.Choose(restored);
        Assert.Equal(before.Mana + 1, done.State.RunePools["P2"].Mana);
        Assert.DoesNotContain(done.Events, e => e.Kind is "MANA_GAINED" or "EQUIPMENT_DESTROYED");
        OfficialInsightAndSpellLockTests.Restore(done.State);
    }
}
