import type { StackItem } from "./types";

/** The effect that plays this card once it is done, for a card it has had chosen (前来相助 with its echo). */
const playedBy = (item: StackItem) => (item.deckPlayPendingCard as { parentStackItemId?: string } | undefined)?.parentStackItemId;

/**
 * The chain with what comes next in front: the last one on it. Only the cards one effect plays come in the order they were
 * put there, the first one first.
 */
export function chainOrder(stack: StackItem[]): StackItem[] {
  const out: StackItem[] = [];
  for (const item of stack) {
    const effect = playedBy(item);
    const at = effect ? out.findIndex((x) => playedBy(x) !== effect) : 0;
    out.splice(at < 0 ? out.length : at, 0, item);
  }
  return out;
}
