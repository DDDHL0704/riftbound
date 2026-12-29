import type { StackItem } from "./types";

/**
 * The chain with what comes next in front. The cards an effect has had chosen are played first, in the order they were put
 * there, and nothing resolves before the last of them (前来相助 with its echo); then the last one on it, and so on down. 狂野钩爪
 * with its echo has a skill of its own between two such cards.
 */
export function chainOrder(stack: StackItem[]): StackItem[] {
  const toPlay = (item: StackItem) => Boolean(item.deckPlayPendingCard);
  return [...stack.filter(toPlay), ...stack.filter((item) => !toPlay(item)).reverse()];
}
