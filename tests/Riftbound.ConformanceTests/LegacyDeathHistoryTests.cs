using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

public sealed class LegacyDeathHistoryTests
{
    private const string Elephant = "UNL-008/219", Spirit = "RAD·005/167";
    private const string KillUnit = "OGN·229/298", KillGear = "VEN·003";

    private static MatchState Hand(MatchState state, string id, string no)
        => RadGearTestPosition.Put(state, id, no, "P1", "HAND");

    private static async Task Cast(Driver game, string id, string no, string target)
    {
        await game.Act("P1", new PlayCardCommand(id, no, [target]));
        await game.Top();
    }

    // Full accepted streams including the destruction, on unmodified e78a00e17.
    [Theory]
    [InlineData(Elephant, KillUnit, "ENEMY", "27bee84f81f847ec6902976c2cce1607d788fcf32d0e8aea4de69a74fa50a675")]
    [InlineData(Spirit, KillGear, "GEAR", "a4d28a55ae818f45b8c7003e62c59fb13dab98fd6a25e4985db761d75f42548c")]
    public async Task ExistingReadyEntryConditionsKeepTheirEntireEventStream(string card, string spell, string target, string expected)
    {
        foreach (var enabled in new[] { false, true })
        {
            using var scope = enabled ? MadChemistPreview.Open() : null;
            var game = new Driver(Hand(VenUnitEntryBasicTests.Position(card), "KILL", spell));
            await Cast(game, "KILL", spell, target);
            await game.Act("P1", new PlayCardCommand("UNIT", card, []));
            Assert.False(game.State.CardObjects["UNIT"].IsExhausted);
            Assert.Equal(enabled, game.State.DeathLedger.Permanents is not null);
            Assert.Equal(expected, MatchStateHasher.HashValue(game.Events()));
            await game.Replay();
        }
    }

    // All accepted events through the turn change, recorded without a scope on main 928d76883.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RenataKeepsHerFullTokenDeathAndEndStepEventStream(bool preview)
    {
        using var scope = preview ? MadChemistPreview.Open() : null;
        Assert.True(PrintedCardFactory.TryCreate("LEGEND", "P1", "SFD·201/221", out var renata));
        var initial = WithToken(WithLegend("P1", renata), "BOT", Bot, "P1");
        var game = new Driver(Hand(initial, "KILL", KillUnit));
        await Cast(game, "KILL", KillUnit, "BOT");
        await game.Act("P1", new EndTurnCommand());
        Assert.Equal("P2", game.State.TurnPlayerId);
        Assert.Null(game.State.PendingCardChoice);
        Assert.Equal("4063575011c1178b9920e74d9f523aedcd92b1972d0e2ac8b0d40c83a274d7fb",
            MatchStateHasher.HashValue(game.Events()));
        await game.Replay();
    }

    private const string Bot = "SFD·T01", Scrap = "LGC·T06", Body = "OGN·219/298";

    private static async Task<MatchState> WithChemist(string player = "P1", string print = MadChemistPreview.Original)
        => WithLegend(player, PrintedCardFactory.Create("LEGEND", player, await MadChemistPreview.Print(print)));

    private static MatchState WithLegend(string player, CardObjectState legend)
    {
        var state = VenUnitEntryBasicTests.Position(Body);
        return state with {
            CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) { ["LEGEND"] = legend },
            ObjectLocations = new Dictionary<string, ObjectLocationState>(state.ObjectLocations) { ["LEGEND"] = new(player, "LEGEND") },
            PlayerZones = new Dictionary<string, PlayerZones>(state.PlayerZones) {
                [player] = state.PlayerZones[player] with { LegendZone = ["LEGEND"] } } };
    }

    internal static MatchState WithToken(MatchState state, string id, string print, string controller, string? owner = null)
    {
        Assert.True(P6TokenFactoryCatalog.TryGetByCardNo(print, out var factory));
        return state with {
            CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
                [id] = factory.CreateObject(id, owner ?? controller, controller) },
            ObjectLocations = new Dictionary<string, ObjectLocationState>(state.ObjectLocations) { [id] = new(controller, "BASE") },
            PlayerZones = new Dictionary<string, PlayerZones>(state.PlayerZones) {
                [controller] = state.PlayerZones[controller] with { Base = [..state.PlayerZones[controller].Base, id] } } };
    }

    private static PermanentDeath[] Deaths(MatchState state, string player = "P1")
        => CoreRuleEngine.FriendlyDeathsThisTurn(state, player).ToArray();

    [Theory]
    [InlineData("P1", MadChemistPreview.Original)]
    [InlineData("P1", MadChemistPreview.Alternate)]
    [InlineData("P2", MadChemistPreview.Original)]
    [InlineData("P2", MadChemistPreview.Alternate)]
    public async Task FriendlyTokenDeathUsesItsControllerOnEitherPlayersEndStep(string player, string print)
    {
        using var scope = MadChemistPreview.Open();
        var owner = player == "P1" ? "P2" : "P1";
        var initial = WithToken(await WithChemist(player, print), "BOT", Bot, player, owner);
        var game = new Driver(Hand(initial, "KILL", KillUnit));
        var turn = game.State.TurnNumber;
        await Cast(game, "KILL", KillUnit, "BOT");
        var death = Assert.Single(Deaths(game.State, player));
        Assert.True(death.WasUnit && death.WasToken && !death.WasEquipment);
        Assert.Equal(new ObjectBinding("BOT", initial.CardObjects["BOT"].ObjectGeneration), death.Permanent);
        Assert.Empty(Deaths(game.State, owner));
        Assert.False(game.State.CardObjects.ContainsKey("BOT"));
        Assert.Single(game.Events(), e => e.Event.Kind == "TOKEN_CEASED_TO_EXIST");
        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var restored = JsonSerializer.Deserialize<MatchState>(JsonSerializer.Serialize(game.State, json), json)!;
        Assert.Equal(MatchStateHasher.Hash(game.State), MatchStateHasher.Hash(restored));
        Assert.Equal(death, Assert.Single(Deaths(restored, player)));
        ArmamentMightTests.PublicRecovery(restored);
        var withoutHistory = restored with { DeathLedger = restored.DeathLedger with { Permanents = null } };
        static string PublicView(MatchState state) => MatchStateHasher.HashValue(new {
            Players = ResolutionResult.BuildSnapshots(state), Spectator = ResolutionResult.BuildSpectatorSnapshot(state),
            Prompts = ResolutionResult.BuildPrompts(state) });
        Assert.Equal(PublicView(withoutHistory), PublicView(restored));
        await game.ColdCheckpoint();
        await game.Act("P1", new EndTurnCommand());
        var window = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Equal(player, window.PlayerId);
        Assert.Equal("LEGEND", window.SourceObjectId);
        var target = player == "P1" ? "ALLY" : "ENEMY";
        Assert.Equal([target], window.LegalObjectIds);
        await game.Act(player, new ChooseCardsCommand(window.ChoiceId, window.ChoiceWindow, [target]));
        Assert.Equal(0, game.State.CardObjects[target].MightCounterCount);
        await game.ColdCheckpoint();
        var stack = Assert.Single(game.State.StackItems);
        Assert.Equal("LEGEND", stack.SourceObjectId);
        Assert.DoesNotContain(stack.SourceObjectId, stack.StackItemId);
        var context = Assert.IsType<UnitEventContext>(stack.UnitEvent);
        Assert.Equal(print, context.CardNo);
        Assert.Same(MadChemistPreview.Skill, CoreRuleEngine.UnitEventSpecForContext(context));
        await game.Top();
        Assert.Equal(1, game.State.CardObjects[target].MightCounterCount);
        Assert.Equal(turn + 1, game.State.TurnNumber);
        Assert.Empty(Deaths(game.State, player));
        await game.Act("P2", new EndTurnCommand());
        Assert.Single(game.Events(), e => e.Event.Kind == "MIGHT_COUNTERS_PLACED");
        await game.Replay();
    }

    [Fact]
    public async Task PaymentAndTokenCleanupRecordOneGearDeathEachAndOneEndSkill()
    {
        using var scope = MadChemistPreview.Open();
        using var creation = new TokenCreationScope(new CreateTokenInstruction(Body, CoreRuleEngine.UnitEventEffect, Scrap));
        var initial = WithToken(await WithChemist(print: MadChemistPreview.Alternate), "BOT", Bot, "P1");
        var game = new Driver(WithToken(WithToken(initial, "A", Scrap, "P1"), "B", Scrap, "P1"));
        foreach (var id in new[] { "A", "B" })
        {
            await game.Act("P1", new ActivateAbilityCommand(id, P4ActivatedAbilityCatalog.ScrapResourceAbilityId, []));
            await game.ColdCheckpoint();
        }
        var deaths = Deaths(game.State);
        Assert.Equal(2, CoreRuleEngine.FriendlyEquipmentDeathsThisTurn(game.State, "P1"));
        Assert.All(deaths, d => Assert.True(d.WasToken && !d.WasUnit));
        Assert.Empty(game.State.DeathLedger.Counts);
        Assert.Equal(2, game.Events().Count(e => e.Event.Kind == "EQUIPMENT_DESTROYED"));
        Assert.Equal(2, game.Events().Count(e => e.Event.Kind == "TOKEN_CEASED_TO_EXIST"));
        await game.Act("P1", new EndTurnCommand());
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Equal(1, choice.RequiredCount);
        Assert.Equal(1, choice.MaxCount);
        Assert.Equal(["ALLY", "BOT"], choice.LegalObjectIds.Order());
        await game.ColdCheckpoint();
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["BOT"]));
        await game.Top();
        Assert.Equal(1, game.State.CardObjects["BOT"].MightCounterCount);
        Assert.Equal(0, game.State.CardObjects["ALLY"].MightCounterCount);
        Assert.Single(game.Events(), e => e.Event.Kind == "MIGHT_COUNTERS_PLACED");
        Assert.Empty(Deaths(game.State));
        await game.Replay();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ConfirmedScrapPaymentSurvivesPendingReplacementWithoutRecounting(bool replace)
    {
        using var scope = MadChemistPreview.Open();
        using var creation = new TokenCreationScope(new CreateTokenInstruction(Body, CoreRuleEngine.UnitEventEffect, Scrap));
        var initial = ReplacementResourceTests.AddResource(OfficialSettReplacementTests.Position(), Scrap);
        var opened = await OfficialSettReplacementTests.Open(initial);
        Assert.Empty(Deaths(opened.State, "P2"));
        var paid = await ReplacementResourceTests.Resource(opened.State);
        var restored = OfficialInsightAndSpellLockTests.Restore(paid.State);
        var scrap = Assert.Single(Deaths(restored, "P2"));
        Assert.True(scrap.WasEquipment && scrap.WasToken);
        var done = await OfficialSettReplacementTests.Choose(restored, replace ? "D" : "DECLINE");
        Assert.Equal(scrap, Assert.Single(Deaths(done.State, "P2"), d => d.WasEquipment));
        Assert.Equal(replace ? 0 : 1, Deaths(done.State, "P2").Count(d => d.WasUnit));
        Assert.DoesNotContain(done.Events, e => e.Kind == "EQUIPMENT_DESTROYED");
        OfficialInsightAndSpellLockTests.Restore(done.State);
    }

    [Fact]
    public async Task OneEquipmentUnitDeathCountsOnceForEachType()
    {
        using var scope = MadChemistPreview.Open();
        var game = new Driver(Hand(OriannaLegendEquipmentUnitTests.Position(), "KILL", KillGear));
        await OriannaLegendEquipmentUnitTests.BeginMain(game);
        await OriannaLegendEquipmentUnitTests.Select(game, "GEAR");
        await OriannaLegendEquipmentUnitTests.Pay(game);
        await game.Top();
        await game.TapRunes("P1", ["RUNE-1", "RUNE-2"]);
        await game.Act("P1", new RecycleRuneCommand("RED"));
        await Cast(game, "KILL", KillGear, "GEAR");
        var d = Assert.Single(Deaths(game.State));
        Assert.True(d.WasEquipment && d.WasUnit && !d.WasToken);
        Assert.Equal(1, CoreRuleEngine.FriendlyEquipmentDeathsThisTurn(game.State, "P1"));
        Assert.Equal(1, game.State.DeathLedger.Counts["P1"]);
        await game.Replay();
    }

    [Fact]
    public async Task FriendlyTokenDeathWithNoSurvivingFriendlyUnitDoesNotBlockTurnChange()
    {
        using var scope = MadChemistPreview.Open();
        var initial = WithToken(await WithChemist(), "BOT", Bot, "P1");
        var game = new Driver(Hand(Hand(initial, "FIRST", KillUnit), "SECOND", KillUnit));
        await Cast(game, "FIRST", KillUnit, "ALLY");
        await Cast(game, "SECOND", KillUnit, "BOT");
        Assert.Contains(Deaths(game.State), d => d.WasToken);
        await game.Act("P1", new EndTurnCommand());
        Assert.Null(game.State.PendingCardChoice);
        Assert.Equal("P2", game.State.TurnPlayerId);
        Assert.DoesNotContain(game.Events(), e => e.Event.Kind == "MIGHT_COUNTERS_PLACED");
        await game.Replay();
    }

    [Fact]
    public async Task EndSkillCannotPlaceCounterOnTargetReturnedToHandInResponse()
    {
        using var scope = MadChemistPreview.Open();
        var initial = WithToken(await WithChemist(), "BOT", Bot, "P1");
        var game = new Driver(Hand(Hand(initial, "KILL", KillUnit), "RETURN", "OGN·104/298"));
        await Cast(game, "KILL", KillUnit, "BOT");
        await game.Act("P1", new EndTurnCommand());
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["ALLY"]));
        await Cast(game, "RETURN", "OGN·104/298", "ALLY");
        await game.ColdCheckpoint();
        await game.Top();
        Assert.Contains("ALLY", game.State.PlayerZones["P1"].Hand);
        Assert.DoesNotContain(game.Events(), e => e.Event.Kind == "MIGHT_COUNTERS_PLACED");
        await game.Replay();
    }

    [Fact]
    public async Task SimultaneousDeathsAreDistinctAndDuplicateOccurrencesCannotBeRestored()
    {
        using var scope = MadChemistPreview.Open();
        var initial = Hand(VenUnitEntryBasicTests.Position(Body), "AOE", "OGN·133/298");
        foreach (var id in new[] { "A", "B" })
            initial = LocalDestructionRecallTests.At(WithToken(initial, id, P6TokenFactoryCatalog.WarhawkTokenCardNo, "P1"),
                id, "P1", "BATTLEFIELD", "BF");
        var game = new Driver(initial);
        await game.Act("P1", new PlayCardCommand("AOE", "OGN·133/298", []));
        await game.Top();
        var deaths = Deaths(game.State);
        Assert.Equal(["A", "B"], deaths.Select(d => d.Permanent.ObjectId).Order());
        Assert.All(deaths, d => Assert.True(d.WasToken && d.WasUnit));
        Assert.Equal(deaths[0].OriginTick, deaths[1].OriginTick);
        Assert.NotEqual(deaths[0].Ordinal, deaths[1].Ordinal);
        var duplicate = game.State.DeathLedger with { Permanents = [deaths[0], deaths[0]] };
        Assert.Contains("invalid turn permanent death history",
            OfficialInsightAndSpellLockTests.Errors(game.State with { DeathLedger = duplicate }));
        await game.Replay();
    }

    [Fact]
    public async Task ReplayedUnitDiesTwiceButNeitherDeathQualifiesAsAToken()
    {
        using var scope = MadChemistPreview.Open();
        var initial = await WithChemist();
        var game = new Driver(Hand(Hand(Hand(initial, "FIRST", KillUnit), "PLAY", "OGN·198/298"), "SECOND", KillUnit));
        await Cast(game, "FIRST", KillUnit, "ALLY");
        await Cast(game, "PLAY", "OGN·198/298", "ALLY");
        await game.Act("P1", new PlayCardCommand("ALLY", Body, [], Destination: "BASE"));
        await Cast(game, "SECOND", KillUnit, "ALLY");
        var deaths = Deaths(game.State);
        Assert.Equal(2, deaths.Length);
        Assert.All(deaths, d => Assert.True(d.Permanent.ObjectId == "ALLY" && d.WasUnit && !d.WasToken));
        Assert.True(deaths[1].Permanent.Generation > deaths[0].Permanent.Generation);
        await game.Act("P1", new EndTurnCommand());
        Assert.Equal("P2", game.State.TurnPlayerId);
        await game.Replay();
    }

    [Theory]
    [InlineData("PLAY", "P1", KillUnit)]
    [InlineData(TurnDeathScope.FriendlyTokenEnd, "P2", KillUnit)]
    [InlineData(TurnDeathScope.FriendlyTokenEnd, "P1", "OGN·104/298")]
    public async Task UnmarkedAbilityEnemyDeathAndReturnNeverTrigger(string timing, string controller, string spell)
    {
        using var scope = timing == TurnDeathScope.FriendlyTokenEnd ? MadChemistPreview.Open()
            : new TurnDeathScope((MadChemistPreview.Original, MadChemistPreview.Skill with { Timing = timing }));
        var initial = WithToken(await WithChemist(), "BOT", Bot, controller);
        var game = new Driver(Hand(initial, "SPELL", spell));
        await Cast(game, "SPELL", spell, "BOT");
        Assert.Single(game.Events(), e => e.Event.Kind == "TOKEN_CEASED_TO_EXIST");
        Assert.Empty(Deaths(game.State));
        if (controller == "P2") Assert.True(Assert.Single(Deaths(game.State, "P2")).WasToken);
        else Assert.Null(game.State.DeathLedger.Permanents);
        await game.Act("P1", new EndTurnCommand());
        Assert.Equal("P2", game.State.TurnPlayerId);
        Assert.Null(game.State.PendingCardChoice);
        await game.Replay();
    }
}
