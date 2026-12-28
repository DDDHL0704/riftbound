import type { GameEvent } from "../../../game/types";
import { text } from "../events";

/** A battlefield that was conquered, or held as its player's turn began. */
export type Taken = { event: GameEvent; field: string; mine: boolean; held: boolean };
/** Points for one player. `from`: what they came from, a battlefield or a card. */
export type Points = { event: GameEvent; player: string; mine: boolean; amount: number; from: string };
export type ConquestMoments = {
  taken: Taken[];
  points: Points[];
  /** The events of both: Stage and EventFx tell them not as they come in, but when the layer says so (gpu.ts). */
  told: Set<GameEvent>;
};

export function planConquests(events: GameEvent[], meId: string): ConquestMoments {
  const plan: ConquestMoments = { taken: [], points: [], told: new Set() };
  for (const event of events) {
    const { kind, payload: p = {} } = event;
    const player = text(p.playerId);
    const mine = player === meId;
    const field = text(p.battlefieldObjectId ?? p.battlefieldId);
    // Conquering or holding may bring a card in place of the point, or nothing at all: then no SCORE_GAINED follows.
    if (kind === "BATTLEFIELD_CONQUERED" || kind === "BATTLEFIELD_HELD") plan.taken.push({ event, field, mine, held: kind === "BATTLEFIELD_HELD" });
    else if (kind === "SCORE_GAINED" && Number(p.amount) > 0) plan.points.push({ event, player, mine, amount: Number(p.amount), from: field || text(p.sourceObjectId) });
    else continue;
    plan.told.add(event);
  }
  return plan;
}
