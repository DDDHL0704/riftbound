import type { Prompt, Snapshot } from "../game/types";

/** Room numbers read the same in either case, as on the server. */
export const sameRoom = (a: string, b: string) => a.toUpperCase() === b.toUpperCase();

/** What a page holds of its room before that room's first messages. */
export const EMPTY_ROOM = { snapshot: null, prompt: null, log: [], plays: null, chat: [], eventBatches: [], rewindList: null, history: null, restoring: false };

/**
 * Taking a seat: a reconnect keeps what the page holds of the room, another room starts empty. With two rooms asked for
 * in quick succession, the first one's board, at a high tick, comes in before the second one's seat.
 */
export const enterRoom = (roomId: string, now: { roomId: string }) => ({ ...(sameRoom(roomId, now.roomId) ? {} : EMPTY_ROOM), roomId });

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
