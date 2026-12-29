using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed class GameSummaryTests
{
    [Fact]
    public async Task TerminalViewsCountPublicEventsAndReplayTheSameSummary()
    {
        const string spell = "OGN·083/298";
        var initial = ConquestLifecycleRegressionTests.State("OGN·296/298", handCount: 0);
        initial = RadGearTestPosition.Put(initial, "DRAW-SPELL", spell, "P1", "HAND");
        initial = RadGearTestPosition.Put(initial, "P2-PRIVATE-DECK", "OGN·219/298", "P2", "MAIN_DECK");
        initial = initial with { RunePools = new Dictionary<string, RunePool>(initial.RunePools) { ["P1"] = new(10, 10) } };
        var journal = new SealedSubmittedOpeningTests.Journal();
        var engine = new CoreRuleEngine();
        var live = new MatchSession(initial, engine, journal);

        var play = new PlayCardCommand("DRAW-SPELL", spell, []);
        journal.FailNext = true;
        await Assert.ThrowsAsync<IOException>(() => live.SubmitAsync("P1", "play", play, null, default).AsTask());
        var played = await Submit("P1", "play", play);
        Assert.Equal(played with { IsDuplicate = true }, await Submit("P1", "play", play));
        Assert.Single(journal.Entries);
        Assert.All(played.Snapshots.Values, snapshot => Assert.Null(snapshot.GameSummaries));
        await Submit("P1", "pass-1", new PassPriorityCommand());
        var draw = await Submit("P2", "pass-2", new PassPriorityCommand());
        Assert.Equal(2, Assert.Single(draw.Events, e => e.Kind == "CARD_DRAWN").Payload["count"]);
        await Submit("P1", "move", new MoveUnitCommand("UNIT", "BASE", "BATTLEFIELD:BF", []));
        await Submit("P1", "focus-1", new PassFocusCommand());
        var conquered = await Submit("P2", "focus-2", new PassFocusCommand());
        Assert.Single(conquered.Events, e => e.Kind == "BATTLEFIELD_CONQUERED");
        await TurnSequenceTestDriver.Complete(await Submit("P1", "end-1", new EndTurnCommand()), Advance);
        var held = await TurnSequenceTestDriver.Complete(await Submit("P2", "end-2", new EndTurnCommand()), Advance);
        Assert.Single(held.Events, e => e.Kind == "BATTLEFIELD_HELD");
        var ended = await Submit("P2", "surrender", new SurrenderCommand());

        var summary = Assert.Single(ended.Snapshots["P1"].GameSummaries!);
        Assert.Equal(1, summary.GameNumber);
        Assert.Equal(7, summary.TurnCount);
        Assert.Equal(new GamePlayerStatsDto(1, 1, 1, 2), summary.Players["P1"]);
        Assert.Equal(new GamePlayerStatsDto(0, 0, 0, 1), summary.Players["P2"]);
        var expected = MatchStateHasher.HashValue(ended.Snapshots["P1"].GameSummaries);
        Assert.Equal(expected, MatchStateHasher.HashValue(ended.Snapshots["P2"].GameSummaries));
        Assert.Equal(expected, MatchStateHasher.HashValue(live.SnapshotFor("P1").GameSummaries));
        var summaryJson = JsonSerializer.SerializeToElement(summary, JsonSerializerOptions.Web);
        Assert.Equal(new[] { "gameNumber", "players", "turnCount" }, summaryJson.EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal(new[] { "battlefieldsConquered", "battlefieldsHeld", "cardsDrawn", "cardsPlayed" },
            summaryJson.GetProperty("players").GetProperty("P1").EnumerateObject().Select(p => p.Name).Order());

        var last = journal.Entries[^1];
        var commands = journal.Entries.Select(entry => new RecoveredCommand(entry.PlayerId, entry.ClientIntentId,
            entry.CommandType, entry.RawCommand, entry.StartedTick, entry.CompletedTick, entry.StartedEventSequence,
            entry.CompletedEventSequence, entry.Accepted, entry.ErrorMessage) { TypedCommand = entry.TypedCommand }).ToArray();
        var events = journal.Entries.SelectMany(entry => entry.Events.Select((item, index) =>
            new RecoveredEvent(entry.StartedEventSequence + index + 1, entry.CompletedTick, index, item))).ToArray();
        var views = last.Snapshots.ToDictionary(pair => pair.Key, pair => new RecoveredPlayerView(pair.Key,
            last.CompletedTick, last.CompletedEventSequence, pair.Value, last.CompletedTick,
            last.CompletedEventSequence, last.Prompts[pair.Key]));
        var frame = new MatchRecoveryFrame(last.RoomId, last.CompletedTick, last.CompletedEventSequence,
            commands, events, views, [], last.AuthoritativeState, initial, MatchReplayRedactor.BuildSpectatorFrame(last))
            { OpeningSeed = initial.Seed };
        var loaded = JsonSerializer.Deserialize<MatchRecoveryFrame>(
            JsonSerializer.Serialize(frame, JsonSerializerOptions.Web), JsonSerializerOptions.Web)!;
        var replay = await MatchActionLogReplayer.VerifyFinalStateAsync(loaded.ReplayInitialState!, loaded.Commands,
            loaded.AuthoritativeState!, engine, default, loaded.Events);
        Assert.True(replay.IsMatch, string.Join("\n", replay.Errors));
        var restored = MatchSession.Restore(loaded, engine, NoopMatchJournal.Instance);
        Assert.Equal(expected, MatchStateHasher.HashValue(restored.SnapshotFor("P1").GameSummaries));
        Assert.Equal(expected, MatchStateHasher.HashValue(restored.SnapshotFor("P2").GameSummaries));
        Assert.Equal(expected, MatchStateHasher.HashValue(loaded.SpectatorReplayFrame!.SpectatorSnapshot.GameSummaries));
        Assert.Equal(expected, MatchStateHasher.HashValue(ResolutionResult.BuildSpectatorSnapshot(loaded.AuthoritativeState!).GameSummaries));

        async Task<ResolutionResult> Submit(string player, string intent, GameCommand command)
        {
            var result = await live.SubmitAsync(player, intent, command, null, default);
            Assert.True(result.Accepted, result.ErrorMessage);
            return result;
        }

        ValueTask<ResolutionResult> Advance(string player, GameCommand command) =>
            new(Submit(player, "advance-" + journal.Entries.Count, command));
    }
}
