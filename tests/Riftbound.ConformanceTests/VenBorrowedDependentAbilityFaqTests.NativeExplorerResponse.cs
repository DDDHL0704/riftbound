using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

public sealed partial class VenBorrowedDependentAbilityFaqTests
{
    private const string BellowsBreath = "SFD·080/221";
    private const string Starfall = "OGN·029/298";
    private const string StellarConvergence = "OGN·105/298";

    [Theory]
    [InlineData("SFD·199/221", BellowsBreath, "ENEMY", "SECOND-ENEMY")]
    [InlineData("SFD·248/221", StellarConvergence, "ENEMY", "SECOND-ENEMY")]
    [InlineData("SFD·199/221", Starfall, "ENEMY", "ENEMY")]
    public async Task NativeExplorerCountsEachEnemyChoiceInOneSpell(
        string legend, string spell, string first, string second)
    {
        var initial = RadGearTestPosition.Put(ReadyExplorer(legend), "SECOND-ENEMY", "OGN·219/298", "P2", "BASE");
        var game = new Driver(AttackDamageDistributionTests.Spell(initial, "SPELL", spell, "P1"));
        await game.Act("P1", new PlayCardCommand("SPELL", spell, [first, second]));
        await AssertExplorerCanDraw(game);
    }

    [Fact]
    public async Task NativeExplorerIgnoresTheFriendlyChoiceInOneSpell()
    {
        var initial = AttackDamageDistributionTests.Spell(ReadyExplorer("SFD·199/221"), "SPELL", Starfall, "P1");
        var game = new Driver(initial);
        await game.Act("P1", new PlayCardCommand("SPELL", Starfall, ["ENEMY", "ALLY"]));
        Assert.Contains("EZREAL_ENEMY_TARGETS_THIS_TURN:P1:1", game.State.UntilEndOfTurnEffects);
        Assert.DoesNotContain(game.PromptFor("P1").Candidates ?? [], c => c.Action == CommandTypes.LegendAct);
        await RadGearTestPosition.Reject(game.State, "P1",
            new LegendActCommand("UNIT", LegendActionAbilityCatalog.EzrealLegendAbilityId, [], []));
        await game.Top();
        await game.Replay();
    }

    [Theory]
    [InlineData("ENEMY")]
    [InlineData("SECOND-ENEMY")]
    public async Task NativeExplorerCountsEchoChoicesDuringTheSpellDeclaration(string echoTarget)
    {
        var initial = RadGearTestPosition.Put(ReadyExplorer("SFD·199/221"), "SECOND-ENEMY", "OGN·219/298", "P2", "BASE");
        var game = new Driver(AttackDamageDistributionTests.Spell(initial, "SPELL", BellowsBreath, "P1"));
        await game.Act("P1", new PlayCardCommand("SPELL", BellowsBreath, ["ENEMY"], OptionalCosts: ["ECHO"],
            RepeatChoices: [new("", [echoTarget])]));
        Assert.Equal(echoTarget, Assert.Single(Assert.Single(game.State.StackItems).RepeatExecutions![1].TargetObjectIds));
        await AssertExplorerCanDraw(game);
    }

    [Fact]
    public async Task NativeExplorerCombinesAUnitSkillChoiceWithASpellChoice()
    {
        var initial = RadGearTestPosition.Put(ReadyExplorer("SFD·248/221"), "XERATH",
            P4ActivatedAbilityCatalog.XerathCardNo, "P1", "BATTLEFIELD", "BF");
        var game = new Driver(initial);
        await game.Act("P1", new ActivateAbilityCommand("XERATH", P4ActivatedAbilityCatalog.XerathDamageAbilityId, ["ENEMY"]));
        Assert.Contains("EZREAL_ENEMY_TARGETS_THIS_TURN:P1:1", game.State.UntilEndOfTurnEffects);
        await game.Top();
        await CloseExplorerDuel(game);
        await game.Act("P1", new PlayCardCommand("EXPLORER-TARGET-1", "OGN·004/298", ["ENEMY"]));
        await AssertExplorerCanDraw(game);
    }

    [Fact]
    public async Task NativeExplorerCountsTwoTargetsConfirmedForOneUnitSkill()
    {
        const string dragon = "UNL-118/219";
        var initial = RadGearTestPosition.Put(ReadyExplorer("SFD·199/221"), "DRAGON", dragon, "P1", "HAND");
        initial = RadGearTestPosition.Put(initial, "FIELD-ENEMY", "OGN·219/298", "P2", "BATTLEFIELD", "OTHER");
        var game = new Driver(initial);
        await game.Act("P1", new PlayCardCommand("DRAGON", dragon, []));
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.DoesNotContain("EZREAL_ENEMY_TARGETS_THIS_TURN:P1:2", game.State.UntilEndOfTurnEffects);
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["ENEMY", "FIELD-ENEMY"]));
        await AssertExplorerCanDraw(game);
    }

    private static MatchState ReadyExplorer(string legend)
    {
        var state = ExplorerReactionPosition(legend);
        return state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            ["UNIT"] = state.CardObjects["UNIT"] with { IsExhausted = false } } };
    }

    private static async Task AssertExplorerCanDraw(Driver game)
    {
        Assert.Contains("EZREAL_ENEMY_TARGETS_THIS_TURN:P1:2", game.State.UntilEndOfTurnEffects);
        var prompt = Assert.Single(game.PromptFor("P1").Candidates ?? [], c => c.Action == CommandTypes.LegendAct);
        var requirements = Assert.IsAssignableFrom<IEnumerable<IReadOnlyDictionary<string, object?>>>(prompt.Metadata!["sourceRequirements"]);
        Assert.Contains(requirements, r => Equals(r["sourceObjectId"], "UNIT")
            && Equals(r["abilityId"], LegendActionAbilityCatalog.EzrealLegendAbilityId));
        var before = game.State.PlayerZones["P1"];
        await game.Act("P1", new LegendActCommand("UNIT", LegendActionAbilityCatalog.EzrealLegendAbilityId, [], []));
        Assert.Equal(before.Hand, game.State.PlayerZones["P1"].Hand);
        await game.Top();
        Assert.Equal([..before.Hand, before.MainDeck[0]], game.State.PlayerZones["P1"].Hand);
        await game.Top();
        await CloseExplorerDuel(game);
        await game.Replay();
    }

    // Core 337.2 / 338.1.a.4: drawing cards does not qualify for the
    // immediate resolution exception granted to resource abilities.
    [Theory]
    [InlineData("SFD·199/221")]
    [InlineData("SFD·248/221")]
    public async Task NativeExplorerReactionKeepsAnIndependentResponseWindowBeforeDrawing(string donor)
    {
        var initial = ExplorerReactionPosition(donor);
        initial = initial with { CardObjects = new Dictionary<string, CardObjectState>(initial.CardObjects) {
            ["UNIT"] = initial.CardObjects["UNIT"] with { IsExhausted = false } } };
        var game = new Driver(initial);
        await game.Act("P1", new PlayCardCommand("EXPLORER-TARGET-1", "OGN·004/298", ["ENEMY"]));
        await game.Top();
        await CloseExplorerDuel(game);
        await game.Act("P1", new PlayCardCommand("EXPLORER-TARGET-2", "OGN·004/298", ["ENEMY"]));
        Assert.Contains("EZREAL_ENEMY_TARGETS_THIS_TURN:P1:2", game.State.UntilEndOfTurnEffects);
        var before = game.State;
        var secondSpell = Assert.Single(before.StackItems).StackItemId;
        await game.Act("P1", new LegendActCommand("UNIT", LegendActionAbilityCatalog.EzrealLegendAbilityId, [], []));
        Assert.True(game.State.CardObjects["UNIT"].IsExhausted);
        Assert.Equal(before.PlayerZones["P1"].MainDeck, game.State.PlayerZones["P1"].MainDeck);
        Assert.Equal(before.PlayerZones["P1"].Hand, game.State.PlayerZones["P1"].Hand);
        Assert.Equal(2, game.State.StackItems.Count);
        var item = game.State.StackItems[^1];
        var context = Assert.IsType<LegendDiscardDrawContext>(item.LegendDiscardDraw);
        foreach (var forged in new[] { item with { LegendDiscardDraw = null },
            item with { EffectKind = "LEGEND_DISCARD_DRAW" }, item with { TimingContext = "FORGED" },
            item with { LegendDiscardDraw = context with { CardNo = "VEN·143" } } })
            Assert.Contains("invalid captured legend discard effect", OfficialInsightAndSpellLockTests.Errors(game.State with {
                StackItems = [game.State.StackItems[0], forged] }));
        Assert.Contains("invalid captured legend discard effect", OfficialInsightAndSpellLockTests.Errors(game.State with {
            UntilEndOfTurnEffects = game.State.UntilEndOfTurnEffects.Where(e => !e.StartsWith("EZREAL_ENEMY_TARGETS_THIS_TURN:", StringComparison.Ordinal)).ToArray() }));
        await game.Top();
        Assert.Contains(before.PlayerZones["P1"].MainDeck[0], game.State.PlayerZones["P1"].Hand);
        Assert.Equal(secondSpell, Assert.Single(game.State.StackItems).StackItemId);
        await game.Top();
        await CloseExplorerDuel(game);
        await game.Replay();
    }
    [Theory]
    [InlineData("SFD·199/221", false)]
    [InlineData("SFD·248/221", false)]
    [InlineData("SFD·199/221", true)]
    [InlineData("SFD·248/221", true)]
    public async Task NativeExplorerReactionCanStartAChainAtOpenPriorityOrDuelFocus(string donor, bool duel)
    {
        var initial = ExplorerReactionPosition(donor);
        initial = initial with { CardObjects = new Dictionary<string, CardObjectState>(initial.CardObjects) {
            ["UNIT"] = initial.CardObjects["UNIT"] with { IsExhausted = false } } };
        var game = new Driver(initial);
        foreach (var spell in new[] { "EXPLORER-TARGET-1", "EXPLORER-TARGET-2" }) {
            await game.Act("P1", new PlayCardCommand(spell, "OGN·004/298", ["ENEMY"]));
            await game.Top();
            await CloseExplorerDuel(game);
        }
        if (duel) {
            await game.Act("P1", new MoveUnitCommand("HOST", "BASE", "BATTLEFIELD:OTHER", []));
            Assert.Equal(TimingStates.SpellDuelOpen, game.State.TimingState);
            Assert.Equal("P1", game.State.FocusPlayerId);
        }
        var before = game.State;
        var candidate = Assert.Single(ResolutionResult.BuildPrompts(before)["P1"].Candidates ?? [], c => c.Action == "LEGEND_ACT");
        var requirements = Assert.IsAssignableFrom<IEnumerable<IReadOnlyDictionary<string, object?>>>(candidate.Metadata!["sourceRequirements"]);
        var requirement = Assert.Single(requirements, r => Equals(r["sourceObjectId"], "UNIT"));
        Assert.False(Assert.IsType<bool>(requirement["resolvesImmediately"]));
        await RadGearTestPosition.Reject(before, "P2", new LegendActCommand("UNIT", LegendActionAbilityCatalog.EzrealLegendAbilityId, [], []));
        await game.Act("P1", new LegendActCommand("UNIT", LegendActionAbilityCatalog.EzrealLegendAbilityId, [], []));
        Assert.Equal(before.PlayerZones["P1"].Hand, game.State.PlayerZones["P1"].Hand);
        Assert.Equal(duel ? TimingStates.SpellDuelClosed : TimingStates.NeutralClosed, game.State.TimingState);
        Assert.NotNull(Assert.Single(game.State.StackItems).LegendDiscardDraw);
        await game.Top();
        Assert.Contains(before.PlayerZones["P1"].MainDeck[0], game.State.PlayerZones["P1"].Hand);
        Assert.Null(game.State.PendingHandChoice);
        await game.Replay();
    }

    [Theory]
    [InlineData("SFD·199/221")]
    [InlineData("SFD·248/221")]
    public async Task NativeExplorerReactionRespondsInsideTheSameDuelWithoutCollapsingItsTiming(string donor)
    {
        var initial = ExplorerReactionPosition(donor);
        initial = initial with { CardObjects = new Dictionary<string, CardObjectState>(initial.CardObjects) {
            ["UNIT"] = initial.CardObjects["UNIT"] with { IsExhausted = false } } };
        initial = AttackDamageDistributionTests.Spell(initial, "DUEL-SPELL", "OGN·004/298", "P1");
        var game = new Driver(initial);
        foreach (var spell in new[] { "EXPLORER-TARGET-1", "EXPLORER-TARGET-2" }) {
            await game.Act("P1", new PlayCardCommand(spell, "OGN·004/298", ["ENEMY"]));
            await game.Top();
            await CloseExplorerDuel(game);
        }
        await game.Act("P1", new MoveUnitCommand("HOST", "BASE", "BATTLEFIELD:OTHER", []));
        Assert.Equal(TimingStates.SpellDuelOpen, game.State.TimingState);
        await game.Act("P1", new PlayCardCommand("DUEL-SPELL", "OGN·004/298", ["ENEMY"]));
        Assert.Equal(TimingStates.SpellDuelClosed, game.State.TimingState);
        var duel = game.State.SpellDuelState;
        var deck = game.State.PlayerZones["P1"].MainDeck;
        await game.Act("P1", new LegendActCommand("UNIT", LegendActionAbilityCatalog.EzrealLegendAbilityId, [], []));
        Assert.Equal(TimingStates.SpellDuelClosed, game.State.TimingState);
        Assert.Equal(duel.SpellDuelId, game.State.SpellDuelState.SpellDuelId);
        Assert.Equal(duel.BattlefieldObjectId, game.State.SpellDuelState.BattlefieldObjectId);
        Assert.Equal(duel.FocusPlayerId, game.State.SpellDuelState.FocusPlayerId);
        Assert.Equal(duel.PassedFocusPlayerIds, game.State.SpellDuelState.PassedFocusPlayerIds);
        Assert.Equal([..duel.StackItemIds, game.State.StackItems[^1].StackItemId], game.State.SpellDuelState.StackItemIds);
        Assert.Equal(duel.StackControllerIds, game.State.SpellDuelState.StackControllerIds);
        Assert.Equal(TimingStates.SpellDuelOpen, game.State.StackItems[^1].TimingContext);
        Assert.Equal(deck, game.State.PlayerZones["P1"].MainDeck);
        await game.Top();
        Assert.Contains(deck[0], game.State.PlayerZones["P1"].Hand);
        await game.Top();
        Assert.Equal(TimingStates.SpellDuelOpen, game.State.TimingState);
        await game.Replay();
    }

}
