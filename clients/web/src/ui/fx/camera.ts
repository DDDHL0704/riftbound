import type { Effect, Layer } from "./layer";

/** What moves: both sides' cards and the battlefields. The hand, the buttons, the numbers and every box stay still. */
const TABLE = ".board > .side, .board > .fields > .field, .board > .board__rift";
/** However much hits it at once, it shakes by no more than so many pixels: the table is played on meanwhile. */
const MOST = 9;

let moving: Camera | null = null;
/** Where something shows on the screen once the camera is back: what is put beside it stays there longer than that. */
export function atRest(el: Element) {
  const at = el.getBoundingClientRect();
  return moving && el.closest(TABLE) ? moving.rest(at) : at;
}

/** Moves the table a little closer and shakes it, and the light and the cards of the effects with it. */
export class Camera implements Effect {
  private parts: HTMLElement[] = [];
  private jolts: { at: number; by: number }[] = [];
  private playing = false;

  constructor(
    private layer: Layer,
    private cards: HTMLElement,
  ) {}

  /** `zoom` 1 is where the table lies. It closes in on the point it was given first, until it is back. */
  look(x: number, y: number, zoom: number) {
    if (zoom !== 1) this.begin(x, y);
    this.layer.view.zoom = zoom;
  }

  /** Shakes by so many pixels, and calms down. */
  jolt(x: number, y: number, by: number) {
    this.begin(x, y);
    this.jolts.push({ at: this.layer.now, by });
  }

  /** Where a point that shows at `x`, `y` lies on the table at rest: places are measured while the camera moves, too, and on a page that has been scrolled. */
  still<P extends { x: number; y: number; w?: number }>(p: P): P {
    const { x, y, zoom, dx, dy } = this.layer.view;
    return { ...p, x: x + (p.x - dx - x) / zoom, y: y + (p.y - this.layer.scrolled - dy - y) / zoom, ...(p.w === undefined ? {} : { w: p.w / zoom }) };
  }

  rest({ x, y, width, height }: DOMRect) {
    const { zoom } = this.layer.view;
    const at = this.still({ x, y });
    return new DOMRect(at.x, at.y + this.layer.scrolled, width / zoom, height / zoom);
  }

  private begin(x: number, y: number) {
    if (this.playing) return;
    this.playing = true;
    moving = this;
    Object.assign(this.layer.view, { x, y });
    this.parts = [...document.querySelectorAll<HTMLElement>(TABLE), this.cards];
    for (const part of this.parts) {
      const at = part.getBoundingClientRect();
      part.style.transformOrigin = `${x - at.left}px ${y + this.layer.scrolled - at.top}px`;
      part.style.willChange = "scale, translate";
    }
    this.layer.play(this, { first: true });
  }

  frame(now: number) {
    const { view } = this.layer;
    this.jolts = this.jolts.filter((j) => now - j.at < 0.6);
    view.dx = view.dy = 0;
    for (const { at, by } of this.jolts) {
      const t = now - at;
      const left = by * Math.exp(-7.5 * t);
      view.dx += left * Math.sin(t * 92 + 0.6);
      view.dy += left * Math.cos(t * 78);
    }
    const over = Math.max(1, Math.hypot(view.dx, view.dy) / MOST);
    view.dx /= over;
    view.dy /= over;
    for (const part of this.parts) {
      part.style.scale = String(view.zoom);
      part.style.translate = `${view.dx.toFixed(2)}px ${view.dy.toFixed(2)}px`;
    }
    return this.jolts.length > 0 || view.zoom !== 1;
  }

  end() {
    for (const part of this.parts) for (const name of ["scale", "translate", "transform-origin", "will-change"]) part.style.removeProperty(name);
    this.layer.view = { x: 0, y: 0, zoom: 1, dx: 0, dy: 0 };
    this.parts = [];
    this.jolts = [];
    this.playing = false;
    moving = null;
  }
}
