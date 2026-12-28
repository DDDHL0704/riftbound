import { battleFx, motionSpeed } from "../../game/motion";
import type { EventBatch } from "../../net/client";
import { planMoments, type Moments } from "./plan";
import type { Color } from "./spell/plan";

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

/** What a spell did to a unit. `at`: where on the screen that is told, if it could be seen there. `unit`: it stands there still. `burnt`: the layer shows it go. */
export type Blow = { at: { x: number; y: number } | null; unit: string | null; damage: number; killed: boolean; color: Color; burnt: boolean };
/** Numbers and sounds come from EventFx, but only the layer knows when the spell gets there: it says so, once for each. `wipe`: what is up already is past, too. */
type Teller = { tell: (blow: Blow) => void; wipe: () => void };
let teller: Teller | null = null;
export const setTeller = (next: Teller | null) => void (teller = next);
export const tellBlow = (blow: Blow) => teller?.tell(blow);
export const wipeBlows = () => teller?.wipe();
