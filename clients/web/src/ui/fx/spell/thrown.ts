import { clamp, mix, out, RATIO, type Box, type Scene } from "../kit";
import type { Effect, Layer } from "../layer";

const GATHER = 0.42;
/** So long it waits for the spell to resolve before it goes out; the one that flies then comes from the chain. */
const PATIENCE = 1.5;
/** How long it takes to go out. */
const OUT = 0.3;

/** That of an ability is so much smaller, and so much quicker, but never too quick to be seen. */
const SLIGHT = 0.6;
export const slightFlight = (flight: number) => Math.max(flight * 0.55, 0.12);

type Point = { x: number; y: number };
/** One frame of it: `t` seconds old, `f` from 0 to 1 on its way. */
export type Flying = {
  now: number;
  t: number;
  f: number;
  at: Point;
  /** Where it was a frame ago, and how far that is. */
  last: Point;
  step: number;
  /** From 0 to 1 as it gathers, and back as it goes out. */
  grown: number;
  weak: number;
};

/**
 * What gathers over the card a spell was cast from, waits for that to resolve and flies at its target. `slight`: that of an
 * ability, which does not gather and comes straight out of its card.
 */
export abstract class Thrown implements Effect {
  protected seed = Math.random();
  /** Its size. */
  protected r: number;
  protected to: Box | null = null;
  readonly home: Point;
  private begun: number;
  private loosed = Infinity;
  private target: (() => Box) | null = null;
  private last: Point | null = null;
  private hit = (_at: Box, _dx: number, _dy: number) => {};
  /** From when on it goes out. */
  private left: number;

  constructor(
    protected scene: Scene,
    from: Box,
    private flight: number,
    protected slight = false,
  ) {
    this.begun = scene.layer.now;
    this.left = this.begun + PATIENCE;
    this.r = Math.max(from.w, 84) * 0.3;
    if (slight) {
      this.begun -= GATHER;
      this.r *= SLIGHT;
      this.flight = slightFlight(flight);
      this.home = { x: from.x, y: from.y };
      return;
    }
    // Over the card, towards the table.
    const up = from.y > window.innerHeight / 2 ? -1 : 1;
    this.home = { x: from.x, y: from.y + up * (from.w * RATIO * 0.5 + this.r * 1.7) };
  }

  /** It can still be thrown. */
  waits() {
    return !this.target && this.scene.layer.now <= this.left;
  }

  /** Lets it fly to where its target is, `wait` seconds from now; `hit` is told where that was and which way it came in. */
  loose(target: () => Box, hit: (at: Box, dx: number, dy: number) => void, wait = 0) {
    this.target = target;
    this.to = target();
    this.hit = hit;
    this.loosed = this.scene.layer.now + wait;
    this.left = Infinity;
    return this;
  }

  /** It hits nothing: the spell was countered, or its target has gone elsewhere, be it while it is in the air. One that has not been seen yet never is. */
  leave() {
    this.left = this.last ? Math.min(this.left, this.scene.layer.now) : -Infinity;
  }

  /** Its way: up out of the hand and round in a bow. `k` from 0 to 1. */
  protected way(k: number): Point {
    const { home, to } = this;
    const bend = { x: mix(home.x, to!.x, 0.32) + (home.y - to!.y) * 0.16, y: mix(home.y, to!.y, 0.62) };
    const [a, b, c] = [(1 - k) ** 2, 2 * k * (1 - k), k * k];
    return { x: a * home.x + b * bend.x + c * to!.x, y: a * home.y + b * bend.y + c * to!.y };
  }

  frame(now: number, layer: Layer) {
    const t = now - this.begun;
    const f = (now - this.loosed) / this.flight;
    const grown = Math.max(out(t / GATHER), f > 0 ? clamp(f * 4) : 0);
    const weak = 1 - clamp((now - this.left) / OUT);
    if (weak <= 0) return false;
    if (this.target && weak === 1) this.to = this.target();
    if (f >= 1) {
      if (weak < 1) return false;
      const to = this.to!;
      const before = this.way(0.92);
      const d = Math.hypot(to.x - before.x, to.y - before.y) || 1;
      this.hit(to, (to.x - before.x) / d, (to.y - before.y) / d);
      return false;
    }
    // It draws back a touch, then goes faster and faster.
    const at = f > 0 ? this.way(f ** 1.75) : { x: this.home.x, y: this.home.y + Math.sin(t * 6) * 3 };
    const last = this.last ?? at;
    this.last = at;
    this.show(layer, { now, t, f, at, last, step: Math.hypot(at.x - last.x, at.y - last.y), grown, weak });
    return true;
  }

  protected abstract show(layer: Layer, flying: Flying): void;
  end() {}
}
/** While it still gathers. */
export const gathers = ({ t, f }: Flying) => f <= 0 && t < GATHER;
