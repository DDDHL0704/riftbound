using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

/// <summary>
/// Nocturne (OGN·194) may be banished when its owner sees it while looking at the top of their deck. Nobody else sees which
/// cards are there, so nothing they receive may differ from a look that finds any other unit.
/// </summary>
public sealed partial class PrivateLookPrivacyTests
{
    private const string Nocturne = "OGN·194/298";
    private const string OtherUnit = "SFD·125/221";
    private const string CardTrick = "OGN·183/298";
    private const string LunarEclipse = "UNL-063/219";

    public static TheoryData<string> Looks => new() { "CARD_TRICK", "INSIGHT", "HOOK", "HOOK_WITHOUT_A_LEGAL_UNIT", "BRIGHT_FUTURE", "BRIGHT_FUTURE_OPPONENT" };

    [Theory]
    [MemberData(nameof(Looks))]
    public async Task TheOthersCannotTellThatNocturneWasSeen(string look)
    {
        var found = await Open(look, Nocturne);
        var ordinary = await Open(look, OtherUnit);
        Assert.Null(ordinary.Driver.State.PendingRuleChoice);
        Assert.Equal("DECK_OBSERVATION_BANISH", found.Driver.State.PendingRuleChoice!.Request.Kind);
        Assert.Equal(found.Looker, found.Driver.State.PendingRuleChoice.Request.PlayerId);
        AssertSameForTheOthers(ordinary, found);

        // Only the player who looked is asked, and may still take the time that any other choice from these cards takes.
        var prompts = ResolutionResult.BuildPrompts(found.Driver.State);
        Assert.Contains(CommandTypes.PayCost, prompts[found.Looker].EnabledActions());
        Assert.DoesNotContain(CommandTypes.PayCost, prompts[found.Opponent].EnabledActions());

        var kept = await Decide(found.Driver, "KEEP");
        Assert.Empty(kept.Events);
        AssertSameForTheOthers(ordinary with { Result = ordinary.Result with { Events = [] } }, found with { Result = kept });

        // From here on it is the same look for the player as well.
        var choice = Assert.IsType<PendingCardChoiceState>(found.Driver.State.PendingCardChoice);
        Assert.Equal(ordinary.Driver.State.PendingCardChoice!.ChoiceId, choice.ChoiceId);
        var last = await Close(found.Driver);
        AssertSameForTheOthers(ordinary with { Result = await Close(ordinary.Driver) }, found with { Result = last });
        await RideTheWindCurrentMovementTests.Replay(found.Initial, found.Driver);
        await RideTheWindCurrentMovementTests.Replay(ordinary.Initial, ordinary.Driver);
    }

    [Theory]
    [MemberData(nameof(Looks))]
    public async Task BanishingItIsTheFirstThingTheOthersLearn(string look)
    {
        var found = await Open(look, Nocturne);
        var seen = found.Driver.Events().Length;
        var banished = await Decide(found.Driver, "BANISH");
        // With no card left to choose from, the spell is resolved as well, and that is announced ahead of what it did.
        Assert.Equal(look == "INSIGHT" ? ["STACK_ITEM_RESOLVED", "CARD_BANISHED"] : ["CARD_BANISHED"], GameEventObjectRefProjector
            .ProjectEvents(banished.Events, banished.State, found.Opponent).Take(look == "INSIGHT" ? 2 : 1).Select(e => e.Kind));
        // Nothing that was announced with the look is announced again.
        var kinds = found.Driver.Events().Take(seen).Select(e => e.Event).Where(e => e.Kind != "CARD_CHOICE_REQUESTED")
            .Select(e => MatchStateHasher.HashValue(e)).ToHashSet();
        Assert.DoesNotContain(banished.Events, e => kinds.Contains(MatchStateHasher.HashValue(e)));

        while (found.Driver.State.PendingEffectPlay is null) await Close(found.Driver);
        await found.Driver.Act(found.Looker, new PlayCardCommand(found.Card, Nocturne, []));
        Assert.Contains(found.Card, found.Driver.State.PlayerZones[found.Looker].Base);
        Assert.Equal(1, found.Driver.Events().Last(e => e.Event.Kind == "COST_PAID").Event.Payload["power"]);
        await RideTheWindCurrentMovementTests.Replay(found.Initial, found.Driver);
    }

    [Fact]
    public async Task EveryNocturneFoundIsAskedAboutWithoutASignToTheOthers()
    {
        var found = await Open("THREE", Nocturne);
        var ordinary = await Open("THREE", OtherUnit);
        AssertSameForTheOthers(ordinary, found);
        var question = found.Driver.State.PendingRuleChoice!.Request.Id;
        var kept = await Decide(found.Driver, "KEEP");
        Assert.NotEqual(question, found.Driver.State.PendingRuleChoice!.Request.Id);
        AssertSameForTheOthers(ordinary with { Result = ordinary.Result with { Events = [] } }, found with { Result = kept });

        var banished = await Decide(found.Driver, "BANISH");
        Assert.Equal("P1_SECOND", Assert.Single(banished.Events, e => e.Kind == "CARD_BANISHED").Payload["targetObjectId"]);
        Assert.NotNull(found.Driver.State.PendingRuleChoice);
        // The third one stays unknown as well.
        Assert.DoesNotContain("RULE_CHOICE_REQUESTED", banished.Events.Select(e => e.Kind));
        Assert.DoesNotContain(CommandTypes.PayCost, JsonSerializer.Serialize(ResolutionResult.BuildPrompts(banished.State)["P2"]));
        Assert.Empty((await Decide(found.Driver, "KEEP")).Events);
        Assert.Equal(["NOCT", "P1_THIRD"], found.Driver.State.PendingCardChoice!.LegalObjectIds);
        await RideTheWindCurrentMovementTests.Replay(found.Initial, found.Driver);
    }

    // That a player looks before they reveal, and may recycle the card, is known to everyone. What they saw is not.
    [Theory]
    [InlineData("SMITH", 1)]
    [InlineData("SMITH", 2)]
    [InlineData("BLIND_FURY", 1)]
    public async Task TheOthersCannotTellThatNocturneWasSeenBeforeAReveal(string reveal, int looks)
    {
        var found = await OpenReveal(reveal, looks, Nocturne);
        var ordinary = await OpenReveal(reveal, looks, OtherUnit);
        var asked = 0;
        while (true)
        {
            AssertSameForTheOthers(ordinary, found);
            if (found.Driver.State.PendingRuleChoice is not { } pending) break;
            if (pending.Request.Kind == "DECK_OBSERVATION_BANISH")
            {
                asked++;
                var kept = await Decide(found.Driver, "KEEP");
                Assert.Empty(kept.Events);
                AssertSameForTheOthers(ordinary with { Result = ordinary.Result with { Events = [] } }, found with { Result = kept });
            }
            // The order of two looks comes first, and the card is recycled after the last look: it would be revealed otherwise.
            var question = found.Driver.State.PendingRuleChoice!.Request;
            Assert.Equal(ordinary.Driver.State.PendingRuleChoice!.Request.Id, question.Id);
            var option = question.Kind == CoreRuleEngine.BeforeDeckRevealOrderKind ? question.Options[0].Id : asked == looks ? "RECYCLE" : "KEEP";
            found = found with { Result = await Decide(found.Driver, option) };
            ordinary = ordinary with { Result = await Decide(ordinary.Driver, option) };
        }
        Assert.Equal(looks, asked);
        Assert.Equal(found.Card, found.Driver.State.PlayerZones[found.Looker].MainDeck[^1]);
        if (reveal == "SMITH") Assert.Contains("P1-D1", found.Driver.State.PlayerZones["P1"].Hand);
        else Assert.Equal(["P2-D1"], found.Driver.State.PendingCardChoice!.LegalObjectIds);
        await RideTheWindCurrentMovementTests.Replay(found.Initial, found.Driver);
        await RideTheWindCurrentMovementTests.Replay(ordinary.Initial, ordinary.Driver);
    }

    // Each player looks at their own deck before both reveal, and P2 finds a Nocturne as well.
    [Fact]
    public async Task TheOpponentsOwnQuestionDoesNotTellThatNocturneWasSeen()
    {
        var (found, asked) = await UntilTheOpponentIsAsked(Nocturne);
        var (ordinary, askedToo) = await UntilTheOpponentIsAsked(OtherUnit);
        Assert.Equal(asked, askedToo + 1);
        Assert.Equal("P2", ordinary.Driver.State.PendingRuleChoice!.Request.PlayerId);
        AssertSameForTheOthers(ordinary, found);
        var kept = await Decide(found.Driver, "KEEP");
        AssertSameForTheOthers(ordinary with { Result = await Decide(ordinary.Driver, "KEEP") }, found with { Result = kept });
        await RideTheWindCurrentMovementTests.Replay(found.Initial, found.Driver);

        static async Task<(Position Position, int Asked)> UntilTheOpponentIsAsked(string card)
        {
            var initial = RadSlotBotTests.Position(card, Nocturne);
            foreach (var player in new[] { "P1", "P2" })
                initial = RadGearTestPosition.Put(initial, player + "-SEED", BeforeDeckRevealTests.Seedling, player, "BASE");
            var driver = new StandbyDefendObserverTests.Driver(initial);
            await driver.Act("P1", new PassPriorityCommand());
            var result = await driver.Top();
            var asked = 0;
            while (driver.State.PendingRuleChoice!.Request is { PlayerId: "P1" } question)
            {
                var looked = question.Kind == "DECK_OBSERVATION_BANISH";
                if (looked) asked++;
                result = await Decide(driver, looked ? "KEEP" : "RECYCLE");
            }
            return (new(initial, driver, result, "P1", "P1-D0"), asked);
        }
    }

    // Two looks before one reveal: the second one sees the next card, because the first one is gone.
    [Fact]
    public async Task TwoOfThemFoundOneAfterTheOtherAreBothPlayed()
    {
        var initial = BeforeDeckRevealTests.Position(Nocturne);
        initial = RadGearTestPosition.Put(initial, "SEED1", BeforeDeckRevealTests.Seedling, "P1", "BASE");
        initial = initial with
        {
            CardObjects = new Dictionary<string, CardObjectState>(initial.CardObjects)
                { ["P1-D1"] = OfficialGarenConquestBattlefieldCountTests.Printed("P1-D1", Nocturne, "P1") },
            RunePools = new Dictionary<string, RunePool>(initial.RunePools) { ["P1"] = new(0, 2) }
        };
        var driver = new StandbyDefendObserverTests.Driver(initial);
        await driver.Act("P1", new MoveUnitCommand("SMITH", "BASE", "BATTLEFIELD:BF", []));
        await driver.Top();
        await Decide(driver, driver.State.PendingRuleChoice!.Request.Options[0].Id);
        await Decide(driver, "BANISH");
        await Decide(driver, "BANISH");
        Assert.Equal(["P1-D0", "P1-D1"], driver.State.ObservedDeckPlays!.Select(play => play.Card.ObjectId));

        foreach (var card in new[] { "P1-D0", "P1-D1" })
            await driver.Act("P1", new PlayCardCommand(card, Nocturne, []));
        Assert.All(new[] { "P1-D0", "P1-D1" }, card => Assert.Contains(card, driver.State.PlayerZones["P1"].Base));
        await RideTheWindCurrentMovementTests.Replay(initial, driver);
    }

    [Theory]
    [InlineData("CARD_TRICK", "KEEP")]
    [InlineData("CARD_TRICK", "BANISH")]
    [InlineData("THREE", "KEEP")]
    [InlineData("THREE", "BANISH")]
    public async Task AGameLeftAtTheQuestionGoesOnInAnotherRoom(string look, string answer)
    {
        var found = await Open(look, Nocturne);
        // With three of them, the game is left at the last question.
        for (var kept = 0; look == "THREE" && kept < 2; kept++) await Decide(found.Driver, "KEEP");
        await AssertGoesOn(found.Driver.State, answer);
    }

    // Before private looks were kept private, the question stopped everyone, and it was numbered like any other choice.
    [Theory]
    [InlineData("CARD_TRICK", "KEEP")]
    [InlineData("CARD_TRICK", "BANISH")]
    [InlineData("THREE", "KEEP")]
    [InlineData("THREE", "BANISH")]
    public async Task AGameThatAnOlderVersionLeftAtTheQuestionGoesOn(string look, string answer)
    {
        var found = await Open(look, Nocturne);
        var origin = found.Driver.State.PendingRuleChoice!.Origin with {
            RuleInputs = RuleInputIdentity.Current with { ImplementationSha256 = new string('0', 64) } };
        var answers = new List<RuleChoiceAnswer>();
        for (var kept = 0; look == "THREE" && kept < 2; kept++)
        {
            var question = found.Driver.State.PendingRuleChoice!.Request;
            var old = question with { Id = $"REPLACEMENT:{origin.Tick}:{kept}", Preview = null };
            answers.Add(new(MatchStateHasher.HashValue(old), "KEEP"));
            await Decide(found.Driver, "KEEP");
        }
        var pending = found.Driver.State.PendingRuleChoice!;
        var left = origin with
        {
            Tick = origin.Tick + pending.Answers.Count + 1, PriorityPlayerId = null, PassedPriorityPlayerIds = [],
            PendingRuleChoice = pending with
            {
                Origin = origin, IfKept = null, Answers = answers,
                Request = pending.Request with { Id = $"REPLACEMENT:{origin.Tick}:{pending.Answers.Count}" }
            }
        };
        if (answers.Count == 0)
        {
            // Only the open question was renumbered. There is no incompatible answer to discard.
            await AssertGoesOn(left, answer);
            return;
        }
        var game = new VenBasicFlowSpellTests.Driver(DevelopmentResumeTests.ReadRollback(left));
        Assert.Null(game.State.DeckObservationView);
        Assert.Null(game.State.PendingCardChoice);
        await game.Act(pending.Intent.PlayerId, new PassPriorityCommand());
        Assert.Empty(game.State.PendingRuleChoice!.Answers);
        foreach (var _ in answers)
        {
            var request = game.State.PendingRuleChoice!.Request;
            await game.Act("P1", new PayCostCommand(request.Id, "RULE_REPLACEMENT", ["KEEP"]));
        }
        await game.ColdCheckpoint();
        await AssertGoesOn(game.State, answer);
    }

    private static async Task AssertGoesOn(MatchState left, string answer)
    {
        var saved = Assert.IsType<MatchState>(ResumedMatchState.In("NEW-ROOM", left));
        var room = await new InMemoryMatchSessionRegistry(new CoreRuleEngine(), NoopMatchJournal.Instance)
            .CreateDevelopmentResumeAsync("NEW-ROOM", saved, default);
        var answered = await Submit(new PayCostCommand(saved.PendingRuleChoice!.Request.Id, "RULE_REPLACEMENT", [answer]));
        Assert.Equal(answer == "KEEP" ? [] : ["CARD_BANISHED", "CARD_CHOICE_REQUESTED"], answered.Events.Select(e => e.Kind));
        var choice = Assert.IsType<PendingCardChoiceState>(answered.State.PendingCardChoice);
        var closed = await Submit(new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow,
            choice.LegalObjectIds.TakeLast(1).ToArray()));
        Assert.Equal(answer == "BANISH", closed.State.PendingEffectPlay is not null);

        async Task<ResolutionResult> Submit(GameCommand command)
        {
            var result = await room.SubmitAsync("P1", command.CmdType, command, JsonSerializer.SerializeToElement(command,
                command.GetType(), new JsonSerializerOptions(JsonSerializerDefaults.Web)), default);
            Assert.True(result.Accepted, result.ErrorMessage);
            return result;
        }
    }

    [Fact]
    public async Task ConcedingAtTheQuestionEndsTheGameWhereTheOthersSeeIt()
    {
        var found = await Open("CARD_TRICK", Nocturne);
        var ordinary = await Open("CARD_TRICK", OtherUnit);
        found = found with { Result = await found.Driver.Act("P1", new SurrenderCommand()) };
        ordinary = ordinary with { Result = await ordinary.Driver.Act("P1", new SurrenderCommand()) };
        Assert.Equal(MatchStatuses.Finished, found.Driver.State.Status);
        Assert.Null(found.Driver.State.PendingRuleChoice);
        Assert.Equal(ordinary.Result.Events.Select(e => e.Kind), found.Result.Events.Select(e => e.Kind));
        await RideTheWindCurrentMovementTests.Replay(found.Initial, found.Driver);
    }

    private sealed record Position(MatchState Initial, StandbyDefendObserverTests.Driver Driver, ResolutionResult Result,
        string Looker, string Card)
    {
        public string Opponent => Looker == "P1" ? "P2" : "P1";
    }

    private sealed record View(string Snapshot, string Prompt, string Spectator, string Events, string SpectatorEvents, string Replay, string OwnReplay);

    // Everything that the server sends to the opponent, to spectators and to those who watch the replay.
    private static View Received(Position position, ResolutionResult result) => new(
        JsonSerializer.Serialize(result.Snapshots[position.Opponent]),
        JsonSerializer.Serialize(result.Prompts[position.Opponent]),
        JsonSerializer.Serialize(ResolutionResult.BuildSpectatorSnapshot(result.State)),
        JsonSerializer.Serialize(GameEventObjectRefProjector.ProjectEvents(result.Events, result.State, position.Opponent)),
        JsonSerializer.Serialize(GameEventObjectRefProjector.ProjectEvents(result.Events, result.State)),
        JsonSerializer.Serialize(ResolutionResult.BuildViewingFrame(result.State, result.Events, 1, result.State.Tick)),
        JsonSerializer.Serialize(ResolutionResult.BuildViewingFrame(result.State, result.Events, 1, result.State.Tick, selfPlayerId: position.Opponent)));

    private static void AssertSameForTheOthers(Position ordinary, Position found)
    {
        var expected = Received(ordinary, ordinary.Result);
        var actual = Received(found, found.Result);
        Assert.Equal(expected.Snapshot, actual.Snapshot);
        Assert.Equal(expected.Prompt, actual.Prompt);
        Assert.Equal(expected.Spectator, actual.Spectator);
        Assert.Equal(expected.Events, actual.Events);
        Assert.Equal(expected.SpectatorEvents, actual.SpectatorEvents);
        Assert.Equal(expected.Replay, actual.Replay);
        Assert.Equal(expected.OwnReplay, actual.OwnReplay);
        Assert.Equal(ordinary.Result.State.Tick, found.Result.State.Tick);
    }

    private static Task<ResolutionResult> Decide(StandbyDefendObserverTests.Driver driver, string answer)
    {
        var question = Assert.IsType<RuleChoiceContinuation>(driver.State.PendingRuleChoice).Request;
        return driver.Act(question.PlayerId, new PayCostCommand(question.Id, "RULE_REPLACEMENT", [answer]));
    }

    // Takes the lowest card if one has to be taken, and none otherwise. The top card is what the players must not learn about.
    private static Task<ResolutionResult> Close(StandbyDefendObserverTests.Driver driver)
    {
        var choice = Assert.IsType<PendingCardChoiceState>(driver.State.PendingCardChoice);
        return driver.Act(choice.PlayerId, new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow,
            choice.LegalObjectIds.TakeLast(choice.RequiredCount).ToArray()));
    }

    private static async Task<Position> OpenReveal(string reveal, int looks, string card)
    {
        if (reveal == "BLIND_FURY")
        {
            // P1 makes P2 reveal, and P2 has the Seedling.
            var state = RadGearTestPosition.Put(RadGearTestPosition.Create(), "SEED", BeforeDeckRevealTests.Seedling, "P2", "BASE");
            state = RadGearTestPosition.Put(state, "SPELL", DeckPlaySequenceTests.BlindFury, "P1", "HAND");
            state = state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects)
                { ["P2-D0"] = OfficialGarenConquestBattlefieldCountTests.Printed("P2-D0", card, "P2") } };
            var game = new StandbyDefendObserverTests.Driver(state);
            await game.Act("P1", new PlayCardCommand("SPELL", DeckPlaySequenceTests.BlindFury, []));
            return new(state, game, await game.Top(), "P2", "P2-D0");
        }
        var initial = BeforeDeckRevealTests.Position(card);
        for (var more = 1; more < looks; more++)
            initial = RadGearTestPosition.Put(initial, "SEED" + more, BeforeDeckRevealTests.Seedling, "P1", "BASE");
        var driver = new StandbyDefendObserverTests.Driver(initial);
        await driver.Act("P1", new MoveUnitCommand("SMITH", "BASE", "BATTLEFIELD:BF", []));
        return new(initial, driver, await driver.Top(), "P1", "P1-D0");
    }

    private static async Task<Position> Open(string look, string card)
    {
        var (initial, top) = Start(look, card);
        var driver = new StandbyDefendObserverTests.Driver(initial);
        if (look.StartsWith("HOOK", StringComparison.Ordinal)) await HookDeckPlayTests.Activate(driver);
        else if (look.StartsWith("BRIGHT", StringComparison.Ordinal)) await driver.Act("P1", new PlayCardCommand("PARENT", DeckPlaySequenceTests.BrightFuture, []));
        else if (look == "INSIGHT") await driver.Act("P1", new PlayCardCommand("INSIGHT", LunarEclipse, ["HOST"]));
        else await driver.Act("P1", new PlayCardCommand("TRICK", CardTrick, []));
        var result = await driver.Top();
        // The players look one after the other.
        if (look == "BRIGHT_FUTURE_OPPONENT") result = await Close(driver);
        return new(initial, driver, result, look == "BRIGHT_FUTURE_OPPONENT" ? "P2" : "P1", top);
    }

    internal static (MatchState Initial, string Top) Start(string look, string card)
    {
        var top = look switch { "BRIGHT_FUTURE" => "P1_TOP", "BRIGHT_FUTURE_OPPONENT" => "P2_TOP", _ when look.StartsWith("HOOK", StringComparison.Ordinal) => "HOOK_TOP", _ => "NOCT" };
        var initial = look switch
        {
            "BRIGHT_FUTURE" or "BRIGHT_FUTURE_OPPONENT" => DeckPlaySequenceTests.Position(DeckPlaySequenceTests.BrightFuture),
            // The hook takes a unit with up to 1 more might than the one it killed: Nocturne has 4.
            "HOOK" => HookDeckPlayTests.Position("SFD·125/221"),
            "HOOK_WITHOUT_A_LEGAL_UNIT" => HookDeckPlayTests.Position(),
            "INSIGHT" => AttackDamageDistributionTests.Spell(DeckObservationPlayTests.Position(), "INSIGHT", LunarEclipse, "P1"),
            _ => DeckObservationPlayTests.Position()
        };
        if (look == "THREE") initial = WithMore(initial, "P1_SECOND", "P1_THIRD");
        foreach (var id in look == "THREE" ? [top, "P1_SECOND", "P1_THIRD"] : new[] { top })
            initial = DeckPlaySequenceTests.TopCard(initial, id, card);
        // Playing the unit that was banished costs one rune power.
        return (initial with { RunePools = initial.RunePools.ToDictionary(pool => pool.Key,
            pool => pool.Key == "P2" ? new RunePool(0, 1) : pool.Value) }, top);
    }

    private static MatchState WithMore(MatchState state, params string[] ids)
    {
        var cards = state.CardObjects.ToDictionary(); var locations = state.ObjectLocations.ToDictionary();
        foreach (var id in ids) { cards[id] = cards["NOCT"] with { ObjectId = id }; locations[id] = new("P1", "MAIN_DECK"); }
        return state with { CardObjects = cards, ObjectLocations = locations, PlayerZones = new Dictionary<string, PlayerZones>(state.PlayerZones) {
            ["P1"] = state.PlayerZones["P1"] with { MainDeck = ["NOCT", .. ids, .. state.PlayerZones["P1"].MainDeck.Skip(1)] } } };
    }
}
