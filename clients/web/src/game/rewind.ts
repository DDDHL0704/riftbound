import type { RewindTarget } from "./types";

/**
 * The step a rewind target names (AUD-047): ACTION goes back to before a command; UNDO_REWIND takes back the last
 * accepted rewind and restores the position it left, in the turn the target names. A server that sends no kind
 * means ACTION.
 */
export const isUndoRewind = (t: RewindTarget | undefined) => t?.kind === "UNDO_REWIND";

/** What asking for the undo restores. */
export const undoText = (turn: number) => `撤销上次回退，恢复到第 ${turn} 回合`;

/** What the undo did, once both players agreed. */
export const restoredText = (turn: number) => `已恢复到第 ${turn} 回合`;
