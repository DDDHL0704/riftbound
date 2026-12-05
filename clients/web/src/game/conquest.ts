import type { TableBattlefield } from "./types";

/**
 * What conquering a battlefield now would bring the viewer (CN 470–473):
 * - `score`: one point;
 * - `win`: the final point;
 * - `scored`: nothing, the viewer has scored this battlefield this turn;
 * - `draw`: a card instead of the point, because some other battlefield was not scored this turn (CN 473.1.b) or a card
 *   says so;
 * - `prevented`: no point, a card or the battlefield itself stops it.
 * `sourceIds` are the public objects behind a draw or a prevented point, when the server names them.
 */
export type Conquest = { kind: "score" | "win" | "scored" | "draw" | "prevented"; sourceIds?: string[] };

const SERVER_KIND: Record<string, Conquest["kind"]> = {
  SCORE: "score",
  WIN: "win",
  SCORED: "scored",
  DRAW_CARD: "draw",
  PREVENTED: "prevented",
};

/** Who scored the battlefield this turn. Older servers only say that someone scored; that is taken as its controller. */
export function scoredBy(bf: TableBattlefield): string[] {
  return bf.scoredThisTurnPlayerIds ?? (bf.scoredThisTurn && bf.controllerId ? [bf.controllerId] : []);
}

/**
 * The viewer's conquest at this battlefield, or null unless they are about to conquer it: it is contested, they have
 * units here, the opponent has none and the viewer does not control it. Conquest happens only as a contest ends, so a
 * battlefield that is not contested shows nothing. The outcome is the server's (#1000), which runs the same checks as
 * the scoring itself, card statics included; an older server sends none, and then it is worked out from the scores.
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
  const server = bf.conquestOutcomeByPlayer?.[meId];
  const kind = server && SERVER_KIND[server.kind];
  if (kind) return server.sourceObjectIds?.length ? { kind, sourceIds: server.sourceObjectIds } : { kind };
  if (scoredBy(bf).includes(meId)) return { kind: "scored" };
  if (score < goal - 1) return { kind: "score" };
  // The final point by conquest needs every battlefield scored this turn, this one included (CN 473.1.b).
  return battlefields.some((other) => other.battlefieldObjectId !== bf.battlefieldObjectId && !scoredBy(other).includes(meId))
    ? { kind: "draw" }
    : { kind: "win" };
}
