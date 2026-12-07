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
  STANDARD: "开局流程不变",
  S5_CITY_MODE1: "第五赛季城市挑战赛测试：后手在第一次抽牌阶段额外抽一张",
  S5_CITY_MODE2: "第五赛季城市挑战赛测试：后手在第一次抽牌前查看牌库顶一张，可以回收",
  S5_CITY_MODE3: "第五赛季城市挑战赛测试：后手以 1 分开始",
};

export const isCityRule = (rule?: string | null): rule is Exclude<OpeningRule, "STANDARD"> =>
  !!rule && rule !== "STANDARD" && rule in OPENING_LABEL;

/** "城市赛 · 后手多抽" for a test room; nothing for the standard opening. */
export const openingTag = (rule?: string | null) => (isCityRule(rule) ? `城市赛 · ${OPENING_LABEL[rule]}` : null);

export const CITY_MAIN = 40;
export const CITY_SIDEBOARD_MAX = 10;

/** A city room registers the deck's main deck and its own sideboard, as built in the deck editor. */
export function citySplit(deck: PreconstructedDeck) {
  return { mainDeck: deck.mainDeck, sideboard: deck.sideboard ?? [] };
}

// The server takes exactly 40 main cards and at most 10 sideboard cards here (S5CityOpening.SubmissionErrors).
export function cityDeckProblem(deck: PreconstructedDeck) {
  const main = deck.mainDeck.length;
  if (main > CITY_MAIN) return `城市赛主牌堆要正好 ${CITY_MAIN} 张，现在 ${main} 张，多出的牌请移到备牌`;
  if (main < CITY_MAIN) return `城市赛主牌堆要正好 ${CITY_MAIN} 张，现在 ${main} 张`;
  if ((deck.sideboard?.length ?? 0) > CITY_SIDEBOARD_MAX) return `备牌至多 ${CITY_SIDEBOARD_MAX} 张`;
  return null;
}
