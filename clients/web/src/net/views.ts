import type { Prompt, Snapshot } from "../game/types";

/** Room numbers read the same in either case, as on the server. */
export const sameRoom = (a: string, b: string) => a.toUpperCase() === b.toUpperCase();

/** The room this page is in and what it shows of it: neither view until that room's first ones arrive. */
type Shown = { roomId: string; snapshot?: Pick<Snapshot, "tick"> | null; prompt?: Pick<Prompt, "snapshotTick"> | null };

/**
 * Whether a snapshot or prompt that just arrived still counts. When both players act at almost the same moment the
 * server pushes the two results side by side, and the first one's prompt can come in last: put over the newer board, it
 * would leave this player nothing to press. A room's ticks only rise, rewinds included, and the same tick sent again
 * brings a change (手动让过). One still on its way from a room this page has left never counts: its high tick would
 * keep the next room's views out.
 */
export function isCurrent(roomId: string, tick: number, shown: Shown) {
  return sameRoom(roomId, shown.roomId) && tick >= (shown.snapshot?.tick ?? 0) && tick >= (shown.prompt?.snapshotTick ?? 0);
}
