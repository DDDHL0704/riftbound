import { cardInfo } from "../../game/cards";
import type { CardInfo, GameEvent } from "../../game/types";

/*
 * Which of the server's events the effects layer shows. All others keep the effects they have (Stage.tsx, Overlay.tsx).
 */

/** From this cost on a unit enters with the big entrance. */
const BIG = 6;
export const isBig = (card: CardInfo | undefined) => Boolean(card?.category.includes("单位") && (card.cost ?? 0) >= BIG);
/** A red spell that deals damage. */
export const isFire = (card: CardInfo | undefined) => Boolean(card?.category.includes("法术") && card.colors.includes("red") && /造成.{0,12}伤害/.test(card.effect ?? ""));

/** Its play is shown by the layer. */
export const isShown = (card: CardInfo | undefined) => isBig(card) || isFire(card);

/** A card on its way to the chain. */
export type Cast = { id: string; cardNo: string; mine: boolean };
export type Moments = {
  /** Big units played to the chain, and those that are in play now. */
  shown: Cast[];
  entered: Cast[];
  /** Fire spells played to the chain. */
  cast: Cast[];
  /** What a fire spell that resolved hits: each unit once, `killed` when that destroys it. */
  hits: { source: string; mine: boolean; target: string; killed: boolean }[];
};

const text = (v: unknown) => (typeof v === "string" ? v : "");

export function planMoments(events: GameEvent[], meId: string, infoOf = cardInfo): Moments {
  const plan: Moments = { shown: [], entered: [], cast: [], hits: [] };
  const fires = new Map<string, boolean>();
  for (const { kind, payload: p = {} } of events) {
    const card = { id: text(p.sourceObjectId), cardNo: text(p.cardNo), mine: (p.controllerId ?? p.playerId) === meId };
    const info = infoOf(card.cardNo);
    if (kind === "STACK_ITEM_ADDED" && isBig(info)) plan.shown.push(card);
    else if (kind === "STACK_ITEM_ADDED" && isFire(info)) plan.cast.push(card);
    else if ((kind === "UNIT_PLAYED_TO_BASE" || kind === "UNIT_PLAYED_TO_BATTLEFIELD") && isBig(info)) plan.entered.push(card);
    else if (kind === "STACK_ITEM_RESOLVED" && isFire(info)) fires.set(card.id, card.mine);
    else if (kind === "DAMAGE_APPLIED" && Number(p.damage) > 0 && fires.has(card.id)) {
      const target = text(p.targetObjectId);
      if (target && !plan.hits.some((h) => h.target === target)) plan.hits.push({ source: card.id, mine: fires.get(card.id)!, target, killed: false });
    } else if (kind === "UNIT_DESTROYED") {
      const hit = plan.hits.find((h) => h.target === p.targetObjectId);
      if (hit) hit.killed = true;
    }
  }
  return plan;
}
