import { enabledCandidate, isRecycle, isTap, recyclesByLoss, traitColor } from "../../game/actions";
import type { Choice, GameObject, Prompt, SnapshotPlayer } from "../../game/types";
import { asSplit, powerLack, type QuotedCost } from "./pick";

/*
 * A payment the server waits for (PAY_COST): what the pool does not cover, the runes that can make it up, and the
 * commands that pay. The payment box and the practice opponent both go by it.
 */

/** Counts the colored power of a skill in the whole power it takes; every other window names the two apart. */
const TRIGGER_COST = "TRIGGER_COST_CONFIRMATION";
/** The assembly cost 百炼 has a unit pay. */
const TEMPERED = "TEMPERED_EQUIPMENT_PAYMENT";

export type Due = {
  /** What it takes, and the power the pool has for it. Nothing for a rule choice: its options are paid as they stand. */
  cost: QuotedCost;
  /** Choices that tap a rune for one mana. */
  taps: string[];
  /** Choices that recycle a rune for one power of its color, of those that bring the payment closer; tapped runes first. */
  runes: string[];
  traits: Record<string, string>;
  /** This payment takes no recycled runes, so they are recycled ahead of it. */
  ahead: boolean;
  payment: { paymentId?: string; paymentWindow?: string };
};

/** The rune a choice taps or recycles. */
export const runeOf = (id: string) => id.slice(id.indexOf(":") + 1);
const traitOf = (o?: GameObject) => o?.tags.find((t) => t.startsWith("COLOR:"))?.slice(6) ?? "";
const lack = (cost: QuotedCost) => powerLack(cost, asSplit(cost));
const withRune = (cost: QuotedCost, trait: string): QuotedCost => {
  const pool = cost.availablePowerByTrait ?? {};
  return { ...cost, availablePowerByTrait: { ...pool, [trait]: (pool[trait] ?? 0) + 1 } };
};

export function duePayment(prompt: Prompt | null, player: SnapshotPlayer | undefined, objects: Record<string, GameObject>): Due {
  const cand = enabledCandidate(prompt, "PAY_COST");
  const md = cand?.metadata ?? {};
  const later = (cand?.selectionSteps ?? []).slice(1);
  const asked: { mana?: number; power?: number; powerByTrait?: Record<string, number>; experience?: number } =
    md.paymentWindow === "RULE_REPLACEMENT" ? {} : md.cost ?? {};
  const pool = player?.runePool;
  const { mana = 0, power = 0, powerByTrait = {}, experience = 0 } = asked;
  const colored = Object.values(powerByTrait).reduce((n, x) => n + x, 0);
  const cost: QuotedCost = {
    mana,
    experience,
    powerByTrait,
    genericPower: power - (md.paymentWindow === TRIGGER_COST ? colored : 0),
    availableRainbowPower: pool?.untypedPower ?? 0,
    availablePowerByTrait: pool?.powerByTrait ?? {},
    missingMana: Math.max(0, mana - (pool?.mana ?? 0)),
    missingPower: 0,
    missingExperience: Math.max(0, experience - (player?.experience ?? 0)),
  };
  // Power kept for equipment, or for playing a unit or equipment, pays for some skills. The prompt does not say which: it
  // only has a step less for each power that covers. It has none for a rune that is not there either, and then the
  // payment is offered and the server has the last word.
  const { equipmentOnlyPower = 0, unitOrEquipmentPlayOnlyPower = 0 } = pool ?? {};
  if (md.paymentWindow === TEMPERED) cost.availableRainbowPower! += equipmentOnlyPower;
  if (md.paymentWindow === TRIGGER_COST)
    cost.availableRainbowPower! += Math.min(equipmentOnlyPower + unitOrEquipmentPlayOnlyPower, Math.max(0, lack(cost).all - later.length));

  const resources = [...new Set([...later.flatMap((s) => s.choices), ...((md.paymentResourceChoices ?? []) as Choice[])].map((c) => c.id))];
  const taps = resources.filter(isTap);
  const own = resources.filter(isRecycle);
  const offered = own.length ? own : (enabledCandidate(prompt, "RECYCLE_RUNE")?.sources ?? []).map((s) => `RECYCLE_RUNE:${s.id}`);
  const traits = Object.fromEntries(offered.map((id) => [id, traitOf(objects[runeOf(id)])]));
  const missing = lack(cost).all;
  return {
    cost: { ...cost, missingPower: missing },
    taps,
    runes: recyclesByLoss(offered, taps).filter((id) => lack(withRune(cost, traits[id])).all < missing),
    traits,
    ahead: !own.length,
    payment: { paymentId: md.paymentId, paymentWindow: md.paymentWindow },
  };
}

/**
 * The runes to recycle for the power the pool lacks: the wanted ones first, then as offered, each once and only while it
 * brings the payment closer. As many as are needed when that many can.
 */
export function recycledFor(due: Due, wanted: string[] = []): string[] {
  let cost = due.cost;
  return [...new Set([...wanted.filter((id) => due.runes.includes(id)), ...due.runes])].filter((id) => {
    const next = withRune(cost, due.traits[id]);
    if (lack(next).all >= lack(cost).all) return false;
    cost = next;
    return true;
  });
}

/**
 * The runes to recycle after a click on one: a new one takes the place of one of its color if it can, else of another;
 * one taken out gives way to the next that can. The same runes when it cannot be spared.
 */
export function swapRune(due: Due, chosen: string[], id: string): string[] {
  const others = chosen.filter((x) => x !== id);
  if (others.length === chosen.length) {
    const alike = (x: string) => due.traits[x] === due.traits[id];
    return recycledFor(due, [id, ...others.filter((x) => !alike(x)), ...others.filter(alike)]);
  }
  const without = recycledFor({ ...due, runes: due.runes.filter((x) => x !== id) }, others);
  return without.length === chosen.length ? without : chosen;
}

/** What is still missing with every rune that helps tapped and recycled, in words. Empty when it can be paid. */
export function stillShort({ cost, taps, traits }: Due, recycled: string[]): string {
  const { colors, colored, all } = lack(recycled.reduce((c, id) => withRune(c, traits[id]), cost));
  const parts: [number, string][] = [
    [cost.missingMana - taps.length, "法力"],
    [all, `${colored === all && colors.length === 1 ? traitColor(colors[0]) : ""}符能`],
    [cost.missingExperience, "经验"],
  ];
  return parts.flatMap(([n, unit]) => (n > 0 ? [`${unit}还差 ${n} 点`] : [])).join("，");
}

/** What paying does to the runes, in words: 横置 1 枚符文，回收 1 枚红色符文. Empty when the pool covers it. */
export function runesInWords({ cost, runes, traits }: Due, recycled: string[]): string {
  const colors = new Map<string, number>();
  for (const id of runes.filter((x) => recycled.includes(x))) colors.set(traits[id], (colors.get(traits[id]) ?? 0) + 1);
  const each = [...colors].map(([trait, n]) => `${n} 枚${trait && traitColor(trait)}`).join("、");
  return [cost.missingMana ? `横置 ${cost.missingMana} 枚符文` : "", each && `回收 ${each}符文`].filter(Boolean).join("，");
}

/**
 * The commands that pay with these answers: one, unless its runes have to be recycled ahead of it. A rune that is
 * recycled is the first to be tapped, so its mana is not lost with it.
 */
export function payCommands({ cost, taps, ahead, payment }: Due, answers: string[], recycled: string[]): Record<string, unknown>[] {
  const going = new Set(recycled.map(runeOf));
  const tapped = [...taps.filter((id) => going.has(runeOf(id))), ...taps.filter((id) => !going.has(runeOf(id)))].slice(0, cost.missingMana);
  const pay = (paymentChoiceIds: string[]) => ({ cmdType: "PAY_COST", ...payment, paymentChoiceIds });
  if (!ahead || !recycled.length) return [pay([...tapped, ...answers, ...recycled])];
  const runes = (cmdType: string, ids: string[]) => (ids.length ? [{ cmdType, sourceObjectId: runeOf(ids[0]), sourceObjectIds: ids.map(runeOf) }] : []);
  return [...runes("TAP_RUNE", tapped), ...runes("RECYCLE_RUNE", recycled), pay(answers)];
}
