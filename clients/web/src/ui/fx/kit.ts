import type { Camera } from "./camera";
import type { Layer, Rgb } from "./layer";

/*
 * What the effects are made with. Each runs on the layer's clock, page elements and light alike, so a card and the light
 * on it move in the same frame.
 */

/** A card's place on the page: its middle, how wide it is drawn and how far it is turned, in degrees. */
export type Box = { x: number; y: number; w: number; turn: number };
/** `cards` holds the page elements that belong to effects; it lies below the light. */
export type Scene = { layer: Layer; camera: Camera; cards: HTMLElement };

/** How much higher than wide a card is. */
export const RATIO = 1.398;
export const EMBER: Rgb = [1.5, 0.52, 0.12];
export const HOT: Rgb = [1.7, 0.95, 0.35];

export const clamp = (n: number) => Math.max(0, Math.min(1, n));
export const mix = (a: number, b: number, k: number) => a + (b - a) * k;
export const out = (t: number) => 1 - (1 - clamp(t)) ** 3;
export const inOut = (t: number) => ((t = clamp(t)), t * t * (3 - 2 * t));
/** Up from 0 to 1 between `a` and `b`. */
export const ramp = (t: number, a: number, b: number) => inOut((t - a) / (b - a));
/** From 0 to 1, as one jumps at something: it draws back a touch first. */
export const leap = (t: number) => t * t * (2.4 * t - 1.4);
export const rand = (a: number, b: number) => a + Math.random() * (b - a);
export const times = (n: number, make: (i: number) => void) => {
  for (let i = 0; i < n; i++) make(i);
};
export const radians = (degrees: number) => (degrees * Math.PI) / 180;

/** Puts a page element where the effect has its card. */
export function place(el: HTMLElement, { x, y, turn }: Box, scale = 1) {
  el.style.transform = `translate(${x}px, ${y}px) translate(-50%, -50%) rotate(${turn}deg) scale(${scale})`;
}

/** Draws a card's picture over all of a canvas, as object-fit: cover does. */
export function drawCard(c: CanvasRenderingContext2D, image: HTMLImageElement, width: number, height: number, round: number) {
  c.save();
  c.beginPath();
  c.roundRect(0, 0, width, height, round);
  c.clip();
  const { naturalWidth: iw, naturalHeight: ih } = image;
  if (iw) {
    const k = Math.max(width / iw, height / ih);
    c.drawImage(image, (width - iw * k) / 2, (height - ih * k) / 2, iw * k, ih * k);
  }
  c.restore();
}
