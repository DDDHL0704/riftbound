import { revealedCards } from "./reveal";
import type { GameEvent, Snapshot } from "./types";

/**
 * One public play by a player this game, as this tab saw it arrive: a card played, a face-down standby card set
 * (never named), or cards shown to both players.
 */
export type PlayRecord = {
  id: number;
  playerId: string;
  kind: "play" | "hidden" | "reveal";
  /** In the order shown; null is a card this viewer may not see, drawn as its back. */
  cards: (string | null)[];
  turn: number;
  turnPlayerId: string;
  /** Room event step of the command that made it, from the next snapshot's rewind targets (rewindable rooms only). */
  step?: number;
  /**
   * Waiting for the snapshot that follows its batch: "step" for the rewind step, "turn" also for the turn (a new
   * turn began earlier in the same batch, so the snapshot from before the batch names the previous one).
   */
  pending?: "step" | "turn";
};

/**
 * The current game's plays. The server keeps no history a client can fetch, so a page loaded mid-game starts
 * from the turn it joined on (`from`); `from` is null when this tab saw the game begin.
 *
 * `records` is what the game now stands on. A rewind may later pick a step of a branch it left (ADR 0007), so
 * every play seen stays in `seen` and each rewind in `rewinds`, and `records` is worked out again from them.
 */
export type Plays = {
  game: number;
  from: number | null;
  lastStep: number;
  records: PlayRecord[];
  seen: PlayRecord[];
  /** `at` is the accepting command's step, known from the snapshot after it; `to` is the step it went back to. */
  rewinds: { at?: number; to: number }[];
};

let seq = 0;

const gameOf = (s: Snapshot | null) => s?.series?.gameNumber ?? 1;

// The server redacts what a viewer may not see: a hidden object's card number is null or "HIDDEN".
const visible = (cardNo: unknown) => (typeof cardNo === "string" && cardNo && cardNo !== "HIDDEN" ? cardNo : null);

function fresh(s: Snapshot | null): Plays {
  // Before play (room setup, a series between games, the mulligan) nothing has been played yet, so the record is
  // complete from here.
  const began = !s || s.timing.roomStatus !== "IN_PROGRESS" || s.timing.phase === "MULLIGAN" || (s.series != null && s.series.phase !== "playing");
  return { game: gameOf(s), from: began ? null : s.turnNumber, lastStep: maxStep(s), records: [], seen: [], rewinds: [] };
}

function maxStep(s: Snapshot | null) {
  return Math.max(0, ...(s?.rewindTargets ?? []).map((t) => t.step));
}

/**
 * The plays behind the current state. Steps rise across branches, so walking back from now: the plays after the
 * latest rewind belong, then those before the step it went back to and after the rewind before that, and so on.
 * A play without a step (a room without rewinds, or one still waiting for its snapshot) always belongs.
 */
function onPath(seen: PlayRecord[], rewinds: Plays["rewinds"], pendingAt: number) {
  const at = (r: Plays["rewinds"][number]) => r.at ?? pendingAt;
  const kept = new Set<PlayRecord>();
  let until = Infinity;
  for (;;) {
    const before = rewinds.filter((r) => at(r) < until);
    const last = before.reduce<Plays["rewinds"][number] | null>((a, r) => (!a || at(r) > at(a) ? r : a), null);
    const from = last ? at(last) : -Infinity;
    for (const r of seen) if (r.step !== undefined && r.step > from && r.step < until) kept.add(r);
    if (!last) break;
    until = last.to;
  }
  return seen.filter((r) => r.step === undefined || kept.has(r));
}

/** Adds the plays in one event batch; `snapshot` is the latest one, from before these events. */
export function recordPlays(plays: Plays | null, events: GameEvent[], snapshot: Snapshot | null): Plays {
  let next = plays && plays.game === gameOf(snapshot) ? plays : fresh(snapshot);
  let turnBegan = false;
  const added: PlayRecord[] = [];
  for (const e of events) {
    const p = e.payload ?? {};
    if (e.kind === "TURN_START_BEGAN") {
      turnBegan = true;
      continue;
    }
    if (e.kind === "MATCH_REWOUND" && typeof p.targetStep === "number") {
      // The game went back to before that command. Until the snapshot names the accepting step, the rewind counts
      // as after every play seen.
      const rewinds = [...next.rewinds, { to: p.targetStep }];
      next = { ...next, rewinds, records: onPath(next.seen, rewinds, next.lastStep + 0.5) };
      continue;
    }
    const playerId = p.playerId;
    if (typeof playerId !== "string") continue;
    let kind: PlayRecord["kind"];
    let cards: (string | null)[];
    if (e.kind === "CARD_PLAYED") {
      kind = "play";
      cards = [visible(p.cardNo)];
    } else if (e.kind === "CARD_HIDDEN") {
      kind = "hidden";
      cards = [null];
    } else {
      cards = revealedCards(e)
        .map(visible)
        .filter((c) => c !== null);
      if (!cards.length) continue;
      kind = "reveal";
    }
    added.push({
      id: ++seq,
      playerId,
      kind,
      cards,
      turn: snapshot?.turnNumber ?? 0,
      turnPlayerId: snapshot?.timing.turnPlayerId ?? "",
      pending: turnBegan || !snapshot ? "turn" : "step",
    });
  }
  return added.length ? { ...next, records: [...next.records, ...added], seen: [...next.seen, ...added] } : next;
}

/** Fills in what only the snapshot after a batch knows: the rewind step of its plays, and the turn of a new turn's. */
export function settlePlays(plays: Plays | null, snapshot: Snapshot): Plays {
  if (!plays || plays.game !== gameOf(snapshot)) return fresh(snapshot);
  const top = maxStep(snapshot);
  const unplaced = plays.rewinds.some((r) => r.at === undefined);
  if (!unplaced && !plays.seen.some((r) => r.pending)) return top === plays.lastStep ? plays : { ...plays, lastStep: top };
  // A command's events come first, then its snapshot, whose newest rewind target is that command.
  const step = top > plays.lastStep ? top : undefined;
  const settle = (r: PlayRecord): PlayRecord => {
    if (!r.pending) return r;
    const { pending, ...settled } = r;
    return {
      ...settled,
      ...(step !== undefined ? { step } : {}),
      ...(pending === "turn" ? { turn: snapshot.turnNumber, turnPlayerId: snapshot.timing.turnPlayerId } : {}),
    };
  };
  const seen = plays.seen.map(settle);
  const rewinds = plays.rewinds.map((r) => (r.at === undefined ? { ...r, at: step ?? plays.lastStep + 0.5 } : r));
  return { ...plays, lastStep: top, seen, rewinds, records: onPath(seen, rewinds, top + 0.5) };
}
