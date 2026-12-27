import { revealedCards } from "./reveal";
import type { EventPosition, GameEvent, Snapshot } from "./types";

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
  /** Room event step of the command that made it: its batch's own, or from the next snapshot's rewind targets. */
  step?: number;
  /**
   * Waiting for the snapshot that follows its batch: "step" for the rewind step, "turn" also for the turn (a new
   * turn began earlier in the same batch, so the snapshot from before the batch names the previous one).
   */
  pending?: "step" | "turn";
};

/**
 * The current game's plays. A page loaded mid-game starts from the turn it joined on (`from`) until the event
 * history is read back (playsFromHistory); `from` is null when the record reaches the game's beginning.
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

/** Which game of the match a snapshot shows: the first where only one is played. */
export const gameOf = (s: Snapshot | null) => s?.series?.gameNumber ?? 1;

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

/** Who did what in one event, when it is a public play: a card played, a standby card set, or cards shown. */
function playOf(e: GameEvent): Pick<PlayRecord, "playerId" | "kind" | "cards"> | null {
  const p = e.payload ?? {};
  const playerId = p.playerId;
  if (typeof playerId !== "string") return null;
  if (e.kind === "CARD_PLAYED") return { playerId, kind: "play", cards: [visible(p.cardNo)] };
  if (e.kind === "CARD_HIDDEN") return { playerId, kind: "hidden", cards: [null] };
  const cards = revealedCards(e)
    .map(visible)
    .filter((c) => c !== null);
  return cards.length ? { playerId, kind: "reveal", cards } : null;
}

export type HistoryBatch = { position: EventPosition; events: GameEvent[] };

/**
 * The current game's plays rebuilt from this seat's event history (RequestEventHistory), for a page loaded mid-game
 * or a connection that dropped batches. Every batch's plays are kept in `seen` with its rewinds, so a later rewind
 * back onto an old branch still finds them; `records` are the plays on the path the game stands on, walked from the
 * newest batch back through each one's previous step. The list is complete when that walk reaches the game's first
 * batch. Plays that arrived live after the history was read (a newer step, or one not known yet) stay; those the history
 * has too are the history's.
 */
export function playsFromHistory(batches: HistoryBatch[], current: Plays | null, snapshot: Snapshot | null): Plays {
  const game = gameOf(snapshot);
  const byStep = new Map(batches.map((b) => [b.position.step, b]));
  const head = Math.max(0, ...byStep.keys());
  const onPath = new Set<number>();
  let step = head;
  for (let b = byStep.get(step); b; b = byStep.get(step)) {
    onPath.add(step);
    step = b.position.previousStep;
  }
  const seen: PlayRecord[] = [];
  const rewinds: Plays["rewinds"] = [];
  for (const b of [...byStep.values()].sort((x, y) => x.position.step - y.position.step)) {
    // A batch that begins a turn holds the end of the last one first; plays after the turn start are the new turn's.
    let turn = b.position.turnNumber;
    let turnPlayerId = b.position.turnPlayerId;
    for (const e of b.events) {
      if (e.kind === "TURN_START_BEGAN") {
        turn = b.position.nextTurnNumber;
        turnPlayerId = b.position.nextTurnPlayerId;
        continue;
      }
      if (e.kind === "MATCH_REWOUND" && typeof e.payload?.targetStep === "number") {
        rewinds.push({ at: b.position.step, to: e.payload.targetStep });
        continue;
      }
      const play = playOf(e);
      if (play) seen.push({ id: ++seq, ...play, turn, turnPlayerId, step: b.position.step });
    }
  }
  const later = current && current.game === game ? current.seen.filter((r) => (r.step === undefined ? r.pending : r.step > head)) : [];
  const first = byStep.get(Math.min(...onPath));
  return {
    game,
    // The walk stops at 0 only after the game's first batch; a gap leaves it on the missing step.
    from: step === 0 ? null : (first?.position.turnNumber ?? snapshot?.turnNumber ?? null),
    lastStep: maxStep(snapshot),
    records: [...seen.filter((r) => onPath.has(r.step!)), ...later],
    seen: [...seen, ...later],
    rewinds,
  };
}

/** Adds the plays in one event batch, made at `step`; `snapshot` is the latest one, from before these events. */
export function recordPlays(plays: Plays | null, events: GameEvent[], snapshot: Snapshot | null, step?: number): Plays {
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
      const rewinds = [...next.rewinds, { at: step, to: p.targetStep }];
      next = { ...next, rewinds, records: onPath(next.seen, rewinds, next.lastStep + 0.5) };
      continue;
    }
    const play = playOf(e);
    if (!play) continue;
    added.push({
      id: ++seq,
      ...play,
      turn: snapshot?.turnNumber ?? 0,
      turnPlayerId: snapshot?.timing.turnPlayerId ?? "",
      step,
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
      step: settled.step ?? step,
      ...(pending === "turn" ? { turn: snapshot.turnNumber, turnPlayerId: snapshot.timing.turnPlayerId } : {}),
    };
  };
  const seen = plays.seen.map(settle);
  const rewinds = plays.rewinds.map((r) => (r.at === undefined ? { ...r, at: step ?? plays.lastStep + 0.5 } : r));
  return { ...plays, lastStep: top, seen, rewinds, records: onPath(seen, rewinds, top + 0.5) };
}
