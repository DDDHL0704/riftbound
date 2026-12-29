import type { Choice, GameObject, SelectionStep } from "./types";

/**
 * What the next step of a card choice offers once `picked` are taken, or null where every step offers the same cards, to
 * be picked in any order. Steps that each offer their own are answered in order (祸心陌客: a battlefield, then an enemy
 * unit there, sent as [battlefield, unit]), and one after a battlefield offers only the cards at it ("该处的敌方单位").
 */
export function nextStep(steps: SelectionStep[], picked: string[], objects: Record<string, GameObject>): Choice[] | null {
  if (steps.every((s) => sameIds(s.choices, steps[0].choices))) return null;
  const offer = steps[picked.length]?.choices ?? [];
  const last = picked[picked.length - 1];
  const field = objects[last]?.location?.zoneKind === "battlefield-site" ? last : undefined;
  return field ? offer.filter((c) => objects[c.id]?.location?.battlefieldObjectId === field) : offer;
}

/** Whether a card goes with those picked: of each group the server names, one is taken at most (远古巨龙: a unit at each place). */
export const goesWith = (id: string, picked: string[], groups: string[][] = []) => !groups.some((g) => g.includes(id) && picked.some((p) => p !== id && g.includes(p)));

/** The cards picked in any order, with one more or that one put back. Where a single one is asked for, another takes its place. */
export function toggledCard(picked: string[], id: string, max: number, groups?: string[][]): string[] {
  if (picked.includes(id)) return picked.filter((x) => x !== id);
  if (max === 1) return [id];
  return picked.length < max && goesWith(id, picked, groups) ? [...picked, id] : picked;
}

/** The cards that wait until one of those picked is put back. None where a single one is asked for, as another takes its place. */
export const closedTo = (ids: string[], picked: string[], max: number, groups?: string[][]) => new Set(max === 1 ? [] : ids.filter((id) => !goesWith(id, picked, groups)));

function sameIds(a: Choice[], b: Choice[]) {
  return a.length === b.length && a.every((c, i) => c.id === b[i].id);
}
