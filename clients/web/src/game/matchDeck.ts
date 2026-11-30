/**
 * The deck a player registered for a room, kept in this browser so the table can show it during the game.
 * The server does not send a player's own list back, so the copy is taken from the accepted SUBMIT_DECK.
 * A later submission (the next game of a series, a sideboard swap) replaces it.
 */
export type MatchDeck = {
  legendCardNo: string;
  championCardNo: string;
  mainDeck: string[];
  runeDeck: string[];
  battlefields: string[];
};

const key = (roomId: string, handle: string) => `riftbound.web.matchDeck.${roomId}.${handle}`;

export function saveMatchDeck(roomId: string, handle: string, cmd: Record<string, unknown>): void {
  const list = (v: unknown) => (Array.isArray(v) ? v.filter((x): x is string => typeof x === "string") : []);
  const deck: MatchDeck = {
    legendCardNo: String(cmd.legendCardNo ?? ""),
    championCardNo: String(cmd.championCardNo ?? ""),
    mainDeck: list(cmd.mainDeck),
    runeDeck: list(cmd.runeDeck),
    battlefields: list(cmd.battlefields),
  };
  try {
    localStorage.setItem(key(roomId, handle), JSON.stringify(deck));
  } catch {
    /* without storage the deck just cannot be shown later */
  }
}

export function loadMatchDeck(roomId: string, handle: string): MatchDeck | null {
  try {
    const raw = localStorage.getItem(key(roomId, handle));
    const deck = raw ? (JSON.parse(raw) as MatchDeck) : null;
    return deck && Array.isArray(deck.mainDeck) && deck.mainDeck.length ? deck : null;
  } catch {
    return null;
  }
}
