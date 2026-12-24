import type { Choice, Snapshot } from "./types";

/**
 * Options that are the players themselves (魅惑之灵: one of them discards a card). The server words them by seat or
 * account ("自己（P1）", "P2"), so here they read 对手 and 自己, the opponent first. Any other options stay as they are.
 */
export function namePlayers(choices: Choice[], { snapshot, handle }: { snapshot: Pick<Snapshot, "players"> | null; handle: string }): Choice[] {
  const players = snapshot?.players ?? {};
  if (!choices.some((c) => players[c.id])) return choices;
  return [...choices.filter((c) => c.id !== handle), ...choices.filter((c) => c.id === handle)].map((c) =>
    players[c.id] ? { ...c, label: c.id === handle ? "自己" : "对手" } : c,
  );
}
