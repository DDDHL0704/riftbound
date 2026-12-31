using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed partial class MatchClockTests
{
    [Fact]
    public async Task AColdRetryShowsTheOriginalWindowAndClockEvenAfterThePreferenceChanges()
    {
        var time = new TestClock();
        var engine = new CoreRuleEngine();
        var journal = new Journal();
        var options = MatchSessionOptions.Default with { RewindAllowed = true };
        var initial = MatchState.Create("REPLAY-VIEWS") with { Seed = 873712, SessionOptions = options };
        var room = new MatchSession(initial, engine, journal, NoopMatchPlayerStore.Instance, options, time);
        var opening = await OpenAsync(engine, time, journal, room);
        var actor = opening.Started.State.ActivePlayerId;
        var other = opening.Started.State.OpeningSecondActionPlayerId!;
        await ActAsync(room, actor, "keep", new MulliganCommand([]));
        await ActAsync(room, other, "keep", new MulliganCommand([]));
        await ActAsync(room, actor, "on", new SetStopAtEveryWindowCommand(true));
        var prompt = room.PromptFor(actor);
        var tap = new TapRuneCommand(prompt.Candidates!.Single(c => c.Action == CommandTypes.TapRune).Sources![0].Id);
        var input = JsonSerializer.SerializeToElement(new
        {
            tap.CmdType, tap.SourceObjectId, prompt.PromptId, prompt.SnapshotTick
        }, Json);
        time.Advance(2200);
        var played = await room.SubmitAsync(actor, "tap", tap, input, default);
        Assert.True(played.Accepted, played.ErrorMessage);
        Assert.True(played.Prompts[actor].StopAtEveryWindow);
        var old = await room.SubmitAsync(actor, "late", tap, input, default);
        Assert.Equal(ErrorCodes.PromptExpired, old.ErrorCode);
        await ActAsync(room, actor, "off", new SetStopAtEveryWindowCommand(false));
        time.Advance(1800);
        var next = await ActAsync(room, actor, "pass", new EndTurnCommand());
        var frame = Frame(journal, next.State);
        var cold = await new InMemoryMatchSessionRegistry(engine, journal, new RecoveryStore(frame),
            NoopMatchPlayerStore.Instance, MatchSessionOptions.Default, timeProvider: time)
            .GetOrCreateAsync(room.RoomId, default);
        Assert.False(cold.PromptFor(actor).StopAtEveryWindow);
        var retry = await cold.SubmitAsync(actor, "tap", tap, input, default);
        Assert.True(retry.IsDuplicate);
        Assert.Equal(MatchStateHasher.HashValue(played.Snapshots), MatchStateHasher.HashValue(retry.Snapshots));
        Assert.Equal(MatchStateHasher.HashValue(played.Prompts), MatchStateHasher.HashValue(retry.Prompts));
        var rejected = await cold.SubmitAsync(actor, "late", tap, input, default);
        Assert.True(rejected.IsDuplicate);
        Assert.Equal(old.ErrorCode, rejected.ErrorCode);
        Assert.Equal(MatchStateHasher.HashValue(old.Prompts), MatchStateHasher.HashValue(rejected.Prompts));
        Assert.Equal(frame.Commands.Count, journal.Entries.Count);
    }
}
