using System.Text.Json.Serialization;
using Riftbound.Contracts;

namespace Riftbound.Engine;

// An in-process server decision, deliberately not a GameCommand or wire DTO.
public sealed record TournamentGameLossDecision(
    [property: JsonRequired] int GameNumber,
    [property: JsonRequired] string LoserPlayerId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Reason = null)
{
    public const string RankedClockIdPrefix = "timeout:";
    public const string CommandType = "TOURNAMENT_GAME_LOSS";
}

public interface IMatchTournamentAdjudicator
{
    ValueTask<ResolutionResult> ApplyGameLossAsync(string decisionId, TournamentGameLossDecision decision,
        CancellationToken cancellationToken);
}

public sealed partial class MatchSession : IMatchTournamentAdjudicator
{
    private readonly Dictionary<string, CachedResolution> tournamentDecisions = new(StringComparer.Ordinal);

    public async ValueTask<ResolutionResult> ApplyGameLossAsync(string decisionId, TournamentGameLossDecision decision,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(decision);
        var playerId = NormalizePlayerId(decision.LoserPlayerId);
        RequirePlayer(playerId);
        var intentId = NormalizeClientIntentId(decisionId, trustedDecision: true);
        var input = TypedCommandInput.CaptureGameLoss(decision);
        var fingerprint = InputFingerprint(null, input);
        await EnterSessionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            BeginClockCommand();
            if (tournamentDecisions.TryGetValue(intentId, out var cached))
                return IntentConflicts(cached, TournamentGameLossDecision.CommandType, fingerprint)
                    ? ResolutionResult.Rejected(state, ClientIntentConflictMessage, ErrorCodes.ClientIntentConflict)
                    : MatchMode == MatchModes.Ranked ? cached.Result with { IsDuplicate = true } : cached.Result;

            ResolutionResult result;
            var series = RoomMatchSeries.Current(state);
            if (MatchMode == MatchModes.Ranked)
                result = ApplyRankedGameLoss(decision, playerId);
            else if (series is null || decision.Reason is not null)
                result = ResolutionResult.Rejected(state, "当前房间未开放比赛裁定。", ErrorCodes.PhaseNotAllowed);
            else if (series.Phase == MatchSeriesPhase.Finished)
                result = ResolutionResult.Rejected(state, "比赛已经结束，不能追加单局判负。", ErrorCodes.MatchFinished);
            else if (decision.GameNumber != series.GameNumber)
                result = ResolutionResult.Rejected(state, "单局判负的局号与当前对局不一致。", ErrorCodes.PhaseNotAllowed);
            else
            {
                var completed = series.AwardGameLoss(decision.GameNumber, playerId);
                var winner = completed.State.Games[decision.GameNumber - 1].WinnerPlayerId!;
                var terminal = BuildGameLossTerminalState(winner);
                var events = new[]
                {
                    new GameEvent("GAME_LOSS_AWARDED", "服务端裁定单局判负", new Dictionary<string, object?>
                    { ["gameNumber"] = decision.GameNumber, ["loserPlayerId"] = playerId,
                        ["skipped"] = completed.State.Games[decision.GameNumber - 1].Skipped }),
                    new GameEvent("MATCH_WON", "对手被判本局负", new Dictionary<string, object?>
                    { ["winnerPlayerId"] = winner, ["reason"] = "GAME_LOSS" })
                };
                var scored = GameSummaryRules.Record(state, new ResolutionResult(true, null, terminal, events,
                    new Dictionary<string, SnapshotDto>(), new Dictionary<string, ActionPromptDto>()));
                result = FinalizeSeriesGame(scored, series, completed);
            }
            if (MatchMode == MatchModes.Ranked)
                result = GameSummaryRules.Record(state, result);
            result = await RecordCommandAsync(playerId, intentId, TournamentGameLossDecision.CommandType,
                null, input, result, cancellationToken).ConfigureAwait(false);
            tournamentDecisions[intentId] = new(TournamentGameLossDecision.CommandType, fingerprint, result);
            return result;
        }
        finally
        {
            EndClockCommand();
            serialGate.Release();
        }
    }

    private ResolutionResult ApplyRankedGameLoss(TournamentGameLossDecision decision, string playerId)
    {
        if (state.Status != MatchStatuses.InProgress || decision.GameNumber != 1)
            return ResolutionResult.Rejected(state, "当前排位赛无法裁定单局判负。", ErrorCodes.PhaseNotAllowed);
        var winner = state.Seats.Keys.Single(id => id != playerId);
        var terminal = BuildGameLossTerminalState(winner);
        return new(true, null, terminal, [RankedLossEvent(winner, playerId, decision.Reason)],
            ResolutionResult.BuildSnapshots(terminal), ResolutionResult.BuildPrompts(terminal));
    }

    private MatchState BuildGameLossTerminalState(string winnerPlayerId) => state with
    {
        Tick = state.Tick + 1,
        Status = MatchStatuses.Finished,
        WinnerPlayerId = winnerPlayerId,
        PendingRuleChoice = null
    };
    private static GameEvent RankedLossEvent(string winner, string loser, string? reason) =>
        new("MATCH_WON", "对手被判本局负", new Dictionary<string, object?>
        {
            ["winnerPlayerId"] = winner,
            ["loserPlayerId"] = loser,
            ["reason"] = reason ?? "GAME_LOSS"
        });
}
