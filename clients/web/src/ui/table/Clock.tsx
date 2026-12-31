import { useEffect, useRef, useState } from "react";
import { client } from "../../net/client";
import type { MatchClock, RankedClock } from "../../game/types";

// When this tab received each clock, on this machine's monotonic clock. The server's totals hold as of the moment it
// sent them, so counting on from their arrival keeps a wrong system clock on either side out of the figures; the
// listener runs inside the store update, before any render, so a late render does not lose time.
const receivedAt = new WeakMap<MatchClock, number>();
const stamp = (clock: MatchClock) => {
  let at = receivedAt.get(clock);
  if (at === undefined) receivedAt.set(clock, (at = performance.now()));
  return at;
};

// The server stops a player's time as soon as their command arrives and keeps it stopped while the rules resolve,
// which can take a while; the next snapshot only says so afterwards. So this player's own time stops here when a
// command goes out, until a clock newer than the command arrives. A rejected command brings no snapshot, and its
// time was never stopped, so the count resumes in full a moment after the answer.
const RESUME_MS = 1500;
let command: { sentAt: number; answeredAt: number | null } | null = null;
let wasPending = false;
// Nobody knows here what a clock has done since the page's seat went away with its connection: all of them stand at that
// moment, and go on from the figures that come back with the seat.
let awaySince: number | null = null;
const clockNow = () => awaySince ?? performance.now();
client.subscribe(() => {
  const { snapshot, pending, restoring } = client.getState();
  const now = performance.now();
  awaySince = restoring ? (awaySince ?? now) : null;
  if (pending && !wasPending) command = { sentAt: now, answeredAt: null };
  if (!pending && wasPending && command) command.answeredAt = now;
  wasPending = pending;
  if (snapshot?.clock && stamp(snapshot.clock) > (command?.sentAt ?? Infinity)) command = null;
});

/** Where this player's own running time stands still: from the command sent after this clock arrived. */
function ownStop(clock: MatchClock, now: number) {
  if (!command || command.sentAt < stamp(clock)) return now;
  return command.answeredAt !== null && now - command.answeredAt > RESUME_MS ? now : command.sentAt;
}

/** m:ss, or h:mm:ss from an hour on. */
export function clockText(ms: number) {
  const s = Math.floor(Math.max(0, ms) / 1000);
  const two = (n: number) => String(n).padStart(2, "0");
  const h = Math.floor(s / 3600);
  const m = Math.floor((s % 3600) / 60);
  return h ? `${h}:${two(m)}:${two(s % 60)}` : `${m}:${two(s % 60)}`;
}

// A player's time stops on the server when their command arrives there, but here only when the next snapshot does,
// so a running total can come back a fraction of a second lower than the one shown. Keep showing the higher figure
// until the count passes it instead of stepping back; a bigger drop is a new game or a rewind and shows at once.
// The final figures of a finished game are the server's exactly.
const HOLD_MS = 2000;

/** The clock's figures as they stand now; re-renders a few times a second while any of them runs. */
function useReading(clock: MatchClock | null | undefined) {
  const running = Boolean(clock && (clock.matchRunning || clock.runningPlayerIds.length));
  const [, tick] = useState(0);
  useEffect(() => {
    if (!running) return;
    const id = window.setInterval(() => tick((n) => n + 1), 250);
    return () => window.clearInterval(id);
  }, [running]);
  const shown = useRef(new Map<string, number>());
  if (!clock) return null;
  const now = clockNow();
  const at = stamp(clock);
  return (key: string, base: number, on: boolean) => {
    const ms = base + (on ? Math.max(0, (key === client.getState().handle ? ownStop(clock, now) : now) - at) : 0);
    const last = shown.current.get(key);
    const value = clock.matchRunning && last !== undefined && last > ms && last - ms < HOLD_MS ? last : ms;
    shown.current.set(key, value);
    return value;
  };
}

const LOW_TOTAL_MS = 3 * 60_000;

/**
 * One player's thinking time; brighter while it runs. Nothing before the game's clock starts. In a ranked game it
 * counts down what is left of the player's budget instead: the budget is the remaining time plus the time used, both
 * from the same capture, so the count runs exactly like the thinking time it mirrors.
 */
export function PlayerTime({
  clock,
  ranked,
  playerId,
  className,
  label,
}: {
  clock?: MatchClock | null;
  ranked?: RankedClock | null;
  playerId?: string;
  className: string;
  label: string;
}) {
  const read = useReading(clock);
  if (!read || !clock || !playerId || !(playerId in clock.playerElapsedMs)) return null;
  const on = clock.runningPlayerIds.includes(playerId);
  const used = read(playerId, clock.playerElapsedMs[playerId], on);
  const runs = on && awaySince === null;
  const budget = ranked && playerId in ranked.totalRemainingMs ? ranked.totalRemainingMs[playerId] + clock.playerElapsedMs[playerId] : null;
  const left = budget === null ? null : budget - used;
  const text = clockText(left ?? used);
  const name = left === null ? label : label.replace("用时", "剩余时间");
  return (
    <span
      className={`${className}${runs ? " is-running" : ""}${left !== null && left < LOW_TOTAL_MS ? " is-low" : ""}`}
      role="timer"
      aria-label={`${name} ${text}`}
      title={name}
    >
      {text}
    </span>
  );
}

const IDLE_WARN_MS = 60_000;

/**
 * The ranked limits about to run out, over the table: the player's own decision under a minute from an idle loss,
 * the same for the opponent, and an opponent who dropped, with the time they have to come back. All counted from
 * when this tab received the snapshot, like the thinking times.
 */
export function RankedWarning({ clock, ranked, me, opp }: { clock?: MatchClock | null; ranked?: RankedClock | null; me: string; opp?: string }) {
  const [, tick] = useState(0);
  const live = Boolean(clock && ranked);
  useEffect(() => {
    if (!live) return;
    const id = window.setInterval(() => tick((n) => n + 1), 250);
    return () => window.clearInterval(id);
  }, [live]);
  if (!clock || !ranked || awaySince !== null) return null;
  const now = performance.now();
  const since = (playerId: string) => (playerId === client.getState().handle ? ownStop(clock, now) : now) - stamp(clock);
  const idle = (playerId: string | undefined) => {
    if (!playerId || !clock.runningPlayerIds.includes(playerId) || !(playerId in ranked.idleRemainingMs)) return null;
    const left = ranked.idleRemainingMs[playerId] - since(playerId);
    return left <= IDLE_WARN_MS ? Math.max(0, Math.ceil(left / 1000)) : null;
  };
  const gone = opp ? ranked.disconnectedSinceUtc[opp] : undefined;
  const away = gone ? ranked.disconnectGraceMs - (Date.parse(ranked.asOfUtc) - Date.parse(gone)) - (now - stamp(clock)) : null;
  const mine = idle(me);
  const theirs = idle(opp);
  const text =
    mine !== null
      ? `${mine} 秒内不操作判负`
      : away !== null
        ? `对手掉线了，${clockText(away)} 内不回来判对手负`
        : theirs !== null
          ? `对手 ${theirs} 秒内不操作判负`
          : null;
  if (!text) return null;
  return (
    <div className={`ranked-warning${mine !== null ? " is-mine" : ""}`} role="timer" aria-live={mine !== null ? "polite" : "off"}>
      {text}
    </div>
  );
}

/** The game's time so far, stopped once the game is over. */
export function MatchTime({ clock, className }: { clock?: MatchClock | null; className: string }) {
  const read = useReading(clock);
  if (!read || !clock) return null;
  const text = clockText(read("match", clock.matchElapsedMs, clock.matchRunning));
  return (
    <span className={`${className}${clock.matchRunning && awaySince === null ? " is-running" : ""}`} role="timer" aria-label={`整局用时 ${text}`} title="整局用时">
      {text}
    </span>
  );
}
