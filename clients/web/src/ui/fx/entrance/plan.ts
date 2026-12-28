import type { CardInfo, GameEvent } from "../../../game/types";
import { cardOf, text, type InfoOf } from "../events";
import type { Cast } from "../plan";
import { COLORS, type Color } from "../spell/plan";

/** From this cost on a unit enters with the big entrance. */
const BIG = 6;
const isBig = (card: CardInfo | undefined) => Boolean(card?.category.includes("单位") && (card.cost ?? 0) >= BIG);

export type EntranceMoments = {
  /** Big units that came into play: a unit does not go on the chain. */
  entered: Cast[];
  /** All other units that came into play, from wherever, tokens among them. `turned`: one that lay there face down. */
  arrived: { id: string; colors: Color[]; turned: boolean }[];
};
const ENTERS = ["UNIT_PLAYED_TO_BASE", "UNIT_PLAYED_TO_BATTLEFIELD", "UNIT_TOKEN_CREATED"];

export function planEntrances(events: GameEvent[], meId: string, infoOf: InfoOf): EntranceMoments {
  const entered: Cast[] = [];
  const arrived: EntranceMoments["arrived"] = [];
  const confirmed = new Map<string, Cast>();
  const turned = new Set<string>();
  for (const event of events) {
    const { kind, payload: p = {} } = event;
    const card = cardOf(event, meId);
    // One that lay there face down turns over instead (ui/Stage.tsx).
    if (kind === "CARD_PLAYED" && p.playedFromStandby) turned.add(card.id);
    // The event of the unit itself names the unit but not its card; this one comes before it.
    else if (kind === "PERMANENT_CONFIRMED" && isBig(infoOf(card.cardNo)) && !turned.has(card.id)) confirmed.set(card.id, card);
    else if (ENTERS.includes(kind)) {
      const id = text(p.tokenObjectId ?? p.unitObjectId);
      if (confirmed.has(id)) entered.push(confirmed.get(id)!);
      else arrived.push({ id, colors: COLORS.filter((c) => Array.isArray(p.tags) && p.tags.includes(`COLOR:${c}`)), turned: turned.has(id) });
    }
  }
  return { entered, arrived };
}
