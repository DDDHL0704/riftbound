import type { PlayerMatch } from "./types";

export type HistoryMode = "" | "ranked" | "quick" | "friend" | "sealed" | "practice" | "tournament";
export type HistoryResult = "" | "win" | "loss";

/**
 * The filter the history server applies, for a server that only has the latest matches: an empty mode or result
 * keeps everything, and a voided match is neither a win nor a loss.
 */
export function pickMatches(items: readonly PlayerMatch[], mode: HistoryMode, result: HistoryResult): PlayerMatch[] {
  return items.filter((m) => (!mode || m.mode === mode) && (!result || (!m.voided && m.won === (result === "win"))));
}
