import { BLANK_BATTLEFIELD } from "./cards";
import type { CardInfo } from "./types";

/*
 * Search over the public card catalog (the same cards.json every card name comes from): nothing from the match
 * is read, so a search can never show what the opponent holds.
 */

/** Domains by the names the catalog's basic runes carry (炽烈符文…), plus the plain colour words. */
const DOMAIN_WORDS: Record<string, string> = {
  red: "炽烈 红色",
  green: "翠意 绿色",
  blue: "灵光 蓝色",
  orange: "摧破 橙色",
  purple: "混沌 紫色",
  yellow: "序理 黄色",
  colorless: "无色",
  neutral: "无色",
};

type Entry = { no: string; nos: string[]; name: string; sub: string; kind: string; text: string; info: CardInfo };

/** Effect text as words: {{法盾}} reads 法盾, {{S}} 战力, {{A}} 符能. */
const plainEffect = (effect: string) =>
  effect.replace(/\{\{([^}]*)\}\}/g, (_, raw: string) => {
    const symbol = raw.replace(/>$/, "");
    return symbol === "S" ? "战力" : symbol === "A" ? "符能" : symbol;
  });

let index: Entry[] = [];
let indexFor: Record<string, CardInfo> | null = null;

/**
 * One entry per card: alternate arts share name, subtitle and type, and the earliest printing stands for them.
 * Every printing's number is searchable, so a number copied from a deck list finds its card (AUD-021).
 */
function entries(cards: Record<string, CardInfo>) {
  if (indexFor === cards) return index;
  const printings = new Map<string, string[]>();
  for (const [no, c] of Object.entries(cards)) {
    if (no === BLANK_BATTLEFIELD) continue;
    const key = `${c.category}|${c.name}|${c.sub ?? ""}`;
    printings.set(key, [...(printings.get(key) ?? []), no]);
  }
  index = [...printings.values()].map((nos) => {
    const no = nos.reduce((a, b) => ((cards[b].sort ?? 1e9) < (cards[a].sort ?? 1e9) ? b : a));
    const c = cards[no];
    return {
      no,
      nos,
      name: c.name.toLowerCase(),
      sub: (c.sub ?? "").toLowerCase(),
      kind: [c.category, c.tag, c.hero, ...c.colors.map((x) => DOMAIN_WORDS[x]), ...nos].filter(Boolean).join(" ").toLowerCase(),
      text: plainEffect(c.effect ?? "").toLowerCase(),
      info: c,
    };
  });
  indexFor = cards;
  return index;
}

/** How well one word matches: the name first, then subtitle, type, trait or domain, then the card text; -1 none. */
function rank(e: Entry, term: string) {
  if (e.name === term) return 0;
  if (e.name.startsWith(term)) return 1;
  if (e.name.includes(term) || e.sub.includes(term)) return 2;
  if (e.kind.includes(term)) return 3;
  if (e.text.includes(term)) return 4;
  return -1;
}

/** Every printing of each card (alternate arts and reprints), by the printing that stands for the card. */
export function cardPrintings(cards: Record<string, CardInfo>): Map<string, string[]> {
  return new Map(entries(cards).map((e) => [e.no, e.nos]));
}

/** Every card once (alternate arts share one entry) in catalog order, set by set, for browsing without a query. */
export function catalogCards(cards: Record<string, CardInfo>): string[] {
  return entries(cards)
    .slice()
    .sort((a, b) => (a.info.sort ?? 1e9) - (b.info.sort ?? 1e9))
    .map((e) => e.no);
}

/**
 * Cards matching every word of the query (words are split by spaces), best first; at most `limit` of them, with
 * the number that matched.
 */
export function searchCards(cards: Record<string, CardInfo>, query: string, limit: number): { hits: string[]; total: number } {
  const terms = query.trim().toLowerCase().split(/\s+/).filter(Boolean);
  if (!terms.length) return { hits: [], total: 0 };
  const scored: { e: Entry; score: number }[] = [];
  for (const e of entries(cards)) {
    let score = 0;
    for (const term of terms) {
      const r = rank(e, term);
      if (r < 0) {
        score = -1;
        break;
      }
      score += r;
    }
    if (score >= 0) scored.push({ e, score });
  }
  scored.sort(
    (a, b) =>
      a.score - b.score ||
      (a.e.info.cost ?? 99) - (b.e.info.cost ?? 99) ||
      a.e.info.name.localeCompare(b.e.info.name, "zh") ||
      (a.e.info.sort ?? 0) - (b.e.info.sort ?? 0),
  );
  return { hits: scored.slice(0, limit).map((s) => s.e.no), total: scored.length };
}
