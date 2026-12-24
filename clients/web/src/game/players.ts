import { wayOut } from "./ruleChoice";
import type { Choice, Snapshot } from "./types";

/**
 * Options that are the players themselves (魅惑之灵: one of them discards a card). The server words them by seat or
 * account ("自己（P1）", "P2"), so here they read 对手 and 自己, the opponent first and giving up last. Any other options
 * stay as they are: among spell names to declare, one may happen to be a player's account.
 */
export function namePlayers(choices: Choice[], { snapshot, handle }: { snapshot: Pick<Snapshot, "players"> | null; handle: string }): Choice[] {
  const players = snapshot?.players ?? {};
  const isPlayer = (c: Choice) => Boolean(players[c.id]);
  if (!choices.some(isPlayer) || !choices.every((c) => isPlayer(c) || wayOut(c.id))) return choices;
  return [
    ...choices.filter((c) => isPlayer(c) && c.id !== handle).map((c) => ({ ...c, label: "对手" })),
    ...choices.filter((c) => isPlayer(c) && c.id === handle).map((c) => ({ ...c, label: "自己" })),
    ...choices.filter((c) => !isPlayer(c)),
  ];
}
