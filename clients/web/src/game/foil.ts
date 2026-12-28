import type { CardRarity } from "./types";

/** How much a card shines. Commons and uncommons are plain prints and have no level. */
export type FoilLevel = "rare" | "epic" | "showcase";

/**
 * By the rarity code of the catalog, never by a card's number or name: `showcase` there covers alternate arts,
 * overnumbered cards and signed ones alike (scripts/build-cards.mjs). A pack also holds foil copies of plain cards
 * (`copy`), which shine as a rare does.
 */
export const foilOf = (rarity: CardRarity | undefined, copy = false): FoilLevel | null =>
  rarity === "rare" || rarity === "epic" || rarity === "showcase" ? rarity : copy ? "rare" : null;

/** Crossing something smaller than this, a row of a deck list say, does not take the light all the way over. */
const SPAN = 120;

/** Where the light falls while the pointer is at `x`, `y`: from -1 at the left and top of `box` to 1 at its right and bottom. */
export function lightAt(box: Pick<DOMRect, "left" | "top" | "width" | "height">, x: number, y: number) {
  const along = (at: number, from: number, size: number) => Math.max(-1, Math.min(1, (at - from - size / 2) / (Math.max(size, SPAN) / 2)));
  return { x: along(x, box.left, box.width), y: along(y, box.top, box.height) };
}
