import type { LogEntry } from "../net/client";
import { recordLine } from "./endReason";
import { logFacts } from "./logFacts";
import { revealedCards } from "./reveal";
import type { GameObject, ReplayFrame } from "./types";

/** Frames asked for at a time (#1268 allows 1–8); the page after the one on screen is read ahead. */
export const FRAME_PAGE = 4;
/** So many whole frames are held on either side of the one on screen. Those further off are read again if the viewer comes back to them. */
export const FRAMES_HELD = 30;

export type FramePage = { frames: { index: number; frame: ReplayFrame }[]; nextFrom: number | null };
export type FrameRead = (from: number, limit: number) => Promise<FramePage>;

/** What a replay read answered when it was not the data: the HTTP status (0 without an answer), the server's code, and how long to wait. */
export type ReadError = { status: number; code: string | null; retryAfter: number | null };

/** The server has asked for a pause: until it is over, no page is worth asking for. */
const busy = (e: ReadError) => e.status === 429 || e.status === 503;

/** A read that may well come through in a moment: the network is out, or the server is busy. */
export const passing = (e: ReadError) => e.status === 0 || busy(e);

/** A read there is nothing to wait for. A replay no longer allowed (403) closes, and one that expired (410) is looked up again. */
export const forGood = (e: ReadError | null | undefined) => Boolean(e && !passing(e) && e.status !== 403 && e.status !== 410);

/**
 * The frames of one game of a replay, read a page at a time as the viewer reaches them, never all at once. Wanting
 * a frame reads the page that starts there (or, stepping back towards frames already held, the page that ends
 * there), and once that page is in, the next page ahead too, so stepping and playing forward seldom wait. A page
 * the server cut short leaves its missing frames to be asked for again. A failed read is kept, with the frames it
 * was for, for the screen to show or wait out; `retry` clears it and asks again, and so does wanting another frame,
 * unless the server is busy: the pause it asked for holds for every frame.
 *
 * A frame is a whole board, so only those around the one on screen are held (`FRAMES_HELD`); the record lines of every
 * frame read are kept, each made once.
 */
export function frameStore(count: number, read: FrameRead) {
  const frames = new Map<number, ReplayFrame>();
  const lines = new Map<number, LogEntry[]>();
  let run: { from: number; to: number; lines: LogEntry[] } = { from: 0, to: -1, lines: [] };
  const asked = new Set<number>();
  const listeners = new Set<() => void>();
  let version = 0;
  let failure: { error: ReadError; from: number; end: number } | null = null;
  let last = 0;
  const changed = () => {
    version++;
    for (const l of listeners) l();
  };
  const drop = () => {
    for (const i of frames.keys()) if (Math.abs(i - last) > FRAMES_HELD) frames.delete(i);
  };
  const free = (i: number) => i >= 0 && i < count && !frames.has(i) && !asked.has(i);

  const readAround = (i: number) => {
    if (!free(i)) return;
    let from = i;
    // Coming back towards frames already held: read the page that ends here rather than one frame at a time.
    if (i + 1 < count && !free(i + 1)) while (from > i - FRAME_PAGE + 1 && free(from - 1)) from--;
    let limit = 0;
    while (limit < FRAME_PAGE && free(from + limit)) limit++;
    for (let k = from; k < from + limit; k++) asked.add(k);
    read(from, limit).then(
      (page) => {
        for (const { index, frame } of page.frames) {
          frames.set(index, frame);
          // Numbered by its frame, a line keeps its number (and stays opened) when frames before it are read later.
          let id = index * 1000;
          if (!lines.has(index)) lines.set(index, frameLines(frame, index, () => ++id));
        }
        for (let k = from; k < from + limit; k++) asked.delete(k);
        drop();
        forget();
        changed();
        want(last);
      },
      (error: ReadError) => {
        for (let k = from; k < from + limit; k++) asked.delete(k);
        if (failure && busy(failure.error)) return;
        // The viewer has moved on, and this page is nowhere near: it is asked for again if they come back to it.
        if (!busy(error) && (last < from - FRAME_PAGE || last >= from + limit)) return want(last);
        failure = { error, from, end: from + limit };
        changed();
      },
    );
  };

  /** Lets go of a failure, but not of a pause the server asked for: only `retry`, at the end of it, does. */
  const forget = () => {
    if (failure && !busy(failure.error)) failure = null;
  };

  const want = (i: number) => {
    // What failed for one frame says nothing about the next one wanted.
    if (i !== last) forget();
    last = i;
    drop();
    if (failure) return;
    readAround(i);
    if (!frames.has(i)) return;
    // One page ahead of the frame on screen.
    let next = i + 1;
    while (next < count && frames.has(next)) next++;
    if (next <= i + FRAME_PAGE) readAround(next);
  };

  return {
    count,
    frame: (i: number) => frames.get(i),
    want,
    failure: () => failure?.error ?? null,
    /** The failure that keeps this very frame from the screen; one of a page read ahead does not. */
    failedAt: (i: number) => (failure && i >= failure.from && i < failure.end ? failure.error : null),
    retry() {
      failure = null;
      changed();
      want(last);
    },
    /**
     * The record leading up to frame `i`: the lines of the unbroken run of frames read that ends there, in order, the
     * same list while that run is the same. After a jump it starts at the jump, not with the early frames read before
     * and a gap after them.
     */
    upTo(i: number): LogEntry[] {
      let from = i + 1;
      while (lines.has(from - 1)) from--;
      if (run.from !== from || run.to !== i) {
        const all: LogEntry[] = [];
        for (let k = from; k <= i; k++) all.push(...lines.get(k)!);
        run = { from, to: i, lines: all };
      }
      return run.lines;
    },
    subscribe(fn: () => void) {
      listeners.add(fn);
      return () => void listeners.delete(fn);
    },
    version: () => version,
  };
}

export type FrameStore = ReturnType<typeof frameStore>;

/**
 * What playing does at frame `at`: goes on, waits for a frame still on its way, or stops at the end of the game or at a
 * frame that will not come, which it goes to like any other so that the screen says why. `gone` when the replay itself
 * cannot be read any more and only the frames held are left.
 */
export function playFrom(store: Pick<FrameStore, "count" | "frame" | "failedAt">, at: number, gone = false): "step" | "wait" | "stop" {
  const lost = (i: number) => !store.frame(i) && (gone || forGood(store.failedAt(i)));
  if (at >= store.count - 1 || lost(at)) return "stop";
  return store.frame(at) && (store.frame(at + 1) || lost(at + 1)) ? "step" : "wait";
}

/**
 * Who won what a frame shows the end of, as its board says: a player who leads the series may still have been given its
 * loss, and both may have lost. Without a board the games won tell it.
 */
export function winnerOf(frame: ReplayFrame): string | null {
  if (frame.snapshot) return frame.snapshot.timing.winnerPlayerId ?? null;
  const [a, b] = Object.entries(frame.wins ?? {});
  if (frame.phase !== "matchEnded" || !a || !b || a[1] === b[1]) return null;
  return a[1] > b[1] ? a[0] : b[0];
}

/** Every card on a frame's board, by object id. */
export function frameObjects(frame: ReplayFrame) {
  const all: Record<string, GameObject> = {};
  for (const p of Object.values(frame.snapshot?.players ?? {})) Object.assign(all, p.objects);
  return all;
}

/**
 * One frame's events as record lines, numbered from `nextId`: the server's own live lines (#1279), already hidden as
 * this viewer sees them, built as the live table builds its record. A GAME_UPDATED is only a stand-in for an event
 * the viewer may not see, so it leaves no line. `tick` groups one frame's lines as one action.
 */
export function frameLines(frame: ReplayFrame, tick: number, nextId: () => number): LogEntry[] {
  const facts = logFacts(frame.events);
  return frame.events.flatMap((e, i): LogEntry[] => {
    if (e.kind === "GAME_UPDATED") return [];
    const cards = revealedCards(e);
    // A viewer's turn event does not say whose turn it is, which colours the divider; the board it leads to does.
    const actor = facts[i].actor ?? (e.kind === "TURN_PLAYER_ADVANCED" ? frame.snapshot?.timing.turnPlayerId : undefined);
    return [{ id: nextId(), tick, game: frame.gameNumber, kind: e.kind, text: recordLine(e), tone: "event", ...(cards.length ? { cards } : {}), ...facts[i], ...(actor ? { actor } : {}) }];
  });
}
