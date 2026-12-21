import { motion } from "motion/react";
import { client } from "../../net/client";
import type { GameSummary, MatchSeries, RatingChange, SnapshotPlayer } from "../../game/types";
import { signed, tierClass } from "../Profile";
import { Confetti } from "../Ambient";
import { SeriesGames } from "../Series";

/** The end-of-game screen: result, score (and series score), what each side did, and the way out. */
export function ResultPanel({
  winner,
  meId,
  me,
  opp,
  series,
  summaries,
  matchContinues,
  rating,
  reason,
  onLook,
}: {
  winner: string;
  meId: string;
  me: SnapshotPlayer;
  opp?: SnapshotPlayer;
  series?: MatchSeries | null;
  /** The server's counts for every finished game of the match; without them only the score shows. */
  summaries: GameSummary[];
  matchContinues: boolean;
  /** A ranked game's rating change for this player, once the server sends it. */
  rating?: RatingChange | null;
  /** How the game was decided (endReason), when this tab saw it. */
  reason?: string | null;
  /** Hides this screen to look at the final board. */
  onLook: () => void;
}) {
  return (
    <motion.div className={`result ${winner === meId ? "result--win" : "result--loss"}`} role="status" initial={{ opacity: 0 }} animate={{ opacity: 1 }}>
      <span className="result__rays" aria-hidden />
      {winner === meId && <Confetti />}
      <motion.p className="result__title" initial={{ scale: 1.4, opacity: 0 }} animate={{ scale: 1, opacity: 1 }} transition={{ type: "spring", stiffness: 260, damping: 18 }}>
        {winner === meId ? "胜利" : "落败"}
      </motion.p>
      {series && series.bestOf > 1 ? (
        <>
          <p className="result__score">
            {series.wins[meId] ?? 0} : {opp ? (series.wins[opp.id] ?? 0) : 0}
          </p>
          <p className="result__series">
            三局两胜 · 第 {series.gameNumber} 局 {me.score} : {opp?.score ?? 0}
          </p>
        </>
      ) : (
        <p className="result__score">
          {me.score} : {opp?.score ?? 0}
        </p>
      )}
      {reason && <p className="result__why">{reason}</p>}
      {rating && <RatingLine rating={rating} />}
      <SeriesGames summaries={summaries} meId={meId} perGame={Boolean(series && series.bestOf > 1)} />
      <div className="result__actions">
        {matchContinues ? (
          <p className="muted">等待下一局…</p>
        ) : client.tournamentOf(client.state.roomId) ? (
          <button className="btn btn--primary" onClick={() => client.backToTournament()}>
            回到比赛
          </button>
        ) : (
          <button className="btn btn--primary" onClick={() => client.leaveRoom()}>
            返回大厅
          </button>
        )}
        <button className="btn btn--ghost" onClick={onLook}>
          看看终局
        </button>
      </div>
    </motion.div>
  );
}

/** The rating before → after with the change, and the new tier when it moved. */
function RatingLine({ rating }: { rating: RatingChange }) {
  return (
    <motion.p className="result__rating" initial={{ opacity: 0, y: 6 }} animate={{ opacity: 1, y: 0 }} transition={{ delay: 0.4 }}>
      <span className="muted">{rating.before}</span> → <b>{rating.after}</b>
      <span className={rating.delta >= 0 ? "records__win" : "records__loss"}>{signed(rating.delta)}</span>
      {rating.tierAfter !== rating.tierBefore && <span className={tierClass(rating.tierAfter)}>{rating.tierAfter}</span>}
    </motion.p>
  );
}
