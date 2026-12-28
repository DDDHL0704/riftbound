import { battleFx, motionSpeed } from "../../game/motion";
import type { EventBatch } from "../../net/client";
import { planMoments, type Moments } from "./plan";

/*
 * Whether effects go to the graphics card (GpuFx.tsx) or stay as they are without it, and what passes between that layer
 * and those who draw the rest (Stage.tsx, Overlay.tsx). The two never show the same moment.
 */

let ready = false;
/** The layer is there, or is not: not made yet, no WebGL2, or this device cannot keep up with it. */
export const setGpuReady = (next: boolean) => void (ready = next);

const STILL = "(prefers-reduced-motion: reduce)";
/** The player wants to see them. */
export const gpuWanted = () => battleFx() === "rich" && motionSpeed() !== "off" && !matchMedia(STILL).matches;
export const gpuFx = () => ready && !document.hidden && gpuWanted();

const claimed = new WeakMap<EventBatch, Moments>();
/** What the layer shows of a batch. Settled once, by whoever asks first as it comes in: the layer may come or go before the board does. */
export function claim(batch: EventBatch, meId: string): Moments {
  let moments = claimed.get(batch);
  if (!moments) claimed.set(batch, (moments = planMoments(gpuFx() ? batch.events : [], meId)));
  return moments;
}

/** What fire did to a unit, and where on the screen that is told, if it could be seen there. `burnt`: the layer shows it go. */
export type Blow = { at: { x: number; y: number } | null; target: string; damage: number; killed: boolean; burnt: boolean };
let show: ((blow: Blow) => void) | null = null;
/** Numbers and sounds come from here (EventFx), but only the layer knows when the fire gets there: it says so once for each. */
export const onBlow = (next: typeof show) => void (show = next);
export const blow = (b: Blow) => show?.(b);
