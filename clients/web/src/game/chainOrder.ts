import type { Snapshot, StackItem } from "./types";

/**
 * The chain with what comes next in front. The cards an effect has had chosen are played first, in the order they were put
 * there, and nothing resolves before the last of them (前来相助 with its echo); then the last one on it, and so on down. 狂野钩爪
 * with its echo has a skill of its own between two such cards.
 */
export function chainOrder(stack: StackItem[]): StackItem[] {
  const toPlay = (item: StackItem) => Boolean(item.deckPlayPendingCard);
  return [...stack.filter(toPlay), ...stack.filter((item) => !toPlay(item)).reverse()];
}

/**
 * What the chain is shown as: a spell still in the middle of resolving goes first. It has left the chain while a card it
 * plays is played (传送门大营救), so it is only read: nothing can be aimed at it, and it has no place in the order.
 */
export function chainRows({ stack, timing }: Snapshot): { item: StackItem; resolving: boolean }[] {
  const items = chainOrder(stack ?? []).map((item) => ({ item, resolving: false }));
  return timing.resolvingSpell ? [{ item: timing.resolvingSpell, resolving: true }, ...items] : items;
}
