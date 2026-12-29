/**
 * What keeps a combat damage plan from being taken, in the order the server judges it (CN 467.2.c): a unit takes
 * lethal before the next gets any, bulwark (0) before ordinary (1) before back row (2), a unit with both counting as
 * either, the same rank in any order; and what is left once every unit has lethal goes to one unit, a last one.
 * `first` names the unit to bring to lethal; `last` says the excess is spread or on a unit that is not a last one.
 * Units that cannot be dealt damage are left out. Null exactly when the server takes the plan's order.
 */
export type DamageProblem = { first: string } | "last" | null;

/** What the server calls lethal for a unit that takes none of this damage (反击风暴): the largest number it has. No plan gets there. */
export const NEVER_LETHAL = 2 ** 31 - 1;

export function damageProblem(
  targets: string[],
  onTarget: (t: string) => number,
  lethal: Record<string, number>,
  ranks: (t: string) => number[],
  immune: Set<string>,
): DamageProblem {
  const live = targets.filter((t) => !immune.has(t));
  const need = (t: string) => (lethal[t] ?? 0) - onTarget(t);
  const hit = live.filter((t) => onTarget(t) > 0);
  const comesAfter = (t: string, u: string) => Math.min(...ranks(t)) > Math.max(...ranks(u));
  const short = live.filter((t) => need(t) > 0);
  // Not yet lethal, and one that must come after it is hit already.
  const passed = short.find((u) => hit.some((t) => comesAfter(t, u)));
  if (passed) return { first: passed };
  // Two hit and neither lethal: the first had to be finished before the second got any. One that may go first or last
  // fits neither with an ordinary one hit before it and another still short.
  const begun = short.filter((t) => onTarget(t) > 0).sort((a, b) => onTarget(b) - onTarget(a));
  const fits = (rank: number) => hit.every((t) => t === begun[0] || Math.min(...ranks(t)) <= rank) && short.every((u) => u === begun[0] || Math.max(...ranks(u)) >= rank);
  if (begun.length > 1 || (begun.length && !ranks(begun[0]).some(fits))) return { first: begun[0] };
  const over = live.filter((t) => need(t) < 0);
  if (over.length && short.length) return { first: begun[0] ?? short[0] };
  if (over.length > 1 || (over.length && live.some((t) => comesAfter(t, over[0])))) return "last";
  return null;
}
