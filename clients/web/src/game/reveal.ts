import type { GameEvent } from "./types";

/**
 * Events that show cards from a hidden zone (deck top, rune deck, hand) to both players (CN 425.1). CARD_REVEALED
 * shows one card: the one a deck search picked and shows before it is drawn or put in hand (命运编织者, 龙虎双雄,
 * 奥恩, 进化日), or the deck top after Diana's insight.
 */
const REVEAL_KINDS = new Set(["CARDS_REVEALED", "MAIN_DECK_CARDS_REVEALED", "HAND_REVEALED", "CARD_REVEALED"]);

/**
 * The card numbers an event reveals, in the order shown; empty for other events.
 * The server names them in `objectRefs` with role 展示 (#735); older events carry `payload.cards`
 * (a hand or several cards) or a single `payload.cardNo`. Watching and in a replay they come as bare
 * numbers (`revealedCardNos`), in no order that says anything. A standby card flipped face up is not
 * listed here: it stays on the table where both players already see it.
 */
export function revealedCards(e: GameEvent): string[] {
  if (!REVEAL_KINDS.has(e.kind)) return [];
  const p = e.payload ?? {};
  // A standby card played face up is a CARD_REVEALED too, the only one that names a battlefield, and the server marks
  // that card 展示 as well.
  if (e.kind === "CARD_REVEALED" && "battlefieldObjectId" in p) return [];
  const refs = (e.objectRefs ?? []).filter((r) => r.role === "展示" && r.cardNo).map((r) => r.cardNo!);
  if (refs.length) return refs;
  if (Array.isArray(p.revealedCardNos)) return p.revealedCardNos.filter((n): n is string => typeof n === "string");
  if (Array.isArray(p.cards))
    return p.cards.map((c) => (c && typeof c === "object" ? (c as { cardNo?: unknown }).cardNo : undefined)).filter((n): n is string => typeof n === "string");
  return typeof p.cardNo === "string" ? [p.cardNo] : [];
}
