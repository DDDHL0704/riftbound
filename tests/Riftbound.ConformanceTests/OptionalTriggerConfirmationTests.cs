using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

// CN 383.3.a, 383.3.b and 355.10.a: whether a "you may" trigger is used, which public graveyard card it names and
// what is paid for it are settled while it is confirmed. Only its other instructions wait for responses.
public sealed class OptionalTriggerConfirmationTests
{
    private const string Kaisa = "OGN·112/298";
    private const string Fizz = "SFD·140/221";
    private const string Rumble = "SFD·026/221";
    private const string Spell = "OGN·048/298";
    private const string Mech = "SFD·075/221";
    private const string Revival = "UNL-142/219";
    private const string Return = "OGN·104/298";

    private static MatchState Position(string host)
    {
        var state = RadGearTestPosition.Put(RadGearTestPosition.Create("OGN·296/298"),
            "HOST", host, "P1", host == Fizz ? "HAND" : "BASE");
        foreach (var (id, card) in new[] { ("SPELL0", Spell), ("SPELL1", Spell), ("EXPENSIVE", "OGN·083/298"), ("MECH0", Mech), ("MECH1", Mech) })
            state = RadGearTestPosition.Put(state, id, card, "P1", "GRAVEYARD");
        state = RadGearTestPosition.Put(state, "RESPONSE", "UNL-103/219", "P2", "HAND");
        // The conquest brings the score to three, so Kai'Sa may name a two-cost spell but not the four-cost one.
        return state with { PlayerScores = new Dictionary<string, int>(state.PlayerScores) { ["P1"] = 2 } };
    }

    private static async Task<PendingCardChoiceState> Trigger(Driver game, string host)
    {
        if (host == Fizz) await game.Act("P1", new PlayCardCommand("HOST", Fizz, []));
        else await Conquer(game, "HOST");
        return Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
    }

    private static async Task Conquer(Driver game, params string[] units)
    {
        await game.Act("P1", new MoveUnitCommand(units[0], "BASE", "BATTLEFIELD:OTHER", [], SourceObjectIds: units));
        await game.Act("P1", new PassFocusCommand());
        await game.Act("P2", new PassFocusCommand());
    }

    private static async Task Choose(Driver game, params string[] ids)
    {
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ids));
    }

    // P1 lets the opponent answer; the answer recycles the named card before the skill resolves.
    private static async Task RecycleInResponse(Driver game, string card)
    {
        await game.Act("P1", new PassPriorityCommand());
        await game.Act("P2", new PlayCardCommand("RESPONSE", "UNL-103/219", [card], "RECYCLE_OPPONENT_GRAVEYARD_UP_TO_3"));
        await game.Top();
        Assert.Contains(card, game.State.PlayerZones["P1"].MainDeck);
    }

    [Theory]
    [InlineData(Kaisa)]
    [InlineData("OGN·112a/298")]
    [InlineData(Fizz)]
    public async Task TheSpellIsNamedBeforeResponsesAndIsNotPlayedOnceItLeftTheGraveyard(string host)
    {
        var game = new Driver(Position(host));
        var choice = await Trigger(game, host);
        Assert.Equal(("TRIGGER_CONFIRMATION", "P1", 0, 1), (choice.ChoiceWindow, choice.PlayerId, choice.RequiredCount, choice.MaxCount));
        Assert.Equal(["SPELL0", "SPELL1"], choice.LegalObjectIds);
        Assert.Null(game.State.PriorityPlayerId);
        await Choose(game, "SPELL1");
        Assert.Equal(["SPELL1"], Assert.Single(game.State.StackItems).TargetObjectIds);
        Assert.Contains("SPELL1", JsonSerializer.Serialize(game.SnapshotFor("P2").Stack));

        await RecycleInResponse(game, "SPELL1");
        await game.Top();
        Assert.Null(game.State.PendingEffectPlay);
        Assert.Empty(game.State.StackItems);
        Assert.Contains("SPELL0", game.State.PlayerZones["P1"].Graveyard);
        Assert.DoesNotContain(game.Events(), e => e.Event.Kind == "CARD_PLAYED_FROM_GRAVEYARD");
        await game.Replay();
    }

    [Theory]
    [InlineData(Kaisa)]
    [InlineData(Fizz)]
    [InlineData(Rumble)]
    public async Task DecliningWhileConfirmingLeavesNothingToRespondTo(string host)
    {
        var initial = Position(host);
        var game = new Driver(initial);
        await Trigger(game, host);
        await Choose(game);
        Assert.Empty(game.State.StackItems);
        Assert.Null(game.State.PendingCardChoice);
        Assert.Null(game.State.PendingEffectPlay);
        Assert.Null(game.State.PriorityPlayerId);
        Assert.Contains("ALLY", game.State.PlayerZones["P1"].Base);
        Assert.Equal(initial.PlayerZones["P1"].Graveyard, game.State.PlayerZones["P1"].Graveyard);
        await game.Replay();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RumbleRecyclesTheUnitBeforeResponsesAndOnlyTheNamedMechCanBePlayed(bool recycled)
    {
        var game = new Driver(Position(Rumble));
        Assert.Equal(["MECH0", "MECH1"], (await Trigger(game, Rumble)).LegalObjectIds);
        await Choose(game, "MECH1");
        var cost = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Equal(("TRIGGER_COST_CONFIRMATION", 0, 1), (cost.ChoiceWindow, cost.RequiredCount, cost.MaxCount));
        Assert.Equal(["ALLY"], cost.LegalObjectIds);
        await Choose(game, "ALLY");
        Assert.Contains("ALLY", game.State.PlayerZones["P1"].MainDeck);
        Assert.Null(game.State.PendingEffectPlay);

        if (recycled)
        {
            await RecycleInResponse(game, "MECH1");
            await game.Top();
            Assert.Null(game.State.PendingEffectPlay);
            Assert.Empty(game.State.StackItems);
            Assert.Contains("MECH0", game.State.PlayerZones["P1"].Graveyard);
            Assert.Contains("ALLY", game.State.PlayerZones["P1"].MainDeck); // A paid cost is not returned.
            await game.Replay();
            return;
        }
        await game.Top();
        var pending = Assert.IsType<PendingEffectPlayState>(game.State.PendingEffectPlay);
        Assert.Equal(["MECH1"], pending.Sources.Keys);
        Assert.Equal(4, pending.ManaReduction); // The recycled unit's might.
        var pool = game.State.RunePools["P1"];
        await game.Act("P1", new PlayCardCommand("MECH1", Mech, []));
        Assert.Equal(pool.Mana, game.State.RunePools["P1"].Mana);
        Assert.Equal(pool.TotalPower - 1, game.State.RunePools["P1"].TotalPower);
        Assert.Contains("MECH1", game.State.PlayerZones["P1"].Base);
        Assert.Contains("MECH0", game.State.PlayerZones["P1"].Graveyard);
        await game.Replay();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RumbleIsConfirmedOnceAndOnlyWhenTheUnitIsRecycled(bool pays)
    {
        var game = new Driver(Position(Rumble));
        await Trigger(game, Rumble);
        await Choose(game, "MECH1");
        Assert.Equal("CARD_CHOICE_RESOLVED", game.Events()[^1].Event.Kind);
        Assert.DoesNotContain(game.Events(), IsConfirmation);
        await Choose(game, pays ? ["ALLY"] : []);
        Assert.Equal(pays ? 1 : 0, game.Events().Count(IsConfirmation));
        Assert.Equal(pays ? 1 : 0, game.State.StackItems.Count);
        await game.Replay();

        static bool IsConfirmation(RecoveredEvent e) => e.Event.Kind == "TRIGGER_CONFIRMED";
    }

    [Fact]
    public async Task ANewConfirmationWindowAsksInItsOwnWords()
    {
        var rumble = new Driver(Position(Rumble));
        await Trigger(rumble, Rumble);
        await Choose(rumble, "MECH1");
        Assert.StartsWith("选择回收另一名友方单位", StepLabel(rumble.State));

        var reksai = AttackDeckPlayTests.Driver(AttackDeckPlayTests.Position(), "step-label");
        await AttackDeckPlayTests.Attack(reksai, reveal: null);
        Assert.StartsWith("确认展示你主牌堆顶部的牌", StepLabel(reksai.State));
    }

    internal static string StepLabel(MatchState state)
    {
        var prompt = ResolutionResult.BuildPrompts(state)[state.PendingCardChoice!.PlayerId];
        var choose = Assert.Single(prompt.Candidates!, c => c.Action == CommandTypes.ChooseCards);
        return Assert.Single(choose.SelectionSteps!).Label;
    }

    [Fact]
    public async Task AMechThatWasPlayedAndDiedAgainIsNoLongerTheNamedCard()
    {
        var state = RadGearTestPosition.Put(Position(Rumble), "SPARE", Mech, "P1", "BASE");
        foreach (var id in new[] { "REVIVE0", "REVIVE1" }) state = RadGearTestPosition.Put(state, id, Revival, "P1", "HAND");
        var game = new Driver(state);
        await Trigger(game, Rumble);
        await Choose(game, "MECH0");
        await Choose(game, "ALLY");
        await Revive("REVIVE0", "MECH0", destroyed: "SPARE");
        await Revive("REVIVE1", "MECH1", destroyed: "MECH0");
        Assert.Contains("MECH0", game.State.PlayerZones["P1"].Graveyard);

        await game.Top();
        Assert.Null(game.State.PendingEffectPlay);
        Assert.Empty(game.State.StackItems);
        Assert.Contains("MECH0", game.State.PlayerZones["P1"].Graveyard);
        await game.Replay();

        async Task Revive(string spell, string unit, string destroyed)
        {
            await game.Act("P1", new PlayCardCommand(spell, Revival, [unit], OptionalCosts: ["DESTROY_FRIENDLY_UNIT:" + destroyed]));
            await game.Top();
            await game.Act("P1", new PlayCardCommand(unit, Mech, []));
            Assert.Contains(unit, game.State.PlayerZones["P1"].Base);
        }
    }

    [Fact]
    public async Task KaisaComparesTheNamedSpellWithTheScoreAgainAtResolution()
    {
        var game = new Driver(Position(Kaisa));
        await Trigger(game, Kaisa);
        await Choose(game, "SPELL1");
        // No published card lowers a score, so the position is changed directly.
        var done = await OfficialGraveyardRecastTests.Top(game.State with {
            PlayerScores = new Dictionary<string, int>(game.State.PlayerScores) { ["P1"] = 2 } });
        Assert.Null(done.State.PendingEffectPlay);
        Assert.Empty(done.State.StackItems);
        Assert.Contains("SPELL1", done.State.PlayerZones["P1"].Graveyard);
    }

    // The second unit is the printed card itself, or the copy of it that 镜花水月 makes.
    private static async Task<(Driver Game, string Unit)> WithSecondUnit(string card, bool copied)
    {
        var state = RadGearTestPosition.Put(Position(Rumble), "UNIT", card, "P1", "BASE");
        state = RadGearTestPosition.Put(state, "RETURN", Return, "P1", "HAND");
        var game = new Driver(RadGearTestPosition.Put(state, "COPY", "UNL-200/219", "P1", "HAND"));
        if (!copied) return (game, "UNIT");
        await game.Act("P1", new PlayCardCommand("COPY", "UNL-200/219", ["UNIT"]));
        await game.Top(); // An image is played first,
        await game.Top(); // and then becomes the copy.
        Assert.Equal(card, game.State.CardObjects["COPY-TOKEN-001"].CardNo);
        return (game, "COPY-TOKEN-001");
    }

    // Two units conquer together and the second one pays for the first one's skill. It is then a card in the deck,
    // or a copy that no longer exists, but its own skill has already triggered.
    [Theory]
    [InlineData(Kaisa, false)]
    [InlineData(Kaisa, true)]
    [InlineData(Rumble, false)]
    [InlineData(Rumble, true)]
    public async Task AUnitRecycledAsTheCostStillConfirmsItsOwnSkill(string card, bool copied)
    {
        var (game, unit) = await WithSecondUnit(card, copied);
        await Conquer(game, "HOST", unit);
        // The first skill in this order resolves first, so it is put on the chain and confirmed last.
        await game.Act("P1", new OrderTriggersCommand(OrderedTriggerIds: game.State.TriggerQueue
            .OrderBy(t => t.SourceObjectId == "HOST").Select(t => t.TriggerId).ToArray()));
        await Choose(game, "MECH1");
        await Choose(game, unit);
        Assert.Equal(!copied, game.State.CardObjects.ContainsKey(unit));

        var own = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Equal((unit, "TRIGGER_CONFIRMATION"), (own.SourceObjectId, own.ChoiceWindow));
        await Choose(game, card == Kaisa ? "SPELL0" : "MECH0");
        if (card == Rumble) await Choose(game, "HOST");
        await game.Top();
        await game.Act("P1", card == Kaisa ? new PlayCardCommand("SPELL0", Spell, []) : new PlayCardCommand("MECH0", Mech, []));
        if (card == Kaisa) await game.Top();
        Assert.Contains(card == Kaisa ? "SPELL0" : "MECH0",
            card == Kaisa ? game.State.PlayerZones["P1"].MainDeck : game.State.PlayerZones["P1"].Base);

        await game.Top();
        Assert.Equal(card == Kaisa ? 6 : 4, Assert.IsType<PendingEffectPlayState>(game.State.PendingEffectPlay).ManaReduction);
        await game.Act("P1", new PlayCardCommand("MECH1", Mech, []));
        Assert.Contains("MECH1", game.State.PlayerZones["P1"].Base);
        await game.Replay();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AConfirmedSkillOutlivesItsSource(bool copied)
    {
        var (game, unit) = await WithSecondUnit(Kaisa, copied);
        await Conquer(game, unit);
        await Choose(game, "SPELL1");
        await game.Act("P1", new PlayCardCommand("RETURN", Return, [unit]));
        await game.Top();
        Assert.Equal(!copied, game.State.PlayerZones["P1"].Hand.Contains(unit));
        Assert.Single(game.State.StackItems, item => item.SourceObjectId == unit);
        if (!copied) Assert.Contains("replay skill source is missing without its recorded token cessation", ErrorsWithoutCard(game, unit));

        await game.Top();
        await game.Act("P1", new PlayCardCommand("SPELL1", Spell, []));
        await game.Top();
        Assert.Contains("SPELL1", game.State.PlayerZones["P1"].MainDeck);
        await game.Replay();
    }

    private static IReadOnlyList<string> ErrorsWithoutCard(Driver game, string id)
    {
        var zones = game.State.PlayerZones["P1"];
        var state = game.State with {
            CardObjects = game.State.CardObjects.Where(c => c.Key != id).ToDictionary(c => c.Key, c => c.Value),
            ObjectLocations = game.State.ObjectLocations.Where(l => l.Key != id).ToDictionary(l => l.Key, l => l.Value),
            PlayerZones = new Dictionary<string, PlayerZones>(game.State.PlayerZones) {
                ["P1"] = zones with { Hand = zones.Hand.Where(card => card != id).ToArray() } } };
        var (events, snapshots, prompts) = (game.Events(), ResolutionResult.BuildSnapshots(state), ResolutionResult.BuildPrompts(state));
        var sequence = events[^1].Sequence;
        return MatchRecoveryValidator.Validate(state.RoomId, sequence, game.Commands(), events, state.Seats.Keys.ToDictionary(p => p,
            p => new RecoveredPlayerView(p, state.Tick, sequence, snapshots[p], state.Tick, sequence, prompts[p])), state, state.Tick,
            MatchReplayRedactor.BuildSpectatorFrame(state.RoomId, state.Tick, sequence, [], state));
    }

    [Fact]
    public async Task RecoveryRejectsAForgedConfirmation()
    {
        var game = new Driver(Position(Kaisa));
        var choice = await Trigger(game, Kaisa);
        Assert.Empty(Errors(game.State));
        Assert.NotEmpty(Errors(game.State with { PendingCardChoice = choice with { LegalObjectIds = ["SPELL0"], ContextObjectIds = ["SPELL0"] } }));
        Assert.NotEmpty(Errors(game.State with { PendingCardChoice = null, PriorityPlayerId = "P1" }));

        await Choose(game, "SPELL1");
        var item = Assert.Single(game.State.StackItems);
        Assert.Empty(Errors(game.State));
        Assert.NotEmpty(Errors(game.State with { StackItems = [item with { TargetObjectIds = [], TargetGenerations = null }] }));
        Assert.NotEmpty(Errors(game.State with { StackItems = [item with { TargetObjectIds = ["SPELL0", "SPELL1"],
            TargetGenerations = new Dictionary<string, long> { ["SPELL0"] = 0, ["SPELL1"] = 0 } }] }));

        await game.Top();
        var pending = Assert.IsType<PendingEffectPlayState>(game.State.PendingEffectPlay);
        Assert.Empty(Errors(game.State));
        Assert.NotEmpty(Errors(game.State with { PendingEffectPlay = pending with { Optional = true } }));
        Assert.NotEmpty(Errors(game.State with { PendingEffectPlay = pending with { Sources = new Dictionary<string, long> { ["SPELL0"] = 0 } } }));

        static IReadOnlyList<string> Errors(MatchState state) => OfficialInsightAndSpellLockTests.Errors(state);
    }
}
