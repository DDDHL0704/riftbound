import type { CardInfo, PlayerMatch, PlayerProfile } from "./types";

/*
 * Figures for a player's card. The streak, the modes and the season's rating line come from the server with the
 * profile; the row of recent results is drawn from the matches it lists. An admin-voided match never counts.
 */

/** The newest `n` results, oldest first, so a row of them reads left to right as time goes on. Voided ones are left out. */
export const form = (matches: PlayerMatch[], n = 10) =>
  matches
    .filter((m) => !m.voided)
    .slice(0, n)
    .reverse();

/** Has played a ranked match, this season or an earlier one: the lobby then gives the ladder its room. */
export const hasRanked = ({ season, modes }: Pick<PlayerProfile, "season" | "modes">) =>
  season.wins + season.losses > 0 || modes.some((m) => m.mode === "ranked" && m.matches > 0);

const AVATAR_RESULTS = 60;

/**
 * What the avatar picker offers, as [card number, name]. With nothing typed: each legend once (its first print with
 * art), by name, as the picker always began. Typing searches every card in the catalog (the official sets only:
 * preview cards never enter it) by name or number, every print with art, at most 60, by name then number.
 */
export function avatarChoices(cards: Record<string, CardInfo>, query: string): [string, string][] {
  const q = query.trim().toLowerCase();
  if (!q) {
    const first = new Map<string, string>();
    for (const [no, c] of Object.entries(cards)) if (c.category === "传奇" && c.image && !first.has(c.name)) first.set(c.name, no);
    return [...first].map(([name, no]): [string, string] => [no, name]).sort(([, a], [, b]) => a.localeCompare(b, "zh-Hans-CN"));
  }
  return Object.entries(cards)
    .filter(([no, c]) => c.image && (c.name.toLowerCase().includes(q) || no.toLowerCase().includes(q)))
    .map(([no, c]): [string, string] => [no, c.name])
    .sort(([na, a], [nb, b]) => a.localeCompare(b, "zh-Hans-CN") || na.localeCompare(nb))
    .slice(0, AVATAR_RESULTS);
}

/** Ladder tiers from lowest to highest (#1076); the class colours each so a column of them reads at a glance. */
const TIERS = ["黑铁", "青铜", "白银", "黄金", "铂金", "钻石", "大师", "王者"];
export const tierClass = (tier: string) => `tier tier--${Math.max(0, TIERS.indexOf(tier))}`;

/** Tier floors from LadderRules.Tier; 王者 is 大师 in the top three, so it has no line of its own. */
export const TIER_FLOORS: readonly (readonly [number, string])[] = [
  [900, "青铜"],
  [1000, "白银"],
  [1100, "黄金"],
  [1200, "铂金"],
  [1300, "钻石"],
  [1450, "大师"],
];
