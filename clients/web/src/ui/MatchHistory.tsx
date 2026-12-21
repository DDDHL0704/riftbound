import { useEffect, useState } from "react";
import { cardName, useCards } from "../game/cards";
import { client } from "../net/client";
import { pickMatches, type HistoryMode as Mode, type HistoryResult as Result } from "../game/history";
import type { PlayerMatch } from "../game/types";
import { Seg } from "./Pickers";
import { Avatar, MODE_NAME, signed } from "./Profile";
import { Name } from "./Name";

type Page = { items: PlayerMatch[]; nextCursor: string | null; total: number | null };

const MODES: readonly (readonly [Mode, string])[] = [
  ["", "全部"],
  ["ranked", "排位"],
  ["quick", "快速"],
  ["friend", "好友"],
  ["sealed", "现开"],
  ["practice", "人机"],
  ["tournament", "小比赛"],
];
const RESULTS: readonly (readonly [Result, string])[] = [
  ["", "全部"],
  ["win", "胜"],
  ["loss", "负"],
];

/**
 * One page of a player's finished matches, newest first, by mode and result. GET /players/{handle}/history pages
 * and filters on the server; a server without it answers 404 or the web page itself (the SPA fallback), and then
 * the latest 20 from /matches are filtered here, with no further pages.
 */
async function readPage(server: string, handle: string, mode: Mode, result: Result, cursor: string | null): Promise<Page> {
  const base = `${server.replace(/\/$/, "")}/players/${encodeURIComponent(handle)}`;
  const query = new URLSearchParams({ limit: "20" });
  if (mode) query.set("mode", mode);
  if (result) query.set("result", result);
  if (cursor) query.set("cursor", cursor);
  const paged = await fetch(`${base}/history?${query}`);
  if (paged.ok && paged.headers.get("content-type")?.includes("json")) return (await paged.json()) as Page;
  const latest = await fetch(`${base}/matches?limit=20`);
  if (!latest.ok) throw latest.status;
  return { items: pickMatches((await latest.json()) as PlayerMatch[], mode, result), nextCursor: null, total: null };
}

const date = (iso: string) => {
  const d = new Date(iso);
  return Number.isNaN(d.getTime())
    ? ""
    : d.toLocaleString("zh-CN", { year: d.getFullYear() === new Date().getFullYear() ? undefined : "numeric", month: "numeric", day: "numeric", hour: "2-digit", minute: "2-digit" });
};

/**
 * Every match a player finished (12-21): date, mode, opponent, both legends, result and best-of-three score, newest
 * first. Anyone may read the list; only the player's own rows carry 回放, since a replay is theirs alone.
 */
export function MatchHistory({ server, handle, own, onBack }: { server: string; handle: string; own: boolean; onBack: () => void }) {
  useCards();
  const [mode, setMode] = useState<Mode>("");
  const [result, setResult] = useState<Result>("");
  const [page, setPage] = useState<Page | null>(null);
  const [state, setState] = useState<"loading" | "ready" | "failed">("loading");
  const [more, setMore] = useState(false);

  useEffect(() => {
    let alive = true;
    setState("loading");
    readPage(server, handle, mode, result, null).then(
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
  }, [server, handle, mode, result]);

  const next = async () => {
    if (!page?.nextCursor) return;
    setMore(true);
    try {
      const p = await readPage(server, handle, mode, result, page.nextCursor);
      setPage({ items: [...page.items, ...p.items.filter((m) => !page.items.some((x) => x.roomId === m.roomId))], nextCursor: p.nextCursor, total: p.total ?? page.total });
    } catch {
      client.toast("没能读到更多对局，稍后再试。");
    }
    setMore(false);
  };

  const items = page?.items ?? [];
  return (
    <div className="history">
      <div className="history__bar">
        <Seg<Mode> label="模式" value={mode} options={MODES} onChange={setMode} />
        <Seg<Result> label="胜负" value={result} options={RESULTS} onChange={setResult} />
        {page?.total != null && <span className="muted history__total">共 {page.total} 局</span>}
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
            <HistoryRow key={m.roomId} m={m} own={own} />
          ))}
        </ol>
      )}
      {page?.nextCursor && state === "ready" && (
        <button className="btn btn--ghost history__more" disabled={more} onClick={() => void next()}>
          更多对局
        </button>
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

function HistoryRow({ m, own }: { m: PlayerMatch; own: boolean }) {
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
      {own && (
        // The replay screen comes with the replay line's contract (PR 4); the entry already sits where it will be.
        <button className="btn btn--small history__replay" disabled title="回放还没开放">
          回放
        </button>
      )}
    </li>
  );
}
