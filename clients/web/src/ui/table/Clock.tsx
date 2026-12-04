import { useEffect, useRef, useState } from "react";
import { client } from "../../net/client";
import type { MatchClock } from "../../game/types";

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
client.subscribe(() => {
  const { snapshot, pending } = client.getState();
  const now = performance.now();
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
  const now = performance.now();
  const at = stamp(clock);
  return (key: string, base: number, on: boolean) => {
    const ms = base + (on ? Math.max(0, (key === client.getState().handle ? ownStop(clock, now) : now) - at) : 0);
    const last = shown.current.get(key);
    const value = clock.matchRunning && last !== undefined && last > ms && last - ms < HOLD_MS ? last : ms;
    shown.current.set(key, value);
    return value;
  };
}

/** One player's thinking time; brighter while it runs. Nothing before the game's clock starts. */
export function PlayerTime({ clock, playerId, className, label }: { clock?: MatchClock | null; playerId?: string; className: string; label: string }) {
  const read = useReading(clock);
  if (!read || !clock || !playerId || !(playerId in clock.playerElapsedMs)) return null;
  const on = clock.runningPlayerIds.includes(playerId);
  const text = clockText(read(playerId, clock.playerElapsedMs[playerId], on));
  return (
    <span className={`${className}${on ? " is-running" : ""}`} role="timer" aria-label={`${label} ${text}`} title={label}>
      {text}
    </span>
  );
}

/** The game's time so far, stopped once the game is over. */
export function MatchTime({ clock, className }: { clock?: MatchClock | null; className: string }) {
  const read = useReading(clock);
  if (!read || !clock) return null;
  const text = clockText(read("match", clock.matchElapsedMs, clock.matchRunning));
  return (
    <span className={`${className}${clock.matchRunning ? " is-running" : ""}`} role="timer" aria-label={`整局用时 ${text}`} title="整局用时">
      {text}
    </span>
  );
}
