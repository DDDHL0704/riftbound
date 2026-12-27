/**
 * The deck a player registered for a room, kept in this browser so the table can show it during the game.
 * It is taken from the accepted SUBMIT_DECK, and in a best-of-three also from the server's copy of the viewer's
 * registered deck (`openingSetup.ownDeck`), which is newer when the same seat changed it on another device.
 * A later submission (the next game of a series, a sideboard swap) replaces it.
 */
export type MatchDeck = {
  legendCardNo: string;
  championCardNo: string;
  mainDeck: string[];
  runeDeck: string[];
  battlefields: string[];
  /** The other legends a card in the deck may call on (妮蔻); absent for a deck without them. */
  additionalLegendCardNos?: string[];
  /** The series game the list was registered for; absent outside a best-of-three. */
  gameNumber?: number;
};

const key = (roomId: string, handle: string) => `riftbound.web.matchDeck.${roomId}.${handle}`;

function store(roomId: string, handle: string, deck: MatchDeck): void {
  try {
    const raw = JSON.stringify(deck);
    if (localStorage.getItem(key(roomId, handle)) !== raw) localStorage.setItem(key(roomId, handle), raw);
  } catch {
    /* without storage the deck just cannot be shown later */
  }
}

const list = (v: unknown) => (Array.isArray(v) ? v.filter((x): x is string => typeof x === "string") : []);

export function saveMatchDeck(roomId: string, handle: string, cmd: Record<string, unknown>, gameNumber?: number): void {
  store(roomId, handle, {
    legendCardNo: String(cmd.legendCardNo ?? ""),
    championCardNo: String(cmd.championCardNo ?? ""),
    mainDeck: list(cmd.mainDeck),
    runeDeck: list(cmd.runeDeck),
    battlefields: list(cmd.battlefields),
    additionalLegendCardNos: list(cmd.additionalLegendCardNos),
    gameNumber,
  });
}

/** Takes the server's copy of the viewer's registered deck, so a change made on another device shows here too. */
export function saveRegisteredDeck(roomId: string, handle: string, deck: Record<string, unknown>, gameNumber?: number): void {
  if (!list(deck.mainDeck).length) return;
  saveMatchDeck(roomId, handle, deck, gameNumber);
}

/**
 * The stored deck, or null when there is none or it belongs to another game of the series. A list from an
 * earlier game may have been changed between games on another device, so the table then shows only the
 * pile count rather than counts that may be wrong.
 */
export function loadMatchDeck(roomId: string, handle: string, gameNumber?: number): MatchDeck | null {
  try {
    const raw = localStorage.getItem(key(roomId, handle));
    const deck = raw ? (JSON.parse(raw) as MatchDeck) : null;
    if (gameNumber !== undefined && deck?.gameNumber !== undefined && deck.gameNumber !== gameNumber) return null;
    return deck && Array.isArray(deck.mainDeck) && deck.mainDeck.length ? deck : null;
  } catch {
    return null;
  }
}

/**
 * Whether a deck matches the one this browser last registered for the room. Before READY the server takes a
 * new deck (#742), so the setup screens offer "resubmit" only when the deck on screen differs from it.
 */
export function sameAsSubmitted(
  roomId: string,
  handle: string,
  d: Cards & { legendCardNo?: string | null },
): boolean {
  const s = loadMatchDeck(roomId, handle);
  if (!s || s.legendCardNo !== (d.legendCardNo ?? "")) return false;
  // A list kept by a page from before it held the additional legends does not say which they were.
  return sameCards({ ...s, additionalLegendCardNos: s.additionalLegendCardNos ?? d.additionalLegendCardNos }, d);
}

type Cards = { championCardNo?: string | null; mainDeck: string[]; runeDeck: string[]; battlefields: string[]; additionalLegendCardNos?: string[] | null };

/** Whether two decks hold the same champion, main deck, runes, battlefields and additional legends, in any order. */
export function sameCards(a: Cards, b: Cards): boolean {
  const same = (x: string[], y: string[]) => x.length === y.length && [...x].sort().join("|") === [...y].sort().join("|");
  return (
    (a.championCardNo ?? "") === (b.championCardNo ?? "") &&
    same(a.mainDeck, b.mainDeck) &&
    same(a.runeDeck, b.runeDeck) &&
    same(a.battlefields, b.battlefields) &&
    same(a.additionalLegendCardNos ?? [], b.additionalLegendCardNos ?? [])
  );
}

/** One string for a deck and its cards, so a note about the deck can tell that the deck has changed since. */
export function deckSignature(d: Cards & { id: string; legendCardNo?: string | null; sideboard?: string[] }): string {
  const list = (x: string[] | null | undefined) => [...(x ?? [])].sort().join(",");
  return [d.id, d.legendCardNo ?? "", d.championCardNo ?? "", list(d.mainDeck), list(d.runeDeck), list(d.battlefields), list(d.additionalLegendCardNos), list(d.sideboard)].join("|");
}
