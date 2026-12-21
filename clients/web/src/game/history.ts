export type HistoryMode = "" | "ranked" | "quick" | "friend" | "sealed" | "draft" | "practice" | "tournament";
export type HistoryResult = "" | "win" | "loss";

/** Matches on one page of the history. */
export const HISTORY_PAGE = 20;

/** How many pages `total` matches fill; an empty list is still one page. */
export const pageCount = (total: number) => Math.max(1, Math.ceil(total / HISTORY_PAGE));
