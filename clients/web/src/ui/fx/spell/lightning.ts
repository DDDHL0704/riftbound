import { clamp, mix, rand, times, type Box, type Scene } from "../kit";
import type { Effect, Layer, Rgb } from "../layer";
import { HEAD } from "../shaders";
import { Shatter } from "../shatter";
import { Press, dimmed, extent, flare, gentle } from "./landing";
import type { Magic, Struck } from "./magic";
import { gathers, Thrown, type Flying } from "./thrown";

type Point = { x: number; y: number };
/** So many pieces a bolt has at most. */
const PIECES = 32;

/** Lightning along given ways: the first `uMain` pieces are the bolt itself, the others what forks off it. */
export const BOLT = `${HEAD}
uniform vec4 uWay[${PIECES}];
uniform vec3 uColor;
uniform float uMany, uMain, uWide, uPower;
float off(vec4 s) {
  vec2 a = vP - s.xy, b = s.zw - s.xy;
  return length(a - b * clamp(dot(a, b) / max(dot(b, b), .01), 0., 1.));
}
void main() {
  float bolt = 1e4, fork = 1e4;
  for (int i = 0; i < ${PIECES}; i++) {
    if (float(i) >= uMany) break;
    float d = off(uWay[i]);
    if (float(i) < uMain) bolt = min(bolt, d); else fork = min(fork, d);
  }
  float core = exp(-pow(bolt / uWide, 2.)) + .5 * exp(-pow(fork / (uWide * .5), 2.));
  float halo = exp(-bolt / (uWide * 3.2)) * .55 + exp(-bolt / (uWide * 13.)) * .16 + exp(-fork / (uWide * 2.)) * .3;
  o = vec4((uColor * halo + vec3(1.5, 1.9, 2.5) * core) * uPower, 0.);
}`;

/** A ball of lightning: thin veins that wander over it, and a white core. */
export const PLASMA = `${HEAD}
uniform vec3 uColor;
uniform float uSize, uPower;
float vein(float n, float w) { return exp(-pow((n - .5) / w, 2.)); }
void main() {
  vec2 q = vP / uSize;
  float d = length(q);
  // As on a ball: closer together towards the rim.
  vec2 p = q * (1. + d * d * .55);
  float veins = vein(cloud(p * .3 + vec2(uTime * .31, uSeed)), .022) + vein(cloud2(p * .24 + vec2(uSeed, -uTime * .37)), .03) * .8;
  float body = smoothstep(1.04, .8, d);
  float rim = exp(-pow((d - .9) / .09, 2.));
  float core = exp(-d * d * 11.);
  o = vec4((uColor * (body * (.16 + veins * 1.1) + rim * .5 + exp(-max(d - .9, 0.) * 3.4) * .3) + vec3(1.2, 1.6, 2.2) * core) * uPower, 0.);
}`;

const ELECTRIC: Rgb = [0.24, 0.66, 1.95];
const WHITE: Rgb = [0.9, 1.35, 2.1];
/** A new shape so many times a second: it jumps, but it does not flicker. */
const JUMPS = 15;

/** From one point to another in a jagged line. */
function jagged(a: Point, b: Point, swing: number, times_: number) {
  let way = [a, b];
  for (let s = swing, n = times_; n > 0; n--, s *= 0.5)
    way = way.flatMap((p, i) => {
      if (!i) return [p];
      const o = way[i - 1];
      const d = Math.hypot(p.x - o.x, p.y - o.y) || 1;
      const by = rand(-s, s);
      return [{ x: (o.x + p.x) / 2 - ((p.y - o.y) / d) * by, y: (o.y + p.y) / 2 + ((p.x - o.x) / d) * by }, p];
    });
  return way;
}

/** One bolt, which finds a new way again and again. */
class Bolt {
  private pieces: number[][] = [];
  private main = 0;
  private jumped = -1;

  constructor(private forks: number) {}

  /** `grown`: how much of it is there, from its start. */
  draw(layer: Layer, a: Point, b: Point, wide: number, power: number, grown = 1) {
    if (power <= 0.01) return;
    const jump = Math.floor(layer.now * JUMPS);
    const far = Math.hypot(b.x - a.x, b.y - a.y);
    if (jump !== this.jumped) {
      this.jumped = jump;
      const way = jagged(a, b, far * 0.1, 4);
      const asPieces = (points: Point[]) => points.slice(1).map((p, i) => [points[i].x, points[i].y, p.x, p.y]);
      const bolt = asPieces(way);
      this.main = bolt.length;
      const forks = Array.from({ length: this.forks }, () => {
        const at = Math.floor(rand(0.15, 0.8) * way.length);
        const turn = Math.atan2(b.y - a.y, b.x - a.x) + rand(0.35, 0.95) * (Math.random() < 0.5 ? -1 : 1);
        const long = far * rand(0.12, 0.3);
        return asPieces(jagged(way[at], { x: way[at].x + Math.cos(turn) * long, y: way[at].y + Math.sin(turn) * long }, long * 0.16, 2));
      });
      this.pieces = [...bolt, ...forks.flat()].slice(0, PIECES);
    }
    const shown = grown >= 1 ? this.pieces : this.pieces.slice(0, Math.max(1, Math.round(this.main * grown)));
    const [xs, ys] = [shown.flatMap((p) => [p[0], p[2]]), shown.flatMap((p) => [p[1], p[3]])];
    const room = wide * 26;
    const [x, y] = [(Math.min(...xs) + Math.max(...xs)) / 2, (Math.min(...ys) + Math.max(...ys)) / 2];
    layer.draw("bolt", x, y, [Math.max(...xs) - x + room, Math.max(...ys) - y + room], { uWay: shown.flatMap((p) => [p[0] - x, p[1] - y, p[2] - x, p[3] - y]), uMany: shown.length, uMain: Math.min(this.main, shown.length), uWide: wide, uPower: power, uColor: ELECTRIC });
  }
}

/** A ball of lightning that gathers, and the bolt that leaps from it. */
class Charge extends Thrown {
  private arcs = [new Bolt(0), new Bolt(0), new Bolt(0)];
  private bolt = new Bolt(3);

  constructor(scene: Scene, from: Box, slight?: boolean) {
    super(scene, from, FLIGHT, slight);
  }

  protected show(layer: Layer, flight: Flying) {
    const { t, f, grown, weak } = flight;
    const { r, home } = this;
    const power = grown * weak * (f > 0 ? 1 - f * 0.4 : 1);
    const at = f > 0 ? home : flight.at;
    flare(layer, { ...at, w: r, turn: 0 }, ELECTRIC, 0.2 * power, 12);
    layer.draw("plasma", at.x, at.y, [r * 3, r * 3], { uColor: ELECTRIC, uSize: r * grown * (1.02 + 0.05 * Math.sin(t * 31)), uPower: power, uSeed: this.seed });
    this.arcs.forEach((arc, i) => {
      // Each holds on to somewhere for a while, one after the other.
      const beat = t * 3.4 + i * 0.37 + this.seed;
      const a = Math.floor(beat) * 2.4 + i * 2.1;
      const far = r * (1.7 + 0.7 * ((Math.floor(beat) * 0.618 + i * 0.3) % 1));
      arc.draw(layer, at, { x: at.x + Math.cos(a) * far, y: at.y + Math.sin(a) * far }, r * 0.05, power * (0.35 + 0.65 * Math.sin((beat % 1) * Math.PI)));
    });
    if (f <= 0)
      times(gathers(flight) ? 4 : 1, () => {
        const a = rand(0, Math.PI * 2);
        const far = rand(2, 4.6) * r;
        const life = rand(0.18, 0.32);
        layer.speck({ kind: "spark", x: at.x + Math.cos(a) * far, y: at.y + Math.sin(a) * far, vx: (-Math.cos(a) * far) / life, vy: (-Math.sin(a) * far) / life, drag: 0.6, life, size: rand(0.8, 1.5), grown: 0.6, tint: WHITE });
      });
    else if (this.to) this.bolt.draw(layer, home, this.to, r * 0.1, weak, 0.15 + 0.85 * f);
  }
}

/** The bolt strikes: it holds on for a moment, and what it hit crackles. */
class Discharge implements Effect {
  private begun: number;
  private seed = Math.random();
  private bolt = new Bolt(4);
  private arcs = [new Bolt(1), new Bolt(1), new Bolt(0)];
  private half: [number, number];

  constructor(
    { layer }: Scene,
    private struck: Struck,
  ) {
    this.begun = layer.now;
    const { at, share, size } = struck;
    this.half = extent(at);
    const k = (at.w * size) / 100;
    times(Math.round(90 * share), (i) => {
      const a = rand(0, Math.PI * 2);
      const speed = rand(180, 1100) * k;
      layer.speck({ kind: i % 6 ? "spark" : "ember", x: at.x, y: at.y, vx: Math.cos(a) * speed + struck.dx * 150 * k, vy: Math.sin(a) * speed + struck.dy * 150 * k, drag: rand(3, 5.4), fall: i % 6 ? 420 : 60, life: rand(0.3, 0.85), size: (i % 6 ? rand(0.9, 1.9) : rand(5, 9)) * k, grown: 0.5, tint: i % 3 ? ELECTRIC : WHITE });
    });
    times(Math.round(7 * size), () => layer.speck({ kind: "smoke", x: at.x + rand(-0.3, 0.3) * at.w, y: at.y + rand(-0.3, 0.3) * at.w, vx: rand(-30, 30) * k, vy: rand(-60, -20) * k, drag: 1.6, fall: -30, wait: rand(0.1, 0.3), life: rand(0.7, 1.2), size: 18 * k, grown: rand(46, 76) * k, tint: [0.05, 0.065, 0.1] }));
  }

  /** Somewhere on the edge of the card; `a` goes round it once from 0 to 1. */
  private rim(a: number): Point {
    const [w, h] = this.half;
    const { x, y } = this.struck.at;
    const [c, s] = [Math.cos(a * Math.PI * 2), Math.sin(a * Math.PI * 2)];
    const k = Math.min(w / Math.max(Math.abs(c), 0.001), h / Math.max(Math.abs(s), 0.001)) * 0.96;
    return { x: x + c * k, y: y + s * k };
  }

  frame(now: number, layer: Layer) {
    const t = now - this.begun;
    const { at, from, gone, share, size } = this.struck;
    const { x, y } = at;
    const w = at.w * size;
    flare(layer, at, ELECTRIC, 0.42 * share ** 1.5 * Math.exp(-t * 6.5));
    this.bolt.draw(layer, from, at, w * 0.028 * (1 - t * 1.6), 1.15 * size * (1 - clamp(t / 0.3)));
    if (t < 0.45) layer.draw("ring", x, y, [w * 2.5, w * 2.5], { uColor: ELECTRIC.map((c) => c * share), uReach: w * 2.5, uAge: t / 0.45, uStart: 0.08, uCard: [0, 0], uCardTurn: 0, uSeed: this.seed });
    layer.draw("shine", x, y, [this.half[0] + 40, this.half[1] + 40], { uColor: ELECTRIC, uCard: this.half, uRound: at.w * 0.05, uRim: size * Math.exp(-t * (gone ? 9 : 4)), uGleam: 0, uFlash: 0.8 * share * Math.exp(-t * 26) });
    this.arcs.forEach((arc, i) => {
      const beat = Math.floor(t * 7) + i;
      const a = (beat * 0.382 + this.seed) % 1;
      arc.draw(layer, this.rim(a), this.rim(a + 0.2 + 0.25 * ((beat * 0.618) % 1)), w * 0.012, 0.9 * (1 - clamp((t - 0.15 * i) / (gone ? 0.3 : 0.65))));
    });
    return t < 0.95;
  }
}

/** Arcs that hold a weakened unit, on top of what presses it down. */
class Grounded extends Press {
  private arcs = [new Bolt(0), new Bolt(0)];

  protected more(layer: Layer, t: number, age: number) {
    super.more(layer, t, age);
    const { at, half } = this;
    this.arcs.forEach((arc, i) => {
      const y = at.y + half[1] * (mix(-0.9, 0.9, clamp(age * 1.3 - i * 0.22)) as number);
      arc.draw(layer, { x: at.x - half[0] * 1.02, y }, { x: at.x + half[0] * 1.02, y }, at.w * 0.013, 0.95 * (1 - clamp((age - 0.45) / 0.5)));
    });
  }
}

const FLIGHT = 0.13;
const discharge = (scene: Scene, struck: Struck) => new Discharge(scene, struck);
export const LIGHTNING: Magic = {
  flight: FLIGHT,
  jolt: 8,
  gather: (scene, from, slight) => new Charge(scene, from, slight),
  spend: (scene, card) => new Shatter(scene, card, { wait: 0, edge: ELECTRIC, pieces: 14, speed: 0.8, fall: -240 }),
  strike: { ...gentle(ELECTRIC, "spark"), harm: discharge, banish: discharge, weaken: (scene, struck) => new Grounded(scene, struck.at, dimmed(ELECTRIC, struck), "spark") },
  slay: (scene, card, { from, wait, over }) => new Shatter(scene, card, { wait, from, edge: ELECTRIC, pieces: 20, speed: 1, over }),
};
