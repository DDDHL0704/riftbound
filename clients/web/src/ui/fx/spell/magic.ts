import type { Box, Scene } from "../kit";
import type { Effect } from "../layer";
import type { Remains } from "../remains";
import type { Deed } from "./plan";
import type { Thrown } from "./thrown";

type Point = { x: number; y: number };
/**
 * Where a spell gets to a unit: `from` where it came from, `dx`, `dy` its way there, and what it does. `gone`: the card is
 * not on the board any more. `share`: 1 for one unit alone, less for each of several that are hit together. `size`: 1 for
 * a spell, less for an ability (fx/skill).
 */
export type Struck = { at: Box; from: Point; dx: number; dy: number; deed: Deed; gone: boolean; share: number; size: number };
/** A card that is gone from the board, for as long as it is seen to go. It is told the way of the blow that ends it. */
export type Dying = Effect & { hit(dx: number, dy: number): void };
/** `from` is where the spell comes from, `wait` how long until it is there, Infinity where only the blow tells; `over` is called once the place is free. */
export type End = { from: Point; wait: number; over: () => void };

/** What the spells of one color look like. */
export type Magic = {
  /** Seconds from the caster to the unit. */
  flight: number;
  /** How hard a blow of it shakes the table. */
  jolt: number;
  /** Gathers over the card that is cast, waits for the spell to resolve and goes to its target. `slight`: see Thrown. */
  gather(scene: Scene, from: Box, slight?: boolean): Thrown;
  /** The card itself goes as it is cast. */
  spend(scene: Scene, card: Remains): Effect;
  /** What is seen at the unit. */
  strike: Record<Deed, (scene: Scene, struck: Struck) => Effect>;
  slay(scene: Scene, card: Remains, end: End): Dying;
};
