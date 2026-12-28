import { battleFx, motionSpeed } from "../../game/motion";

/*
 * Whether effects go to the graphics card (GpuFx.tsx) or stay as they are without it. The two never show the same
 * moment: whoever draws one asks here first.
 */

let ready = false;
/** The layer is there, or is not: not made yet, no WebGL2, or this device cannot keep up with it. */
export const setGpuReady = (next: boolean) => void (ready = next);

/** The player wants to see them. */
export const gpuWanted = () => battleFx() === "rich" && motionSpeed() !== "off" && !matchMedia("(prefers-reduced-motion: reduce)").matches;
export const gpuFx = () => ready && !document.hidden && gpuWanted();
