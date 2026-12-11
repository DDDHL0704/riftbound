import type { PreconstructedDeck } from "./types";

/*
 * Opening rules a constructed room is created with (src/Riftbound.Contracts/OpeningRules.cs).
 * The three city-challenge modes are the season-five test: the second player is compensated and the
 * opening runs in the tested order. The server applies all of it; the client only picks and shows.
 */

export type OpeningRule = "STANDARD" | "S5_CITY_MODE1" | "S5_CITY_MODE2" | "S5_CITY_MODE3";

export const OPENING_RULES: OpeningRule[] = ["STANDARD", "S5_CITY_MODE1", "S5_CITY_MODE2", "S5_CITY_MODE3"];

export const OPENING_LABEL: Record<OpeningRule, string> = {
  STANDARD: "现有规则",
  S5_CITY_MODE1: "后手多抽",
  S5_CITY_MODE2: "后手洞察",
  S5_CITY_MODE3: "后手 1 分",
};

export const OPENING_HINT: Record<OpeningRule, string> = {
  STANDARD: "后手第一个回合召出 3 张符文，平时 2 张",
  S5_CITY_MODE1: "第五赛季城市挑战赛测试：后手在第一次抽牌阶段额外抽一张",
  S5_CITY_MODE2: "第五赛季城市挑战赛测试：后手在第一次抽牌前查看牌库顶一张，可以回收",
  S5_CITY_MODE3: "第五赛季城市挑战赛测试：后手以 1 分开始",
};

export const isCityRule = (rule?: string | null): rule is Exclude<OpeningRule, "STANDARD"> =>
  !!rule && rule !== "STANDARD" && rule in OPENING_LABEL;

/** "城市赛 · 后手多抽" for a test room; nothing for the standard opening. */
export const openingTag = (rule?: string | null) => (isCityRule(rule) ? `城市赛 · ${OPENING_LABEL[rule]}` : null);

export const SIDEBOARD_MAIN = 40;
export const SIDEBOARD_MAX = 10;

/**
 * Rooms that register a sideboard: every city room, and constructed best-of-three rooms, which swap between
 * games (CN tournament 403.3–4, #1056). A standard single-game room takes none.
 */
export const takesSideboard = (rule: string | null | undefined, bestOf: number) => isCityRule(rule) || bestOf > 1;

/** Such a room registers the deck's main deck and its own sideboard, as built in the deck editor. */
export function sideboardSplit(deck: PreconstructedDeck) {
  return { mainDeck: deck.mainDeck, sideboard: deck.sideboard ?? [] };
}

// The server takes exactly 40 main cards and at most 10 sideboard cards in those rooms (CityOpeningRules.SubmissionErrors).
export function sideboardDeckProblem(deck: PreconstructedDeck) {
  const main = deck.mainDeck.length;
  if (main > SIDEBOARD_MAIN) return `主牌堆要正好 ${SIDEBOARD_MAIN} 张，现在 ${main} 张，多出的牌请移到备牌`;
  if (main < SIDEBOARD_MAIN) return `主牌堆要正好 ${SIDEBOARD_MAIN} 张，现在 ${main} 张`;
  if ((deck.sideboard?.length ?? 0) > SIDEBOARD_MAX) return `备牌至多 ${SIDEBOARD_MAX} 张`;
  return null;
}
