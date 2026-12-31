import { burnMap } from "../burn";
import { Dissolve } from "../dissolve";
import { clamp, rand, times, type Box, type Scene } from "../kit";
import type { Effect, Layer, Rgb } from "../layer";
import type { Remains } from "../remains";
import { HEAD } from "../shaders";
import { Bless, dimmed, flare, gentle } from "./landing";
import type { Magic, Struck } from "./magic";
import { gathers, Thrown, type Flying } from "./thrown";

/** Wind that goes round: thin lines, each on its own way and at its own pace. `uOpen` from 0 to 1 is how far it has opened. */
export const WHIRL = `${HEAD}
uniform vec3 uColor;
uniform float uReach, uOpen, uPower, uFlat;
void main() {
  vec2 q = vec2(vP.x, vP.y * uFlat) / uReach;
  float lines = 0., cores = 0.;
  for (int i = 0; i < 9; i++) {
    vec3 h = fract(sin(vec3(float(i) * 12.99, float(i) * 78.23, float(i) * 37.72) + uSeed * 40.) * 43758.5453);
    vec2 p = q - (h.xy - .5) * .16;
    float d = length(p);
    // Back along the line from its head, once round is 1.
    float back = fract(uTime * (1. + h.y * .7) + h.z - atan(p.y, p.x) / 6.2832);
    float long_ = .3 + .4 * h.x;
    float far = (.2 + .72 * (float(i) + h.y) / 9.) * uOpen * (1. + .22 * back);
    float body = smoothstep(0., .04, back) * smoothstep(long_, long_ * .2, back);
    float w = .006 + .015 * body;
    float x = (d - far) / w;
    lines += exp(-x * x * .12) * body;
    cores += exp(-x * x * 1.6) * body;
  }
  float mist = smoothstep(uOpen, 0., length(q)) * smoothstep(.3, .75, cloud(q * .5 + uSeed + uTime * .1));
  o = vec4((uColor * (lines * .34 + mist * .14) + vec3(.8, 1.15, .85) * cores * .75) * uPower, 0.);
}`;

/** A gust from one place to another: lines that wave as they go. Along the quad, `uHead` from 0 to 1 is how far it has come. */
export const GUST = `${HEAD}
uniform vec3 uColor;
uniform vec2 uHalf_;
uniform float uHead, uPower;
void main() {
  float k = vP.x / uHalf_.x * .5 + .5;
  float lines = 0., cores = 0.;
  for (int i = 0; i < 8; i++) {
    vec3 h = fract(sin(vec3(float(i) * 12.99, float(i) * 78.23, float(i) * 37.72) + uSeed * 40.) * 43758.5453);
    float head = uHead * 1.12 - h.x * .2;
    float tail = head - .35 - .3 * h.y;
    float body = smoothstep(tail, head, k) * smoothstep(head, head - .02, k);
    // Wide in the middle of the way, together at both ends.
    float bow = sin(clamp(k, 0., 1.) * 3.1416);
    float y = ((h.z - .5) * 1.7 * bow + .16 * sin(k * (6. + h.y * 5.) - uTime * 5. + h.x * 6.28)) * uHalf_.y * .8;
    float x = (vP.y - y) / (.7 + 1.3 * body);
    lines += exp(-x * x * .06) * body;
    cores += exp(-x * x * .7) * body;
  }
  o = vec4((uColor * lines * .32 + vec3(.8, 1.15, .85) * cores * .7) * uPower, 0.);
}`;

/** A cut of the wind: a thin crescent that sweeps through. `uAge` goes from 0 to 1. */
export const CUT = `${HEAD}
uniform vec3 uColor;
uniform float uReach, uAge;
void main() {
  vec2 q = vP / uReach;
  // Part of a wide circle, its middle far below.
  float r = length(q - vec2(0., 1.5));
  float along = q.x;
  float head = mix(-1.1, 1.5, 1. - pow(1. - uAge, 2.2));
  float behind = head - along;
  float body = smoothstep(0., .05, behind) * exp(-max(behind, 0.) * 1.7);
  float taper = smoothstep(1., .2, abs(q.x));
  float x = r - 1.5;
  float edge = exp(-pow(x / (.012 * taper + .002), 2.));
  float veil = exp(min(x, 0.) / .09) * step(x, 0.) * .32 + exp(-max(x, 0.) / .02) * .2;
  float torn = .6 + .8 * cloud2(vec2(q.x * .5 + uSeed, r * 1.7));
  o = vec4((uColor * veil * torn + mix(uColor, vec3(1.4), .55) * edge * 1.5) * body * taper * (1. - smoothstep(.6, 1., uAge)), 0.);
}`;

const GREEN: Rgb = [0.36, 1.25, 0.5];
const LEAVES: readonly Rgb[] = [[0.2, 0.62, 0.2], [0.36, 0.74, 0.22], [0.12, 0.46, 0.22], [0.62, 0.72, 0.2]];
const leaf = (): Rgb => LEAVES[Math.floor(Math.random() * LEAVES.length)];

/** A whirl of leaves that gathers and is let go as a gust. */
class Gust extends Thrown {
  constructor(scene: Scene, from: Box, slight?: boolean) {
    super(scene, from, FLIGHT, slight);
  }

  protected show(layer: Layer, flight: Flying) {
    const { t, f, at, last, step, grown, weak } = flight;
    const { r, home, to } = this;
    const power = grown * weak;
    flare(layer, { ...at, w: r, turn: 0 }, GREEN, 0.1 * power, 11);
    if (f < 1) layer.draw("whirl", home.x, home.y, [r * 3, r * 3], { uColor: GREEN, uReach: r * 3, uOpen: 0.35 + 0.6 * grown, uPower: power * (1 - clamp(f * 2)), uFlat: 1, uSeed: this.seed });
    if (f > 0 && to) gust(layer, home, to, r, f ** 1.4, weak);
    if (f <= 0)
      times(gathers(flight) || Math.sin(t * 40) > 0 ? 1 : 0, () => {
        // Goes round with the wind, and in.
        const a = rand(0, Math.PI * 2);
        const far = rand(1.2, 2.8) * r;
        const speed = rand(3.4, 5) * far;
        layer.speck({ kind: "leaf", x: at.x + Math.cos(a) * far, y: at.y + Math.sin(a) * far, vx: -Math.sin(a) * speed - Math.cos(a) * far * 2.4, vy: Math.cos(a) * speed - Math.sin(a) * far * 2.4, drag: 1.6, life: rand(0.45, 0.75), size: rand(7, 11), grown: rand(5, 8), tint: leaf(), stray: 6 });
      });
    else {
      // The leaves go with it.
      const [ux, uy] = step > 0.5 ? [(at.x - last.x) / step, (at.y - last.y) / step] : [0, -1];
      times(3, () => {
        const side = rand(-1.6, 1.6) * r;
        const speed = rand(500, 1200);
        layer.speck({ kind: "leaf", x: at.x - uy * side - ux * rand(0, 2) * r, y: at.y + ux * side - uy * rand(0, 2) * r, vx: ux * speed + rand(-90, 90), vy: uy * speed + rand(-90, 90), drag: 3, fall: 40, life: rand(0.5, 1), size: rand(7, 13), grown: rand(5, 9), tint: leaf(), stray: 18 });
      });
    }
  }
}

/** `head` from 0 to 1 on its way; beyond that it runs out into what it has reached. */
function gust(layer: Layer, a: { x: number; y: number }, b: { x: number; y: number }, r: number, head: number, power: number) {
  const [dx, dy] = [b.x - a.x, b.y - a.y];
  const half: [number, number] = [Math.hypot(dx, dy) / 2, r * 2.6];
  layer.draw("gust", a.x + dx / 2, a.y + dy / 2, half, { uColor: GREEN, uHalf_: half, uHead: head, uPower: power, uSeed: 0.37 }, Math.atan2(dy, dx));
}

/** The gust cuts through what it hits, and leaves fly everywhere. */
class Gale implements Effect {
  private begun: number;
  private seed = Math.random();
  private way: number;

  constructor(
    { layer }: Scene,
    private struck: Struck,
  ) {
    this.begun = layer.now;
    const { at, dx, dy, deed, share, size } = struck;
    this.way = dx || dy ? Math.atan2(dy, dx) : -0.5;
    const k = (at.w * size) / 100;
    times(Math.round((deed === "move" ? 34 : 52) * share), (i) => {
      const a = rand(0, Math.PI * 2);
      const speed = rand(120, 620) * k;
      // Round as much as out.
      layer.speck({ kind: "leaf", x: at.x + Math.cos(a) * 14 * k, y: at.y + Math.sin(a) * 14 * k, vx: (Math.cos(a) - Math.sin(a) * 0.7) * speed + dx * 180 * k, vy: (Math.sin(a) + Math.cos(a) * 0.7) * speed + dy * 180 * k - 40 * k, drag: rand(1.8, 3), fall: 120, wait: (i % 5) * 0.02, life: rand(0.7, 1.5), size: rand(8, 15) * k, grown: rand(6, 10) * k, tint: leaf(), stray: 20 });
    });
    times(Math.round(30 * share), () => {
      const a = rand(0, Math.PI * 2);
      const speed = rand(200, 900) * k;
      layer.speck({ kind: "spark", x: at.x, y: at.y, vx: (Math.cos(a) - Math.sin(a) * 0.5) * speed, vy: (Math.sin(a) + Math.cos(a) * 0.5) * speed, drag: rand(3, 5), life: rand(0.25, 0.6), size: rand(0.8, 1.6) * k, grown: 0.4, tint: [0.6, 1.3, 0.7] });
    });
  }

  frame(now: number, layer: Layer) {
    const t = now - this.begun;
    const { at, from, deed, share, size } = this.struck;
    const { x, y } = at;
    const w = at.w * size;
    flare(layer, at, GREEN, 0.18 * share * Math.exp(-t * 5));
    if (deed !== "move" && t < 0.3) gust(layer, from, at, w * 0.3, 1 + t * 3, 1);
    if (t < 0.75) layer.draw("whirl", x, y, [w * 1.7, w * 1.7], { uColor: GREEN, uReach: w * 1.7, uOpen: clamp(0.3 + t * 3), uPower: 1.1 * (1 - clamp(t / 0.75)), uFlat: 1, uSeed: this.seed });
    if (deed === "harm")
      for (const [i, turn] of [-0.55, 0.7, 0.1].entries()) {
        const age = (t - i * 0.075) / 0.34;
        if (age > 0 && age < 1) layer.draw("cut", x, y, [w * 1.35, w * 1.35], { uColor: GREEN, uReach: w * 1.35, uAge: age, uSeed: this.seed + i }, this.way + turn);
      }
    return t < 0.95;
  }
}

/** Leaves that go round a unit as they rise. */
class Breeze extends Bless {
  protected more(layer: Layer, t: number, age: number) {
    super.more(layer, t, age);
    const { at, half } = this;
    layer.draw("whirl", at.x, at.y + half[1] * (0.7 - age * 1.3), [half[0] * 2.1, half[0] * 1.1], { uColor: this.color, uReach: half[0] * 2.1, uOpen: 0.95, uPower: 0.75 * Math.sin(age * Math.PI), uFlat: 2.4, uSeed: 0.3 });
  }
}

const FLIGHT = 0.36;
/** The card turns to leaves, and the wind takes them the way it goes. */
const scatter = (scene: Scene, card: Remains, from: { x: number; y: number } | null, wait: number, lasts: number, over?: () => void) => {
  const { box } = card;
  const a = from ? Math.atan2(box.y - from.y, box.x - from.x) : -Math.PI / 2;
  const own = a - (box.turn * Math.PI) / 180;
  const [dx, dy] = [Math.cos(a), Math.sin(a)];
  return new Dissolve(scene, card, {
    wait,
    lasts,
    // It begins on the side the wind comes from.
    map: burnMap(0.5 - Math.cos(own) * 2.4, 0.5 - Math.sin(own) * 1.8, Math.random()),
    edge: [0.26, 0.85, 0.34],
    turns: [18, 60, 26],
    many: 60,
    shed: (layer, x, y, k) => layer.speck({ kind: Math.random() < 0.8 ? "leaf" : "spark", x, y, vx: (dx * rand(120, 420) + rand(-70, 70)) * k, vy: (dy * rand(120, 420) + rand(-110, 50)) * k, drag: 1.3, fall: -20, life: rand(0.6, 1.4), size: rand(6, 12) * k, grown: rand(4, 8) * k, tint: leaf(), stray: 22 }),
    over,
  });
};
const gale = (scene: Scene, struck: Struck) => new Gale(scene, struck);
export const WIND: Magic = {
  flight: FLIGHT,
  jolt: 4,
  gather: (scene, from, slight) => new Gust(scene, from, slight),
  spend: (scene, card) => scatter(scene, card, null, 0, 0.5),
  strike: { ...gentle(GREEN, "leaf", leaf), harm: gale, banish: gale, move: gale, help: (scene, struck) => new Breeze(scene, struck.at, dimmed(GREEN, struck), "leaf", leaf) },
  slay: (scene, card, { from, wait, over }) => scatter(scene, card, from, wait, 0.85, over),
};
