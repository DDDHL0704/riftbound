import type { GameObject } from "./types";

/** What is attached to each object, by its id, in the order the board lists it: read once for a board, not once for each card on it. */
export function gearByHost(objects: Record<string, GameObject>): Map<string, GameObject[]> {
  const worn = new Map<string, GameObject[]>();
  for (const o of Object.values(objects)) {
    if (!o.attachedToObjectId) continue;
    const gear = worn.get(o.attachedToObjectId);
    if (gear) gear.push(o);
    else worn.set(o.attachedToObjectId, [o]);
  }
  return worn;
}
