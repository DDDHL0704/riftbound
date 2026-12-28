import type { GameEvent } from "../game/types";
import { pointSource } from "./fx/conquer/plan";
import { byOid, centre, heldAt } from "./Stage";

type Pos = { x: number; y: number };

/** What an event brings to whom. A burnout brings a point without an event for that, unless the next one says that it was prevented. */
export function pointIn({ kind, payload: p = {} }: GameEvent, next?: GameEvent): { player: string; amount: number } | null {
  if (kind === "SCORE_GAINED" && Number(p.amount) > 0) return { player: String(p.playerId), amount: Number(p.amount) };
  const prevented = next?.kind === "SCORE_GAIN_PREVENTED" && next.payload?.reason === "BURNOUT";
  if (kind === "BURNOUT_APPLIED" && p.scoredPlayerId && !prevented) return { player: String(p.scoredPlayerId), amount: 1 };
  return null;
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
