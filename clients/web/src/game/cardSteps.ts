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

function sameIds(a: Choice[], b: Choice[]) {
  return a.length === b.length && a.every((c, i) => c.id === b[i].id);
}
