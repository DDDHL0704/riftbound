import { useMemo, useRef } from "react";
import { client, type ClientState } from "../net/client";
import { frameObjects } from "../game/replay";
import type { ReplayFrame } from "../game/types";
import { Name, useDisplayName } from "./Name";
import { Log } from "./Rail";
import { TournamentCall } from "./Tournament";
import { ReplayBoard, useCardPreview, useStageScale } from "./Replay";
import { Flights } from "./Stage";

/*
 * Watching a room live (#1272): the board as anyone watching sees it, both hands face down, with the record beside
 * it. The first seat sits at the bottom. Between the games of a series there is no board, only the score; when the
 * match is over the last board stays until the watcher leaves.
 */

/** The two seats, first seat first: from the board, else from the series score, else as last seen. */
function seatsOf(frame: ReplayFrame | null, last: string[]) {
  const players = Object.values(frame?.snapshot?.players ?? {}) as { id: string; seat?: string }[];
  if (players.length === 2) return [...players].sort((a, b) => (a.seat ?? "").localeCompare(b.seat ?? "")).map((p) => p.id);
  const scored = Object.keys(frame?.wins ?? {});
  return last.length === 2 ? last : scored.length === 2 ? scored : last;
}

function winnerOf(frame: ReplayFrame) {
  const wins = Object.entries(frame.wins ?? {});
  if (frame.phase === "matchEnded" && wins.length === 2 && wins[0][1] !== wins[1][1]) return wins[0][1] > wins[1][1] ? wins[0][0] : wins[1][0];
  return frame.snapshot?.timing.winnerPlayerId ?? null;
}

function TurnLine({ frame }: { frame: ReplayFrame }) {
  const winner = winnerOf(frame);
  const winnerName = useDisplayName(winner);
  const active = useDisplayName(frame.snapshot?.activePlayerId);
  if (frame.phase === "betweenGames") return <>第 {frame.gameNumber} 局准备中</>;
  if (frame.phase === "matchEnded") return <>{winner ? `${winnerName} 获胜` : "对局结束"}</>;
  if (frame.phase === "gameEnded") return <>{winner ? `${winnerName} 赢下第 ${frame.gameNumber} 局` : `第 ${frame.gameNumber} 局结束`}</>;
  if (!frame.snapshot) return null;
  return (
    <>
      第 {frame.snapshot.turnNumber} 回合 · {active}的回合
    </>
  );
}

export function Watch({ state }: { state: ClientState }) {
  const watching = state.watching!;
  const { watch, ended } = watching;
  const frame = watch.frame;
  const seen = useRef<string[]>([]);
  const seats = seatsOf(frame, seen.current);
  seen.current = seats;
  const [low, high] = seats;
  const objects = useMemo(() => (frame ? frameObjects(frame) : {}), [frame]);
  const stage = useStageScale();
  const { hoverCard, preview } = useCardPreview(frame, low ?? "");
  const series = frame?.snapshot?.bestOf ?? (frame?.wins ? 3 : 1);
  const wins = frame?.wins ?? {};
  const over = ended === "finished" || frame?.phase === "matchEnded";

  return (
    <div className="replay replay--watch" role="main" aria-label="观战">
      <div className="replay__stage" ref={stage}>
        {frame?.snapshot && low ? (
          <ReplayBoard frame={frame} meId={low} oppId={high} loading={false} hoverCard={hoverCard} />
        ) : (
          <div className="replay__blank">
            {frame && low && high ? (
              // Between two games: the series score, each number under its player's name.
              <div className="watch__score">
                <span className="watch__side is-me">
                  <Name handle={low} />
                  <b>{wins[low] ?? 0}</b>
                </span>
                <span className="muted">:</span>
                <span className="watch__side is-opp">
                  <Name handle={high} />
                  <b>{wins[high] ?? 0}</b>
                </span>
              </div>
            ) : (
              <span className="pulse" aria-hidden />
            )}
          </div>
        )}
      </div>

      <aside className="replay__rail">
        <header className="replay__head">
          <button className={`btn btn--small${over ? " btn--primary" : " btn--ghost"}`} onClick={() => client.stopWatching()}>
            {!over ? "退出观战" : watching.table ? "返回比赛" : "返回大厅"}
          </button>
          {/* The two players as the board sets them out, upper seat first, in their sides' colours; a series adds games won. */}
          <ol className="watch__seats">
            {[high, low].map((id, i) =>
              id ? (
                <li key={id} className={`watch__seat ${i ? "is-me" : "is-opp"}`}>
                  <Name handle={id} />
                  {series > 1 && <b>{wins[id] ?? 0}</b>}
                </li>
              ) : null,
            )}
          </ol>
          {!over && <span className="live" aria-label="直播中" />}
        </header>

        {/* A player of the event may watch another table while waiting: their own next one still calls them. */}
        {state.tournamentMatch && <TournamentCall target={state.tournamentMatch} className="tcall--watch" />}

        <p className="replay__turn">{frame ? <TurnLine frame={frame} /> : " "}</p>

        <div className="replay__log log">
          {frame && low && <Log entries={watch.events} objects={objects} meId={low} oppId={high} full={false} watching />}
        </div>
      </aside>
      {frame?.snapshot && low && <Flights key={watch.watchId} snapshot={frame.snapshot} meId={low} batches={[{ seq: watch.seq, events: frame.events }]} frames />}
      {preview}
    </div>
  );
}
