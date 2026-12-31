import { battleFx, motionSpeed } from "../../game/motion";
import type { GameEvent } from "../../game/types";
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
export const wipeBlows = () => {
  teller?.wipe();
  for (const wipe of wipers) wipe();
};
const wipers = new Set<() => void>();
/** As with the numbers, so with what else is up already when the game went back, was left or lost its connection. */
export const onWipe = (wipe: () => void) => (wipers.add(wipe), () => void wipers.delete(wipe));

/**
 * Events with a stamp, a number or a sound that the layer gets to only later (`told` in its plan): Stage and EventFx, who
 * show those, hear of each once, when the light is there. Without `lit` there is none, and they show their own. `from`:
 * where on the screen a point came from.
 */
type Hear = (event: GameEvent, lit: boolean, from: { x: number; y: number } | null) => void;
const hearers = new Set<Hear>();
export const onTold = (hear: Hear) => (hearers.add(hear), () => void hearers.delete(hear));
export const tellEvent: Hear = (event, lit, from) => hearers.forEach((hear) => hear(event, lit, from));

/** Its sound alone: before it is told, or instead of that where nobody sees the page. */
type Sound = (event: GameEvent) => void;
const sounds = new Set<Sound>();
const sounded = new WeakSet<GameEvent>();
export const onSound = (sound: Sound) => (sounds.add(sound), () => void sounds.delete(sound));
export const soundEvent: Sound = (event) => {
  if (sounded.has(event)) return;
  sounded.add(event);
  for (const sound of sounds) sound(event);
};
export const wasHeard = (event: GameEvent) => sounded.has(event);
