import { cardInfo } from "./cards";
import { MAIN_CATEGORIES } from "./decks";
import type { DraftCard, DraftPick } from "./types";

// A two-player draft (unofficial): each player opens four packs, one at a time. Both pick a card from the pack in hand
// at once, and when both have, the packs change hands; packs 1 and 3 go one way round the table, 2 and 4 the other.

export const DRAFT_ROUNDS = 4;

/** Which side of the screen the pack in hand leaves by: the way round the table the server passes it. */
export const passSide = (packNumber: number): "left" | "right" => (packNumber % 2 === 1 ? "right" : "left");

/** The four packs' sets for a line of text: one set and its count, or the sets in the order the packs open. */
export function draftSetsText(codes: string[], nameOf: (code: string) => string) {
  if (!codes.length) return "";
  return new Set(codes).size === 1 ? `${nameOf(codes[0])} ${codes.length} 包` : codes.map(nameOf).join(" → ");
}

export type PackCard = DraftCard & { key: string };

/**
 * The cards of a pack, each with a key it keeps while the pack shrinks: a copyId does not, as the server numbers the
 * rest anew once a card is taken. Copies alike are counted, passing over the number of the one just taken (`gone`).
 */
export function packCards(cards: DraftCard[], gone?: PackCard | null): PackCard[] {
  const seen = new Map<string, number>();
  return cards.map((c) => {
    const kind = c.foil ? `${c.cardNo}*` : c.cardNo;
    let n = (seen.get(kind) ?? 0) + 1;
    if (gone?.key === `${kind}/${n}`) n++;
    seen.set(kind, n);
    return { ...c, key: `${kind}/${n}` };
  });
}

/**
 * What goes on to the other player. Once a pick is confirmed the server sends only the rest, so all of it; confirmed
 * last, the packs change hands at once and the last view of this one still holds the card just taken.
 */
export const passedOn = (cards: PackCard[], confirmed: boolean, taken: PackCard | null) => (confirmed ? cards : cards.filter((c) => c.copyId !== taken?.copyId));

const RATIO = 1.398;

export type PackFit = { cols: number; width: number };
type Limits = { gap: number; min: number; max: number };

/** As many cards a row as stay readable (`min` wide), filling a width of `w`. */
function readable(w: number, { gap, min, max }: Limits): PackFit {
  const cols = Math.max(1, Math.floor((w + gap) / (min + gap)));
  return { cols, width: Math.min(max, (w - gap * (cols - 1)) / cols) };
}

/**
 * The largest cards that show the whole pack in a `w`×`h` area. Below `min` they stay readable instead and the area
 * grows (`packHeight`), so a short screen scrolls.
 */
export function fitPack(n: number, w: number, h: number, limits: Limits): PackFit {
  const { gap, min, max } = limits;
  let best: PackFit = { cols: 1, width: 0 };
  for (let cols = 1; cols <= Math.max(1, n); cols++) {
    const rows = Math.ceil(n / cols);
    const width = Math.min(max, (w - gap * (cols - 1)) / cols, (h - gap * (rows - 1)) / rows / RATIO);
    // On a tie fewer rows win (three in one row), and with as many rows the narrower grid: 5, 5, 3 rather than 6, 6, 1.
    if (width > best.width || (width === best.width && rows < Math.ceil(n / best.cols))) best = { cols, width };
  }
  return best.width >= min ? best : readable(w, limits);
}

/** The height that shows `n` cards readably; it depends on the width alone and never grows as the pack empties. */
export function packHeight(n: number, w: number, limits: Limits) {
  const { cols, width } = readable(w, limits);
  const rows = Math.ceil(Math.max(1, n) / cols);
  return Math.ceil(rows * width * RATIO + (rows - 1) * limits.gap);
}

export type Spot = { x: number; y: number; width: number; rotate: number };

/** Where each card of the open pack lies: rows centred in the area, a short last row too. */
export function gridSpots(n: number, w: number, h: number, { cols, width }: PackFit, gap: number): Spot[] {
  const height = width * RATIO;
  const rows = Math.ceil(n / cols);
  const top = Math.max(0, (h - rows * height - (rows - 1) * gap) / 2);
  return Array.from({ length: n }, (_, i) => {
    const row = Math.floor(i / cols);
    const inRow = Math.min(cols, n - row * cols);
    const left = (w - inRow * width - (inRow - 1) * gap) / 2;
    return { x: left + (i % cols) * (width + gap), y: top + row * (height + gap), width, rotate: 0 };
  });
}

/** The pack gathered into one hand, ready to pass: overlapping, in a shallow arc. */
export function fanSpots(n: number, w: number, h: number): Spot[] {
  const width = Math.min(170, (h * 0.62) / RATIO, w * 0.3);
  const step = n > 1 ? Math.min(width * 0.42, (w * 0.9 - width) / (n - 1)) : 0;
  const left = (w - width - step * (n - 1)) / 2;
  const top = (h - width * RATIO) / 2;
  return Array.from({ length: n }, (_, i) => {
    const off = i - (n - 1) / 2;
    return { x: left + i * step, y: top + off * off * (width / 150), width, rotate: off * 1.3 };
  });
}

/** Main-deck picks by cost, 0 to 7 and over, each a count per domain (`domainOf` names it). */
export function costBins(picks: DraftPick[], domainOf: (cardNo: string) => string) {
  const bins = Array.from({ length: 8 }, () => new Map<string, number>());
  for (const p of picks) {
    const info = cardInfo(p.cardNo);
    if (!info || !MAIN_CATEGORIES.has(info.category)) continue;
    const bin = bins[Math.min(7, info.cost ?? 0)];
    const d = domainOf(p.cardNo);
    bin.set(d, (bin.get(d) ?? 0) + 1);
  }
  return bins;
}
