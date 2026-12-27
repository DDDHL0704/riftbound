import type { PreconstructedDeck } from "../game/types";

export const anyOf = (decks: PreconstructedDeck[]): PreconstructedDeck | undefined => decks[Math.floor(Math.random() * decks.length)];

/**
 * The deck a practice computer plays: the one its room was opened with, else any. The list may not be readable as it
 * sits down, on a page reloaded at a bad moment say, so it is read again whenever the deck is asked for and not in hand.
 */
export function computerDeck(deckId: string, read: () => Promise<PreconstructedDeck[]>) {
  let deck: PreconstructedDeck | null = null;
  let refused = false;
  return {
    /** The deck, or null while the list cannot be read. */
    async take() {
      if (!deck && !refused) {
        const decks = await read().catch((): PreconstructedDeck[] => []);
        deck = decks.find((d) => d.id === deckId) ?? anyOf(decks) ?? null;
      }
      return deck;
    },
    /** The server turned it down, and would again. */
    refuse() {
      deck = null;
      refused = true;
    },
    refused: () => refused,
  };
}
