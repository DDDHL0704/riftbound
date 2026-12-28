import type { GameEvent } from "../../../game/types";
import { text } from "../events";

export type GearMoments = {
  /** Gear that came into play, tokens among it. `turned`: one that lay there face down. */
  forged: { id: string; turned: boolean }[];
  /** Gear that was put on a unit, whatever did that; one after the other, only the last counts. */
  worn: { gear: string; unit: string }[];
  /** Gear that was destroyed. `by`: the card that did it. */
  scrapped: { gear: string; by: string }[];
};

const ENTERS = ["EQUIPMENT_PLAYED_TO_BASE", "EQUIPMENT_PLAYED_TO_BATTLEFIELD", "EQUIPMENT_TOKEN_CREATED"];

export function planGear(events: GameEvent[]): GearMoments {
  const forged: GearMoments["forged"] = [];
  const worn = new Map<string, string>();
  const scrapped: GearMoments["scrapped"] = [];
  const turned = new Set<string>();
  for (const { kind, payload: p = {} } of events) {
    const gear = text(p.tokenObjectId ?? p.equipmentObjectId);
    if (kind === "CARD_PLAYED" && p.playedFromStandby) turned.add(text(p.sourceObjectId));
    else if (ENTERS.includes(kind)) forged.push({ id: gear, turned: turned.has(gear) });
    else if (kind === "EQUIPMENT_ATTACHED") worn.set(gear, text(p.unitObjectId));
    else if (kind === "EQUIPMENT_DESTROYED") scrapped.push({ gear: text(p.targetObjectId), by: text(p.sourceObjectId) });
  }
  return { forged, worn: [...worn].map(([gear, unit]) => ({ gear, unit })), scrapped };
}
