import { useEffect, useState } from "react";
import type { SealedDeck } from "../../game/sealed";

const LIMIT = 200;

/**
 * Undo and redo over the decks this builder made. The history lives in the page only and starts over when
 * `resetKey` changes (the next game, or a lock), so it never brings back a deck the current game cannot use.
 */
export function useDeckHistory(deck: SealedDeck, apply: (deck: SealedDeck) => void, resetKey: string) {
  const [h, setH] = useState<{ past: SealedDeck[]; future: SealedDeck[] }>({ past: [], future: [] });
  useEffect(() => setH({ past: [], future: [] }), [resetKey]);

  const commit = (next: SealedDeck) => {
    setH((x) => ({ past: [...x.past.slice(1 - LIMIT), deck], future: [] }));
    apply(next);
  };
  const undo = () => {
    const prev = h.past[h.past.length - 1];
    if (!prev) return;
    setH({ past: h.past.slice(0, -1), future: [deck, ...h.future] });
    apply(prev);
  };
  const redo = () => {
    const next = h.future[0];
    if (!next) return;
    setH({ past: [...h.past, deck], future: h.future.slice(1) });
    apply(next);
  };
  return { commit, undo, redo, canUndo: h.past.length > 0, canRedo: h.future.length > 0 };
}
