/**
 * The decks the plaza lists for one choice of order and legend (`choice`), read a page at a time. Another choice starts
 * from nothing: neither the decks of the one before nor a page still on its way for it belong in the new list. Coming
 * back to a choice is a new one, so its pages go by `turn`.
 */
export type PlazaList<S> = { choice: string; turn: number; decks: S[]; cursor: string | null; state: "loading" | "ready" | "failed" };
export type PlazaPage<S> = { items: S[]; nextCursor: string | null };

export const plazaList = <S>(choice: string, turn: number): PlazaList<S> => ({ choice, turn, decks: [], cursor: null, state: "loading" });

/** The list with a page read in `turn` after `after` (null for the first one), or as it was when that page is late. */
export function withPage<S extends { id: string }>(now: PlazaList<S>, turn: number, after: string | null, page: PlazaPage<S>): PlazaList<S> {
  if (now.turn !== turn || now.cursor !== after) return now;
  const seen = new Set(now.decks.map((s) => s.id));
  return { ...now, decks: [...now.decks, ...page.items.filter((s) => !seen.has(s.id))], cursor: page.nextCursor, state: "ready" };
}

export const withoutDeck = <S extends { id: string }>(now: PlazaList<S>, id: string): PlazaList<S> => ({ ...now, decks: now.decks.filter((s) => s.id !== id) });

/** The deck open beside the list: the one picked while it is listed, else the first. */
export const openDeck = <S extends { id: string }>(now: PlazaList<S>, picked: string | null) =>
  now.decks.some((s) => s.id === picked) ? picked : (now.decks[0]?.id ?? null);
