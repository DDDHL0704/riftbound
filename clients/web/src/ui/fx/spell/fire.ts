import { Burn } from "../burn";
import { Haze } from "../haze";
import { clamp, EMBER, HOT, mix, radians, rand, times, type Box, type Scene } from "../kit";
import type { Effect, Layer, Rgb } from "../layer";
import { HEAD } from "../shaders";
import { gentle } from "./landing";
import type { Magic, Struck } from "./magic";
import { gathers, Thrown, type Flying } from "./thrown";

/** A ball of fire with its tail; it flies along x. `uTail` is the tail's length for a ball of 1; the ball is `uAhead` of the middle. */
export const BALL = `${HEAD}
uniform float uSize, uTail, uHeat, uAhead;
void main() {
  vec2 q = (vP - vec2(uAhead, 0.)) / uSize;
  float back = clamp(-q.x / uTail, 0., 1.);
  vec2 flow = vec2(q.x * .085 + uTime * (.55 + .12 * uTail), q.y * .13 + uSeed);
  float n = cloud(flow) * .62 + cloud2(flow * 1.9 + vec2(uTime * .4, .37)) * .38;
  float wide = q.x > 0. ? 1. : mix(1., .22, pow(back, .7));
  float d = q.x > 0. ? length(q) : abs(q.y) / wide;
  float body = 1.06 - d + (n - .5) * mix(1.1, 3., back) - pow(back, 1.3) * 1.15;
  float heat = smoothstep(-.08, 1.05, body) * mix(1.12, .5, smoothstep(0., .8, back));
  float core = exp(-dot(q, q) * 2.6) * .8;
  float halo = exp(-length(vec2(max(q.x, 0.) + max(-q.x, 0.) * .45, q.y)) * 1.35) * .3;
  o = vec4((flame(heat * step(0., body + .08)) + flame(1.2) * core * .55 + vec3(1., .33, .07) * halo) * uHeat, 0.);
}`;

/** The burst where it hits: fire rolling outwards that breaks up and leaves smoke. `uAge` goes from 0 to 1. */
export const BOOM = `${HEAD}
uniform float uReach, uAge;
void main() {
  vec2 q = vP / uReach;
  float d = length(q);
  vec2 way = q / max(d, .001);
  float grown = 1. - exp(-7. * uAge);
  // Clouds that grow with it, themselves bent by clouds: billows instead of a ball.
  vec2 at = q * .3 / (.35 + .75 * grown) + uSeed + vec2(0., uAge * .08);
  vec2 bend = vec2(cloud(at), cloud(at + 5.3)) - .5;
  float big = cloud(at + bend * .3);
  float fine = cloud2(at * 2.1 + bend * .5 + uSeed * 1.7 + vec2(0., uAge * .1));
  float lobes = cloud(way * .19 + uSeed * 3.1);
  float rim = grown * (.34 + .62 * smoothstep(.25, .75, lobes)) * (.86 + (big - .5) * .9);
  float body = smoothstep(rim, rim * .45, d);
  float n = big * .55 + fine * .45;
  float torn = smoothstep(uAge * 1.3 - .3, uAge * 1.3 + .1, n + body * .22 - .06);
  float heat = body * torn * (.05 + n * 1.95) * mix(1.05, .45, smoothstep(.08, .6, uAge));
  float smoke = body * smoothstep(.12, .45, uAge) * (1. - smoothstep(.5, 1., uAge)) * n * .7;
  o = vec4(flame(heat) * (1. - smoothstep(.45, .85, uAge)) + vec3(.045, .03, .035) * smoke, smoke);
}`;

/** A ball of fire. */
class Fireball extends Thrown {
  /** The air over a small one stays as it is. */
  private air: Haze | null;

  constructor(scene: Scene, from: Box, slight?: boolean) {
    super(scene, from, FLIGHT, slight);
    this.air = slight ? null : new Haze(scene.cards, scene.layer);
  }

  protected show(layer: Layer, flight: Flying) {
    const { now, t, f, at, last, step, grown, weak } = flight;
    const { r } = this;
    const flying = f > 0;
    const [dx, dy] = [at.x - last.x, at.y - last.y];

    this.air?.show(at.x - dx * 1.5, at.y - dy * 1.5 - (flying ? 0 : r), r * 11, r * 11, now, grown * weak);

    const angle = flying && step > 0.5 ? Math.atan2(dy, dx) : -Math.PI / 2;
    const tail = flying ? mix(2.2, 6.5, clamp(f * 1.4)) : 2;
    const size = r * grown * (flying ? 1 : 0.86 + 0.06 * Math.sin(t * 21));
    layer.draw("light", at.x, at.y, [r * 13, r * 13], { uColor: [0.34 * grown * weak, 0.13 * grown * weak, 0.03 * grown * weak], uReach: r * 13 });
    if (!flying)
      times(gathers(flight) ? 5 : 2, () => {
        const a = rand(0, Math.PI * 2);
        const far = rand(1.8, 4.2) * r;
        const life = rand(0.2, 0.36);
        layer.speck({ kind: "ember", x: at.x + Math.cos(a) * far, y: at.y + Math.sin(a) * far, vx: (-Math.cos(a) * far) / life, vy: (-Math.sin(a) * far) / life, drag: 0.6, life, size: rand(3, 7), grown: 2, tint: EMBER });
      });
    // What it leaves behind, evenly along the way it has come.
    const many = flying ? Math.max(1, Math.round(step / 5)) : 1;
    times(many, (i) => {
      const k = i / many;
      const [x, y] = [last.x + dx * k, last.y + dy * k];
      const back = flying ? 1 : 0;
      const [ux, uy] = step > 0.5 ? [dx / step, dy / step] : [0, 1];
      layer.speck({ kind: "fire", x: x + rand(-0.4, 0.4) * r, y: y + rand(-0.4, 0.4) * r, vx: -ux * 60 * back + rand(-40, 40), vy: -uy * 60 * back + rand(-40, 20) - 30, drag: 2.5, fall: -90, life: rand(0.22, 0.5), size: r * rand(0.7, 1.15) * grown, grown: r * rand(0.2, 0.7), tint: flying ? [0.3, 0.3, 0.3] : [0.2, 0.2, 0.2] });
      const spark = Math.random() < 0.5;
      if (flying || Math.random() < 0.4)
        layer.speck({ kind: spark ? "spark" : "ember", x, y, vx: ux * rand(-60, 260) * back + rand(-150, 150), vy: uy * rand(-60, 260) * back + rand(-150, 110), drag: 2.6, fall: rand(-60, 160), life: rand(0.35, 0.95), size: spark ? 1.2 : rand(3, 6), tint: Math.random() < 0.5 ? HOT : EMBER, stray: 14 });
      if (flying && i % 4 === 0) layer.speck({ kind: "smoke", x, y, vx: rand(-20, 20), vy: rand(-50, -10), drag: 1.6, life: rand(0.5, 0.9), size: r * 0.7, grown: r * 1.9, tint: [0.07, 0.05, 0.06] });
    });
    const long = size * (tail * 0.5 + 1.4);
    const shift = size * (tail * 0.5 - 0.4);
    // The quad's middle lies behind the ball, halfway down its tail.
    this.ball(layer, at.x - Math.cos(angle) * shift, at.y - Math.sin(angle) * shift, long, size, tail, angle, shift, weak);
  }

  end() {
    this.air?.remove();
  }

  private ball(layer: Layer, x: number, y: number, long: number, size: number, tail: number, angle: number, shift: number, heat: number) {
    layer.draw("ball", x, y, [long + size, size * 2.6], { uSize: size, uTail: tail, uHeat: heat, uSeed: this.seed, uAhead: shift }, angle);
  }
}

/** The burst where the fire hits. */
class Blast implements Effect {
  private begun: number;
  private seed = Math.random();

  constructor(
    { layer }: Scene,
    private struck: Struck,
  ) {
    this.begun = layer.now;
    const { at, dx, dy, size } = struck;
    const { x, y } = at;
    const w = at.w * size;
    const k = w / 100;
    // A smaller one has less of everything, and as much of each as of the others.
    const step = 1 / size ** 2;
    times(Math.round(120 / step), (n) => {
      const i = Math.floor(n * step);
      // More of it goes on the way the ball was going.
      const a = rand(0, Math.PI * 2);
      const speed = rand(150, 900) * k;
      const [vx, vy] = [Math.cos(a) * speed + dx * 170 * k, Math.sin(a) * speed + dy * 170 * k];
      if (i < 78) layer.speck({ kind: "spark", x, y, vx, vy, drag: rand(2.8, 4.6), fall: 320, life: rand(0.4, 1), size: rand(1, 2.1) * k, grown: 0.5, tint: i % 3 ? HOT : EMBER });
      else if (i < 104) layer.speck({ kind: "ember", x, y, vx: vx * 0.5, vy: vy * 0.5 - 50, drag: 2, fall: -30, life: rand(0.8, 1.8), size: rand(4, 9) * k, grown: 3, tint: EMBER, stray: 26 });
      else layer.speck({ kind: "fire", x: x + Math.cos(a) * w * 0.2, y: y + Math.sin(a) * w * 0.2, vx: vx * 0.42, vy: vy * 0.42 - 30, drag: 3.6, fall: -120, life: rand(0.35, 0.7), size: rand(18, 34) * k, grown: rand(8, 18) * k, tint: [0.3, 0.3, 0.3] });
    });
    times(Math.round(12 / step), () => {
      const a = rand(0, Math.PI * 2);
      layer.speck({ kind: "smoke", x: x + Math.cos(a) * w * 0.3, y: y + Math.sin(a) * w * 0.3, vx: Math.cos(a) * 90 * k, vy: Math.sin(a) * 70 * k - 40, drag: 2.2, fall: -40, wait: rand(0.08, 0.25), life: rand(0.8, 1.4), size: 24 * k, grown: rand(60, 95) * k, tint: [0.07, 0.055, 0.06] });
    });
  }

  frame(now: number, layer: Layer) {
    const t = now - this.begun;
    const { at, size } = this.struck;
    const { x, y } = at;
    const w = at.w * size;
    const glow = Math.exp(-t * 5.5) * size;
    layer.draw("light", x, y, [w * 5, w * 5], { uColor: [0.55 * glow, 0.21 * glow, 0.05 * glow], uReach: w * 5 });
    if (t < 0.8) layer.draw("boom", x, y, [w * 1.55, w * 1.55], { uReach: w * 1.55, uAge: t / 0.8, uSeed: this.seed });
    if (t < 0.5) layer.draw("ring", x, y, [w * 2.7, w * 2.7], { uColor: [1.2 * size, 0.62 * size, 0.24 * size], uReach: w * 2.7, uAge: t / 0.5, uStart: 0.1, uCard: [0, 0], uCardTurn: 0, uSeed: this.seed });
    return t < 1;
  }
}

const FLIGHT = 0.42;
const GLOW: Rgb = [1.4, 0.55, 0.16];

/** Where on a card the fire starts: the edge that faces where the ball came from, in shares of its width and height. */
function lit({ x, y, turn }: Box, from: { x: number; y: number }): [number, number] {
  const a = Math.atan2(from.y - y, from.x - x) - radians(turn);
  return [0.5 + Math.cos(a) * 0.32, 0.5 + Math.sin(a) * 0.3];
}

const blast = (scene: Scene, struck: Struck) => new Blast(scene, struck);
export const FIRE: Magic = {
  flight: FLIGHT,
  jolt: 7,
  gather: (scene, from, slight) => new Fireball(scene, from, slight),
  spend: (scene, card) => new Burn(scene, card, { wait: 0, lasts: 0.5, lit: [0.5, 0], lift: card.box.w * 0.5 }),
  strike: { ...gentle(GLOW, "ember"), harm: blast, banish: blast },
  // Lit where the ball comes in, which is from the caster's side.
  slay: (scene, card, { from, wait, over }) => new Burn(scene, card, { wait, lasts: 1.7, lit: lit(card.box, from), over }),
};
