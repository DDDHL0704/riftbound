import { clamp, inOut, mix, radians, ramp, rand, RATIO, times, type Box } from "../kit";
import type { Effect, Layer, Rgb } from "../layer";

/** Gear comes with every other turn: all of it is over in less than half a second, and the table stays still. */
const lit = (color: Rgb, by: number) => color.map((c) => c * by);

/** Sparks from somewhere on a line of so many pixels around a point. */
function sparks(layer: Layer, { x, y, w }: Box, wide: number, colors: readonly Rgb[], many: number) {
  const k = w / 100;
  times(many, (i) => {
    const a = rand(0, Math.PI * 2);
    const speed = rand(60, 330) * k;
    layer.speck({ kind: i % 4 ? "spark" : "glint", x: x + rand(-0.5, 0.5) * wide, y, vx: Math.cos(a) * speed, vy: Math.sin(a) * speed, drag: 5, fall: 160 * k, life: rand(0.18, 0.36), size: (i % 4 ? rand(0.8, 1.4) : rand(4, 7)) * Math.max(k, 0.7), grown: 0.5, tint: colors[i % colors.length] });
  });
}

const GLINT = 0.34;

/** Gear comes into play: light glints across it once, as on metal. */
export class Glint implements Effect {
  private struck = false;

  constructor(
    private begun: number,
    /** Where the gear is now; null once it is gone. */
    private slot: () => Box | null,
    private colors: readonly [Rgb, Rgb],
  ) {}

  frame(now: number, layer: Layer) {
    const t = now - this.begun;
    const at = this.slot();
    if (!at || t >= GLINT) return false;
    const { x, y, w, turn } = at;
    const [one, two] = this.colors;
    if (!this.struck) {
      this.struck = true;
      sparks(layer, at, w, this.colors, 14);
    }
    const left = 1 - t / GLINT;
    layer.draw("light", x, y, [w * 1.5, w * 1.5], { uColor: lit(two, 0.5 * left * left), uReach: w * 1.5 });
    layer.draw("shine", x, y, [w / 2 + 40, (w * RATIO) / 2 + 40], { uColor: one, uCard: [w / 2, (w * RATIO) / 2], uRound: w * 0.05, uRim: ramp(t, 0, 0.04) * left ** 1.5, uGleam: clamp(t / 0.28), uFlash: 0.16 * Math.exp(-t * 16) }, radians(turn));
    return true;
  }
}

/** The light gets to the unit a little ahead of the gear, whose tag shows at 0.35 seconds (stage.css, flight-land). */
const GOES = 0.24;
const GLOWS = 0.18;
/** So far behind its head the light still shows. */
const TRAILS = 0.1;

/** Gear is put on a unit: light runs there with it, and the unit's rim lights up. */
export class Clasp implements Effect {
  private begun: number;
  private there = false;

  constructor(
    now: number,
    /** Where the gear was; null where that was not to be seen, and then only the unit lights up. */
    private from: Box | null,
    /** Where it is worn, and the unit that wears it; null once they are gone. */
    private tag: () => Box | null,
    private unit: () => Box | null,
    private colors: readonly [Rgb, Rgb],
    /** Seconds until the gear itself leaves: several cards that fly at once go one by one. Known only as the first frame comes. */
    private wait: () => number,
  ) {
    this.begun = now;
  }

  frame(now: number, layer: Layer) {
    const unit = this.unit();
    const to = this.tag();
    if (!unit || !to) return false;
    const [one, two] = this.colors;
    const k = unit.w / 100;
    const t = now - this.begun - this.wait();
    if (t < 0) return true;
    const lands = this.from ? GOES : 0;
    if (this.from && t < GOES + TRAILS) this.run(layer, this.from, to, t, k);
    const since = t - lands;
    if (since < 0) return true;
    if (!this.there) {
      this.there = true;
      sparks(layer, { ...to, w: unit.w }, unit.w * 0.9, this.colors, 16);
    }
    const on = ramp(since, -0.02, 0.03) * (1 - ramp(since, 0.04, GLOWS));
    const card: [number, number] = [unit.w / 2, (unit.w * RATIO) / 2];
    layer.draw("light", unit.x, unit.y, [unit.w * 1.6, unit.w * 1.6], { uColor: lit(two, 0.05 * on), uReach: unit.w * 1.6 });
    layer.draw("shine", unit.x, unit.y, [card[0] + 50, card[1] + 50], { uColor: one, uCard: card, uRound: unit.w * 0.05, uRim: 0.85 * on, uGleam: 0, uFlash: 0 }, radians(unit.turn));
    return since < GLOWS;
  }

  /** Along the way the gear itself flies (Stage.tsx, FlyingCard). */
  private run(layer: Layer, from: Box, to: Box, t: number, k: number) {
    const lift = Math.min(40, Math.hypot(to.x - from.x, to.y - from.y) * 0.12) * (from.y + to.y > window.innerHeight ? -1 : 1);
    const bend = { x: mix(from.x, to.x, 0.5), y: mix(from.y, to.y, 0.5) + lift * 2 };
    const wide = 19 * k;
    // Wide enough that its glow has died away at the edge.
    const pad = wide * 9;
    const [x0, x1] = [Math.min(from.x, to.x) - pad, Math.max(from.x, to.x) + pad];
    const [y0, y1] = [Math.min(from.y, to.y, bend.y) - pad, Math.max(from.y, to.y, bend.y) + pad];
    const [x, y] = [(x0 + x1) / 2, (y0 + y1) / 2];
    const own = (p: { x: number; y: number }) => [p.x - x, p.y - y];
    const head = inOut(t / GOES);
    const tail = inOut((t - TRAILS) / GOES);
    layer.draw("streak", x, y, [(x1 - x0) / 2, (y1 - y0) / 2], { uColor: lit(this.colors[0], 0.7 * (1 - ramp(t, GOES * 0.7, GOES + TRAILS))), uA: own(from), uB: own(bend), uC: own(to), uHead: head, uTail: tail, uWide: wide, uSeed: 0.4 });
    if (head >= 1) return;
    const on = (of: "x" | "y") => mix(mix(from[of], bend[of], head), mix(bend[of], to[of], head), head);
    times(2, () => layer.speck({ kind: "ember", x: on("x") + rand(-6, 6) * k, y: on("y") + rand(-6, 6) * k, vx: rand(-40, 40) * k, vy: rand(-40, 40) * k, drag: 2.4, life: rand(0.18, 0.34), size: rand(3, 5.5) * k, grown: 0.8, tint: this.colors[1] }));
  }
}
