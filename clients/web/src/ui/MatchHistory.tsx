import { useEffect, useState } from "react";
import { cardName, useCards } from "../game/cards";
import { client } from "../net/client";
import { HISTORY_PAGE, pageCount, type HistoryMode as Mode, type HistoryResult as Result } from "../game/history";
import type { PlayerMatch } from "../game/types";
import { Seg } from "./Pickers";
import { Avatar, MODE_NAME, signed } from "./Profile";
import { Name } from "./Name";
import { Replay } from "./Replay";

type Page = { items: PlayerMatch[]; nextCursor: string | null; total: number };

const MODES: readonly (readonly [Mode, string])[] = [
  ["", "全部"],
  ["ranked", "排位"],
  ["quick", "快速"],
  ["friend", "好友"],
  ["sealed", "现开"],
  ["draft", "轮抽"],
  ["practice", "人机"],
  ["tournament", "小比赛"],
];
const RESULTS: readonly (readonly [Result, string])[] = [
  ["", "全部"],
  ["win", "胜"],
  ["loss", "负"],
];

/** One page of a player's finished matches, newest first, filtered on the server (#1268). */
export async function readHistory(handle: string, mode: Mode = "", result: Result = "", cursor: string | null = null): Promise<Page> {
  const query = new URLSearchParams({ limit: String(HISTORY_PAGE) });
  if (mode) query.set("mode", mode);
  if (result) query.set("result", result);
  if (cursor) query.set("cursor", cursor);
  const response = await client.readSigned(`/players/${encodeURIComponent(handle)}/history?${query}`);
  if (!response?.ok) throw response?.status ?? 0;
  return (await response.json()) as Page;
}

const date = (iso: string) => {
  const d = new Date(iso);
  return Number.isNaN(d.getTime())
    ? ""
    : d.toLocaleString("zh-CN", { year: d.getFullYear() === new Date().getFullYear() ? undefined : "numeric", month: "numeric", day: "numeric", hour: "2-digit", minute: "2-digit" });
};

/**
 * Every match a player finished (12-21): date, mode, opponent, both legends, result and best-of-three score, newest
 * first, a page at a time. Anyone may read the list; only the player's own rows carry 回放, since a replay is theirs
 * alone. A replay opens over the list and closing it comes back to the same page.
 */
export function MatchHistory({ handle, own, onBack, onWatch }: { handle: string; own: boolean; onBack: () => void; onWatch?: (on: boolean) => void }) {
  useCards();
  const [mode, setMode] = useState<Mode>("");
  const [result, setResult] = useState<Result>("");
  // The cursor each page was read with; page n is cursors[n], the first page has none.
  const [cursors, setCursors] = useState<(string | null)[]>([null]);
  const [at, setAt] = useState(0);
  const [page, setPage] = useState<Page | null>(null);
  const [state, setState] = useState<"loading" | "ready" | "failed">("loading");
  const [watching, setWatching] = useState<PlayerMatch | null>(null);
  // Matches whose replay the server refused to this player (403): their 回放 goes away.
  const [refused, setRefused] = useState<Set<string>>(new Set());

  // A new filter starts again from the first page.
  const filter = (m: Mode, r: Result) => {
    setMode(m);
    setResult(r);
    setCursors([null]);
    setAt(0);
  };

  useEffect(() => {
    let alive = true;
    setState("loading");
    readHistory(handle, mode, result, cursors[at] ?? null).then(
      (p) => {
        if (!alive) return;
        setPage(p);
        setState("ready");
      },
      () => alive && setState("failed"),
    );
    return () => {
      alive = false;
    };
  }, [handle, mode, result, cursors, at]);

  const next = () => {
    if (!page?.nextCursor) return;
    setCursors([...cursors.slice(0, at + 1), page.nextCursor]);
    setAt(at + 1);
  };

  const watch = (m: PlayerMatch | null) => {
    setWatching(m);
    onWatch?.(m !== null);
  };

  if (watching)
    return (
      <Replay
        match={watching}
        onClose={() => watch(null)}
        onRefused={() => {
          setRefused(new Set([...refused, watching.roomId]));
          watch(null);
          client.toast("这局的回放只有对局双方能看。");
        }}
      />
    );

  const items = page?.items ?? [];
  const pages = page ? pageCount(page.total) : 1;
  return (
    <div className="history">
      <div className="history__bar">
        <Seg<Mode> label="模式" value={mode} options={MODES} onChange={(m) => filter(m, result)} />
        <Seg<Result> label="胜负" value={result} options={RESULTS} onChange={(r) => filter(mode, r)} />
        {page && <span className="muted history__total">共 {page.total} 局</span>}
        <button className="btn btn--ghost btn--small history__back" onClick={onBack}>
          返回资料
        </button>
      </div>
      {state === "failed" ? (
        <p className="muted">对局没有读到，请稍后再试。</p>
      ) : state === "ready" && !items.length ? (
        <p className="muted">{mode || result ? "没有符合条件的对局。" : "还没有打完的对局。"}</p>
      ) : (
        <ol className={`history__list${state === "loading" ? " is-loading" : ""}`}>
          {items.map((m) => (
            <HistoryRow key={m.roomId} m={m} replay={own && m.replayAvailable === true && !refused.has(m.roomId)} onReplay={() => watch(m)} />
          ))}
        </ol>
      )}
      {pages > 1 && state !== "failed" && (
        <nav className="history__pages" aria-label="翻页">
          <button className="btn btn--ghost btn--small" disabled={at === 0 || state === "loading"} onClick={() => setAt(at - 1)}>
            上一页
          </button>
          <span className="muted">
            {at + 1} / {pages}
          </span>
          <button className="btn btn--ghost btn--small" disabled={!page?.nextCursor || state === "loading"} onClick={next}>
            下一页
          </button>
        </nav>
      )}
    </div>
  );
}

function Legend({ cardNo }: { cardNo: string | null }) {
  if (!cardNo) return <span className="history__legend muted">—</span>;
  return (
    <span className="history__legend">
      <Avatar cardNo={cardNo} name={cardName(cardNo)} size={22} />
      <span>{cardName(cardNo)}</span>
    </span>
  );
}

function HistoryRow({ m, replay, onReplay }: { m: PlayerMatch; replay: boolean; onReplay: () => void }) {
  const games = m.myGameWins != null && m.opponentGameWins != null ? `${m.myGameWins}:${m.opponentGameWins}` : "";
  const outcome = m.voided ? "作废" : m.won ? "胜" : "负";
  return (
    <li className="history__row">
      <span className={`history__result ${m.voided ? "muted" : m.won ? "records__win" : "records__loss"}`}>{outcome}</span>
      <span className="history__when muted">{date(m.finishedAtUtc)}</span>
      <span className="history__mode">{MODE_NAME[m.mode ?? ""] ?? "早期对局"}</span>
      <span className="history__opp">{m.mode === "practice" ? "电脑" : m.opponent ? <Name handle={m.opponent} /> : "—"}</span>
      <span className="history__legends">
        <Legend cardNo={m.myLegendCardNo} />
        <span className="muted">对</span>
        <Legend cardNo={m.opponentLegendCardNo} />
      </span>
      <b className="history__games">{games}</b>
      <span className={`history__delta ${m.ratingDelta != null && m.ratingDelta < 0 ? "records__loss" : "records__win"}`}>
        {m.ratingDelta != null && !m.voided ? signed(m.ratingDelta) : ""}
      </span>
      {replay ? (
        <button className="btn btn--small history__replay" onClick={onReplay}>
          回放
        </button>
      ) : (
        <span className="history__replay" />
      )}
    </li>
  );
}
