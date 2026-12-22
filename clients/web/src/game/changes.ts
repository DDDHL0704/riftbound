import { gameOver } from "./endReason";
import { boonCountOf, isStunned } from "./fieldMight";
import type { GameEvent, GameObject, Snapshot } from "./types";

/*
 * What a step did without moving a card: to the units that were on the table before it and still are, and to the
 * table around them. ui/Stage.tsx shows it.
 */

/**
 * Told from the two boards alone: a unit's might counts as the table shows it, whatever moved it (an aura, gear, a
 * battlefield, an attack), and of several changes in one step only the difference is left.
 */
export type UnitChange = {
  id: string;
  /** By how much its might went up or down; 0 when it stayed. */
  might: number;
  stunned: boolean;
  boon: boolean;
};

const onTable = (o: GameObject) =>
  !o.isFaceDown && (o.location?.zone === "BASE" || o.location?.zone === "BATTLEFIELD") && Boolean(o.tags?.includes("CARD_TYPE:UNIT"));
const unitsOn = (board: Snapshot) =>
  new Map(Object.values(board.players).flatMap((p) => Object.values(p.objects)).filter(onTable).map((o) => [o.objectId, o]));

/** A board that comes without events is the same moment sent again (a reconnect); a rewind is no step of play. */
const isStep = (events: GameEvent[]) => events.length > 0 && !events.some((e) => e.kind === "MATCH_REWOUND");

export function planChanges(before: Snapshot, after: Snapshot, events: GameEvent[]): UnitChange[] {
  if (!isStep(events)) return [];
  const was = unitsOn(before);
  return [...unitsOn(after)].flatMap(([id, o]) => {
    const old = was.get(id);
    if (!old) return [];
    const change = { id, might: o.effectivePower - old.effectivePower, stunned: isStunned(o) && !isStunned(old), boon: boonCountOf(o) > boonCountOf(old) };
    return change.might || change.stunned || change.boon ? [change] : [];
  });
}

export type TableChange = {
  /** Spells and abilities made to fail while they waited on the chain: the card shown there, none if it is masked. */
  countered: (string | undefined)[];
  /** Legends that used an ability or had one triggered. */
  legends: string[];
  /** Players who now need one more point to win and did not before. */
  point: string[];
};

/** The players who win with their next point: it takes them to the score this table asks for and ahead of everyone else (CN 474). */
export function matchPoint(board: Snapshot): string[] {
  if (gameOver(board)) return [];
  const goal = board.timing.winningScore || 8;
  const players = Object.values(board.players);
  return players.filter((p) => p.score + 1 >= goal && players.every((o) => p.score + 1 > o.score)).map((p) => p.id);
}

/** How many of a card's abilities wait on the chain. */
const waiting = (board: Snapshot, id: unknown) => board.stack.filter((i) => i.sourceObjectId === id).length;

export function planTable(before: Snapshot, after: Snapshot, events: GameEvent[]): TableChange {
  if (!isStep(events)) return { countered: [], legends: [], point: [] };
  // A player is told which entry it was, a watcher which card it came from. Neither is once that card is back in a hidden
  // hand: then it is the one entry its player has lost.
  const countered = events.flatMap(({ kind, payload: p }) => {
    if (kind !== "STACK_ITEM_COUNTERED") return [];
    const { stack } = before;
    const lost = stack.filter((i) => i.controllerId === p.controllerId && !waiting(after, i.sourceObjectId));
    const item =
      stack.find((i) => i.stackItemId === p.stackItemId) ??
      stack.find((i) => i.sourceObjectId === p.sourceObjectId && p.sourceObjectId !== "HIDDEN") ??
      (lost.length === 1 ? lost[0] : undefined);
    return item ? [item.cardNo && item.cardNo !== "HIDDEN" ? item.cardNo : undefined] : [];
  });
  // An ability shows when it goes on the chain, or as it resolves when it never waited there.
  const has = (kind: string, id: string) => events.some((e) => e.kind === kind && (e.payload.legendObjectId ?? e.payload.sourceObjectId) === id);
  const legends = Object.values(after.players)
    .flatMap((p) => p.zones.legendZone)
    .filter((id) => waiting(after, id) > waiting(before, id) || has("LEGEND_ABILITY_ACTIVATED", id) || (!waiting(before, id) && has("LEGEND_TRIGGER_RESOLVED", id)));
  const old = matchPoint(before);
  return { countered, legends, point: matchPoint(after).filter((p) => !old.includes(p)) };
}
