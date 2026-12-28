import { cardInfo } from "../../game/cards";
import type { CardInfo, GameEvent } from "../../game/types";

/*
 * Which of the server's events the effects layer shows. All others keep the effects they have (Stage.tsx, Overlay.tsx).
 */

/** From this cost on a unit enters with the big entrance. */
const BIG = 6;
const isBig = (card: CardInfo | undefined) => Boolean(card?.category.includes("单位") && (card.cost ?? 0) >= BIG);
const isRedSpell = (card: CardInfo | undefined) => Boolean(card?.category.includes("法术") && card.colors.includes("red"));
/** One that is about to deal damage. Of a card with several effects to choose from, `mode` is the one that was chosen. */
const isFire = (card: CardInfo | undefined, mode: string) => isRedSpell(card) && /造成[^。]*伤害/.test(card!.effect ?? "") && (!mode || mode.includes("DAMAGE"));

/** A card that was played. */
export type Cast = { id: string; cardNo: string; mine: boolean };
/** What a fire spell does to one unit: all the damage it deals to that, `killed` when that is what destroys it. */
export type Hit = { source: string; target: string; damage: number; killed: boolean };
export type Moments = {
  /** Big units that came into play: a unit does not go on the chain. */
  entered: Cast[];
  /** Fire spells played to the chain. */
  cast: Cast[];
  hits: Hit[];
  /** The events those hits are made of: damage from elsewhere to the same unit is not among them. */
  hitBy: Set<GameEvent>;
  /** More happened than a player letting something pass: what is still in the air makes way. */
  any: boolean;
};

/** What a spell does is told after one of these. One that asks for another play before it leaves the chain (曼舞手雷) has done its damage by then. */
const DONE = ["STACK_ITEM_RESOLVED", "EFFECT_PLAY_REQUESTED"];
const text = (v: unknown) => (typeof v === "string" ? v : "");

export function planMoments(events: GameEvent[], meId: string, infoOf = cardInfo): Moments {
  const plan: Moments = { entered: [], cast: [], hits: [], hitBy: new Set(), any: events.some((e) => !e.kind.endsWith("_PASSED")) };
  const fires = new Set<string>();
  const confirmed = new Map<string, Cast>();
  const turned = new Set<string>();
  for (const event of events) {
    const { kind, payload: p = {} } = event;
    const card = { id: text(p.sourceObjectId), cardNo: text(p.cardNo), mine: (p.controllerId ?? p.playerId) === meId };
    const info = infoOf(card.cardNo);
    if (DONE.includes(kind) && isRedSpell(info)) fires.add(card.id);
    // One that lay there face down turns over instead (ui/Stage.tsx).
    if (kind === "CARD_PLAYED" && p.playedFromStandby) turned.add(card.id);
    // The event of the unit itself names the unit but not its card; this one comes before it.
    else if (kind === "PERMANENT_CONFIRMED" && isBig(info) && !turned.has(card.id)) confirmed.set(card.id, card);
    else if ((kind === "UNIT_PLAYED_TO_BASE" || kind === "UNIT_PLAYED_TO_BATTLEFIELD") && confirmed.has(card.id)) plan.entered.push(confirmed.get(card.id)!);
    else if (kind === "STACK_ITEM_ADDED" && isFire(info, text(p.mode))) plan.cast.push(card);
    else if (kind === "DAMAGE_APPLIED" && Number(p.damage) > 0 && p.targetObjectId && fires.has(card.id)) {
      const target = text(p.targetObjectId);
      const hit = plan.hits.find((h) => h.target === target && h.source === card.id);
      if (hit) hit.damage += Number(p.damage);
      else plan.hits.push({ source: card.id, target, damage: Number(p.damage), killed: false });
      plan.hitBy.add(event);
    } else if (kind === "UNIT_DESTROYED") {
      // Whose damage was the last of it, where damage destroyed it; else what did.
      const by = (p.destructionAttribution as { source?: { objectId?: string } } | undefined)?.source?.objectId ?? p.sourceObjectId;
      const hit = plan.hits.find((h) => h.target === p.targetObjectId && h.source === by);
      if (!hit) continue;
      hit.killed = true;
      plan.hitBy.add(event);
    }
  }
  return plan;
}
