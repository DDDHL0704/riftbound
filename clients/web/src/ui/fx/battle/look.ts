import { clamp, HOT, rand, RATIO, times, type Box, type Scene } from "../kit";
import type { Effect, Layer, Rgb } from "../layer";
import { HEAD } from "../shaders";
import { extent } from "../spell/landing";

/*
 * Two sides that run into each other: steel on steel between them, and what that leaves on each unit. How much of all this
 * there is goes by the damage.
 */

/** Blades of light from where they meet, longest along the front. `uAge` goes from 0 to 1. */
export const CLASH = `${HEAD}
uniform vec3 uColor;
uniform float uReach, uAge;
void main() {
  vec2 q = vP / uReach;
  float d = length(q);
  vec2 way = q / max(d, .001);
  float open = 1. - exp(-uAge * 16.);
  float torn = cloud(way * .37 + uSeed);
  float far = (.16 + .84 * pow(abs(way.x), 5.)) * (.45 + 1.1 * torn) * open;
  float blade = pow(smoothstep(.5, .8, cloud2(way * .83 + uSeed * 1.7)), 1.5) * pow(max(1. - d / max(far, .001), 0.), 1.3);
  float front = exp(-pow(q.y / (.004 + .012 * (1. - uAge)), 2.)) * pow(max(1. - abs(q.x) / max(open, .001), 0.), 1.4);
  float core = exp(-d * d * 190.);
  float left = pow(1. - uAge, 2.2);
  o = vec4((uColor * (blade * 1.5 + front) + vec3(1.6, 1.5, 1.3) * core * 1.4) * left, 0.);
}`;

/** Cracks in a card from where it was hit: they glow, go dark and close again. */
export const SCAR = `${HEAD}
uniform vec2 uCard, uFrom;
uniform float uRound, uReach, uAge;
void main() {
  vec2 q = (vP - uFrom) / uReach;
  float d = length(q);
  float a = atan(q.y, q.x) / 6.2832;
  float grown = 1. - exp(-26. * uAge);
  float line = 0.;
  for (int i = 0; i < 11; i++) {
    float n = fract(sin(float(i) * 71.3 + uSeed * 39.) * 43758.5453);
    float at = (float(i) + n * .8) / 11.;
    float bend = (cloud(vec2(d * .8 + n * 5., uSeed + float(i) * .17)) - .5) * .2;
    float off = abs(fract(a - at + bend + .5) - .5) * 6.2832 * d;
    float far = (.35 + .65 * n) * grown;
    line = max(line, smoothstep(.026 * (1. - d / far) + .004, 0., off) * step(d, far));
  }
  float on = smoothstep(1., -1., outside(vP, uCard, uRound));
  float hot = exp(-uAge * 4.2);
  float left = 1. - smoothstep(.5, 1., uAge);
  float dark = line * .8 * left * on;
  vec3 light = vec3(2., .62, .16) * line * hot * 1.6 + vec3(1.1, .2, .07) * exp(-d * d * 5.) * hot * .8;
  o = vec4(light * on + vec3(.03, .012, .01) * dark, dark);
}`;

/** What keeps a blow off: a bent wall of light before the card, on the side `uSide` (-1 above it, 1 below), that shivers where it was hit. */
export const GUARD = `${HEAD}
uniform vec3 uColor;
uniform float uReach, uSide, uAge;
/** How far from the middle of its cell, of cells with six sides. */
float cell(vec2 p) {
  p = abs(p);
  return max(dot(p, vec2(.5, .8660254)), p.x);
}
void main() {
  vec2 q = vec2(vP.x, vP.y * uSide) / uReach;
  // Part of a wide circle, its middle behind the card.
  float r = length(q + vec2(0., .75));
  float a = abs(atan(q.x, q.y + .75));
  float x = r - 1.35;
  float open = smoothstep(.62, .3, a);
  float line = exp(-pow(x / .016, 2.)) * 2.2 + exp(-abs(x) / .06) * .6;
  vec2 s = vec2(1., 1.7320508), p = q * 9.;
  vec2 one = mod(p, s) - s * .5, two = mod(p - s * .5, s) - s * .5;
  float edge = smoothstep(.36, .49, cell(dot(one, one) < dot(two, two) ? one : two));
  float wall = step(x, 0.) * exp(x / .24) * (.2 + 1.1 * edge);
  float wave = exp(-pow((a - uAge * 1.1) / .1, 2.)) * exp(-abs(x) / .12) * 1.2;
  float hit = exp(-dot(vec2(q.x, q.y - .6), vec2(q.x, q.y - .6)) * 60.) * exp(-uAge * 9.);
  o = vec4((uColor * (line + wall + wave) * open + vec3(1.3, 1.4, 1.5) * hit) * pow(1. - uAge, 1.3), 0.);
}`;

const STEEL: Rgb = [0.95, 1.05, 1.3];
const GOLDEN: Rgb = [1.5, 1.12, 0.62];
const DULL: Rgb = [0.34, 0.38, 0.46];
const WALL: Rgb = [0.45, 0.95, 1.6];

/** 0 for a scratch, 1 for the heaviest blows there are. */
export const force = (damage: number) => clamp(damage / 12) ** 0.7;

/** Where they meet, `at`, on a front so many pixels wide. */
export class Meeting implements Effect {
  private begun: number;
  private seed = Math.random();
  private met = false;

  constructor(
    private scene: Scene,
    private at: Box,
    private wide: number,
    /** From 0, if nobody is hurt, to 1. */
    private power: number,
    wait: number,
  ) {
    this.begun = scene.layer.now + wait;
  }

  private burst() {
    const { scene, at, wide, power } = this;
    const k = at.w / 100;
    this.met = true;
    if (power) scene.camera.jolt(at.x, at.y, 1.5 + power * 5.5);
    times(Math.round(10 + power * 130), (i) => {
      const way = i % 2 ? 1 : -1;
      const speed = rand(120, 420 + power * 900) * k;
      const up = rand(-0.75, 0.45) * speed * 0.55;
      scene.layer.speck({ kind: i % 7 ? "spark" : "ember", x: at.x + (rand(-0.5, 0.5) * wide) / 2, y: at.y + rand(-4, 4) * k, vx: way * speed, vy: up, drag: rand(2.4, 4.6), fall: 520, life: rand(0.25, 0.45 + power * 0.5), size: (i % 7 ? rand(0.8, 1.2 + power) : rand(3, 7)) * k, grown: 0.5, tint: i % 3 ? HOT : STEEL });
    });
  }

  frame(now: number, layer: Layer) {
    const t = now - this.begun;
    if (t < 0) return true;
    if (!this.met) this.burst();
    const { x, y, w } = this.at;
    const { power, seed } = this;
    const k = w / 100;
    const reach = (110 + power * 250) * k + this.wide * 0.35;
    const lit = 0.25 + 0.75 * power;
    if (t < 0.34) layer.draw("clash", x, y, [reach, reach * 0.62], { uColor: GOLDEN.map((c) => c * lit), uReach: reach, uAge: t / 0.34, uSeed: seed });
    const far = (90 + power * 300) * k;
    if (t < 0.5) layer.draw("ring", x, y, [far, far], { uColor: (power ? STEEL : DULL).map((c) => c * lit), uReach: far, uAge: t / 0.5, uStart: 0.06, uCard: [0, 0], uCardTurn: 0, uSeed: seed });
    layer.draw("light", x, y, [reach * 1.3, reach * 1.3], { uColor: GOLDEN.map((c) => c * 0.4 * lit * Math.exp(-t * 9)), uReach: reach * 1.3 });
    return t < 0.6;
  }

  end() {}
}

/** What a unit that stands takes: a crack where it was hit, or nothing but the blow that was kept off or never came to much. */
export class Blow implements Effect {
  private begun: number;
  private seed = Math.random();
  private met = false;

  constructor(
    { layer }: Scene,
    /** It may be moved while this shows. Null once it has left: this ends then, or it would show on what lies there next. */
    private where: () => Box | null,
    /** The side the blow comes from: 1 from below, -1 from above. */
    private side: 1 | -1,
    private damage: number,
    /** So much of it was kept off. */
    private kept: number,
    wait: number,
  ) {
    this.begun = layer.now + wait;
  }

  private burst(layer: Layer, at: Box, high: number) {
    const { side, damage, kept } = this;
    const k = at.w / 100;
    this.met = true;
    // Off a unit that is not hurt they glance sideways.
    const many = damage ? 10 + 44 * force(damage) : kept ? 22 : 6;
    times(Math.round(many), (i) => {
      const speed = rand(80, damage ? 620 : 420) * k;
      const a = damage ? rand(-1.1, 1.1) : (i % 2 ? 1 : -1) * rand(1.1, 1.5);
      layer.speck({ kind: i % 6 ? "spark" : "ember", x: at.x + rand(-0.3, 0.3) * at.w, y: at.y + side * high, vx: Math.sin(a) * speed, vy: side * Math.cos(a) * speed, drag: rand(3, 5), fall: 380, life: rand(0.2, 0.6), size: (i % 6 ? rand(0.8, 1.6) : rand(3, 6)) * k, grown: 0.5, tint: damage ? HOT : kept ? WALL : DULL });
    });
  }

  frame(now: number, layer: Layer) {
    const t = now - this.begun;
    if (t < 0) return true;
    const at = this.where();
    if (!at) return false;
    const half = extent(at);
    if (!this.met) this.burst(layer, at, half[1]);
    const { side, damage, kept, seed } = this;
    const size: [number, number] = [half[0] + 40, half[1] + 40];
    const power = force(damage);
    if (damage) {
      const reach = at.w * (0.5 + 0.75 * power);
      if (t < 1.5) layer.draw("scar", at.x, at.y, half, { uCard: half, uRound: at.w * 0.05, uFrom: [((seed - 0.5) * half[0]) / 1.5, side * half[1] * 0.62], uReach: reach, uAge: t / 1.5, uSeed: seed });
      layer.draw("shine", at.x, at.y, size, { uColor: [1.5, 0.42, 0.16], uCard: half, uRound: at.w * 0.05, uRim: (0.4 + 0.6 * power) * Math.exp(-t * 4), uGleam: 0, uFlash: (0.25 + 0.5 * power) * Math.exp(-t * 14) });
    }
    if (kept && t < 0.7) {
      const reach = at.w * RATIO * 0.7;
      layer.draw("guard", at.x, at.y + side * (half[1] - reach * 0.46), [reach * 1.3, reach], { uColor: WALL, uReach: reach, uSide: side, uAge: t / 0.7 });
    }
    // It only rang on it: a gleam runs over the card, and it stands as before.
    if (!damage && !kept && t < 0.55) layer.draw("shine", at.x, at.y, size, { uColor: STEEL, uCard: half, uRound: at.w * 0.05, uRim: 0.7 * Math.exp(-t * 8), uGleam: clamp(t / 0.5), uFlash: 0 });
    return t < 1.5;
  }

  end() {}
}
