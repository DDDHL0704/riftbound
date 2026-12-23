import type { TableBattlefield } from "./types";

/**
 * What conquering a battlefield now would bring the viewer (CN 470–473):
 * - `score`: one point;
 * - `win`: the final point;
 * - `scored`: control and no conquest, the viewer has scored this battlefield this turn already (CN 471.1);
 * - `draw`: a card instead of the point, because some other battlefield was not scored this turn (CN 473.1.b) or a card
 *   says so;
 * - `prevented`: no point, another card keeps it back;
 * - `taken`: control and no conquest, because this battlefield cannot be scored yet (遗忘丰碑, CN 470.3 and 471.1).
 *   Nothing that waits for a conquest triggers.
 * `sourceIds` are the public objects behind the last three, when the server names them.
 */
export type Conquest = { kind: "score" | "win" | "scored" | "draw" | "prevented" | "taken"; sourceIds?: string[] };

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
  if (kind) {
    const sourceIds = server.sourceObjectIds;
    if (!sourceIds?.length) return { kind };
    return { kind: kind === "prevented" && sourceIds.includes(bf.battlefieldObjectId) ? "taken" : kind, sourceIds };
  }
  if (scoredBy(bf).includes(meId)) return { kind: "scored" };
  if (score < goal - 1) return { kind: "score" };
  // The final point by conquest needs every battlefield scored this turn, this one included (CN 473.1.b).
  return battlefields.some((other) => other.battlefieldObjectId !== bf.battlefieldObjectId && !scoredBy(other).includes(meId))
    ? { kind: "draw" }
    : { kind: "win" };
}

/** The conquest in one line; `source` names the cards behind it, when the server says which. */
export function conquestText({ kind }: Conquest, source: string | null) {
  switch (kind) {
    case "score":
      return "征服 +1 分";
    case "win":
      return "征服 +1 分，获胜";
    case "scored":
      return "取得控制权，本回合已在此得分";
    case "draw":
      return source ? `征服，因「${source}」改为抽一张牌` : "征服，最后一分改为抽一张牌";
    case "prevented":
      return source ? `征服，因「${source}」不能得分` : "征服，不能得分";
    case "taken":
      return `取得控制权，${source ? `因「${source}」` : ""}不算征服`;
  }
}
