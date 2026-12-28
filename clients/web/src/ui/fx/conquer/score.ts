import { useSyncExternalStore } from "react";

/*
 * Points whose light is still on its way to the score column: until it is there, the column shows the player without them.
 */

/** Seconds from the board that has the point to its light getting there. The score may lag behind by half a second at most. */
export const LANDS = 0.42;

const coming = new Map<string, number>();
const listeners = new Set<() => void>();
const subscribe = (listener: () => void) => (listeners.add(listener), () => void listeners.delete(listener));

export const pointsComing = (player = "") => coming.get(player) ?? 0;
export const usePointsComing = (player = "") => useSyncExternalStore(subscribe, () => pointsComing(player), () => 0);

/** So many more are on their way, or fewer as some have got there. */
export function pointsSent(player: string, points: number) {
  coming.set(player, Math.max(0, pointsComing(player) + points));
  for (const listener of listeners) listener();
}
/** The column shows what is true, now. */
export function noPointsComing() {
  if (!coming.size) return;
  coming.clear();
  for (const listener of listeners) listener();
}
