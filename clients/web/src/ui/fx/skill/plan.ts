import type { GameEvent } from "../../../game/types";
import { cardOf, text, type InfoOf } from "../events";
import { add, blank, deedOf, doneBy, targetsOf, type Done } from "../spell/plan";

/*
 * What the abilities of units, gear, legends and battlefields do to units: as one is played, dies, is triggered or used.
 * There are hundreds of them, and which one it is does not matter: something of that card has resolved, and after that
 * things happen to units on its account.
 */

/** `cardNo`: the card it comes from, where an event names that. */
export type Act = Done & { cardNo: string };
export type SkillMoments = {
  acts: Act[];
  /** What is told of those. Numbers and sounds come at once as ever (Overlay.tsx), but the light takes the place of the bursts. */
  lit: Set<GameEvent>;
  /** Abilities that go on the chain with targets. Which those are the chain's own arrows show; the light goes there once it happens. */
  aimed: Set<GameEvent>;
};

/** Something of a card has come off the chain, or has done so as far as it can without an answer. */
const RESOLVED = /_(RESOLVED|SUSPENDED|REQUESTED)$/;
/** Units fight, and that is not an ability (ui/fx/battle). */
const fights = (event: GameEvent) => "combatRole" in (event.payload ?? {}) || doneBy(event).instanceId === "COMBAT";
/** Paid for something, and not what that does. */
const paid = ({ payload }: GameEvent) => text(payload?.reason).endsWith("_COST");

export function planSkills(events: GameEvent[], meId: string, infoOf: InfoOf): SkillMoments {
  const plan: SkillMoments = { acts: [], lit: new Set(), aimed: new Set() };
  const resolved = new Set<string>();
  /** Those have effects of their own (ui/fx/spell). A card that the catalogue does not have, as long as that is not in, may be one. */
  const spells = new Set<string>();
  const cards = new Map<string, string>();
  for (const event of events) {
    const { kind, payload: p = {} } = event;
    const { id, cardNo } = cardOf(event, meId);
    if (cardNo) cards.set(id, cardNo);
    if (cardNo && (infoOf(cardNo)?.category.includes("法术") ?? true)) spells.add(id);
    // Gear that is put on goes to its unit by itself (ui/fx/gear).
    if (kind === "STACK_ITEM_ADDED" && targetsOf(event).length && !spells.has(id) && p.effectKind !== "ASSEMBLE_EQUIPMENT") plan.aimed.add(event);
    if (RESOLVED.test(kind)) resolved.add(id);
    const deed = deedOf(event);
    const target = text(p.targetObjectId);
    if (!deed || !target || fights(event) || paid(event)) continue;
    // Not always the card whose ability it is: that may make units strike each other.
    const by = doneBy(event).source?.objectId ?? (text(p.damageSourceObjectId) || id);
    if (![id, by].some((x) => resolved.has(x)) || [id, by].some((x) => spells.has(x))) continue;
    let act = plan.acts.find((a) => a.source === by && a.target === target);
    if (!act) plan.acts.push((act = { ...blank(by, target, deed), cardNo: "" }));
    add(act, event, deed);
    if (kind === "UNIT_DESTROYED" || kind === "DAMAGE_APPLIED") plan.lit.add(event);
  }
  for (const act of plan.acts) act.cardNo = cards.get(act.source) ?? "";
  return plan;
}
