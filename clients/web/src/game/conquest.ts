import type { TableBattlefield } from "./types";

/**
 * What conquering a battlefield now would bring the viewer (CN 470–473):
 * - `score`: one point;
 * - `win`: the final point (every other battlefield was scored this turn already);
 * - `scored`: nothing, the viewer has scored this battlefield this turn;
 * - `draw`: the final point becomes a card draw, because some other battlefield was not scored this turn (CN 473.1.b).
 */
export type Conquest = "score" | "win" | "scored" | "draw";

/** Who scored the battlefield this turn. Older servers only say that someone scored; that is taken as its controller. */
export function scoredBy(bf: TableBattlefield): string[] {
  return bf.scoredThisTurnPlayerIds ?? (bf.scoredThisTurn && bf.controllerId ? [bf.controllerId] : []);
}

/**
 * The viewer's conquest at this battlefield, or null unless they are about to conquer it: it is contested, they have
 * units here, the opponent has none and the viewer does not control it. Conquest happens only as a contest ends, so a
 * battlefield that is not contested shows nothing. Effects that stop or replace a point (card statics) are not in the
 * snapshot, so they are not reflected here.
 */
export function conquestOutcome(
  bf: TableBattlefield,
  battlefields: TableBattlefield[],
  meId: string,
  oppId: string | undefined,
  score: number,
  goal: number,
): Conquest | null {
  if (!bf.contested || bf.controllerId === meId) return null;
  if (!(bf.unitsBySide[meId]?.length ?? 0) || (oppId && (bf.unitsBySide[oppId]?.length ?? 0))) return null;
  if (scoredBy(bf).includes(meId)) return "scored";
  if (score < goal - 1) return "score";
  // The final point by conquest needs every battlefield scored this turn, this one included (CN 473.1.b).
  return battlefields.some((other) => other.battlefieldObjectId !== bf.battlefieldObjectId && !scoredBy(other).includes(meId))
    ? "draw"
    : "win";
}
