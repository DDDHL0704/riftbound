import { boonCountOf, isStunned } from "./fieldMight";
import type { GameEvent, GameObject, Snapshot } from "./types";

/*
 * What a step did to the units that were on the table before it and still are. Told from the two boards alone: a
 * unit's might counts as the table shows it, whatever moved it (an aura, gear, a battlefield, an attack), and of
 * several changes in one step only the difference is left. ui/Stage.tsx shows them.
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

export function planChanges(before: Snapshot, after: Snapshot, events: GameEvent[]): UnitChange[] {
  // A board that comes without events is the same moment sent again (a reconnect); a rewind is no step of play.
  if (!events.length || events.some((e) => e.kind === "MATCH_REWOUND")) return [];
  const was = unitsOn(before);
  return [...unitsOn(after)].flatMap(([id, o]) => {
    const old = was.get(id);
    if (!old) return [];
    const change = { id, might: o.effectivePower - old.effectivePower, stunned: isStunned(o) && !isStunned(old), boon: boonCountOf(o) > boonCountOf(old) };
    return change.might || change.stunned || change.boon ? [change] : [];
  });
}
