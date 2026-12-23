using System.Text.Json.Serialization;
using Riftbound.Contracts;

namespace Riftbound.Engine;

// An in-process server decision, deliberately not a GameCommand or wire DTO.
public sealed record TournamentGameLossDecision(
    [property: JsonRequired] int GameNumber,
    [property: JsonRequired] string LoserPlayerId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Reason = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] TournamentResultReason? ForfeitReason = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool BothPlayers = false)
{
    public const string RankedClockIdPrefix = "timeout:";
    internal const string TournamentDecisionIdPrefix = "tournament-decision:";
    public const string CommandType = "TOURNAMENT_GAME_LOSS";
    public const string NoShowCode = "TOURNAMENT_NO_SHOW";
    public const string WithdrawalCode = "TOURNAMENT_WITHDRAWAL";
    public const string DisconnectCode = "TOURNAMENT_DISCONNECT";

    public static IReadOnlyList<string> ForfeitCodes { get; } = Array.AsReadOnly<string>([NoShowCode, WithdrawalCode, DisconnectCode]);

    internal static string ForfeitCode(TournamentResultReason reason) => reason switch
    {
        TournamentResultReason.NoShow => NoShowCode,
        TournamentResultReason.Withdrawal => WithdrawalCode,
        TournamentResultReason.Disconnect => DisconnectCode,
        _ => throw new ArgumentOutOfRangeException(nameof(reason))
    };

    internal static bool IsForfeitCode(string? reason) =>
        reason is NoShowCode or WithdrawalCode or DisconnectCode;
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
        if (MatchMode == MatchModes.Tournament && !intentId.StartsWith(TournamentGameLossDecision.TournamentDecisionIdPrefix, StringComparison.Ordinal))
            intentId = TournamentGameLossDecision.TournamentDecisionIdPrefix + intentId;
        var input = TypedCommandInput.CaptureGameLoss(decision);
        var fingerprint = InputFingerprint(null, input);
        await EnterSessionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            BeginClockCommand();
            if (tournamentDecisions.TryGetValue(intentId, out var cached))
                return IntentConflicts(cached, TournamentGameLossDecision.CommandType, fingerprint)
                    ? ResolutionResult.Rejected(state, ClientIntentConflictMessage, ErrorCodes.ClientIntentConflict)
                    : MatchMode is MatchModes.Ranked or MatchModes.Tournament ? cached.Result with { IsDuplicate = true } : cached.Result;

            ResolutionResult result;
            var series = RoomMatchSeries.Current(state);
            if (decision.ForfeitReason is { } forfeitReason)
                result = ApplyTournamentForfeit(decision.GameNumber, playerId, forfeitReason, series, decision.BothPlayers);
            else if (MatchMode == MatchModes.Ranked || MatchMode == MatchModes.Tournament && series is null)
                result = ApplySingleGameLoss(decision, playerId);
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
                    { ["winnerPlayerId"] = winner, ["loserPlayerId"] = playerId, ["reason"] = "GAME_LOSS" })
                };
                var scored = GameSummaryRules.Record(state, new ResolutionResult(true, null, terminal, events,
                    new Dictionary<string, SnapshotDto>(), new Dictionary<string, ActionPromptDto>()));
                result = FinalizeSeriesGame(scored, series, completed);
            }
            if (MatchMode == MatchModes.Ranked || MatchMode == MatchModes.Tournament && series is null
                && (decision.ForfeitReason is null || state.Status == MatchStatuses.InProgress))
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

    private ResolutionResult ApplyTournamentForfeit(int gameNumber, string loser, TournamentResultReason reason, MatchSeries? series, bool bothPlayers)
    {
        if (MatchMode != MatchModes.Tournament || state.Status is not (MatchStatuses.Seating or MatchStatuses.InProgress)
            || state.Seats.Count != 2 || gameNumber != (series?.GameNumber ?? 1))
            return ResolutionResult.Rejected(state, "当前房间无法裁定整场弃权。", ErrorCodes.PhaseNotAllowed);

        var winner = bothPlayers ? null : state.Seats.Keys.Single(player => player != loser);
        var terminal = BuildGameLossTerminalState(winner) with
        {
            SeriesState = (bothPlayers ? series?.ForfeitBoth() : series?.Forfeit(loser))?.State
        };
        var code = TournamentGameLossDecision.ForfeitCode(reason);
        var outcome = bothPlayers
            ? DoubleLossEvent(code)
            : LossEvent(winner!, loser, code);
        return new(true, null, terminal, [outcome],
            ResolutionResult.BuildSnapshots(terminal), ResolutionResult.BuildPrompts(terminal));
    }

    private ResolutionResult ApplySingleGameLoss(TournamentGameLossDecision decision, string playerId)
    {
        if (state.Status != MatchStatuses.InProgress || decision.GameNumber != 1
            || MatchMode == MatchModes.Tournament && decision.Reason is not null)
            return ResolutionResult.Rejected(state, "当前房间无法裁定单局判负。", ErrorCodes.PhaseNotAllowed);
        var winner = state.Seats.Keys.Single(id => id != playerId);
        var terminal = BuildGameLossTerminalState(winner);
        return new(true, null, terminal, [LossEvent(winner, playerId, decision.Reason)],
            ResolutionResult.BuildSnapshots(terminal), ResolutionResult.BuildPrompts(terminal));
    }

    private MatchState BuildGameLossTerminalState(string? winnerPlayerId) => state with
    {
        Tick = state.Tick + 1,
        Status = MatchStatuses.Finished,
        WinnerPlayerId = winnerPlayerId,
        PendingRuleChoice = null
    };
    private static GameEvent DoubleLossEvent(string reason) =>
        new("MATCH_DRAWN", "双方被判负", new Dictionary<string, object?> { ["reason"] = reason });

    private static GameEvent LossEvent(string winner, string loser, string? reason) =>
        new("MATCH_WON", TournamentGameLossDecision.IsForfeitCode(reason) ? "对手被判整场负" : "对手被判本局负", new Dictionary<string, object?>
        {
            ["winnerPlayerId"] = winner,
            ["loserPlayerId"] = loser,
            ["reason"] = reason ?? "GAME_LOSS"
        });
}
