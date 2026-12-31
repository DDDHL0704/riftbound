import type { Snapshot } from "../../game/types";
import type { Scene } from "./kit";
import type { Moments } from "./plan";

/**
 * One kind of effects. Which events it is about it reads in a plan.ts of its own, how that looks lies with it as well;
 * plan.ts, looks.ts and GpuFx.tsx only list it.
 */
export interface Kind {
  /** The layer is there: what takes time is made ready now, and not in the middle of a match. */
  ready?(): void;
  /**
   * The board is about to change; called every time, whether or not `plans` have something for this kind. What is needed of
   * the old board is taken here. What it gives back runs once the new one is there and starts the effects; without a layer
   * it never runs.
   */
  before(plans: Moments[], was: Snapshot, now: Snapshot, scene: Scene | null): (scene: Scene) => void;
  /**
   * All that plays is about to end. What is settled already and still to be told is told now, unless that is `past`: the
   * game went back, was left or lost its connection, or nobody saw the page.
   */
  finish?(past: boolean): void;
  /** The player uses the table. */
  used?(): void;
  /** The player is to choose among the cards on the table. */
  asked?(): void;
}
