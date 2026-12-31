import { useEffect } from "react";
import { client, type Search } from "../net/client";
import { deckProblem, useAllDecks, useChosenDeckId } from "./DeckShelf";

/** A word to the player goes by itself after a while, unless it `waits` for them. */
export function useToastEnds(toast: unknown, waits: boolean) {
  useEffect(() => {
    if (!toast || waits) return;
    const t = setTimeout(() => client.dismissToast(), 4200);
    return () => clearTimeout(t);
  }, [toast, waits]);
}

/**
 * Searches once more in the same queue, with the deck as it is now. It waits for the player, who may well be away. Once
 * that deck is gone, cannot be played or is no longer the one the lobby shows, there is only the lobby's own button.
 */
export function SearchAgain({ again, server }: { again: Search; server: string }) {
  const { all } = useAllDecks(server, true);
  const chosen = useChosenDeckId();
  const deck = all.find((d) => d.id === again.deckId);
  const offered = deck && deck.id === chosen && !deckProblem(deck);
  useToastEnds(again, Boolean(offered));
  if (!offered) return null;
  return (
    <button className="conn__leave" onClick={() => void (again.queue === "ranked" ? client.rankedMatch(deck) : client.quickMatch(deck))}>
      重新匹配
    </button>
  );
}
