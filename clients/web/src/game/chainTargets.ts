import type { StackItem } from "./types";

/** One object a chain entry targets; `valid` turns false once the server says the choice no longer counts. */
export type ChainTarget = { id: string; valid: boolean };

type Choices = { targetObjectIds?: unknown; targetValidity?: unknown };

/**
 * Every object a chain entry targets, in the order first chosen and each once: its own targets, then those of
 * its modes and repeats (AUD-054). The server marks each choice true (still counts), false (gone: the unit went
 * back to hand or left play) or null (this player cannot see it); only false is taken as gone. An object chosen
 * more than once stays valid while any of its choices does.
 */
export function chainTargets(item: StackItem): ChainTarget[] {
  const own: Choices = { targetObjectIds: item.targetObjectIds, targetValidity: item.targetValidity };
  const rows = [own, ...((item.modeExecutions as Choices[] | undefined) ?? []), ...((item.repeatExecutions as Choices[] | undefined) ?? [])];
  const valid = new Map<string, boolean>();
  for (const row of rows) {
    const ids = Array.isArray(row.targetObjectIds) ? row.targetObjectIds : [];
    const marks = Array.isArray(row.targetValidity) ? row.targetValidity : [];
    ids.forEach((id, i) => {
      if (typeof id !== "string" || !id || id === "HIDDEN") return;
      valid.set(id, Boolean(valid.get(id)) || marks[i] !== false);
    });
  }
  return [...valid].map(([id, ok]) => ({ id, valid: ok }));
}
