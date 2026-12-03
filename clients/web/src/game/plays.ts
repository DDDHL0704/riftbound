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
 */
export type Plays = { game: number; from: number | null; lastStep: number; records: PlayRecord[] };

let seq = 0;

const gameOf = (s: Snapshot | null) => s?.series?.gameNumber ?? 1;

// The server redacts what a viewer may not see: a hidden object's card number is null or "HIDDEN".
const visible = (cardNo: unknown) => (typeof cardNo === "string" && cardNo && cardNo !== "HIDDEN" ? cardNo : null);

function fresh(s: Snapshot | null): Plays {
  // Before play (room setup, a series between games, the mulligan) nothing has been played yet, so the record is
  // complete from here.
  const began = !s || s.timing.roomStatus !== "IN_PROGRESS" || s.timing.phase === "MULLIGAN" || (s.series != null && s.series.phase !== "playing");
  return { game: gameOf(s), from: began ? null : s.turnNumber, lastStep: maxStep(s), records: [] };
}

function maxStep(s: Snapshot | null) {
  return Math.max(0, ...(s?.rewindTargets ?? []).map((t) => t.step));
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
      // The game went back to before that command: what it and everything after it played is undone.
      const target = p.targetStep;
      next = { ...next, records: next.records.filter((r) => r.step === undefined || r.step < target) };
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
  return added.length ? { ...next, records: [...next.records, ...added] } : next;
}

/** Fills in what only the snapshot after a batch knows: the rewind step of its plays, and the turn of a new turn's. */
export function settlePlays(plays: Plays | null, snapshot: Snapshot): Plays {
  if (!plays || plays.game !== gameOf(snapshot)) return fresh(snapshot);
  const top = maxStep(snapshot);
  if (!plays.records.some((r) => r.pending)) return top === plays.lastStep ? plays : { ...plays, lastStep: top };
  // A command's events come first, then its snapshot, whose newest rewind target is that command.
  const step = top > plays.lastStep ? top : undefined;
  const records = plays.records.map((r) => {
    if (!r.pending) return r;
    const { pending, ...settled } = r;
    return {
      ...settled,
      ...(step !== undefined ? { step } : {}),
      ...(pending === "turn" ? { turn: snapshot.turnNumber, turnPlayerId: snapshot.timing.turnPlayerId } : {}),
    };
  });
  return { ...plays, lastStep: top, records };
}
