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

/** A card that was played. */
export type Cast = { id: string; cardNo: string; mine: boolean };
export type Moments = {
  /** Big units that came into play: a unit does not go on the chain. */
  entered: Cast[];
  /** Fire spells played to the chain. */
  cast: Cast[];
  /** What a fire spell that resolved hits: each unit once, with all the damage dealt to it, `killed` when that destroys it. */
  hits: { source: string; mine: boolean; target: string; damage: number; killed: boolean }[];
  /** The events those hits are made of: damage from elsewhere to the same unit is not among them. */
  hitBy: Set<GameEvent>;
  /** Spells that left the chain, resolved or countered. */
  done: string[];
  /** More happened than a player letting something pass: what is still in the air makes way. */
  any: boolean;
};

const text = (v: unknown) => (typeof v === "string" ? v : "");

export function planMoments(events: GameEvent[], meId: string, infoOf = cardInfo): Moments {
  const plan: Moments = { entered: [], cast: [], hits: [], hitBy: new Set(), done: [], any: events.some((e) => !e.kind.endsWith("_PASSED")) };
  const fires = new Map<string, boolean>();
  const confirmed = new Map<string, Cast>();
  const turned = new Set<string>();
  for (const event of events) {
    const { kind, payload: p = {} } = event;
    const card = { id: text(p.sourceObjectId), cardNo: text(p.cardNo), mine: (p.controllerId ?? p.playerId) === meId };
    const info = infoOf(card.cardNo);
    if (kind === "STACK_ITEM_RESOLVED" || kind === "STACK_ITEM_COUNTERED") plan.done.push(card.id);
    // One that lay there face down turns over instead (ui/Stage.tsx).
    if (kind === "CARD_PLAYED" && p.playedFromStandby) turned.add(card.id);
    // The event of the unit itself names the unit but not its card; this one comes before it.
    else if (kind === "PERMANENT_CONFIRMED" && isBig(info) && !turned.has(card.id)) confirmed.set(card.id, card);
    else if ((kind === "UNIT_PLAYED_TO_BASE" || kind === "UNIT_PLAYED_TO_BATTLEFIELD") && confirmed.has(card.id)) plan.entered.push(confirmed.get(card.id)!);
    else if (kind === "STACK_ITEM_ADDED" && isFire(info)) plan.cast.push(card);
    else if (kind === "STACK_ITEM_RESOLVED" && isFire(info)) fires.set(card.id, card.mine);
    else if (kind === "DAMAGE_APPLIED" && Number(p.damage) > 0 && p.targetObjectId && fires.has(card.id)) {
      const target = text(p.targetObjectId);
      const hit = plan.hits.find((h) => h.target === target);
      if (hit) hit.damage += Number(p.damage);
      else plan.hits.push({ source: card.id, mine: fires.get(card.id)!, target, damage: Number(p.damage), killed: false });
      plan.hitBy.add(event);
    } else if (kind === "UNIT_DESTROYED") {
      const hit = plan.hits.find((h) => h.target === p.targetObjectId);
      if (!hit) continue;
      hit.killed = true;
      plan.hitBy.add(event);
    }
  }
  return plan;
}
