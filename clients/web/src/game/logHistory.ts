/** An event batch read back from the server: its step, and the one the game stood on before it. */
type Batch = { eventPosition?: { step: number; previousStep: number } | null };

/**
 * The batches on the path the game now stands on, oldest first: walked from the newest one back through each one's
 * previous step, so a branch a rewind left stays out.
 */
export function pathOf<B extends Batch>(batches: B[]): B[] {
  const byStep = new Map(batches.map((b) => [b.eventPosition!.step, b]));
  let head = 0;
  for (const step of byStep.keys()) head = Math.max(head, step);
  const path: B[] = [];
  for (let b = byStep.get(head); b; b = byStep.get(b.eventPosition!.previousStep)) path.push(b);
  return path.reverse();
}

/**
 * The log with the steps of a game it does not have yet, each before the first line of a later step. Both run from old
 * to new, so one walk through the log places them all.
 */
export function fillIn<E extends { game: number; step?: number }>(log: E[], game: number, steps: { step: number; lines: () => E[] }[]): E[] {
  const have = new Set(log.filter((e) => e.game === game).map((e) => e.step));
  const missing = steps.filter((s) => !have.has(s.step));
  const filled: E[] = [];
  let next = 0;
  for (const e of log) {
    if (e.game === game && e.step !== undefined) while (next < missing.length && missing[next].step < e.step) filled.push(...missing[next++].lines());
    filled.push(e);
  }
  for (; next < missing.length; next++) filled.push(...missing[next].lines());
  return filled;
}
