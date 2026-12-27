import { enabledCandidate, isRecycle, isTap, traitColor, type PowerByChoice } from "../../game/actions";
import type { Choice, GameObject, Prompt, SnapshotPlayer } from "../../game/types";

/*
 * A payment the server waits for (PAY_COST). How many runes it still takes, whether they pay it and which of the pool may
 * go into it are the server's to say, as some mana and power is kept for certain cards. The payment box and the practice
 * opponent both go by it.
 */

/** Counts the colored power of a skill in the whole power it takes; every other window names the two apart. */
const TRIGGER_COST = "TRIGGER_COST_CONFIRMATION";

/** Mana, power of any color, and power by color. */
type Pool = { mana: number; power: number; powerByTrait: Record<string, number> };

export type Due = {
  /** What it takes. Nothing for a rule choice: its options are paid as they stand. */
  cost: { mana: number; experience: number; genericPower: number; powerByTrait: Record<string, number> };
  /** What it may take from the pool. */
  pool: Pool;
  /** How much mana the runes tapped for it have to bring, and the choices of runes that can be tapped. */
  mana: number;
  taps: string[];
  /** How many runes it takes recycled, the choices of runes that can be, and the first of them, which go unless others are picked. */
  count: number;
  runes: string[];
  first: string[];
  traits: Record<string, string>;
  /** What is missing for it, in words. Empty when the first runes pay it. */
  short: string;
  /** The pool pays it alone, and then the server takes no word of being unable to. */
  covered: boolean;
  payment: { paymentId?: string; paymentWindow?: string };
};

/** The rune a choice taps or recycles. */
export const runeOf = (id: string) => id.slice(id.indexOf(":") + 1);
const sum = (ns: number[]) => ns.reduce((a, n) => a + n, 0);

/** The colors the cost still lacks with these runes, once power of any color has made up for what it can. */
function colorsLacking({ cost, pool, traits }: Pick<Due, "cost" | "pool" | "traits">, runes: string[]): [string, number][] {
  let any = pool.power;
  return Object.entries(cost.powerByTrait).flatMap(([trait, n]): [string, number][] => {
    const lack = Math.max(0, n - (pool.powerByTrait[trait] ?? 0) - runes.filter((id) => traits[id] === trait).length);
    const made = Math.min(any, lack);
    any -= made;
    return lack > made ? [[trait, lack - made]] : [];
  });
}

export function duePayment(prompt: Prompt | null, player: SnapshotPlayer | undefined, objects: Record<string, GameObject>): Due {
  const md = enabledCandidate(prompt, "PAY_COST")?.metadata ?? {};
  const own = md.paymentWindow === "RULE_REPLACEMENT" ? {} : md;
  const { mana = 0, power = 0, powerByTrait = {}, experience = 0 }: { mana?: number; power?: number; powerByTrait?: Record<string, number>; experience?: number } = own.cost ?? {};
  const { missingMana = 0, missingPower: count = 0, payable = true }: { missingMana?: number; missingPower?: number; payable?: boolean } = own;
  const pool: Pool = own.usablePool ?? { mana: 0, power: 0, powerByTrait: {} };
  const colored = sum(Object.values(powerByTrait));
  const cost = { mana, experience, powerByTrait, genericPower: power - (own.paymentWindow === TRIGGER_COST ? colored : 0) };

  const resources = ((own.paymentResourceChoices ?? []) as Choice[]).map((c) => c.id);
  const taps = resources.filter(isTap);
  const byChoice: PowerByChoice = own.paymentResourcePowerByChoice ?? {};
  const traits = Object.fromEntries(
    resources.filter(isRecycle).map((id) => [id, byChoice[id]?.trait ?? objects[runeOf(id)]?.tags.find((t) => t.startsWith("COLOR:"))?.slice(6) ?? ""]),
  );
  // The runes that pay it together come first. 菲奥娜 is offered every other rune after them, of use or not.
  const runes = Object.keys(traits).filter((id) => cost.genericPower > 0 || traits[id] in powerByTrait);
  const first = runes.slice(0, count);

  const colors = colorsLacking({ cost, pool, traits }, first);
  const missing: [number, string][] = [
    [missingMana - taps.length, "法力"],
    ...colors.map(([trait, n]): [number, string] => [n, `${traitColor(trait)}符能`]),
    [count - first.length - sum(colors.map(([, n]) => n)), "符能"],
    [experience - (player?.experience ?? 0), "经验"],
  ];
  return {
    cost,
    pool,
    mana: missingMana,
    taps,
    count,
    runes,
    first,
    traits,
    short: payable ? "" : missing.flatMap(([n, unit]) => (n > 0 ? [`${unit}还差 ${n} 点`] : [])).join("，") || "资源不足",
    covered: payable && !missingMana && !count,
    payment: { paymentId: md.paymentId, paymentWindow: md.paymentWindow },
  };
}

/** The runes to pick from: of those of one kind, which are as good as each other, no more than it takes. The first ones are among them. */
export const runesOffered = ({ runes, count }: Pick<Due, "runes" | "count">, kindOf: (id: string) => string) =>
  runes.filter((id, i) => runes.slice(0, i).filter((x) => kindOf(x) === kindOf(id)).length < count);

/** What keeps the runes the player picked from paying it, in words. Empty when they do. */
export function pickedShort(due: Due, picked: string[]): string {
  if (picked.length < due.count) return `还要选 ${due.count - picked.length} 枚符文`;
  const colors = colorsLacking(due, picked).map(([trait, n]) => `${n} 枚${traitColor(trait)}`);
  return colors.length ? `还差 ${colors.join("、")}符文` : "";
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

/**
 * The runes tapped for it: those recycled while ready, whose mana would be lost with them, and others for the mana still
 * missing then.
 */
function tapped({ taps, mana }: Due, recycled: string[]) {
  const gone = new Set(recycled.map(runeOf));
  const own = taps.filter((id) => gone.has(runeOf(id)));
  return { own, others: taps.filter((id) => !own.includes(id)).slice(0, Math.max(0, mana - own.length)) };
}

/** What paying does to the runes, in words: 横置 1 枚符文，回收 1 枚红色符文. Empty when the pool covers it. */
export function runesInWords(due: Due, recycled: string[]): string {
  const { own, others } = tapped(due, recycled);
  const ready = new Set(own.map(runeOf));
  const byColor = (runes: string[]) => {
    const colors = new Map<string, number>();
    for (const id of runes) colors.set(due.traits[id], (colors.get(due.traits[id]) ?? 0) + 1);
    return [...colors].map(([trait, n]) => `${n} 枚${trait && traitColor(trait)}`).join("、");
  };
  const gone = due.runes.filter((id) => recycled.includes(id));
  const [both, only] = [gone.filter((id) => ready.has(runeOf(id))), gone.filter((id) => !ready.has(runeOf(id)))].map(byColor);
  return [others.length ? `横置 ${others.length} 枚符文` : "", both && `横置并回收 ${both}符文`, only && `回收 ${only}符文`].filter(Boolean).join("，");
}

/** The command that pays with these answers, its runes tapped before any is recycled. */
export const payCommand = (due: Due, answers: string[], recycled: string[]) => {
  const { own, others } = tapped(due, recycled);
  return { cmdType: "PAY_COST", ...due.payment, paymentChoiceIds: [...own, ...others, ...answers, ...recycled] };
};

/** The command that answers a rule choice with one of its options; null when the prompt asks nothing that has it. */
export function ruleAnswer(prompt: Prompt | null, id: string) {
  const cand = enabledCandidate(prompt, "PAY_COST");
  const { paymentId, paymentWindow } = cand?.metadata ?? {};
  if (paymentWindow !== "RULE_REPLACEMENT" || !cand?.selectionSteps?.[0]?.choices.some((c) => c.id === id)) return null;
  return { cmdType: "PAY_COST", paymentId, paymentWindow, paymentChoiceIds: [id] };
}
