import type { GameEvent } from "../../../game/types";
import { text } from "../events";

export type BattleMoments = {
  /** Units that fall in battle. */
  fallen: string[];
  /** What is told of them. Numbers and sounds come at once as ever (Overlay.tsx), but the card that breaks takes the place of the bursts. */
  broken: Set<GameEvent>;
};

const inBattle = ({ payload }: GameEvent) => (payload?.destructionAttribution as { instanceId?: string } | undefined)?.instanceId === "COMBAT";

export function planBattle(events: GameEvent[]): BattleMoments {
  const target = (e: GameEvent) => text(e.payload?.targetObjectId);
  const fallen = events.filter((e) => e.kind === "UNIT_DESTROYED" && inBattle(e)).map(target);
  return { fallen, broken: new Set(events.filter((e) => ["UNIT_DESTROYED", "DAMAGE_APPLIED"].includes(e.kind) && fallen.includes(target(e)))) };
}
