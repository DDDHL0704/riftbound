import { useEffect, useState } from "react";
import { cardName, useCards } from "../game/cards";
import type { PlayerLegend } from "../game/types";
import { Avatar, seasonName } from "./Profile";

// Announcements and the public head count (#1098): anyone may read them, signed in or not.
export type Notice = { id: number; text: string; createdAtUtc: number; expiresAtUtc?: number | null };
type Summary = { onlinePlayers: number; activeMatches: number };

const base = (server: string) => server.replace(/\/$/, "");
const get = <T,>(server: string, path: string) =>
  fetch(base(server) + path).then((r) => (r.ok ? (r.json() as Promise<T>) : Promise.reject(r.status)));

/** "12月14日" for an announcement's date; times are Unix milliseconds. */
export const noticeDate = (ms: number) => {
  const d = new Date(ms);
  return `${d.getMonth() + 1}月${d.getDate()}日`;
};

const HIDDEN_KEY = "riftbound.web.noticesHidden";
function hiddenIds(): number[] {
  try {
    const ids = JSON.parse(localStorage.getItem(HIDDEN_KEY) ?? "[]");
    return Array.isArray(ids) ? ids : [];
  } catch {
    return [];
  }
}

/** The server's live announcements (newest first, at most 3), read again every few minutes while shown. */
function useNotices(server: string) {
  const [notices, setNotices] = useState<Notice[]>([]);
  useEffect(() => {
    let alive = true;
    const load = () =>
      get<Notice[]>(server, "/announcements").then(
        (list) => alive && setNotices(Array.isArray(list) ? list : []),
        () => undefined,
      );
    void load();
    const timer = window.setInterval(load, 5 * 60_000);
    return () => {
      alive = false;
      window.clearInterval(timer);
    };
  }, [server]);
  return notices;
}

/** Announcements over the lobby; each can be put away, and stays away in this browser. */
export function LobbyNotices({ server }: { server: string }) {
  const notices = useNotices(server);
  const [hidden, setHidden] = useState(hiddenIds);
  const shown = notices.filter((n) => !hidden.includes(n.id));
  if (!shown.length) return null;
  const hide = (id: number) => {
    // Only live ids are kept, so the list does not grow forever.
    const next = [...hidden.filter((h) => notices.some((n) => n.id === h)), id];
    setHidden(next);
    try {
      localStorage.setItem(HIDDEN_KEY, JSON.stringify(next));
    } catch {
      /* hidden for this visit only */
    }
  };
  return (
    <ul className="notices" aria-label="公告">
      {shown.map((n) => (
        <li key={n.id}>
          <p>{n.text}</p>
          <span className="muted small">{noticeDate(n.createdAtUtc)}</span>
          <button className="notices__close" aria-label="不再显示这条公告" onClick={() => hide(n.id)}>
            ✕
          </button>
        </li>
      ))}
    </ul>
  );
}

/** How many are on and playing; nothing while nobody is. */
export function busyLine({ onlinePlayers, activeMatches }: { onlinePlayers: number; activeMatches: number }) {
  if (!onlinePlayers) return "";
  return `${onlinePlayers} 人在线${activeMatches ? `，${activeMatches} 局正在进行` : ""}`;
}

/** On the sign-in page: how many are playing now, and the newest announcement. */
export function LoginNews({ server }: { server: string }) {
  const notices = useNotices(server);
  const [summary, setSummary] = useState<Summary | null>(null);
  useEffect(() => {
    let alive = true;
    get<Summary>(server, "/lobby/summary").then(
      (s) => alive && setSummary(s),
      () => alive && setSummary(null),
    );
    return () => {
      alive = false;
    };
  }, [server]);
  const busy = summary ? busyLine(summary) : "";
  if (!busy && !notices.length) return null;
  return (
    <div className="login__news">
      {busy && <p className="muted small">{busy}</p>}
      {notices[0] && <p className="login__notice">{notices[0].text}</p>}
    </div>
  );
}

type LegendStats = { season: string; totalMatches: number; legends: PlayerLegend[] };

/** This month's ranked games by legend (#1098): the most played first, with how often each won. */
export function LegendMeta({ server }: { server: string }) {
  useCards();
  const [stats, setStats] = useState<LegendStats | null>(null);
  useEffect(() => {
    let alive = true;
    get<LegendStats>(server, "/stats/legends").then(
      (s) => alive && setStats(s),
      () => alive && setStats(null),
    );
    return () => {
      alive = false;
    };
  }, [server]);
  if (!stats?.totalMatches || !stats.legends.length) return null;
  return (
    <section className="standing meta">
      <h2>
        {seasonName(stats.season)}排位传奇 <span className="muted small">共 {stats.totalMatches} 局</span>
      </h2>
      <ul className="profile__legends">
        {stats.legends.slice(0, 8).map((l) => (
          <li key={l.legendCardNo}>
            <Avatar cardNo={l.legendCardNo} name={cardName(l.legendCardNo)} size={36} />
            <span>{cardName(l.legendCardNo)}</span>
            <span className="muted">{l.matches} 局</span>
            <b>{Math.round(l.winRate * 100)}%</b>
          </li>
        ))}
      </ul>
    </section>
  );
}
