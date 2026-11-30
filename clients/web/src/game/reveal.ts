import type { GameEvent } from "./types";

/** Events that show cards from a hidden zone (deck top, rune deck, hand) to both players (CN 425.1). */
const REVEAL_KINDS = new Set(["CARDS_REVEALED", "MAIN_DECK_CARDS_REVEALED", "HAND_REVEALED"]);

/**
 * The card numbers an event reveals, in the order shown; empty for other events.
 * The server names them in `objectRefs` with role 展示 (#735); older events carry `payload.cards`
 * (a hand or several cards) or a single `payload.cardNo`. A standby card flipped face up is not
 * listed here: it stays on the table where both players already see it.
 */
export function revealedCards(e: GameEvent): string[] {
  if (!REVEAL_KINDS.has(e.kind)) return [];
  const refs = (e.objectRefs ?? []).filter((r) => r.role === "展示" && r.cardNo).map((r) => r.cardNo!);
  if (refs.length) return refs;
  const p = e.payload ?? {};
  if (Array.isArray(p.cards))
    return p.cards.map((c) => (c && typeof c === "object" ? (c as { cardNo?: unknown }).cardNo : undefined)).filter((n): n is string => typeof n === "string");
  return typeof p.cardNo === "string" ? [p.cardNo] : [];
}
