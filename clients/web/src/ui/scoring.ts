import type { GameEvent } from "../game/types";
import { pointSource } from "./fx/conquer/plan";
import { byOid, centre, heldAt } from "./Stage";

type Pos = { x: number; y: number };

export type Point = { player: string; amount: number };

/**
 * Which events bring points, and to whom. A burnout has no event of its own for that, and its point may be prevented: it
 * says what the score is after it, which is more than before or not. `scores`: those before the events; they come out as
 * those after them.
 */
export function pointsIn(events: GameEvent[], scores: Map<string, number>): Map<GameEvent, Point> {
  const points = new Map<GameEvent, Point>();
  for (const event of events) {
    const { kind, payload: p = {} } = event;
    const burnout = kind === "BURNOUT_APPLIED";
    if (!burnout && kind !== "SCORE_GAINED") continue;
    const player = String(burnout ? p.scoredPlayerId : p.playerId);
    const was = scores.get(player) ?? 0;
    const amount = burnout ? 1 : Number(p.amount);
    const score = burnout ? Number(p.scoredPlayerScore) : was + amount;
    if (!(score > was)) continue;
    scores.set(player, score);
    points.set(event, { player, amount });
  }
  return points;
}

/** As far up as a number can be told: it rises from there. */
export const TOP = 72;
/** Never off the screen: a score column stands at its edge, and a small screen may be scrolled away from where it happens. */
const inView = ({ x, y }: Pos): Pos => ({ x: Math.min(Math.max(x, 48), innerWidth - 48), y: Math.min(Math.max(y, TOP), innerHeight - 30) });

/**
 * Where a point comes from (`at`), and where that is said ("+1 分"). `lit`: its light was seen. `from`: where that left, as
 * what brought the point may be gone by the time it is told.
 */
export function pointAt({ payload: p = {} }: GameEvent, player: string, mine: boolean, lit: boolean, from: Pos | null): { at: Pos; says: Pos } | null {
  const source = byOid(pointSource(p));
  const field = source?.matches(".field") ? centre(source) : null;
  // Beside the stamp: above it are the numbers of the battle.
  const stamp = p.reason === "BATTLEFIELD_CONQUERED_SCORE" ? field : p.reason === "BATTLEFIELD_HELD_SCORE" ? heldAt(source?.dataset.oid, mine) : null;
  if (stamp) return { at: stamp, says: inView({ x: stamp.x + 112, y: stamp.y }) };
  const at = field ?? from ?? centre(source);
  // Clear of the light, and of the banner of a turn that begins.
  if (at) return { at, says: inView({ x: at.x, y: at.y - (field || lit ? 88 : 0) }) };
  const column = centre(byOid(`score:${player}`));
  return column && { at: column, says: inView({ x: column.x + 62, y: column.y }) };
}
