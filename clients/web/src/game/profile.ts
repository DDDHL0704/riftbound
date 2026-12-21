import type { PlayerMatch } from "./types";

/*
 * Figures for a player's card worked out from the matches the server lists (newest first, at most 20 today).
 * An admin-voided match never counts: it moved no rating and decided nothing.
 */

const live = (matches: PlayerMatch[]) => matches.filter((m) => !m.voided);

/**
 * The run the newest matches make: how many wins (or losses) in a row. `open` when every match read is part of it,
 * so the real run may be longer than the list shows.
 */
export function streak(matches: PlayerMatch[]): { won: boolean; count: number; open: boolean } | null {
  const list = live(matches);
  if (!list.length) return null;
  const won = list[0].won;
  const count = list.findIndex((m) => m.won !== won);
  return count < 0 ? { won, count: list.length, open: true } : { won, count, open: false };
}

/** The newest `n` results, oldest first, so a row of them reads left to right as time goes on. */
export const form = (matches: PlayerMatch[], n = 10) => live(matches).slice(0, n).reverse();

export type ModeRecord = { mode: string; matches: number; wins: number };

/** Matches and wins per mode, the most played first. Results from before modes were recorded group under "". */
export function byMode(matches: PlayerMatch[]): ModeRecord[] {
  const modes = new Map<string, ModeRecord>();
  for (const m of live(matches)) {
    const mode = m.mode ?? "";
    const row = modes.get(mode) ?? { mode, matches: 0, wins: 0 };
    row.matches += 1;
    if (m.won) row.wins += 1;
    modes.set(mode, row);
  }
  return [...modes.values()].sort((a, b) => b.matches - a.matches);
}

/** The ladder season a moment falls in: the Beijing-time calendar month, "2026-12" (LadderRules.SeasonAt). */
export function seasonOf(iso: string) {
  const t = new Date(iso).getTime() + 8 * 3600_000;
  return new Date(t).toISOString().slice(0, 7);
}

/**
 * This season's rating after each ranked match read, oldest first, worked back from the current rating; the first
 * point is the rating before the oldest of them. Fewer than two points means there is no line to draw.
 */
export function ratingSeries(matches: PlayerMatch[], season: string, rating: number) {
  const points = [rating];
  for (const m of live(matches)) {
    if (m.mode !== "ranked" || m.ratingDelta == null || seasonOf(m.finishedAtUtc) !== season) continue;
    points.push(points[points.length - 1] - m.ratingDelta);
  }
  return points.reverse();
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
