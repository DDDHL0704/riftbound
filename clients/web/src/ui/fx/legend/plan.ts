import type { GameEvent } from "../../../game/types";

export type LegendMoments = {
  /** What is said of legends that act. Which ones do is seen together with the chain (game/changes.ts, legendsUsed). */
  legend: GameEvent[];
};

export const planLegends = (events: GameEvent[]): LegendMoments => ({ legend: events.filter((e) => e.kind.startsWith("LEGEND_")) });
