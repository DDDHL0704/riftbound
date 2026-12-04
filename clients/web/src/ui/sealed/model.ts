import { cardInfo, cardName, isNeutralColor } from "../../game/cards";
import type { CardInfo } from "../../game/types";

/** What the pool shows; a champion unit is a main-deck card everywhere but on the 英雄 tab, where it is chosen. */
export type PoolKind = "all" | "legend" | "champion" | "main" | "field" | "rune";
export const POOL_KINDS: [PoolKind, string][] = [
  ["all", "全部"],
  ["legend", "传奇"],
  ["champion", "英雄"],
  ["main", "主牌"],
  ["field", "战场"],
  ["rune", "符文"],
];

/** Main-deck card types for narrowing the pool; a champion counts as a unit. */
export const CARD_TYPES: [string, (c: CardInfo) => boolean][] = [
  ["单位", (c) => c.category.includes("单位")],
  ["法术", (c) => c.category.includes("法术")],
  ["装备", (c) => c.category.includes("装备")],
];

export type WorkspaceView = "list" | "cards" | "stats";

/** Printings of one card (alternate arts, reprints) share a tile: same type, name and subtitle. */
export function cardKey(no: string) {
  const c = cardInfo(no);
  return c ? `${c.category}|${c.name}|${c.sub ?? ""}` : no;
}

/** Plain printing first: alternate arts carry a letter suffix, so the shortest number is the plain one. */
export const byPrinting = (a: string, b: string) => a.length - b.length || a.localeCompare(b);

export const DOMAINS = ["red", "green", "blue", "orange", "purple", "yellow"];
export const DOMAIN_ORDER = [...DOMAINS, "multi", "colorless"];
export const DOMAIN_NAME: Record<string, string> = { red: "炽烈", green: "翠意", blue: "灵光", orange: "摧破", purple: "混沌", yellow: "序理", multi: "多色", colorless: "无色" };

/** The pool groups cards by domain: one colour, several (legends and some others), or none. */
export function domainOf(c?: CardInfo) {
  const colors = (c?.colors ?? []).filter((x) => !isNeutralColor(x));
  return colors.length === 0 ? "colorless" : colors.length === 1 ? colors[0] : "multi";
}

export const byCost = (a: string, b: string) =>
  (cardInfo(a)?.cost ?? 99) - (cardInfo(b)?.cost ?? 99) || cardName(a).localeCompare(cardName(b), "zh") || byPrinting(a, b);

/** One row per tile key, in deck order of first copy; `nos` lists the printings present. */
export type DeckRow = { key: string; face: string; nos: string[]; n: number };

export function deckRows(list: string[], keyOf: (no: string) => string): DeckRow[] {
  const rows = new Map<string, DeckRow>();
  for (const no of list) {
    const key = keyOf(no);
    const row = rows.get(key);
    if (!row) rows.set(key, { key, face: no, nos: [no], n: 1 });
    else {
      row.n++;
      if (!row.nos.includes(no)) row.nos.push(no);
    }
  }
  return [...rows.values()]
    .map((r) => ({ ...r, nos: r.nos.sort(byPrinting), face: [...r.nos].sort(byPrinting)[0] }))
    .sort((a, b) => byCost(a.face, b.face));
}
