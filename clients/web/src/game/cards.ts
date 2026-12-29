import { useSyncExternalStore } from "react";
import type { CardInfo, GameObject } from "./types";

/** The server's reserved number for sealed's blank battlefield (602.3.d.1); it has no catalog entry. */
export const BLANK_BATTLEFIELD = "SEALED·BLANK-BATTLEFIELD";

let cards: Record<string, CardInfo> = {};
/** Whether the catalog is still on its way, in, or failed; a failure is not an empty catalog (P1-11). */
export type CatalogStatus = "loading" | "ready" | "failed";
let status: CatalogStatus = "loading";
let pending = false;
let retries = 0;
const listeners = new Set<() => void>();

/**
 * Fetches the card catalog. A failed fetch tries again on its own a few times and when the browser comes back
 * online; until then names fall back to card numbers, and pages that list cards offer to try again.
 */
export function loadCards() {
  if (status === "ready" || pending) return;
  pending = true;
  if (status === "failed") {
    status = "loading";
    listeners.forEach((fn) => fn());
  }
  fetch(`${import.meta.env.BASE_URL}cards.json`)
    .then((r) => {
      // Too many requests from this address (#1101): try again when the server says the window reopens.
      if (r.status === 429) throw Object.assign(new Error("cards.json 429"), { wait: Number(r.headers.get("Retry-After")) || 60 });
      if (!r.ok) throw new Error(`cards.json ${r.status}`);
      return r.json();
    })
    .then((data: Record<string, CardInfo>) => {
      cards = { ...data, [BLANK_BATTLEFIELD]: { name: "空白战场", category: "战场", colors: ["colorless"], effect: "没有规则文字的战场。" } };
      status = "ready";
    })
    .catch((error: { wait?: number }) => {
      status = "failed";
      if (error.wait) setTimeout(loadCards, error.wait * 1000);
      else if (retries < 3) setTimeout(loadCards, 5000 * ++retries);
    })
    .finally(() => {
      pending = false;
      listeners.forEach((fn) => fn());
    });
}

if (typeof window !== "undefined") window.addEventListener("online", () => status === "failed" && loadCards());

const subscribe = (fn: () => void) => {
  listeners.add(fn);
  return () => listeners.delete(fn);
};

export function useCards() {
  return useSyncExternalStore(subscribe, () => cards);
}

export function useCatalogStatus() {
  return useSyncExternalStore(subscribe, () => status);
}

export const catalogReady = () => status === "ready";

export function cardInfo(cardNo: string | null | undefined): CardInfo | undefined {
  return cardNo ? cards[cardNo] : undefined;
}

/** Whether a card is printed lying down: a battlefield, a token one (草丛, 男爵巢穴) too. */
export const liesDown = (card: CardInfo | undefined) => Boolean(card?.category.endsWith("战场"));

export function cardName(cardNo: string | null | undefined) {
  return cardInfo(cardNo)?.name ?? cardNo ?? "未知卡牌";
}

/**
 * An ability's text without the name the server puts in front ("学徒铁匠：移动后…"), for where the card itself is shown. One
 * lent by gear says so by that card's number ("…（SFD·059/221复制技能）").
 */
export function abilityText(label: string | undefined, cardNo: string | null | undefined) {
  const name = cardInfo(cardNo)?.name;
  return label && nameCardNumbers(name && label.startsWith(`${name}：`) ? label.slice(name.length + 1) : label);
}

// Server labels name cards by number ("横置友方单位：UNL-053/219", "OGN·042b/298"); read them as names.
const CARD_NO = /[A-Z]{2,4}[·-][A-Za-z0-9*]+(?:\/\d+)?(?:·[A-Z])?/g;

/** A label with every catalog card number in it replaced by that card's name. */
export function nameCardNumbers(text: string) {
  return text.replace(CARD_NO, (no) => cards[no]?.name ?? no);
}

// Legends, battlefields, runes and tokens never sit in a deck or hand, so a name never stands for them there.
const OFF_DECK = /^(传奇|战场|符文|指示物)/;
let printings: Map<string, string[]> | null = null;
let printingsFor: Record<string, CardInfo> | null = null;

function printingsByName() {
  if (printingsFor !== cards) {
    printings = new Map();
    const entries = Object.entries(cards)
      .filter(([, info]) => !OFF_DECK.test(info.category))
      .sort(([, a], [, b]) => (a.sort ?? 0) - (b.sort ?? 0));
    for (const [no, info] of entries) printings.set(info.name, [...(printings.get(info.name) ?? []), no]);
    printingsFor = cards;
  }
  return printings!;
}

/**
 * The card behind a choice that is not on the table, such as the top of the deck during insight. Choices
 * label such a card by number, or by name when it comes from a deck or hand. A name can belong to several
 * printings (蔚 has four different units), so the printing the object id names wins (the server builds deck
 * ids from the number, e.g. "p1-MAIN-UNL-053-219-35"), then the first printing of that name.
 */
export function choiceCardNo(label: string, objectId?: string): string | undefined {
  if (cards[label]) return label;
  const named = printingsByName().get(label);
  if (!named?.length) return undefined;
  const key = (no: string) => `-${no.replace(/[^A-Za-z0-9]/g, "-").replace(/^-+|-+$/g, "")}-`;
  return named.find((no) => objectId?.includes(key(no))) ?? named[0];
}

/** Colourless and neutral cards fit any legend and add no trait (server: MatchSession/Models.cs IsNeutral). */
export const isNeutralColor = (c: string) => c === "colorless" || c === "neutral";

export const COLOR_HEX: Record<string, string> = {
  red: "#d9503f",
  blue: "#4f8fdc",
  green: "#4fae6a",
  orange: "#e08a2e",
  purple: "#9a68d0",
  yellow: "#e2c044",
  colorless: "#9d97a6",
  neutral: "#9d97a6",
};

export const COLOR_ZH: Record<string, string> = {
  红色: "red",
  蓝色: "blue",
  绿色: "green",
  橙色: "orange",
  紫色: "purple",
  黄色: "yellow",
};

export type EffectToken =
  | { kind: "text"; text: string }
  | { kind: "mana"; value: string }
  | { kind: "might" }
  | { kind: "power"; color?: string }
  | { kind: "exhaust" }
  | { kind: "keyword"; text: string };

// Keyword explanations come from the cards themselves: the official text prints reminder text in
// parentheses after many keywords, e.g. "{{瞬息}}（在其控制者的开始阶段开始时，结算得分之前将其摧毁。）".
// The most common reminder per keyword wins; keywords the catalog never explains get none.
let glossary: Map<string, string> | null = null;
let glossaryFor: Record<string, CardInfo> | null = null;

function buildGlossary() {
  const seen = new Map<string, Map<string, number>>();
  const add = (kw: string, text: string, weight: number) => {
    const m = seen.get(kw) ?? new Map<string, number>();
    m.set(text, (m.get(text) ?? 0) + weight);
    seen.set(kw, m);
  };
  for (const card of Object.values(cards)) {
    const effect = card.effect ?? "";
    for (const m of effect.matchAll(/\{\{([^}]+)\}\}\s*（([^）]+)）/g)) add(m[1].replace(/>$/, ""), m[2], 1);
    // "{{绝念}}—effect.（reminder）": only trusted when many cards agree (see below).
    for (const m of effect.matchAll(/\{\{(绝念|鼓舞)>?\}\}—[^（{]*（([^）]+)）/g)) add(m[1], m[2], 0.01);
  }
  const out = new Map<string, string>();
  for (const [kw, texts] of seen) {
    const [text, score] = [...texts].sort((a, b) => b[1] - a[1])[0];
    if (score >= 0.03) out.set(kw, text);
  }
  return out;
}

/** The catalog's own reminder text for a keyword, if any card prints one. */
export function keywordReminder(keyword: string): string | undefined {
  if (glossaryFor !== cards) {
    glossary = buildGlossary();
    glossaryFor = cards;
  }
  // Colour-suffixed variants ("装配红色", "回响2红色") share the plain variant's reminder.
  return glossary!.get(keyword) ?? glossary!.get(keyword.replace(/(红色|蓝色|绿色|橙色|紫色|黄色)$/, ""));
}

/** Splits catalog effect text into plain runs and {{…}} symbols. */
export function tokenizeEffect(effect: string): EffectToken[] {
  const out: EffectToken[] = [];
  const re = /\{\{([^}]*)\}\}/g;
  let last = 0;
  for (let m = re.exec(effect); m; m = re.exec(effect)) {
    if (m.index > last) out.push({ kind: "text", text: effect.slice(last, m.index) });
    const raw = m[1].replace(/>$/, "");
    if (/^\d+$/.test(raw)) out.push({ kind: "mana", value: raw });
    else if (raw === "S") out.push({ kind: "might" });
    else if (raw === "A") out.push({ kind: "power" });
    else if (COLOR_ZH[raw]) out.push({ kind: "power", color: COLOR_ZH[raw] });
    else if (raw === "横置") out.push({ kind: "exhaust" });
    else out.push({ kind: "keyword", text: raw });
    last = m.index + m[0].length;
  }
  if (last < effect.length) out.push({ kind: "text", text: effect.slice(last) });
  return out;
}

/** Payment choices arrive labelled by card number ("回收符文支付：OGN·089/298"); name the card instead. */
export function paymentChoiceLabel(id: string, raw: string, objects: Record<string, GameObject>) {
  const label = nameObjectIds(raw, objects);
  const tail = id.split(":").pop() ?? id;
  const o = objects[id] ?? objects[tail];
  if (!o) return nameCardNumbers(label);
  const name = cardName(o.cardNo);
  if (id.startsWith("RECYCLE_RUNE:")) return `回收${name}`;
  // A label that already names the card ("让学徒铁匠变为休眠状态") reads as it is, less the card's number ("拉克丝法术费用：OGS·014/024").
  return label.includes(name) ? label.replace(`：${o.cardNo}`, "") : `${label.split(/[：:]/)[0]}：${name}`;
}

// A real object id: the seat's name, the zone, the card number's parts ("甲-RUNE-SFD-R01-11").
const OBJECT_ID = /[^\s（）()，,：:、；。]+-[A-Z]+-[^\s（）()，,：:、；。]+/g;

/**
 * The server sometimes writes an object's id into a sentence ("摧毁友方单位 甲-MAIN-OGN-001-298-3", "名（甲-…）"):
 * the card's name reads instead, and an id in brackets, which only repeats the name before it, goes.
 */
export function nameObjectIds(text: string, objects: Record<string, GameObject>) {
  if (!text.includes("-")) return text;
  return text
    .replace(/（([^（）]+)）/g, (whole, id: string) => (objects[id]?.cardNo ? "" : whole))
    .replace(OBJECT_ID, (id) => (objects[id]?.cardNo ? cardName(objects[id].cardNo) : id));
}
