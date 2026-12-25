import { enabledCandidate, isRecycle, isTap, traitColor, type PowerByChoice } from "../../game/actions";
import type { Choice, GameObject, Prompt, RunePool, SnapshotPlayer } from "../../game/types";
import { costInWords } from "./pick";

/*
 * A payment the server waits for (PAY_COST). How many runes it still takes and whether they pay it is the server's to
 * say, as some of the pool may only be spent on certain cards. The payment box and the practice opponent both go by it.
 */

/** Counts the colored power of a skill in the whole power it takes; every other window names the two apart. */
const TRIGGER_COST = "TRIGGER_COST_CONFIRMATION";

export type Due = {
  /** What it takes. Nothing for a rule choice: its options are paid as they stand. */
  cost: { mana: number; experience: number; genericPower: number; powerByTrait: Record<string, number> };
  /** The runes tapped for it. */
  tapped: string[];
  /** How many runes it takes recycled, the choices of runes that can be, and the first of them, which go unless others are picked. */
  count: number;
  runes: string[];
  first: string[];
  traits: Record<string, string>;
  /** What is missing for it, in words. Empty when the first runes pay it. */
  short: string;
  /** Power in the pool by color, and how much colored power is left to that of any color: what the first runes leave to it. */
  pool: Record<string, number>;
  spare: number;
  /** This payment takes no recycled runes, so they are recycled ahead of it. */
  ahead: boolean;
  payment: { paymentId?: string; paymentWindow?: string };
};

/** The rune a choice taps or recycles. */
export const runeOf = (id: string) => id.slice(id.indexOf(":") + 1);
const sum = (ns: number[]) => ns.reduce((a, n) => a + n, 0);

/** The colored power of the cost that neither the pool nor these runes have, by color. */
function colorsLacking({ cost, pool, traits }: Pick<Due, "cost" | "pool" | "traits">, runes: string[]): [string, number][] {
  return Object.entries(cost.powerByTrait)
    .map(([trait, n]): [string, number] => [trait, n - (pool[trait] ?? 0) - runes.filter((id) => traits[id] === trait).length])
    .filter(([, n]) => n > 0);
}
/** So much of what is lacking, color by color. */
function upTo(left: number, lacking: [string, number][]): [string, number][] {
  return lacking.flatMap(([trait, n]): [string, number][] => {
    const part = Math.min(n, left);
    left -= part;
    return part > 0 ? [[trait, part]] : [];
  });
}

export function duePayment(prompt: Prompt | null, player: SnapshotPlayer | undefined, objects: Record<string, GameObject>): Due {
  const md = enabledCandidate(prompt, "PAY_COST")?.metadata ?? {};
  const own = md.paymentWindow === "RULE_REPLACEMENT" ? {} : md;
  const { mana = 0, power = 0, powerByTrait = {}, experience = 0 }: { mana?: number; power?: number; powerByTrait?: Record<string, number>; experience?: number } = own.cost ?? {};
  const { missingMana = 0, missingPower: count = 0, payable = true }: { missingMana?: number; missingPower?: number; payable?: boolean } = own;
  const colored = sum(Object.values(powerByTrait));
  const cost = { mana, experience, powerByTrait, genericPower: power - (own.paymentWindow === TRIGGER_COST ? colored : 0) };

  const resources = ((own.paymentResourceChoices ?? []) as Choice[]).map((c) => c.id);
  const taps = resources.filter(isTap);
  const listed = resources.filter(isRecycle);
  const ahead = count > 0 && !listed.length;
  const offered = ahead ? (enabledCandidate(prompt, "RECYCLE_RUNE")?.sources ?? []).map((s) => `RECYCLE_RUNE:${s.id}`) : listed;
  const byChoice: PowerByChoice = own.paymentResourcePowerByChoice ?? {};
  const colorOf = (id: string) => byChoice[id]?.trait ?? objects[runeOf(id)]?.tags.find((t) => t.startsWith("COLOR:"))?.slice(6) ?? "";
  const traits = Object.fromEntries(offered.map((id) => [id, colorOf(id)]));
  // 菲奥娜 is offered every rune there is and 百炼 none, so there the ones of another color are left out here.
  const runes = offered.filter((id) => cost.genericPower > 0 || traits[id] in powerByTrait);
  const first = runes.slice(0, count);
  const pool = player?.runePool?.powerByTrait ?? {};
  const rainbow = player?.runePool?.untypedPower ?? 0;
  const colors = colorsLacking({ cost, pool, traits }, first);

  // `payable` speaks for the first runes the server lists; for others, each being of use, their number is enough.
  const asListed = !ahead && first.every((id, i) => id === listed[i]);
  const missingExperience = experience - (player?.experience ?? 0);
  const enough = asListed ? payable : first.length === count && taps.length >= missingMana && missingExperience <= 0;
  const missingRunes = count && Math.max(count - first.length, sum(colors.map(([, n]) => n)) - rainbow);
  const missingColors = upTo(missingRunes, colors);
  const missing: [number, string][] = [
    [missingMana - taps.length, "法力"],
    ...missingColors.map(([trait, n]): [number, string] => [n, `${traitColor(trait)}符能`]),
    [missingRunes - sum(missingColors.map(([, n]) => n)), "符能"],
    [missingExperience, "经验"],
  ];
  return {
    cost,
    tapped: taps.slice(0, missingMana),
    count,
    runes,
    first,
    traits,
    short: enough ? "" : missing.flatMap(([n, unit]) => (n > 0 ? [`${unit}还差 ${n} 点`] : [])).join("，") || "资源不足",
    pool,
    spare: Math.max(sum(colors.map(([, n]) => n)), rainbow),
    ahead,
    payment: { paymentId: md.paymentId, paymentWindow: md.paymentWindow },
  };
}

/** What keeps the runes the player picked from paying it as the first ones would, in words. Empty when they do. */
export function pickedShort(due: Due, picked: string[]): string {
  if (picked.length < due.count) return `还要选 ${due.count - picked.length} 枚符文`;
  const lacking = colorsLacking(due, picked);
  const colors = upTo(sum(lacking.map(([, n]) => n)) - due.spare, lacking);
  return colors.length ? `还差 ${colors.map(([trait, n]) => `${n} 枚${traitColor(trait)}`).join("、")}符文` : "";
}

/**
 * The picked runes after a click on one. No more go than it takes, so a new one takes the place of one of its color if
 * that still pays, else of another.
 */
export function toggleRune(due: Due, picked: string[], id: string): string[] {
  if (picked.includes(id)) return picked.filter((x) => x !== id);
  if (picked.length < due.count) return [...picked, id];
  const alike = (x: string) => Number(due.traits[x] === due.traits[id]);
  const swaps = [...picked].sort((a, b) => alike(b) - alike(a)).map((out) => [...picked.filter((x) => x !== out), id]);
  return swaps.find((next) => !pickedShort(due, next)) ?? swaps[0];
}

/** What a pool holds, in words, with what it keeps for certain plays and skills apart: 0 法力，0 符能，另有 1 限定符能. */
export function poolInWords(pool: RunePool): string {
  const kept: [number, string][] = [
    [(pool.spellOnlyMana ?? 0) + (pool.duelOnlyMana ?? 0) + (pool.unitPlayOrUnitAbilityOnlyMana ?? 0), "限定法力"],
    [(pool.spellOnlyPower ?? 0) + (pool.equipmentOnlyPower ?? 0) + (pool.unitOrEquipmentPlayOnlyPower ?? 0), "限定符能"],
  ];
  const also = kept.flatMap(([n, unit]) => (n ? [`${n} ${unit}`] : [])).join("、");
  return `${pool.mana} 法力，${costInWords({ powerByTrait: pool.powerByTrait, genericPower: pool.untypedPower }, "0 符能")}${also && `，另有 ${also}`}`;
}

/** What paying does to the runes, in words: 横置 1 枚符文，回收 1 枚红色符文. Empty when the pool covers it. */
export function runesInWords({ tapped, runes, traits }: Due, recycled: string[]): string {
  const colors = new Map<string, number>();
  for (const id of runes.filter((x) => recycled.includes(x))) colors.set(traits[id], (colors.get(traits[id]) ?? 0) + 1);
  const each = [...colors].map(([trait, n]) => `${n} 枚${trait && traitColor(trait)}`).join("、");
  return [tapped.length ? `横置 ${tapped.length} 枚符文` : "", each && `回收 ${each}符文`].filter(Boolean).join("，");
}

/** The commands that pay with these answers: one, unless its runes have to be recycled ahead of it. */
export function payCommands({ tapped, ahead, payment }: Due, answers: string[], recycled: string[]): Record<string, unknown>[] {
  const pay = (paymentChoiceIds: string[]) => ({ cmdType: "PAY_COST", ...payment, paymentChoiceIds });
  if (!ahead) return [pay([...tapped, ...answers, ...recycled])];
  const runes = (cmdType: string, ids: string[]) => (ids.length ? [{ cmdType, sourceObjectId: runeOf(ids[0]), sourceObjectIds: ids.map(runeOf) }] : []);
  return [...runes("TAP_RUNE", tapped), ...runes("RECYCLE_RUNE", recycled), pay(answers)];
}
