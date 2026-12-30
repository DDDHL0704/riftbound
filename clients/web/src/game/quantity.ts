import { enabledCandidate } from "./actions";
import { wayOut } from "./ruleChoice";
import type { Prompt } from "./types";

/**
 * A number the server asks for midway through an effect: how much of a spread damage one unit takes, how many
 * resources a conversion makes, how much power of each colour is paid. The server narrows it by halves, offering the
 * lower and the upper half of the range each round (ids
 * `QUANTITY:<source>:<generation>:<ability>:<purpose>:<min>:<max>:<lo>:<hi>`), so one number can take several rounds.
 * The player picks the number once; the later rounds answer themselves.
 */
export type QuantityChoice = {
  /** The same in every round of one number. */
  key: string;
  min: number;
  max: number;
  halves: { id: string; lo: number; hi: number }[];
  /** The option that goes back to the payment menu, while paying by colour. */
  back?: string;
  /** The card whose effect asks. */
  source: string;
  /** What the number is for; the unit taking damage when it is spread damage. */
  purpose: string;
  paymentId: string;
  paymentWindow: string;
};

const QUANTITY_ID = /^(QUANTITY:([^:]*):[^:]*:[^:]*:([^:]*)):(\d+):(\d+):(\d+):(\d+)$/;

export function quantityChoice(prompt: Prompt | null): QuantityChoice | null {
  const cand = enabledCandidate(prompt, "PAY_COST");
  const md = cand?.metadata;
  const all = cand?.selectionSteps?.[0]?.choices ?? [];
  const choices = all.filter((c) => !wayOut(c.id));
  if (!md || md.paymentWindow !== "RULE_REPLACEMENT" || choices.length !== 2) return null;
  const parsed = choices.map((c) => QUANTITY_ID.exec(c.id));
  const [a, b] = parsed;
  if (!a || !b || a[1] !== b[1] || a[4] !== b[4] || a[5] !== b[5]) return null;
  return {
    key: a[1],
    min: Number(a[4]),
    max: Number(a[5]),
    halves: parsed.map((m, i) => ({ id: choices[i].id, lo: Number(m![6]), hi: Number(m![7]) })),
    back: all.find((c) => wayOut(c.id))?.id,
    source: decodeURIComponent(a[2]),
    purpose: decodeURIComponent(a[3]),
    paymentId: String(md.paymentId),
    paymentWindow: String(md.paymentWindow),
  };
}

/** The answer that keeps `value` in range. */
export function halfFor(q: QuantityChoice, value: number) {
  return q.halves.find((h) => h.lo <= value && value <= h.hi);
}

/** Paying by colour: the total first, then colour by colour, each sentence repeating the total. */
const TOTAL_POWER = /^选择此次支付的符能总量/;
const POWER_OF_COLOUR = /支付 (\d+) 点符能：选择其中使用的(.+?)数量/;
/** Turning power into mana (海克斯异常体), colour by colour. */
const POWER_TO_MANA = /^选择转为法力的(.+?)数量/;

/**
 * The server's sentence says what is asked, then its terms: "为 冷面摆渡人 分配伤害；剩余 5 点，每名目标至少 1 点。"
 * The first part is the box title, the rest the line under it.
 */
export function quantityWords(reason?: string | null): { title: string; note?: string } {
  const text = (reason ?? "").trim();
  if (TOTAL_POWER.test(text)) return { title: "按颜色分配，共支付几点" };
  const colour = POWER_OF_COLOUR.exec(text);
  if (colour) return { title: `其中几点用${colour[2]}`, note: `共支付 ${colour[1]} 点` };
  const converted = POWER_TO_MANA.exec(text);
  if (converted) return { title: `几点${converted[1]}转为法力` };
  const cut = text.search(/[；，]/);
  if (cut < 0) return { title: text.replace(/。$/, "") || "选择数量" };
  return { title: text.slice(0, cut), note: text.slice(cut + 1).trim() || undefined };
}

/**
 * The number the player picked, kept while the server asks the narrower rounds after it. A round follows it only when
 * its range is exactly the half just sent. Any other range is a question of its own (after a rewind the same colour can
 * have another total to share), and the player answers it.
 */
let goal: { key: string; value: number; from: number; to: number; sent?: { lo: number; hi: number } } | null = null;
let sentFor: string | null = null;

export function aimQuantity(q: QuantityChoice, value: number) {
  goal = { key: q.key, value, from: q.min, to: q.max, sent: halfFor(q, value) };
}

/** The picked number and the range it was picked from, when this round only narrows it. */
export function followedQuantity(q: QuantityChoice) {
  return goal?.key === q.key && goal.sent?.lo === q.min && goal.sent.hi === q.max ? goal : null;
}

/** Marks a round as answered; false when it already was (a second mount of the same prompt). */
export function answerRound(q: QuantityChoice, promptId: string | undefined) {
  if (!promptId || sentFor === promptId) return false;
  sentFor = promptId;
  if (goal) goal = { ...goal, sent: halfFor(q, goal.value) };
  return true;
}

/** Drops the pick; a round whose answer was refused can be answered again. */
export function forgetQuantity() {
  goal = null;
  sentFor = null;
}
