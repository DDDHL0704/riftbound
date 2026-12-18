using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;
using static Riftbound.ConformanceTests.VenConditionalPlayCostTests;

namespace Riftbound.ConformanceTests;

// Only these isolated instructions use Set 6 Create. The existing spells
// supply the real costs, targets, factory selection and token counts.
public sealed class LegacyTokenCreationTests
{
    private const string Burst = "UNL-069/219", Money = "SFD·162/221", Lillia = "UNL-058/219";
    private const string Faerie = "OGN·274/298", Gold = "SFD·T03";

    internal static TokenCreationScope CreateFromSpell(string no, string factory)
    {
        Assert.True(CardBehaviorRegistry.TryGetByCardNo(no, out var behavior));
        return new(new CreateTokenInstruction(no, behavior.EffectKind, factory));
    }

    private static void OnlySpellPlayed(Driver game, string source)
    {
        Assert.Equal(source, Assert.Single(game.State.CardPlays.Finalized).Source.ObjectId);
        Assert.Equal(source, Assert.Single(game.State.CardPlays.Resolved).Source.ObjectId);
        Assert.Equal(1, game.State.PlayerCardsPlayedThisTurn["P1"]);
    }

    [Fact]
    public async Task TwoCreatedFaeriesDoNotTriggerLilliaOrCithriaAndOnlyTheSpellCounts()
    {
        using var creation = CreateFromSpell(Burst, Faerie);
        using var entry = new EntryTimingScope(new EntryDefinition(Faerie, AsIEnter: new(IsExhausted: true)));
        var state = Place(LilliaTokenPlayTriggerTests.Position(Lillia), "CITHRIA", "OGN·139/298", "P1", "BASE");
        var game = new Driver(Place(state, "BURST", Burst, "P1", "HAND"));
        await game.Act("P1", new PlayCardCommand("BURST", Burst, []));
        await game.Top();
        OnlySpellPlayed(game, "BURST");
        var tokens = game.State.CardObjects.Values.Where(TokenObjectRules.IsToken).ToArray();
        Assert.Equal(2, tokens.Length);
        Assert.All(tokens, t => {
            Assert.Equal(Faerie, t.TokenFactoryCardNo);
            Assert.Equal(new ObjectLocationState("P1", "BASE"), game.State.ObjectLocations[t.ObjectId]);
            Assert.True(t.IsExhausted);
        });
        Assert.Equal(2, game.Events().Count(e => e.Event.Kind == "UNIT_TOKEN_CREATED"
            && Equals(e.Event.Payload.GetValueOrDefault("tokenInstruction"), "CREATE")));
        Assert.DoesNotContain(game.Events(), e => e.Event.Kind == "TRIGGER_QUEUED");
        Assert.Equal(4, game.State.CardObjects["UNIT"].Power);
        Assert.DoesNotContain(CardObjectTags.Boon, game.State.CardObjects["CITHRIA"].Tags);
        await game.Replay();
    }

    [Fact]
    public async Task CreatedGoldEarnsOneEntrySkillPerObjectWithoutReadyingCrew()
    {
        using var creation = CreateFromSpell(Money, Gold);
        using var entry = new EntryTimingScope(new EntryDefinition(Gold, AsIEnter: new(IsExhausted: false),
            Trigger: new(EntryTimingScope.WhenEnter, "DRAW", 1)));
        var state = Place(CrewEquipmentPlayObserverTests.Position(), "ALLY", "OGN·010/298", "P1", "BATTLEFIELD", "BF");
        var game = new Driver(Place(state, "PLAY", Money, "P1", "HAND"));
        await game.Act("P1", new PlayCardCommand("PLAY", Money, ["ALLY"]));
        await game.Top();
        OnlySpellPlayed(game, "PLAY");
        var gold = ConquestTokenTriggerTests.Gold(game.State);
        Assert.Equal(2, gold.Length);
        Assert.Equal(gold.Order(), game.State.TriggerQueue.Select(t => t.SourceObjectId).Order());
        Assert.All(game.State.TriggerQueue, t => {
            Assert.Equal(EntryTimingScope.WhenEnter, t.UnitEvent!.Timing);
            Assert.Equal(Gold, t.UnitEvent.TokenFactoryCardNo);
            Assert.Equal(new ObjectLocationState("P1", "BASE"), t.UnitEvent.Here);
            Assert.False(game.State.CardObjects[t.SourceObjectId].IsExhausted);
        });
        await game.ColdCheckpoint();
        await CrewEquipmentPlayObserverTests.Drain(game);
        Assert.Equal(2, game.Events().Count(e => e.Event.Kind == "CARD_DRAWN"));
        Assert.True(game.State.CardObjects["UNIT"].IsExhausted);
        await game.Replay();
    }

    [Fact]
    public async Task CreatedLegendTokenStillEntersForVexAndIsNotAPlayForLillia()
    {
        using var creation = new TokenCreationScope(new CreateTokenInstruction("UNL-189/219", "CREATE_FAERIE",
            P6TokenFactoryCatalog.FaerieTokenCardNo));
        var game = new Driver(Place(LilliaTokenPlayTriggerTests.Position(Lillia),
            "VEX", "UNL-150/219", "P2", "BATTLEFIELD", "OTHER"));
        await game.Act("P1", new LegendActCommand("LEGEND", LegendActionAbilityCatalog.LilliaLegendAbilityId, [], ["SPEND_MANA:4"]));
        await game.Top();
        var token = Assert.Single(game.State.CardObjects.Values, TokenObjectRules.IsToken);
        Assert.Equal("VEX", Assert.Single(game.State.StackItems).SourceObjectId);
        Assert.Empty(game.State.TriggerQueue);
        Assert.Empty(game.State.CardPlays.Finalized);
        Assert.Empty(game.State.CardPlays.Resolved);
        await game.ColdCheckpoint();
        await game.Top();
        Assert.Contains("STUNNED", game.State.CardObjects[token.ObjectId].UntilEndOfTurnEffects);
        Assert.Equal(4, game.State.CardObjects["UNIT"].Power);
        await game.Replay();
    }

    [Fact]
    public async Task CreateAtTheTargetBattlefieldDoesNotSpendItsFirstPermanentPlay()
    {
        const string muster = "RAD·007/167";
        using var creation = CreateFromSpell(muster, "OGN·271/298");
        var initial = Place(VenUnitEntryBasicTests.Position(muster), "ENEMY", "OGN·219/298", "P2", "BATTLEFIELD", "OTHER");
        var game = new Driver(initial with { CardObjects = new Dictionary<string, CardObjectState>(initial.CardObjects) {
            ["OTHER"] = initial.CardObjects["OTHER"] with { CardNo = "UNL-218/219" } } });
        await game.Act("P1", new PlayCardCommand("UNIT", muster, ["OTHER"]));
        await game.Top();
        OnlySpellPlayed(game, "UNIT");
        var tokens = game.State.CardObjects.Values.Where(TokenObjectRules.IsToken).ToArray();
        Assert.Equal(3, tokens.Length);
        Assert.All(tokens, t => Assert.Equal(new ObjectLocationState("P1", "BATTLEFIELD", "OTHER"),
            game.State.ObjectLocations[t.ObjectId]));
        Assert.DoesNotContain(game.State.UntilEndOfTurnEffects, e => e.StartsWith("PLAYED_PERMANENT_TO_BATTLEFIELD_THIS_TURN:"));
        Assert.DoesNotContain(CoreRuleEngine.BattlefieldPermanentPlayUse("P1", "OTHER"), game.State.UntilEndOfTurnEffects);
        Assert.Null(game.State.PendingPayment);
        Assert.DoesNotContain(game.Events(), e => e.Event.Kind == "TRIGGER_QUEUED");
        await game.ColdCheckpoint();
        await game.Replay();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OnlyTheMarkedEntrySkillCreatesInsteadOfPlayingItsGold(bool marked)
    {
        const string source = "OGN·219/298";
        using var entry = new EntryTimingScope(new EntryDefinition(source, Trigger: new(
            EntryTimingScope.WhenEnter, "CREATE_EQUIPMENT_TOKEN", 1, CreatedTokenFactoryCardNo: Gold)));
        using var creation = new TokenCreationScope(new CreateTokenInstruction(source, CoreRuleEngine.UnitEventEffect,
            Gold, marked ? EntryTimingScope.WhenEnter : "PLAY"));
        var game = new Driver(Place(CrewEquipmentPlayObserverTests.Position(), "PLAY", source, "P1", "HAND"));
        await game.Act("P1", new PlayCardCommand("PLAY", source, []));
        Assert.Equal(EntryTimingScope.WhenEnter, Assert.Single(game.State.StackItems).UnitEvent!.Timing);
        await game.Top();
        var id = Assert.Single(ConquestTokenTriggerTests.Gold(game.State));
        var placement = Assert.Single(game.Events(), e => e.Event.Kind == "EQUIPMENT_TOKEN_CREATED");
        Assert.Equal(marked, placement.Event.Payload.ContainsKey("tokenInstruction"));
        if (marked)
        {
            Assert.Equal(Gold, game.State.CardObjects[id].TokenFactoryCardNo);
            Assert.Empty(game.State.StackItems);
        }
        else
        {
            Assert.Equal("FRIENDLY_EQUIPMENT_PLAYED", Assert.Single(game.State.StackItems).UnitEvent!.Timing);
            await game.Top();
        }
        Assert.Equal(marked, game.State.CardObjects["UNIT"].IsExhausted);
        await game.Replay();
    }
}
