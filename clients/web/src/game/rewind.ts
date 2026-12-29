import type { Plays } from "./plays";
import type { Prompt, RewindTarget, Snapshot } from "./types";

/**
 * Whether a rewind waits for its answer. The prompt says so too, by offering that answer or taking the request back:
 * one sent on its own (手动让过 switched) can come before the snapshot.
 */
export const rewindPending = (snapshot: Snapshot, prompt: Prompt | null) =>
  Boolean(snapshot.rewindRequest || prompt?.rewindCandidates?.some((c) => c.action !== "REQUEST_REWIND"));

/**
 * The step a rewind target names (AUD-047): ACTION goes back to before a command; UNDO_REWIND takes back the last
 * accepted rewind and restores the position it left, in the turn the target names. A server that sends no kind
 * means ACTION.
 */
export const isUndoRewind = (t: RewindTarget | undefined) => t?.kind === "UNDO_REWIND";

/** Whether the rewind an event tells of took back an earlier one: the step it went back before was a rewind itself. */
export const undidRewind = (targetStep: unknown, rewinds: Plays["rewinds"]) => rewinds.some((r) => r.at !== undefined && r.at === targetStep);

/** What asking for the undo restores. */
export const undoText = (turn: number) => `撤销上次回退，恢复到第 ${turn} 回合`;

/** What the undo did, once both players agreed. */
export const restoredText = (turn: number) => `已恢复到第 ${turn} 回合`;
