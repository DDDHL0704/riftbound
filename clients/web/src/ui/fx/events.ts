import type { CardInfo, GameEvent } from "../../game/types";
import type { Cast } from "./plan";

/** Looks a card up in the catalogue. */
export type InfoOf = (cardNo: string) => CardInfo | undefined;
export const text = (v: unknown) => (typeof v === "string" ? v : "");
/** The card an event is about. */
export const cardOf = ({ payload: p = {} }: GameEvent, meId: string): Cast => ({ id: text(p.sourceObjectId), cardNo: text(p.cardNo), mine: (p.controllerId ?? p.playerId) === meId });
