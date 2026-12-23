using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

public sealed class VenActivatedUnitTests
{
    [Theory]
    [InlineData("VEN·060", 3)] [InlineData("VEN·125", 4)]
    public async Task PrintedUnitsPayAndEnterExhaustedAndRejectInventedTargets(string no, int power)
    {
        var state = VenUnitEntryBasicTests.Position(no);
        await Reject(state, new PlayCardCommand("UNIT", no, ["ALLY"]));
        await Reject(state with { RunePools = new Dictionary<string, RunePool>(state.RunePools) { ["P1"] = RunePool.Empty } },
            new PlayCardCommand("UNIT", no, []));
        var game = new Driver(state); await game.Act("P1", new PlayCardCommand("UNIT", no, []));
        Assert.Equal(16, game.State.RunePools["P1"].Mana); Assert.Equal(power, game.State.CardObjects["UNIT"].Power);
        Assert.True(game.State.CardObjects["UNIT"].IsExhausted); await game.Replay();
    }

    [Theory]
    [InlineData("ALLY")] [InlineData("ENEMY")]
    public async Task StriderPaysDiscardManaAndExhaustBeforeDamagingEitherSidesBattlefieldUnit(string target)
    {
        var state = InBase("VEN·060");
        state = LocalDestructionRecallTests.At(state, target, target == "ALLY" ? "P1" : "P2", "BATTLEFIELD", target == "ALLY" ? "BF" : "OTHER");
        var game = new Driver(state);
        var command = new ActivateAbilityCommand("UNIT", "SKY_STRIDER_DISCARD_DAMAGE", [target], OptionalCosts: ["DISCARD_HAND_CARD:DISCARD"]);
        await Reject(game.State, command with { OptionalCosts = [] });
        await Reject(game.State, command with { OptionalCosts = ["DISCARD_HAND_CARD:WRONG"] });
        await Reject(game.State, command with { TargetObjectIds = ["GEAR"] });
        await Reject(game.State, command with { TargetObjectIds = ["GRAVE"] });
        await game.Act("P1", command);
        Assert.Contains("DISCARD", game.State.PlayerZones["P1"].Graveyard);
        Assert.True(game.State.CardObjects["UNIT"].IsExhausted); Assert.Equal(19, game.State.RunePools["P1"].Mana);
        Assert.Equal(0, game.State.CardObjects[target].Damage); await game.Top();
        Assert.Contains(target, game.State.PlayerZones[target == "ALLY" ? "P1" : "P2"].Graveyard);
        Assert.Contains(game.Events(), e => e.Event.Kind == "DAMAGE_APPLIED"
            && Equals(e.Event.Payload.GetValueOrDefault("targetObjectId"), target)
            && Equals(e.Event.Payload.GetValueOrDefault("damage"), 4));
        await Reject(game.State, command); await game.Replay();
    }

    [Fact]
    public async Task StriderRejectsBaseTargetsAndUnpayableFeesWithoutDiscardingOrExhausting()
    {
        var state = InBase("VEN·060");
        var command = new ActivateAbilityCommand("UNIT", "SKY_STRIDER_DISCARD_DAMAGE", ["ENEMY"], OptionalCosts: ["DISCARD_HAND_CARD:DISCARD"]);
        await Reject(state, command);
        state = LocalDestructionRecallTests.At(state, "ENEMY", "P2", "BATTLEFIELD", "OTHER");
        await Reject(state with { RunePools = new Dictionary<string, RunePool>(state.RunePools) { ["P1"] = RunePool.Empty } }, command);
        Assert.Contains("DISCARD", state.PlayerZones["P1"].Hand); Assert.False(state.CardObjects["UNIT"].IsExhausted);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task HunterRequiresAnActualEnemyUnitTargetAndLimitsItsPaidReadyToOncePerTurn(bool initiallyExhausted)
    {
        var initial = AttackDamageDistributionTests.Spell(InBase("VEN·125"), "SPELL", "SFD·080/221", "P1");
        initial = LocalDestructionRecallTests.At(initial, "ENEMY", "P2", "BATTLEFIELD", "OTHER");
        initial = initial with { CardObjects = new Dictionary<string, CardObjectState>(initial.CardObjects) {
            ["UNIT"] = initial.CardObjects["UNIT"] with { IsExhausted = initiallyExhausted } } };
        var game = new Driver(initial);
        var command = new ActivateAbilityCommand("UNIT", "TUNDRA_HUNTER_READY", []);
        await Reject(game.State, command);
        await game.Act("P1", new PlayCardCommand("SPELL", "SFD·080/221", ["ENEMY"]));
        await game.Top();
        await Reject(game.State, command with { TargetObjectIds = ["ENEMY"] });
        await Reject(game.State with { RunePools = new Dictionary<string, RunePool>(game.State.RunePools) { ["P1"] = RunePool.Empty } }, command);
        var before = game.State.RunePools["P1"].TotalPower;
        await game.Act("P1", command);
        Assert.Equal(before - 1, game.State.RunePools["P1"].TotalPower);
        Assert.Equal(initiallyExhausted, game.State.CardObjects["UNIT"].IsExhausted);
        Assert.Equal(4, game.State.CardObjects["UNIT"].Power); await game.Top();
        Assert.False(game.State.CardObjects["UNIT"].IsExhausted); Assert.Equal(5, game.State.CardObjects["UNIT"].Power);
        await Reject(game.State, command);
        await game.Act("P1", new EndTurnCommand()); await game.Act("P2", new EndTurnCommand());
        Assert.Equal(4, game.State.CardObjects["UNIT"].Power); await Reject(game.State, command); await game.Replay();
    }

    // CN 820.2: whom the echo is for is chosen as the spell is played, just like the first targets.
    [Fact]
    public async Task AnEnemyChosenOnlyForTheEchoUnlocksHunter()
    {
        var initial = AttackDamageDistributionTests.Spell(InBase("VEN·125"), "SPELL", "SFD·080/221", "P1");
        initial = LocalDestructionRecallTests.At(initial, "ENEMY", "P2", "BATTLEFIELD", "OTHER");
        var game = new Driver(initial);
        await game.Act("P1", new PlayCardCommand("SPELL", "SFD·080/221", [], OptionalCosts: ["ECHO"], RepeatChoices: [new("", ["ENEMY"])]));
        await game.Top();
        await game.Act("P1", new ActivateAbilityCommand("UNIT", "TUNDRA_HUNTER_READY", []));
        await game.Top();
        Assert.Equal(5, game.State.CardObjects["UNIT"].Power);
        await game.Replay();
    }

    // CN 753: whoever takes over a spell and makes new choices makes all of them, also where they stay the same.
    [Theory]
    [InlineData("CONFIRM", true)] [InlineData("KEEP_ALL", false)]
    public async Task ASpellThatWasTakenOverUnlocksHunterOnlyWhenItsChoicesAreMadeAgain(string answer, bool unlocked)
    {
        var initial = AttackDamageDistributionTests.Spell(InBase("VEN·125"), "SPELL", "OGN·004/298", "P1");
        initial = AttackDamageDistributionTests.Spell(initial, "MIRROR", "VEN·152", "P1");
        initial = AttackDamageDistributionTests.Spell(initial, "BOOST", "OGN·058/298", "P2");
        var game = new Driver(initial);
        await game.Act("P1", new PlayCardCommand("SPELL", "OGN·004/298", ["ALLY"]));
        await game.Act("P1", new PassPriorityCommand());
        await game.Act("P2", new PlayCardCommand("BOOST", "OGN·058/298", ["ENEMY"]));
        await game.Act("P2", new PassPriorityCommand());
        await game.Act("P1", new PlayCardCommand("MIRROR", "VEN·152", [game.State.StackItems[^1].StackItemId])); await game.Top();
        foreach (var option in new[] { "PAY:TRAIT:red", answer })
            await game.Act("P1", new PayCostCommand(game.State.PendingRuleChoice!.Request.Id, "RULE_REPLACEMENT", [option]));
        Assert.Equal(["ENEMY"], game.State.StackItems[^1].TargetObjectIds);
        while (game.State.StackItems.Count > 0) await game.Top();
        var skill = new ActivateAbilityCommand("UNIT", "TUNDRA_HUNTER_READY", []);
        if (unlocked) { await game.Act("P1", skill); await game.Top(); Assert.Equal(5, game.State.CardObjects["UNIT"].Power); }
        else await Reject(game.State, skill);
        await game.Replay();
    }

    // With Echo the spell is taken over and its choices are made again twice. The first ones count although they do not last.
    [Fact]
    public async Task ChoicesThatAnEchoedTakeoverReplacesAgainStillUnlockHunter()
    {
        var initial = RadGearTestPosition.Put(InBase("VEN·125"), "GATE", "SFD·078/221", "P1", "BASE");
        initial = AttackDamageDistributionTests.Spell(initial, "MIRROR", "VEN·152", "P1");
        initial = AttackDamageDistributionTests.Spell(initial, "BOOST", "OGN·058/298", "P2");
        // P2 has chosen an enemy unit before, so the turn already carries a mark that sorts after P1's.
        initial = initial with { UntilEndOfTurnEffects = [..initial.UntilEndOfTurnEffects, "TARGETED_ENEMY_UNIT_THIS_TURN:P2"],
            RunePools = new Dictionary<string, RunePool>(initial.RunePools) {
                ["P1"] = new(20, 20, new Dictionary<string, int> { ["yellow"] = 5 }) } };
        var game = new Driver(initial);
        await game.Act("P1", new ActivateAbilityCommand("GATE", P4ActivatedAbilityCatalog.NextSpellEchoAbilityId, [])); await game.Top();
        await game.Act("P1", new MoveUnitCommand("ALLY", "BASE", "BATTLEFIELD:OTHER", []));
        await game.Act("P1", new PassFocusCommand());
        await game.Act("P2", new PlayCardCommand("BOOST", "OGN·058/298", ["ENEMY"]));
        await game.Act("P2", new PassPriorityCommand());
        await game.PlayQuoted("P1", new("MIRROR", "VEN·152", [Assert.Single(game.State.StackItems).StackItemId], OptionalCosts: ["ECHO"]));
        await game.Top();
        foreach (var option in new[] { "PAY:ANY", "CONFIRM", "PAY:ANY" }) await Choose(option);
        await Choose(RebuttalRulesTests.Option(game.State, "重选目标 1 为", "（ALLY）"));
        await Choose("CONFIRM");
        Assert.Equal(["ALLY"], Assert.Single(game.State.StackItems).TargetObjectIds);
        await game.Top();
        while (game.State.FocusPlayerId is { } focus) await game.Act(focus, new PassFocusCommand());
        await game.Act("P1", new ActivateAbilityCommand("UNIT", "TUNDRA_HUNTER_READY", [])); await game.Top();
        Assert.Equal(5, game.State.CardObjects["UNIT"].Power);
        await game.Replay();

        Task Choose(string option) => game.Act("P1", new PayCostCommand(game.State.PendingRuleChoice!.Request.Id, "RULE_REPLACEMENT", [option]));
    }

    [Fact]
    public async Task ARejectedEnemyTargetAndAResolvedFriendlyTargetDoNotUnlockHunter()
    {
        var initial = AttackDamageDistributionTests.Spell(InBase("VEN·125"), "SPELL", "SFD·080/221", "P1");
        initial = LocalDestructionRecallTests.At(initial, "ALLY", "P1", "BATTLEFIELD", "BF");
        await Reject(initial, new PlayCardCommand("SPELL", "SFD·080/221", ["GRAVE"]));
        var game = new Driver(initial); await game.Act("P1", new PlayCardCommand("SPELL", "SFD·080/221", ["ALLY"])); await game.Top();
        await Reject(game.State, new ActivateAbilityCommand("UNIT", "TUNDRA_HUNTER_READY", [])); await game.Replay();
    }

    [Fact]
    public async Task HuntersPaidSkillDoesNotReadyOrBuffItsNewHandIncarnation()
    {
        var initial = AttackDamageDistributionTests.Spell(InBase("VEN·125"), "SPELL", "SFD·080/221", "P1");
        initial = AttackDamageDistributionTests.Spell(initial, "BOUNCE", "OGN·104/298", "P1");
        initial = LocalDestructionRecallTests.At(initial, "ENEMY", "P2", "BATTLEFIELD", "OTHER");
        initial = initial with { CardObjects = new Dictionary<string, CardObjectState>(initial.CardObjects) {
            ["UNIT"] = initial.CardObjects["UNIT"] with { IsExhausted = true } } };
        var game = new Driver(initial);
        await game.Act("P1", new PlayCardCommand("SPELL", "SFD·080/221", ["ENEMY"])); await game.Top();
        await game.Act("P1", new ActivateAbilityCommand("UNIT", "TUNDRA_HUNTER_READY", []));
        await game.Act("P1", new PlayCardCommand("BOUNCE", "OGN·104/298", ["UNIT"])); await game.Top();
        Assert.Contains("UNIT", game.State.PlayerZones["P1"].Hand); await game.Top();
        Assert.Equal(4, game.State.CardObjects["UNIT"].Power); Assert.Empty(game.State.StackItems); await game.Replay();
    }

    internal static MatchState InBase(string no)
    {
        var state = LocalDestructionRecallTests.At(VenUnitEntryBasicTests.Position(no), "UNIT", "P1", "BASE");
        return state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
                ["DISCARD"] = OfficialGarenConquestBattlefieldCountTests.Printed("DISCARD", "SFD·022/221", "P1"),
                ["WRONG"] = OfficialGarenConquestBattlefieldCountTests.Printed("WRONG", "OGN·219/298", "P1") },
            PlayerZones = new Dictionary<string, PlayerZones>(state.PlayerZones) { ["P1"] = state.PlayerZones["P1"] with { Hand = ["DISCARD", "WRONG"] } },
            ObjectLocations = new Dictionary<string, ObjectLocationState>(state.ObjectLocations) {
                ["DISCARD"] = new("P1", "HAND"), ["WRONG"] = new("P1", "HAND") },
            RunePools = new Dictionary<string, RunePool>(state.RunePools) { ["P1"] = new(20, 0, new Dictionary<string, int> { ["yellow"] = 5, ["red"] = 2, ["blue"] = 2 }) } };
    }

    private static async Task Reject(MatchState state, GameCommand command)
    {
        var result = await new CoreRuleEngine().ResolveAsync(state, new("bad-activated-unit", "P1", command.CmdType), command, default);
        Assert.False(result.Accepted); Assert.Empty(result.Events); Assert.Equal(MatchStateHasher.Hash(state), MatchStateHasher.Hash(result.State));
    }
}
