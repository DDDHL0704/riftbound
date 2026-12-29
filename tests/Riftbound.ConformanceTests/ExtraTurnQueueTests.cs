using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using static Riftbound.ConformanceTests.RadGearTestPosition;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

public sealed class ExtraTurnQueueTests
{
    [Fact]
    public async Task TwoResolvedSpellsInsertTwoTurnsBeforeNormalPlayResumes()
    {
        const string spell = "OGN·122/298";
        var state = Put(Put(Create(), "ONE", spell, "P1", "HAND"), "TWO", spell, "P1", "HAND");
        var game = new Driver(state);
        foreach (var id in new[] { "ONE", "TWO" })
        {
            await game.Act("P1", new PlayCardCommand(id, spell, []));
            await game.Top();
            Assert.Contains(id, game.State.PlayerZones["P1"].Banished);
        }
        foreach (var next in new[] { "P1", "P1", "P2" })
        {
            await game.Act("P1", new EndTurnCommand());
            Assert.Equal(next, game.State.TurnPlayerId);
        }
        await game.Replay();
    }

    [Theory]
    [InlineData("SFD·209/221", false)]
    [InlineData("OGN·296/298", true)]
    public async Task SecondPlayerStartsTheirThirdTurnAfterBrightFuturePlaysTimeWarp(string field, bool otter)
    {
        const string future = DeckPlaySequenceTests.BrightFuture, warp = "OGN·122/298";
        var state = Create(field) with { TurnNumber = 4, OpeningSecondActionPlayerId = "P1", CardPlays = new(4, [], []),
            PlayerTurnsStarted = new Dictionary<string, int> { ["P1"] = 2, ["P2"] = 2 } };
        state = RadUnitEffectTestFixture.Place(state, "ALLY", "P1", "BATTLEFIELD", "BF");
        state = Put(Put(state, "FUTURE", future, "P1", "HAND"), "PORO", "VEN·029", "P1", "HAND");
        state = Put(Put(state, "R1", "UNL-R01", "P1", "BASE"), "R2", "UNL-R01", "P1", "BASE");
        if (otter) state = Put(state, "OTTER", "VEN·053", "P2", "BASE");
        state = DeckPlaySequenceTests.TopCard(state, "P1-D0", warp);
        var game = new Driver(state);
        await game.Act("P1", new PlayCardCommand("FUTURE", future, []));
        await game.Top();
        foreach (var id in new[] { "P1-D0", "P2-D0" })
        {
            var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
            await game.Act(choice.PlayerId, new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, [id]));
        }
        await game.Act("P2", new PlayCardCommand("P2-D0", "OGN·219/298", []));
        await game.Act("P1", new PlayCardCommand("P1-D0", warp, []));
        await game.Top();
        Assert.Equal("P1", game.State.ExtraTurnPlayerId);
        await game.Act("P1", new EndTurnCommand());
        Assert.Equal(5, game.State.TurnNumber);
        Assert.Equal("P1", game.State.TurnPlayerId);
        Assert.Equal(1, game.State.PlayerScores.GetValueOrDefault("P1"));
        Assert.Equal(3, game.State.PlayerTurnsStarted!["P1"]);
        Assert.Equal(2, game.State.PlayerTurnsStarted["P2"]);
        await game.ColdCheckpoint();
        await game.Act("P1", new EndTurnCommand());
        await game.Act("P2", new EndTurnCommand());
        Assert.Equal(7, game.State.TurnNumber);
        Assert.Equal(4, game.State.PlayerTurnsStarted!["P1"]);
        await game.TapRunes("P1", ["R1", "R2"]);
        await game.Act("P1", new PlayCardCommand("PORO", "VEN·029", []));
        Assert.Contains("PORO", game.State.PlayerZones["P1"].Base);
        await game.Replay();
    }

    [Fact]
    public async Task ReplayChecksTheSavedPlayerCountsOnlyWhenTheSaveHasThem()
    {
        var initial = Create();
        var game = new Driver(initial);
        await game.Act("P1", new EndTurnCommand());
        await game.ColdCheckpoint();
        var old = game.State with { PlayerTurnsStarted = null };
        var replay = await MatchActionLogReplayer.VerifyFinalStateAsync(initial, game.Commands(), old,
            new CoreRuleEngine(), default, game.Events());
        Assert.True(replay.IsMatch, string.Join("; ", replay.Errors));
        Assert.Equal(MatchStateHasher.Hash(old), replay.ReplayedStateHash);

        var wrong = game.State with { PlayerTurnsStarted = new Dictionary<string, int> { ["P1"] = 2, ["P2"] = 4 } };
        var rejected = await MatchActionLogReplayer.VerifyFinalStateAsync(initial, game.Commands(), wrong,
            new CoreRuleEngine(), default, game.Events());
        Assert.False(rejected.IsMatch);
    }

    [Fact]
    public async Task OtherPlayersExtraTurnDoesNotReplaceTheirRegularTurn()
    {
        var game = new Driver(Create() with { ExtraTurnPlayerId = "P2" });
        foreach (var next in new[] { "P2", "P2", "P1" })
        {
            await game.Act(game.State.TurnPlayerId, new EndTurnCommand());
            Assert.Equal(next, game.State.TurnPlayerId);
        }
        await game.Replay();
    }

    [Fact]
    public async Task SecondPlayerStillChannelsThreeRunesAfterTheFirstPlayersExtraTurn()
    {
        var state = Create() with { TurnNumber = 1, CardPlays = new(1, [], []), OpeningSecondActionPlayerId = "P2",
            PlayerTurnsStarted = new Dictionary<string, int> { ["P1"] = 1, ["P2"] = 0 } };
        state = Put(state, "WARP", "OGN·122/298", "P1", "HAND");
        foreach (var rune in new[] { "A", "B", "C" }) state = Put(state, rune, "UNL-R01", "P2", "RUNE_DECK");
        var game = new Driver(state);
        await game.Act("P1", new PlayCardCommand("WARP", "OGN·122/298", []));
        await game.Top();
        await game.Act("P1", new EndTurnCommand());
        Assert.Equal(0, game.State.PlayerTurnsStarted!["P2"]);
        await game.ColdCheckpoint();
        await game.Act("P1", new EndTurnCommand());
        Assert.Equal(3, game.State.TurnNumber);
        Assert.Equal(1, game.State.PlayerTurnsStarted!["P2"]);
        Assert.Empty(game.State.PlayerZones["P2"].RuneDeck);
        await game.Replay();
    }

    [Fact]
    public async Task LegacyExtraTurnKeepsTheOldPoroLimitAcrossResume()
    {
        var state = Create() with { TurnNumber = 4, OpeningSecondActionPlayerId = "P1", CardPlays = new(4, [], []) };
        state = Put(Put(state, "WARP", "OGN·122/298", "P1", "HAND"), "PORO", "VEN·029", "P1", "HAND");
        state = Put(Put(state, "R1", "UNL-R01", "P1", "BASE"), "R2", "UNL-R01", "P1", "BASE");
        var game = new Driver(state);
        await game.Act("P1", new PlayCardCommand("WARP", "OGN·122/298", []));
        await game.Top();
        await game.Act("P1", new EndTurnCommand());
        Assert.Equal("P1", game.State.TurnPlayerId);
        Assert.Null(game.State.PlayerTurnsStarted);
        await game.ColdCheckpoint();
        game = new Driver(Assert.IsType<MatchState>(ResumedMatchState.In("old-extra", game.State)));
        await game.Act("P1", new EndTurnCommand());
        await game.Act("P2", new EndTurnCommand());
        Assert.Null(game.State.PlayerTurnsStarted);
        Assert.Equal(7, game.State.TurnNumber);
        await game.TapRunes("P1", ["R1", "R2"]);
        await Reject(game.State, "P1", new PlayCardCommand("PORO", "VEN·029", []));
        await game.Replay();
    }

    [Fact]
    public async Task LegacySingleTurnUsesTheOldWireShapeAndIsConsumedOnce()
    {
        var legacy = Create() with { ExtraTurnPlayerId = "P1" };
        Assert.DoesNotContain("ExtraTurnTail", System.Text.Json.JsonSerializer.Serialize(legacy));
        Assert.DoesNotContain("PlayerTurnsStarted", System.Text.Json.JsonSerializer.Serialize(legacy));
        var game = new Driver(legacy);
        await game.Act("P1", new EndTurnCommand());
        Assert.Equal("P1", game.State.TurnPlayerId);
        Assert.Null(game.State.ExtraTurnPlayerId);
        await game.Act("P1", new EndTurnCommand());
        Assert.Equal("P2", game.State.TurnPlayerId);
        await game.Replay();
    }
}
