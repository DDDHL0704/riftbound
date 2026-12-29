using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;
using static Riftbound.ConformanceTests.RadGearTestPosition;

namespace Riftbound.ConformanceTests;

public sealed class LegacyTryndamereTests
{
    // Accepted VEN·067 events on 6b22eab88 before adding the preview.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExistingScoreSkillKeepsItsEntireEventStream(bool enabled)
    {
        using var scope = enabled ? Open(await Print()) : null;
        using var skill = enabled ? Survival() : null;
        const string cosmos = "VEN·067";
        var game = new Driver(HandDiscardObserverTests.Put(VenUnitEntryBasicTests.Position(cosmos),
            "EXTRA", "UNL-085/219", "P1", "BASE"));
        await game.Act("P1", new PlayCardCommand("UNIT", cosmos, []));
        await game.Act("P1", new EndTurnCommand());
        await game.Act("P2", new EndTurnCommand());
        var choice = game.State.PendingCardChoice!;
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["ALLY", "GEAR", "EXTRA"]));
        await game.Top();
        Assert.Single(game.Events(), e => e.Event.Kind == "SCORE_GAINED");
        Assert.Null(game.State.CardPlays.AbilityPlays);
        Assert.Equal("617e815f0d8eba10af0fc8709727f206a2806aeabe15ce9f9259621af9b9cfc0",
            MatchStateHasher.HashValue(game.Events()));
        await game.Replay();
    }

    private const string No = "LGC·029/239", Field = "BATTLEFIELD:BF";
    private const string Burn = "OGS·003/024", Ray = "OGN·009/298";

    private static async Task<OfficialCard> Print()
    {
        var preview = await OfficialCardCatalogLoader.LoadFromFileAsync(
            Path.Combine(AppContext.BaseDirectory, "Fixtures", "lgc.en-US.json"));
        return Assert.Single(preview.Cards, c => c.CardNo == No);
    }

    // fest-10.jpg. Count this survival ability only, not other cards or skills.
    private static PreviewCardScope Open(OfficialCard print) => new(print,
        new(No, print.CardName, print.Energy!.Value, "PLAY_GANKING_UNIT", 0, 0,
            PlaysSourceToBaseAsUnit: true, SourceUnitPower: print.Power!.Value, SourceUnitTags: "游走"));

    private static BattlefieldSurvivalScope Survival() => new((No,
        new UnitEventAbilitySpec(BattlefieldSurvivalScope.Timing, MightCounterRules.PutOnSelf, 1)
            { GainPointOnPlayNumber = 3 }));

    private static MatchState Position(OfficialCard print)
    {
        var state = LocalDestructionRecallTests.At(VenUnitEntryBasicTests.Position("OGN·219/298"),
            "ALLY", "P1", "BATTLEFIELD", "BF");
        state = state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            ["UNIT"] = PrintedCardFactory.Create("UNIT", "P1", print) } };
        for (var n = 1; n <= 4; n++)
            state = Put(state, "HIT" + n, n == 4 ? Ray : Burn, "P1", "HAND");
        return state;
    }

    [Fact]
    public async Task OnlyTheReviewedScopeCanPlayThePreview()
    {
        var print = await Print();
        Assert.Equal("Tryndamere", print.CardName);
        Assert.Equal("Wrathful", print.SubTitle);
        Assert.Equal("[Ganking] (I can move from battlefield to battlefield.)\n"
            + "When I’m dealt damage and survive, if I’m at a battlefield → Put a +1 [Might] counter on me. "
            + "Then, if this is the third time you’ve played this ability this turn, you gain 1 point.", print.CardEffect);
        var initial = Position(print);
        var play = new PlayCardCommand("UNIT", No, [], Destination: Field);
        await Reject(initial, "P1", play);
        using (Open(print))
        using (Survival())
        {
            Assert.DoesNotContain((await OfficialCardCatalog.LoadRuntimeAsync()).Cards, c => c.CardNo == No);
            Assert.DoesNotContain(CardBehaviorRegistry.GetAll(), b => b.CardNo == No);
            Assert.False(PrintedCardFactory.TryCreate("UNIT", "P1", No, out _));
            var game = new Driver(initial);
            await game.PlayQuoted("P1", play);
            Assert.Equal(13, game.State.RunePools["P1"].Mana);
            Assert.Equal(initial.RunePools["P1"].TotalStoredPower - 1, game.State.RunePools["P1"].TotalStoredPower);
            Assert.Contains("游走", game.State.CardObjects["UNIT"].Tags);
            Assert.Equal(8, game.State.CardObjects["UNIT"].Power);
        }
        Assert.False(CardBehaviorRegistry.TryGetByCardNo(No, out _));
        await Reject(initial, "P1", play);
    }

    [Fact]
    public async Task APreviewUnitKeepsItsPrintedIdentityWhenLeavingAsACopy()
    {
        var print = await Print();
        Assert.False(CopyCharacteristics.IsUnitFace(No));
        using (Open(print))
        {
            var state = Position(print);
            state = Put(state, "GLASSES", "VEN·137", "P1", "BASE");
            state = Put(state, "RETURN", "OGN·104/298", "P1", "HAND");
            var game = new Driver(state);
            Assert.True(CopyCharacteristics.IsUnitFace(No));
            await game.PlayQuoted("P1", new PlayCardCommand("UNIT", No, [], Destination: "BASE"));
            await TokenDepartureTests.CopyWithGlasses(game, "UNIT", "ALLY");
            await game.Act("P1", new PlayCardCommand("RETURN", "OGN·104/298", ["UNIT"]));
            await game.Top();
            Assert.Contains("UNIT", game.State.PlayerZones["P1"].Hand);
            Assert.Equal(No, game.State.CardObjects["UNIT"].CardNo);
            await game.ColdCheckpoint();
            await game.Replay();
        }
        Assert.False(CopyCharacteristics.IsUnitFace(No));
    }

    private static async Task Hit(Driver game, int n, string target = "UNIT")
    {
        await game.Act("P1", new PlayCardCommand("HIT" + n, n == 4 ? Ray : Burn, [target]));
        await game.Top();
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task OnlyThirdPlayScoresAfterTheCounterUsingNormalPointRules(bool prevented, bool winning)
    {
        var print = await Print();
        using var scope = Open(print);
        using var skill = Survival();
        var initial = Position(print);
        if (prevented) initial = Put(initial, "TIANNA", "SFD·060/221", "P2", "BATTLEFIELD", "OTHER");
        var start = winning ? 7 : 0;
        initial = initial with { PlayerScores = new Dictionary<string, int> { ["P1"] = start, ["P2"] = 0 } };
        var game = new Driver(initial);
        await game.PlayQuoted("P1", new PlayCardCommand("UNIT", No, [], Destination: Field));
        for (var n = 1; n <= (winning ? 3 : 4); n++)
        {
            await Hit(game, n);
            var item = Assert.Single(game.State.StackItems);
            Assert.Equal(BattlefieldSurvivalScope.Timing, item.UnitEvent?.Timing);
            var plays = game.State.CardPlays.AbilityPlays!;
            Assert.Equal(n, plays.Count);
            Assert.Equal(item.StackItemId, plays[^1].PlayId);
            Assert.Equal(n, plays.DistinctBy(p => p.PlayId).Count());
            Assert.Equal(n + 1, game.State.CardPlays.Finalized.Count);
            Assert.Equal(n + 1, game.State.CardPlays.Resolved.Count);
            Assert.Equal(n - 1, game.State.CardObjects["UNIT"].MightCounterCount);
            MatchState? resumed = null;
            if (n == 3)
            {
                Assert.Equal(start, game.State.PlayerScores["P1"]);
                Assert.Null(game.State.WinnerPlayerId);
                var restored = OfficialInsightAndSpellLockTests.Restore(game.State);
                Assert.Equal(plays, restored.CardPlays.AbilityPlays);
                resumed = (await OfficialInsightAndSpellLockTests.ResolveTop(restored)).State;
                await game.ColdCheckpoint();
            }
            var first = game.Events().Length;
            await game.Top();
            var events = game.Events().Skip(first).ToArray();
            var counter = Assert.Single(events, e => e.Event.Kind == "MIGHT_COUNTERS_PLACED");
            Assert.Equal(n, game.State.CardObjects["UNIT"].MightCounterCount);
            var scores = events.Where(e => e.Event.Kind is "SCORE_GAINED" or "SCORE_GAIN_PREVENTED").ToArray();
            if (n == 3)
            {
                Assert.Equal(MatchStateHasher.Hash(resumed!), MatchStateHasher.Hash(game.State));
                var score = Assert.Single(scores);
                Assert.Equal(prevented ? "SCORE_GAIN_PREVENTED" : "SCORE_GAINED", score.Event.Kind);
                Assert.True(counter.Sequence < score.Sequence);
                Assert.Equal(1, score.Event.Payload["amount"]);
                await game.ColdCheckpoint();
            }
            else Assert.Empty(scores);
            Assert.Equal(start + (n >= 3 && !prevented ? 1 : 0), game.State.PlayerScores["P1"]);
        }
        Assert.Equal(winning ? "P1" : null, game.State.WinnerPlayerId);
        await game.Replay();
    }

    [Fact]
    public async Task TwoSourcesHaveSeparateOrdinalsAndTheHistoryClearsWithTheTurn()
    {
        var print = await Print();
        using var scope = Open(print);
        using var skill = Survival();
        var initial = Position(print);
        initial = initial with {
            RunePools = new Dictionary<string, RunePool>(initial.RunePools) { ["P1"] = new(24, 20) },
            CardObjects = new Dictionary<string, CardObjectState>(initial.CardObjects) {
                ["SECOND"] = PrintedCardFactory.Create("SECOND", "P1", print) } };
        var game = new Driver(RadUnitEffectTestFixture.Place(initial, "SECOND", "P1", "HAND"));
        foreach (var id in new[] { "UNIT", "SECOND" })
            await game.Act("P1", new PlayCardCommand(id, No, [], Destination: Field));
        for (var n = 1; n <= 4; n++)
        {
            await Hit(game, n, n == 2 ? "SECOND" : "UNIT");
            await game.Top();
            Assert.Equal(n == 4 ? 1 : 0, game.Events().Count(e => e.Event.Kind == "SCORE_GAINED"));
        }
        Assert.Equal(3, game.State.CardObjects["UNIT"].MightCounterCount);
        Assert.Equal(1, game.State.CardObjects["SECOND"].MightCounterCount);
        await game.Act("P1", new EndTurnCommand());
        Assert.Null(game.State.CardPlays.AbilityPlays);
        await game.ColdCheckpoint();
        await game.Act("P2", new EndTurnCommand());
        await game.Act("P1", new MoveUnitCommand("UNIT", Field, "BATTLEFIELD:OTHER", ["ROAM"]));
        Assert.Equal("OTHER", game.State.ObjectLocations["UNIT"].BattlefieldObjectId);
        Assert.Equal(3, game.State.CardObjects["UNIT"].MightCounterCount);
        Assert.Null(game.State.CardPlays.AbilityPlays);
        await game.Replay();
    }

    [Theory]
    [InlineData("BASE", true)]
    [InlineData(Field, false)]
    public async Task NeitherSurvivalAtBaseNorLethalDamagePlaysTheSkill(string destination, bool shield)
    {
        var print = await Print();
        using var scope = Open(print);
        using var skill = Survival();
        var initial = Put(Position(print), "SPARK", "OGS·022/024", "P1", "HAND");
        if (shield) initial = Put(initial, "SHIELD", "VEN·126", "P1", "HAND");
        var game = new Driver(initial);
        await game.Act("P1", new PlayCardCommand("UNIT", No, [], Destination: destination));
        if (shield)
        {
            await game.Act("P1", new PlayCardCommand("SHIELD", "VEN·126", ["UNIT"]));
            await game.Top();
        }
        await game.Act("P1", new PlayCardCommand("SPARK", "OGS·022/024", ["UNIT"]));
        await game.Top();
        if (shield) Assert.Equal(1, game.State.CardObjects["UNIT"].Damage);
        else Assert.Contains("UNIT", game.State.PlayerZones["P1"].Graveyard);
        Assert.Empty(game.State.StackItems);
        Assert.Null(game.State.CardPlays.AbilityPlays);
        Assert.Equal(0, game.State.CardObjects["UNIT"].MightCounterCount);
        await game.Replay();
    }
}
