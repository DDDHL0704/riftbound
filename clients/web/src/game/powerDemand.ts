import { cardInfo, cardName, isNeutralColor } from "./cards";
import { versionOf } from "./decks";

/** The parts of a deck that can ask for power; custom and sealed decks both have them. */
export type PowerDeck = { legendCardNo: string; mainDeck: string[]; runeDeck: string[]; battlefields: string[]; additionalLegendCardNos?: string[] | null };

/** The use of a printed play cost, as opposed to a cost named in the card text. */
export const PLAY = "打出";

export const POWER_COLORS = ["red", "orange", "yellow", "green", "blue", "purple"];
export const POWER_COLOR_NAME: Record<string, string> = { red: "红", orange: "橙", yellow: "黄", green: "绿", blue: "蓝", purple: "紫" };

export type PowerSource = { name: string; cardNo: string; copies: number; use: string; amount: number; variable?: boolean };

/** The power one kind of payment asks for: a single colour, any of several colours, or any colour (no colours). */
export type PowerDemandRow = {
  key: string;
  colors: string[];
  /** Printed play costs, counted once per copy in the deck. */
  play: number;
  /** Costs in card text (待命, abilities, extra costs…), counted once per copy and once per use. */
  effect: number;
  /** Some text cost can be paid in a larger amount (X, 任意数量). */
  variable: boolean;
  /** The most one payment asks for: a card needing 2 red at once needs at least 2 red runes. */
  most: number;
  sources: PowerSource[];
};

const keyOf = (colors: string[]) => (colors.length ? [...colors].sort((a, b) => POWER_COLORS.indexOf(a) - POWER_COLORS.indexOf(b)).join("/") : "any");

/**
 * Everything the deck may pay in power, by colour: each main-deck card's printed power cost (payable with any
 * of its colours, CN 131.3) and every power cost in its text, plus the legends' and battlefields' abilities.
 * A count adds one per copy; text costs are what one use costs, so repeatable abilities can ask for more.
 */
export function powerDemand(deck: PowerDeck): PowerDemandRow[] {
  const copies = new Map<string, number>();
  for (const no of [...deck.mainDeck, deck.legendCardNo, ...(deck.additionalLegendCardNos ?? []), ...deck.battlefields])
    if (no) copies.set(no, (copies.get(no) ?? 0) + 1);

  const rows = new Map<string, PowerDemandRow>();
  const add = (colors: string[], kind: "play" | "effect", source: PowerSource) => {
    const key = keyOf(colors);
    const row = rows.get(key) ?? { key, colors: key === "any" ? [] : key.split("/"), play: 0, effect: 0, variable: false, most: 0, sources: [] };
    row[kind] += source.amount * source.copies;
    row.variable ||= Boolean(source.variable);
    row.most = Math.max(row.most, source.amount);
    // Alternate printings are listed as one card; two such costs of one card stay apart (完美谢幕's two 回响).
    const same = row.sources.find((s) => versionOf(s.cardNo) === versionOf(source.cardNo) && s.use === source.use && s.amount === source.amount && s.cardNo !== source.cardNo);
    if (same) same.copies += source.copies;
    else row.sources.push(source);
    rows.set(key, row);
  };

  for (const [cardNo, n] of copies) {
    const card = cardInfo(cardNo);
    if (!card) continue;
    const name = cardName(cardNo);
    if (card.powerCost) add(card.colors.filter((c) => !isNeutralColor(c)), "play", { name, cardNo, copies: n, use: PLAY, amount: card.powerCost });
    for (const cost of card.runeCosts ?? [])
      for (const group of cost.power)
        add(group.colors, "effect", { name, cardNo, copies: n, use: cost.use, amount: group.amount, variable: cost.variable });
  }

  for (const row of rows.values()) row.sources.sort((a, b) => b.amount * b.copies - a.amount * a.copies || a.name.localeCompare(b.name, "zh"));
  return [...rows.values()].sort(byColor);
}

/** Single colours in a fixed order, then "either" costs, then any-colour costs. */
export function byColor(a: PowerDemandRow, b: PowerDemandRow) {
  const rank = (row: PowerDemandRow) => (row.colors.length === 1 ? POWER_COLORS.indexOf(row.colors[0]) : row.colors.length ? 10 : 20);
  return rank(a) - rank(b) || a.key.localeCompare(b.key);
}
