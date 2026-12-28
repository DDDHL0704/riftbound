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

/** The chain's entries that were made to fail, in the order of the events. */
function counteredOn(before: Snapshot, after: Snapshot, events: GameEvent[]) {
  const left = [...before.stack];
  const take = (is: (i: (typeof left)[number]) => boolean) => {
    const at = left.findIndex(is);
    return at < 0 ? undefined : left.splice(at, 1)[0];
  };
  // A player is told which entry it was, a watcher which card it came from.
  const told = events
    .filter((e) => e.kind === "STACK_ITEM_COUNTERED")
    .map(({ payload: p }) => ({
      player: p.controllerId,
      item: take((i) => i.stackItemId === p.stackItemId) ?? take((i) => i.sourceObjectId === p.sourceObjectId && p.sourceObjectId !== "HIDDEN"),
    }));
  // Neither is once that card is back in a hidden hand: then those are the entries its player has lost, if they are as many.
  for (const player of new Set(told.map((t) => t.player))) {
    const open = told.filter((t) => !t.item && t.player === player);
    const lost = left.filter((i) => i.controllerId === player && !waiting(after, i.sourceObjectId));
    if (open.length === lost.length) open.forEach((t, i) => (t.item = lost[i]));
  }
  return told.flatMap((t) => (t.item ? [t.item] : []));
}

/** Legends that used an ability or had one triggered. It shows when it goes on the chain, or as it resolves when it never waited there. */
export function legendsUsed(before: Snapshot, after: Snapshot, events: GameEvent[]): string[] {
  const has = (kind: string, id: string) => events.some((e) => e.kind === kind && (e.payload.legendObjectId ?? e.payload.sourceObjectId) === id);
  return Object.values(after.players)
    .flatMap((p) => p.zones.legendZone)
    .filter((id) => waiting(after, id) > waiting(before, id) || has("LEGEND_ABILITY_ACTIVATED", id) || (!waiting(before, id) && has("LEGEND_TRIGGER_RESOLVED", id)));
}

export function planTable(before: Snapshot, after: Snapshot, events: GameEvent[]): TableChange {
  if (!isStep(events)) return { countered: [], legends: [], point: [] };
  const countered = counteredOn(before, after, events).map(({ cardNo }) => (cardNo && cardNo !== "HIDDEN" ? cardNo : undefined));
  const old = matchPoint(before);
  return { countered, legends: legendsUsed(before, after, events), point: matchPoint(after).filter((p) => !old.includes(p)) };
}
