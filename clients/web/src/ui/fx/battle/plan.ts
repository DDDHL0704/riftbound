import type { GameEvent } from "../../../game/types";
import { text } from "../events";

/** One of a battle, and what the others did to it. */
export type Fighter = {
  id: string;
  damage: number;
  /** So much more was kept from it. */
  kept: number;
  /** All that stood against it could do nothing at all: it was run into, and that was that. */
  spared: boolean;
};
/** The moment at which the two sides of a battle run into each other: all of them at once. */
export type Clash = { field: string; fighters: Fighter[] };
export type BattleMoments = {
  clashes: Clash[];
  /** Units that fall in battle. */
  fallen: string[];
  /** What is told of them and of the blows. Numbers and sounds come at once as ever (Overlay.tsx), but the layer shows the rest in place of the bursts. */
  broken: Set<GameEvent>;
};

const isBlow = ({ kind, payload }: GameEvent) => kind === "DAMAGE_APPLIED" && !!payload?.combatRole;
const inBattle = ({ payload }: GameEvent) => (payload?.destructionAttribution as { instanceId?: string } | undefined)?.instanceId === "COMBAT";
const ids = (list: unknown) => (Array.isArray(list) ? list.map(text) : []);

/**
 * With several units on a side the damage is dealt out only after the battle was declared, and comes later. Who fought is
 * told at the end of the battle, that is with the damage; one without any might deals none, and nothing is told of it.
 * One that left before it came to blows (驭风而行) is named there all the same.
 */
function clashesIn(events: GameEvent[]): Clash[] {
  const blows = events.filter(isBlow);
  return events.flatMap(({ kind, payload }) => {
    if (kind !== "BATTLE_CLEANUP_COMPLETED") return [];
    const battle = (payload?.continuation ?? {}) as Record<string, unknown>;
    const field = text(battle.battlefieldId);
    const stood = new Set([
      ...ids(battle.survivingAttackerObjectIds),
      ...ids(battle.survivingDefenderObjectIds),
      ...blows.flatMap(({ payload: p = {} }) => (p.battlefieldId === field ? [text(p.sourceObjectId), text(p.targetObjectId)] : [])),
      ...events.flatMap((e) => (e.kind === "UNIT_RECALLED_TO_BASE" && e.payload?.battlefieldId === field ? [text(e.payload.targetObjectId)] : [])),
    ]);
    const sides = [ids(battle.attackerObjectIds), ids(battle.defenderObjectIds)].map((side) =>
      side.filter((id) => stood.has(id)).map((id) => {
        const taken = blows.map((e) => e.payload!).filter((p) => p.targetObjectId === id && p.battlefieldId === field);
        const sum = (key: string) => taken.reduce((n, p) => n + Math.max(Number(p[key]) || 0, 0), 0);
        return { id, damage: sum("damage"), kept: sum("preventedDamage") };
      }),
    );
    if (sides.some((side) => !side.length)) return [];
    const fighters = sides.flatMap((side) => side.map((f) => ({ ...f, spared: side.every((s) => !s.damage && !s.kept) })));
    return [{ field, fighters }];
  });
}

export function planBattle(events: GameEvent[]): BattleMoments {
  const target = (e: GameEvent) => text(e.payload?.targetObjectId);
  const fallen = events.filter((e) => e.kind === "UNIT_DESTROYED" && inBattle(e)).map(target);
  const clashes = clashesIn(events);
  const shown = (e: GameEvent) => (["UNIT_DESTROYED", "DAMAGE_APPLIED"].includes(e.kind) && fallen.includes(target(e))) || (isBlow(e) && clashes.some((c) => c.field === e.payload!.battlefieldId));
  return { clashes, fallen, broken: new Set(events.filter(shown)) };
}
