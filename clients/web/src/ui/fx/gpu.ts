import { motionSpeed } from "../../game/motion";

/*
 * Whether effects go to the graphics card (GpuFx.tsx) or stay as they are without it. The two never show the same
 * moment: whoever draws one asks here first.
 */

let on = true;
let ready = false;
/** The preview's switch between the two (dev/fx.tsx). */
export const setGpuFx = (next: boolean) => void (on = next);
/** The layer is there, or is not: no WebGL2, or the graphics card gave up. */
export const setGpuReady = (next: boolean) => void (ready = next);

export const gpuFx = () => on && ready && !document.hidden && motionSpeed() !== "off" && !matchMedia("(prefers-reduced-motion: reduce)").matches;
