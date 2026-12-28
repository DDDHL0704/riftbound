import type { CardInfo, GameEvent } from "../../../game/types";
import { cardOf, text, type InfoOf } from "../events";
import type { Cast } from "../plan";

const isRedSpell = (card: CardInfo | undefined) => Boolean(card?.category.includes("法术") && card.colors.includes("red"));
/** One that is about to deal damage. Of a card with several effects to choose from, `mode` is the one that was chosen. */
const isFire = (card: CardInfo | undefined, mode: string) => isRedSpell(card) && /造成[^。]*伤害/.test(card!.effect ?? "") && (!mode || mode.includes("DAMAGE"));

/** What a fire spell does to one unit: all the damage it deals to that, `killed` when that is what destroys it. */
export type Hit = { source: string; target: string; damage: number; killed: boolean };
export type SpellMoments = {
  /** Fire spells played to the chain. */
  cast: Cast[];
  hits: Hit[];
  /** The events those hits are made of: damage from elsewhere to the same unit is not among them. */
  hitBy: Set<GameEvent>;
};

/** What a spell does is told after one of these. One that asks for another play before it leaves the chain (曼舞手雷) has done its damage by then. */
const DONE = ["STACK_ITEM_RESOLVED", "EFFECT_PLAY_REQUESTED"];

export function planSpells(events: GameEvent[], meId: string, infoOf: InfoOf): SpellMoments {
  const plan: SpellMoments = { cast: [], hits: [], hitBy: new Set() };
  const fires = new Set<string>();
  for (const event of events) {
    const { kind, payload: p = {} } = event;
    const card = cardOf(event, meId);
    const info = infoOf(card.cardNo);
    if (DONE.includes(kind) && isRedSpell(info)) fires.add(card.id);
    if (kind === "STACK_ITEM_ADDED" && isFire(info, text(p.mode))) plan.cast.push(card);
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
