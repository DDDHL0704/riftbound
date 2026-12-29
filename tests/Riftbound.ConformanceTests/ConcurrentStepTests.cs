using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Run = Riftbound.ConformanceTests.SealedSubmittedOpeningTests.Run;

namespace Riftbound.ConformanceTests;

// Both players answer the prompts they had at the same moment. The one who arrives second is not sent back.
public sealed class ConcurrentStepTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly string[] Players = ["alice", "bob"];

    private static JsonElement Answer(GameCommand command, ActionPromptDto prompt)
    {
        var node = JsonSerializer.SerializeToNode(command, command.GetType(), Json)!.AsObject();
        node["promptId"] = prompt.PromptId;
        node["snapshotTick"] = prompt.SnapshotTick;
        return JsonSerializer.SerializeToElement(node, Json);
    }

    private static Task<ResolutionResult> Act(Run run, string player, GameCommand command, ActionPromptDto? prompt = null) =>
        run.Act(player, command, Answer(command, prompt ?? run.Live.PromptFor(player)));

    private static async Task<ResolutionResult> Together(Run run, bool restart, Func<string, GameCommand> command)
    {
        var prompts = Players.ToDictionary(player => player, player => run.Live.PromptFor(player));
        await Act(run, "alice", command("alice"), prompts["alice"]);
        if (restart) await run.Cold();
        var second = await Act(run, "bob", command("bob"), prompts["bob"]);
        await run.Cold();
        return second;
    }

    private static SubmitDeckCommand Submit(OfficialDecklist deck, IReadOnlyList<string>? reserve = null) =>
        new(deck.LegendCardNo, deck.ChampionCardNo, deck.MainDeck, deck.RuneDeck, deck.Battlefields, null, reserve);

    private static async Task<(SubmitDeckCommand First, SubmitDeckCommand Swapped)> Decks()
    {
        var (deck, reserve) = await GameHubJoinTests.CityDeck();
        var swapped = deck with { MainDeck = [deck.MainDeck[0], reserve[0], .. deck.MainDeck.Skip(2)] };
        return (Submit(deck, reserve), Submit(swapped, [.. reserve.Skip(1), deck.MainDeck[1]]));
    }

    private static async Task ChooseOrder(Run run)
    {
        var chooser = run.Live.SnapshotFor("alice").Series!.PlayOrderChooserPlayerId!;
        await Act(run, chooser, new ChoosePlayOrderCommand(true));
    }

    private static async Task Mulligans(Run run)
    {
        foreach (var player in new[] { run.State.TurnPlayerId, run.State.OpeningSecondActionPlayerId! })
            await Act(run, player, new MulliganCommand([]));
    }

    private static async Task<Run> Started(bool rewind = false)
    {
        var run = new Run(options: MatchSessionOptions.ForOpeningRule(OpeningRules.Standard), rewindAllowed: rewind);
        var deck = Submit((await GameHubJoinTests.CityDeck()).Deck);
        foreach (var player in Players) await run.Join(player);
        foreach (var player in Players) await Act(run, player, deck);
        foreach (var player in Players) await Act(run, player, new ReadyCommand());
        await Mulligans(run);
        return run;
    }

    private static async Task Refused(Run run, string player, GameCommand command, JsonElement raw)
    {
        var before = MatchStateHasher.Hash(run.State);
        var id = "refused-" + run.Journal.Entries.Count;
        var result = command switch
        {
            SubmitDeckCommand deck => await run.Live.SubmitDeckAsync(player, id, deck, raw, default),
            ReadyCommand => await run.Live.ReadyAsync(player, id, raw, default),
            _ => await run.Live.SubmitAsync(player, id, command, raw, default)
        };
        Assert.False(result.Accepted);
        Assert.Equal(ErrorCodes.PromptExpired, result.ErrorCode);
        Assert.Empty(result.Events);
        Assert.Equal(before, MatchStateHasher.Hash(result.State));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task DecksAndReadinessMayCross(bool sealedPool, bool restart)
    {
        var run = new Run(options: sealedPool ? null : MatchSessionOptions.ForOpeningRule(OpeningRules.Standard));
        await run.Join("alice");
        var alone = run.Live.PromptFor("alice");
        await run.Join("bob");
        if (sealedPool)
        {
            await ChooseOrder(run);
            var decks = new Dictionary<string, GameCommand>();
            foreach (var player in Players)
                decks[player] = Submit(await SealedSubmittedOpeningTests.Deck(run.State.PlayerSealedPools![player], false, false));
            await Together(run, restart, player => decks[player]);
        }
        else
        {
            // Alice sent her deck before she saw Bob sit down, and both change their mind.
            var (first, _) = await Decks();
            var deck = first with { Sideboard = null };
            var before = run.Live.PromptFor("bob");
            await Act(run, "alice", deck, alone);
            if (restart) await run.Cold();
            await Act(run, "bob", deck, before);
            await Together(run, restart, _ => deck with { RuneDeck = [.. deck.RuneDeck.Reverse()], Battlefields = [.. deck.Battlefields.Reverse()] });
        }
        var opened = await Together(run, restart, _ => new ReadyCommand());
        Assert.Equal(MatchPhases.Mulligan, opened.State.Phase);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task EveryStepBetweenTwoGamesMayCross(bool rewind, bool restart)
    {
        var run = new Run(options: MatchSessionOptions.ForConstructedSeries(), rewindAllowed: rewind);
        foreach (var player in Players) await run.Join(player);
        await ChooseOrder(run);
        var (deck, swapped) = await Decks();
        await Together(run, restart, _ => deck);
        await Together(run, restart, _ => new ChooseSeriesBattlefieldCommand(deck.Battlefields[0]));
        await Together(run, restart, _ => new ReadyCommand());
        await Mulligans(run);
        if (rewind)
        {
            // A refused request moves the public position of the room away from its own step count.
            await Act(run, "alice", new RequestRewindCommand(run.Live.SnapshotFor("alice").LastRewindTargetStep!.Value));
            await Act(run, "bob", new RejectRewindCommand(run.Live.SnapshotFor("bob").RewindRequest!.RequestStep));
        }
        await Act(run, "alice", new SurrenderCommand());
        await ChooseOrder(run);
        await Together(run, restart, _ => new ChooseSeriesBattlefieldCommand(deck.Battlefields[1]));
        await Together(run, restart, _ => swapped);
        var opened = await Together(run, restart, _ => new ReadyCommand());
        Assert.Equal(MatchPhases.Mulligan, opened.State.Phase);
        Assert.Equal(2, opened.Snapshots["bob"].Series!.GameNumber);
        Assert.All(Players, player => Assert.Equal(swapped.MainDeck, opened.State.PlayerDecklists[player].MainDeck));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RegistrationAndSideboardsMayCrossUnderTheCityRules(bool restart)
    {
        var run = new Run(options: MatchSessionOptions.ForOpeningRule(OpeningRules.S5CityMode1));
        foreach (var player in Players) await run.Join(player);
        var (deck, swapped) = await Decks();
        await Together(run, restart, _ => deck);
        await Together(run, restart, _ => swapped);
        var opened = await Together(run, restart, _ => new ReadyCommand());
        Assert.Equal(MatchPhases.Mulligan, opened.State.Phase);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConcedingDoesNotDependOnWhatTheOpponentJustDid(bool restart)
    {
        var run = await Started();
        var active = run.State.TurnPlayerId;
        var waiting = Players.Single(player => player != active);
        var prompt = run.Live.PromptFor(waiting);
        await Act(run, active, new EndTurnCommand());
        if (restart) await run.Cold();
        var ended = await Act(run, waiting, new SurrenderCommand(), prompt);
        Assert.Equal(active, ended.State.WinnerPlayerId);
        await run.Cold();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MyOwnActionMakesMyEarlierPromptExpire(bool restart)
    {
        var run = new Run(options: MatchSessionOptions.ForOpeningRule(OpeningRules.Standard));
        foreach (var player in Players) await run.Join(player);
        var deck = (await Decks()).First with { Sideboard = null };
        var other = deck with { Battlefields = [.. deck.Battlefields.Reverse()] };
        var prompt = run.Live.PromptFor("alice");
        var bobs = run.Live.PromptFor("bob");
        await Act(run, "bob", deck, bobs);
        await Refused(run, "alice", deck, Answer(deck, bobs));
        await Refused(run, "alice", deck, Answer(deck, prompt with { SnapshotTick = bobs.SnapshotTick + 1, PromptId = prompt.PromptId }));
        await Refused(run, "alice", deck, Answer(deck, prompt with { SnapshotTick = 0 }));
        // The prompt still counts, but it never offered this command. The refusal has to replay the same way.
        await Refused(run, "alice", new ChoosePlayOrderCommand(true), Answer(new ChoosePlayOrderCommand(true), prompt));
        await run.Cold();

        var raw = Answer(deck, prompt);
        var accepted = await run.Live.SubmitDeckAsync("alice", "deck", deck, raw, default);
        Assert.True(accepted.Accepted, accepted.ErrorMessage);
        if (restart) await run.Cold();
        var steps = run.Journal.Entries.Count;
        Assert.True((await run.Live.SubmitDeckAsync("alice", "deck", deck, raw, default)).Accepted);
        Assert.Equal(steps, run.Journal.Entries.Count);
        await Refused(run, "alice", other, Answer(other, prompt));

        // The same window again, but it was asked before Alice replaced her deck.
        var replace = run.Live.PromptFor("alice");
        await Act(run, "alice", other, replace);
        await Act(run, "bob", new ReadyCommand());
        if (restart) await run.Cold();
        await Refused(run, "alice", deck, Answer(deck, replace));
        await Refused(run, "alice", new ReadyCommand(), Answer(new ReadyCommand(), replace));
        Assert.Equal(other.Battlefields, run.State.PlayerDecklists["alice"].Battlefields);
        await run.Cold();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReadyWithoutEventsKeepsTheOriginalUnreadyPrompt(bool restart)
    {
        var run = new Run(options: MatchSessionOptions.ForOpeningRule(OpeningRules.Standard));
        foreach (var player in Players) await run.Join(player);
        var deck = (await Decks()).First with { Sideboard = null };
        await Act(run, "alice", deck);
        await Act(run, "alice", new ReadyCommand());
        var withdraw = run.Live.PromptFor("alice");

        await Act(run, "bob", deck);
        var again = await run.Act("alice", new ReadyCommand());
        Assert.Empty(again.Events);
        Assert.Equal(withdraw.SnapshotTick + 1, again.ServerTick);
        if (restart) await run.Cold();

        var cancelled = await Act(run, "alice", new UnreadyCommand(), withdraw);
        Assert.Equal("PLAYER_UNREADY", Assert.Single(cancelled.Events).Kind);
        var waiting = await Act(run, "bob", new ReadyCommand());
        Assert.Equal(MatchStatuses.Seating, waiting.State.Status);
        Assert.Equal(["bob"], waiting.State.ReadyPlayerIds);
        await run.Cold();
    }

    [Fact]
    public async Task ReadinessCannotBeWithdrawnOnceTheGameHasStarted()
    {
        var run = new Run(options: MatchSessionOptions.ForOpeningRule(OpeningRules.Standard));
        foreach (var player in Players) await run.Join(player);
        var deck = (await Decks()).First with { Sideboard = null };
        foreach (var player in Players) await Act(run, player, deck);
        await Act(run, "alice", new ReadyCommand());
        var withdraw = run.Live.PromptFor("alice");
        await Act(run, "bob", new ReadyCommand());
        await Refused(run, "alice", new UnreadyCommand(), Answer(new UnreadyCommand(), withdraw));
        Assert.Equal(MatchPhases.Mulligan, run.State.Phase);
        await run.Cold();
    }

    // A room written before this change holds answers that were refused only because the opponent was quicker.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARecordedRefusalStaysRefusedInReplay(bool rewind)
    {
        var run = new Run(options: MatchSessionOptions.ForOpeningRule(OpeningRules.Standard), rewindAllowed: rewind);
        foreach (var player in Players) await run.Join(player);
        var deck = (await Decks()).First with { Sideboard = null };
        var early = run.Live.PromptFor("bob");
        await Act(run, "alice", deck);
        await Refused(run, "bob", deck, Answer(deck, early with { PromptId = "expired" }));
        run.Journal.Entries[^1] = run.Journal.Entries[^1] with { RawCommand = Answer(deck, early) };
        await run.Cold();
        await Act(run, "bob", deck);
        await run.Cold();
        Assert.Equal(2, run.State.PlayerDecklists.Count);
    }
}
