import type { CardInfo, GameEvent } from "../../../game/types";
import { cardOf, type InfoOf } from "../events";
import type { Cast } from "../plan";

/** From this cost on a unit enters with the big entrance. */
const BIG = 6;
const isBig = (card: CardInfo | undefined) => Boolean(card?.category.includes("单位") && (card.cost ?? 0) >= BIG);

export type EntranceMoments = {
  /** Big units that came into play: a unit does not go on the chain. */
  entered: Cast[];
};

export function planEntrances(events: GameEvent[], meId: string, infoOf: InfoOf): EntranceMoments {
  const entered: Cast[] = [];
  const confirmed = new Map<string, Cast>();
  const turned = new Set<string>();
  for (const event of events) {
    const { kind, payload: p = {} } = event;
    const card = cardOf(event, meId);
    // One that lay there face down turns over instead (ui/Stage.tsx).
    if (kind === "CARD_PLAYED" && p.playedFromStandby) turned.add(card.id);
    // The event of the unit itself names the unit but not its card; this one comes before it.
    else if (kind === "PERMANENT_CONFIRMED" && isBig(infoOf(card.cardNo)) && !turned.has(card.id)) confirmed.set(card.id, card);
    else if ((kind === "UNIT_PLAYED_TO_BASE" || kind === "UNIT_PLAYED_TO_BATTLEFIELD") && confirmed.has(card.id)) entered.push(confirmed.get(card.id)!);
  }
  return { entered };
}
