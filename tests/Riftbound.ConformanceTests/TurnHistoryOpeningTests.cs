using System.Text.Json;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Game = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class TurnHistoryOpeningTests
{
    private const string Gem = "UNL-074/219", Study = "OGN·083/298", Sentinel = "OGN·096/298";
    private const string Soul = "OGN·118/298", Volley = "SFD·080/221";
    private const string Horn = "RAD·047/167", Faeries = "UNL-069/219";

    private const string Karthus = "OGN·236/298", Warp = "OGN·122/298";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task JhinsLinkedExilesSurviveTurnsAndClearAtFour(bool playOneEachTurn)
    {
        // Seed 7 draws the second Study at 32. Both burnout boundaries require this deck depth.
        var game = await OpenWithRoles("four-spells", ("UNL-181/219", "UNL-022/219"), [Study, Study, Faeries, Faeries], seed: 7);
        var played = new List<string>();
        foreach (var no in new[] { Study, Faeries, Faeries, Study })
        {
            played.Add(await Play(game, no, no == Study ? 4 : 5, banishSpell: true));
            if (played.Count == 4) break;
            Assert.Equal(played.Order(), Assert.Single(game.State.LinkedExiles).Objects.Keys.Order());
            if (!playOneEachTurn && played.Count == 1) continue;
            await game.Round();
            await game.PassResponses();
            Assert.Empty(game.State.CardPlays.Resolved);
            Assert.Equal(played.Order(), Assert.Single(game.State.LinkedExiles).Objects.Keys.Order());
            if (played.Count == 3)
            {
                Assert.Equal(playOneEachTurn ? 2 : 3, game.State.PlayerZones["P1"].MainDeck.Count);
                await game.RestoreFromJournal();
            }
        }
        Assert.Empty(game.State.LinkedExiles);
        var zones = game.State.PlayerZones["P1"];
        Assert.Empty(zones.Banished);
        if (playOneEachTurn)
        {
            // CN 432.2.b: Study took the last two. Jhin returns all four before
            // drawing, so burnout must recycle them and draw exactly one back.
            Assert.Contains(game.Events, e => e.Kind == "BURNOUT_APPLIED" && Equals(e.Payload["playerId"], "P1"));
            Assert.Empty(zones.Graveyard);
            Assert.Equal(3, zones.MainDeck.Count);
            Assert.Equal(played.Order(), zones.MainDeck.Concat(zones.Hand.Where(played.Contains)).Order());
        }
        else
        {
            Assert.Equal(played.Order(), zones.Graveyard.Order());
        }
        Assert.Equal(4, Draws(game)); // opening draw, Study's two, then Jhin's reward
        await game.Replay();
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task LastBreathAddsAnIndependentDrawForEachAmplifier(int copies)
    {
        var game = await Open("repetition", Karthus, Karthus, Sentinel, Volley);
        for (var i = 0; i < copies; i++) await Play(game, Karthus, 3, power: 1);
        var unit = await Play(game, Sentinel, 2);
        await game.Round();
        var hand = game.State.PlayerZones["P1"].Hand.Count;
        await Play(game, Volley, 1, power: 1, targets: [unit], retry: true);
        Assert.Equal(1, game.State.DeathLedger.Counts["P1"]);
        Assert.Equal(2 + copies, Draws(game));
        Assert.Equal(hand + copies, game.State.PlayerZones["P1"].Hand.Count);
        await game.RestoreFromJournal();
        await game.Replay();
    }

    [Fact]
    public async Task ExtraTurnResetsTheSamePlayersHistoryAndResumesNormalOrder()
    {
        var game = await Open("extra-turn", Warp, Sentinel);
        var number = game.State.TurnNumber;
        var turns = game.State.PlayerTurnsStarted!;
        await Play(game, Sentinel, 2);
        await Play(game, Warp, 10, power: 4, retry: true);
        Assert.Equal(2, game.State.CardPlays.Resolved.Count);
        Assert.Equal(4, game.State.RunePools["P1"].PaidPowerThisTurn);
        await game.RestoreFromJournal();
        await game.Act("P1", new EndTurnCommand());
        Assert.Equal("P1", game.State.TurnPlayerId);
        Assert.Equal(number + 1, game.State.TurnNumber);
        Assert.Equal(turns["P1"] + 1, game.State.PlayerTurnsStarted!["P1"]);
        Assert.Equal(turns["P2"], game.State.PlayerTurnsStarted!["P2"]);
        Assert.Equal(0, game.State.RunePools["P1"].PaidPowerThisTurn);
        Assert.Empty(game.State.CardPlays.Finalized);
        Assert.Empty(game.State.CardPlays.Resolved);
        Assert.Equal(1, Draws(game));
        await game.Act("P1", new EndTurnCommand());
        Assert.Equal("P2", game.State.TurnPlayerId);
        await game.Replay();
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(1, true)]
    public async Task SecondDrawCrossesOnlyOncePerPlayerEvenWhenDrawingTwo(int gems, bool late)
    {
        var game = await Open("second-draw", Sentinel, Study, Study, Gem, Gem);
        var unit = await Play(game, Sentinel, 2);
        await game.Round();
        Assert.Equal(1, Draws(game));
        if (late) await Play(game, Study, 4);
        for (var i = 0; i < gems; i++) await Play(game, Gem, 2);
        await Play(game, Study, 4, gemTarget: unit, retry: true);
        if (!late) await Play(game, Study, 4, gemTarget: unit);
        Assert.Equal(5, Draws(game));
        Assert.Equal(late ? 1 : 1 + 2 * gems, game.State.CardObjects[unit].Power);
        await game.Round();
        Assert.Equal(1, Draws(game));
        Assert.Equal(1, game.State.CardObjects[unit].Power);
        await game.Replay();
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task EachLastBreathDrawsButOnlyTheFirstFriendlyDeathAddsOne(bool together, bool late)
    {
        var game = await Open("last-breath", Sentinel, Sentinel, Soul, Volley, Volley);
        var first = await Play(game, Sentinel, 2);
        var second = await Play(game, Sentinel, 2);
        if (!late) await Play(game, Soul, 6, power: 1);
        await game.Round();
        await Play(game, Volley, 1, power: 1, targets: together ? [first, second] : [first], retry: true);
        if (late) await Play(game, Soul, 6, power: 1);
        if (!together) await Play(game, Volley, 1, power: 1, targets: [second]);
        Assert.Contains(first, game.State.PlayerZones["P1"].Graveyard);
        Assert.Contains(second, game.State.PlayerZones["P1"].Graveyard);
        Assert.Equal(2, game.State.DeathLedger.Counts["P1"]);
        Assert.Equal(late ? 3 : 4, Draws(game));
        await game.Round();
        Assert.Equal(0, game.State.DeathLedger.Counts.GetValueOrDefault("P1"));
        await game.Replay();
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task ThreeUsesArePerExecutionAndEachTokenSpendsOne(int copies)
    {
        var game = await Open("horn", Horn, Horn, Faeries, Sentinel, Sentinel);
        for (var i = 0; i < copies; i++) await Play(game, Horn, 3);
        await Play(game, Faeries, 5, retry: true);
        Assert.Equal(1 + 2 * copies, Draws(game));
        Assert.Equal(copies + 1, game.State.CardPlays.Resolved.Count);
        Assert.Equal(copies, Remaining());
        if (copies == 1)
        {
            await Play(game, Sentinel, 2);
            await Play(game, Sentinel, 2);
            Assert.Equal(4, Draws(game));
            Assert.Equal(0, Remaining());
        }
        await game.Round();
        // Both Ephemeral skills open before the regular draw in this new turn.
        await game.PassResponses();
        Assert.Equal(0, Remaining());
        Assert.Equal(2, game.State.DeathLedger.Counts["P1"]);
        Assert.Equal(1, Draws(game));
        await game.Replay();

        int Remaining() => game.State.UntilEndOfTurnEffects.Count(e => e.StartsWith("TURN_UNIT_PLAY_GRANT|", StringComparison.Ordinal));
    }

    private static int Draws(Game game) => game.State.DrawLedger.Counts["P1"];

    private static CardObjectState[] Ready(Game game) => game.State.PlayerZones["P1"].Base
        .Select(id => game.State.CardObjects[id]).Where(c => !c.IsExhausted && c.Tags.Contains(CardObjectTags.RuneCard)).ToArray();

    private static Task<Game> Open(string room, params string[] wanted)
        => OpenWithRoles(room, wanted.Contains(Karthus) ? ("RAD·151/167", "RAD·138/167") : ("UNL-189/219", "UNL-082/219"), wanted);

    private static async Task<Game> OpenWithRoles(string room, (string Legend, string Champion) roles, string[] wanted,
        long seed = Game.EarlyPairsSeed)
    {
        var deck = wanted.Distinct().SelectMany(n => Enumerable.Repeat(n, 3)).ToArray();
        var game = await Game.Start(room, "OGN·276/298", "OGN·294/298", p1Roles: roles,
            p1MainCards: deck, catalog: await OfficialCardCatalog.LoadRuntimeAsync(),
            seed: seed);
        for (var i = 0; i < 34; i++)
        {
            var hand = game.State.PlayerZones["P1"].Hand.Select(id => game.State.CardObjects[id].CardNo).ToArray();
            if (Ready(game).Length == 12 && wanted.GroupBy(n => n).All(g => hand.Count(n => n == g.Key) >= g.Count()))
                return game;
            await game.Round();
        }
        throw new InvalidOperationException("Required cards were not drawn.");
    }

    private static async Task<string> Play(Game game, string no, int mana, int power = 0, string[]? targets = null,
        string? gemTarget = null, bool retry = false, bool banishSpell = false)
    {
        var id = game.State.PlayerZones["P1"].Hand.First(i => game.State.CardObjects[i].CardNo == no);
        var runes = Ready(game);
        var trait = no == Karthus ? "yellow" : "blue";
        var recycle = runes.Where(r => r.Tags.Contains($"COLOR:{trait}", StringComparer.OrdinalIgnoreCase)).Take(power).ToArray();
        Assert.Equal(power, recycle.Length);
        var costs = runes.Except(recycle).Concat(recycle).Take(mana).Select(r => $"TAP_RUNE:{r.ObjectId}")
            .Concat(recycle.Select(r => $"RECYCLE_RUNE:{r.ObjectId}")).ToArray();
        var destination = no is Sentinel or Soul or Gem or Karthus ? "BASE" : "";
        await game.Act("P1", new PlayCardCommand(id, no, targets ?? [], Destination: destination, OptionalCosts: costs), retry);
        for (var i = 0; i < 32; i++)
        {
            if (game.State.PendingRuleChoice is { Request: var request })
            {
                Assert.Equal("FIRST_DEATH_OCCURRENCE", request.Kind);
                Assert.Equal(2, request.Options.Count);
                await game.RestoreFromJournal();
                await game.Act("P1", new PayCostCommand(request.Id, "RULE_REPLACEMENT", [request.Options[^1].Id]));
            }
            else if (game.State.PendingCardChoice is { } choice)
            {
                var selected = banishSpell ? id : gemTarget;
                Assert.NotNull(selected);
                Assert.Contains(selected, choice.LegalObjectIds);
                await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, [selected]));
            }
            else if (game.State.PriorityPlayerId is { } priority)
                await game.Act(priority, new PassPriorityCommand());
            else if (game.PromptFor("P1").EnabledActions().Contains(CommandTypes.OrderTriggers))
            {
                var option = Assert.Single(game.PromptFor("P1").Candidates!, c => c.Action == CommandTypes.OrderTriggers);
                var ids = JsonSerializer.SerializeToElement(option.Metadata).GetProperty("orderedTriggerIds")
                    .EnumerateArray().Select(t => t.GetString()!).ToArray();
                await game.Act("P1", new OrderTriggersCommand(OrderedTriggerIds: ids));
            }
            else
            {
                Assert.Empty(game.State.TriggerQueue);
                Assert.Empty(game.State.StackItems);
                return id;
            }
        }
        throw new InvalidOperationException("Unfinished trigger sequence.");
    }
}
