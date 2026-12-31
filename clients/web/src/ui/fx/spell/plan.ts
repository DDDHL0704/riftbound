import type { CardInfo, GameEvent, Snapshot } from "../../../game/types";
import { cardOf, text, type InfoOf } from "../events";
import type { Cast } from "../plan";

export const COLORS = ["red", "green", "blue", "orange", "purple", "yellow"] as const;
export type Color = (typeof COLORS)[number];
/** Which look a card has: that of its first color. */
export const lookOf = (card: CardInfo | undefined) => COLORS.find((c) => c === card?.colors[0]);
/** Which look a spell has. */
export const colorOf = (card: CardInfo | undefined) => (card?.category.includes("法术") ? lookOf(card) : undefined);
/** One that has no targets of its own and is about to deal damage. Of a card with several effects to choose from, `mode` is the one that was chosen. */
const deals = (card: CardInfo, mode: string) => /造成[^。]*伤害/.test(card.effect ?? "") && (!mode || mode.includes("DAMAGE"));

/**
 * What becomes of a unit, from the worst to the best: it is hit, is made weaker, is banished, goes elsewhere, or gets better.
 * `touch`: the spell chose it, and nothing of that is told as an event of the unit (血戮 on a strong one, 诺克萨斯断头台).
 */
export const DEEDS = ["harm", "weaken", "banish", "move", "help", "touch"] as const;
export type Deed = (typeof DEEDS)[number];
/**
 * What one card does to one unit: all the damage it deals to that, `killed` when it destroys it, `banished` when it is not
 * seen again otherwise. `led`: it moved the unit as well, to there (board.ts, lies), and that is where the unit is met.
 */
export type Done = { source: string; target: string; deed: Deed; damage: number; killed: boolean; banished: boolean; led: string };
/** What a spell does to a unit. */
export type Hit = Done & { color: Color };
export type SpellMoments = {
  /** Spells played to the chain that will do something to units. `revealed`: one played from standby, as that is told. */
  cast: (Cast & { color: Color; revealed?: GameEvent })[];
  hits: Hit[];
  /** The events of those hits that have numbers and sounds: damage from elsewhere to the same unit is not among them. */
  hitBy: Set<GameEvent>;
};

export const blank = (source: string, target: string, deed: Deed): Done => ({ source, target, deed, damage: 0, killed: false, banished: false, led: "" });
export const targetsOf = ({ payload: p = {} }: GameEvent) => (Array.isArray(p.targetObjectIds) ? p.targetObjectIds.map(text) : []);

export function deedOf({ kind, payload: p = {} }: GameEvent): Deed | undefined {
  switch (kind) {
    case "DAMAGE_APPLIED":
      return Number(p.damage) > 0 ? "harm" : undefined;
    case "UNIT_DESTROYED":
      return "harm";
    case "UNIT_POWER_CHANGED":
    case "POWER_MODIFIED_UNTIL_END_OF_TURN": {
      // Less than was meant where it may not fall below 1 (虹吸能量), and that can be nothing at all.
      const by = Number(p.appliedPowerDelta ?? p.powerDelta);
      return by < 0 ? "weaken" : by > 0 ? "help" : undefined;
    }
    case "STATUS_EFFECT_APPLIED":
      return /^STUN|DAMAGE_RECEIVED/.test(text(p.effectId)) ? "weaken" : "help";
    case "UNIT_EXHAUSTED":
      return "weaken";
    case "UNIT_STATUS_APPLIED":
    case "UNIT_READIED":
    case "BOON_GRANTED":
    case "DAMAGE_REMOVED":
    case "OBJECT_EMPOWERED":
      return "help";
    case "UNIT_RETURNED_TO_HAND":
    case "UNIT_MOVED_TO_BASE":
    case "UNIT_MOVED_TO_BATTLEFIELD":
    case "UNIT_CONTROL_GAINED":
      return "move";
    case "UNIT_BANISHED":
      return "banish";
    // That it is set to so much does not say whether it was more or less before.
    case "BASE_MIGHT_SET_UNTIL_END_OF_TURN":
      return "touch";
  }
}

/** The unit is not there any more: that is what shows, and not how it was weakened first (存在焦虑 with its echo). */
const TAKEN = ["UNIT_RETURNED_TO_HAND", "UNIT_BANISHED"];

/** Whose damage was the last of it, where damage destroyed a unit; else what did. In a duel (决斗) that is the other unit, for the spell. */
export const doneBy = ({ payload }: GameEvent) => (payload?.destructionAttribution ?? {}) as { source?: { objectId?: string }; instanceId?: string };

/** One more event of what a card does to a unit. */
export function add(done: Done, { kind, payload: p = {} }: GameEvent, deed: Deed) {
  if (TAKEN.includes(kind) ? done.deed !== "harm" : DEEDS.indexOf(deed) < DEEDS.indexOf(done.deed)) done.deed = deed;
  if (kind === "UNIT_MOVED_TO_BASE") done.led = "BASE";
  if (kind === "UNIT_MOVED_TO_BATTLEFIELD") done.led = text(p.battlefieldObjectId);
  if (kind === "UNIT_DESTROYED") done.killed = true;
  if (deed === "banish") done.banished = true;
  if (kind === "DAMAGE_APPLIED") done.damage += Number(p.damage);
}

/** What a spell does is told after one of these. One that asks for something before it leaves the chain (曼舞手雷, 月蚀) has done the rest by then. */
const DONE = ["STACK_ITEM_RESOLVED", "STACK_ITEM_SUSPENDED", "EFFECT_PLAY_REQUESTED"];

export function planSpells(events: GameEvent[], meId: string, infoOf: InfoOf): SpellMoments {
  const plan: SpellMoments = { cast: [], hits: [], hitBy: new Set() };
  const done = new Map<string, Color>();
  /** The spell of each item of the chain. */
  const spells = new Map<string, string>();
  const touched: Hit[] = [];
  /** Gear that a spell destroyed: how that goes is not up to the spell (ui/fx/gear), which only gets there. */
  const scrapped: Hit[] = [];
  const revealed = new Map<string, GameEvent>();
  for (const event of events) {
    const { kind, payload: p = {} } = event;
    const card = cardOf(event, meId);
    const info = infoOf(card.cardNo);
    const color = colorOf(info);
    if (kind === "CARD_REVEALED") revealed.set(card.id, event);
    if (color && DONE.includes(kind)) {
      done.set(card.id, color);
      spells.set(text(p.stackItemId), card.id);
    }
    if (color && kind === "STACK_ITEM_RESOLVED") for (const target of targetsOf(event)) touched.push({ ...blank(card.id, target, "touch"), color });
    if (color && kind === "STACK_ITEM_ADDED") {
      if (targetsOf(event).length || deals(info!, text(p.mode))) plan.cast.push({ ...card, color, ...(revealed.has(card.id) ? { revealed: revealed.get(card.id) } : {}) });
      continue;
    }
    const deed = deedOf(event);
    const target = text(p.targetObjectId);
    // What an echo chose is told by nothing else (火箭轰击).
    if (kind === "EQUIPMENT_DESTROYED" && done.has(card.id)) scrapped.push({ ...blank(card.id, target, "touch"), color: done.get(card.id)! });
    if (!deed || !target) continue;
    const killed = kind === "UNIT_DESTROYED";
    const last = doneBy(event);
    const by = last.source ? (spells.get(text(last.instanceId)) ?? text(last.source.objectId)) : card.id;
    const look = done.get(by);
    if (!look) continue;
    let hit = plan.hits.find((h) => h.target === target && h.source === by);
    if (!hit) plan.hits.push((hit = { ...blank(by, target, deed), color: look }));
    add(hit, event, deed);
    if (killed || kind === "DAMAGE_APPLIED") plan.hitBy.add(event);
  }
  const did = new Set(plan.hits.map((h) => h.source));
  // After the units, to which the ball that waited goes first.
  plan.hits.push(...touched.filter((h) => !did.has(h.source) && !scrapped.some((s) => s.source === h.source && s.target === h.target)), ...scrapped);
  return plan;
}

/** A unit that goes back to the opponent's hand is told as "HIDDEN", like all that is there. Which one it was shows: the board has it no more. */
export function named<H extends Done>(hits: H[], was: Snapshot, now: Snapshot): H[] {
  const known = new Set(Object.values(now.players).flatMap((p) => Object.keys(p.objects)));
  const lost = Object.values(was.players)
    .flatMap((p) => Object.keys(p.objects))
    .filter((id) => !known.has(id) && !hits.some((h) => h.target === id));
  return hits.flatMap((hit) => (hit.target !== "HIDDEN" ? [hit] : hit.deed === "move" ? lost.splice(0).map((target) => ({ ...hit, target })) : []));
}
