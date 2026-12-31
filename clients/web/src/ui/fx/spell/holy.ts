import { burnMap } from "../burn";
import { Dissolve } from "../dissolve";
import { clamp, rand, times, type Box, type Scene } from "../kit";
import type { Effect, Layer, Rgb } from "../layer";
import type { Remains } from "../remains";
import { HEAD } from "../shaders";
import { Bless, dimmed, extent, flare, gentle } from "./landing";
import type { Magic, Struck } from "./magic";
import { gathers, Thrown, type Flying } from "./thrown";

/** A shaft of light from above. The quad's lower edge is where it ends; `uDown` from 0 to 1 is how far it has come. */
export const SHAFT = `${HEAD}
uniform vec3 uColor;
uniform vec2 uHalf_;
uniform float uDown, uPower, uWide;
void main() {
  float k = vP.y / uHalf_.y * .5 + .5;
  // A little wider at the foot.
  float x = vP.x / (uWide * mix(.72, 1., k));
  float reach = smoothstep(uDown, uDown - .1, k);
  float body = exp(-pow(abs(x), 3.) * 1.6);
  float core = exp(-x * x * 9.);
  float lanes = .55 + .9 * smoothstep(.35, .75, cloud(vec2(x * .26 + uSeed, k * .1 - uTime * .16)));
  float edge = exp(-pow((abs(x) - .86) / .07, 2.)) * .35;
  // It fades towards the top of the page, and softly where it ends.
  float along = mix(.35, 1., k) * smoothstep(1., .9, k);
  o = vec4((uColor * (body * .62 * lanes + edge) + vec3(1.6, 1.4, .95) * core * .55) * reach * along * uPower, 0.);
}`;

/** A small sun: a bright disc with rays that turn slowly. */
export const SUN = `${HEAD}
uniform vec3 uColor;
uniform float uSize, uPower;
void main() {
  vec2 q = vP / uSize;
  float d = length(q);
  float a = atan(q.y, q.x) / 6.2832;
  float rays = pow(.5 + .5 * cos((a * 12. + uTime * .16) * 6.2832), 5.) * .8 + pow(.5 + .5 * cos((a * 12. - uTime * .22 + .5) * 6.2832), 9.) * .5;
  float shine = rays * smoothstep(3., .7, d) * smoothstep(.5, 1.05, d);
  float disc = smoothstep(1., .82, d);
  float ring = exp(-pow((d - 1.18) / .05, 2.)) * .8;
  o = vec4((uColor * (shine * .8 + disc * .7 + ring + exp(-max(d - .8, 0.) * 2.2) * .3) + vec3(1.7, 1.5, 1.) * exp(-d * d * 3.)) * uPower, 0.);
}`;

const GOLD: Rgb = [1.5, 1.08, 0.36];

/** Light that gathers to a small sun; let go, it rises, and a shaft of it falls on the target. That of an ability flies there itself. */
class Dawn extends Thrown {
  constructor(scene: Scene, from: Box, slight?: boolean) {
    super(scene, from, FLIGHT, slight);
  }

  protected show(layer: Layer, flight: Flying) {
    const { t, f, grown, weak } = flight;
    const { r } = this;
    const flying = f > 0;
    const rises = flying && !this.slight;
    const at = rises ? { x: this.home.x, y: this.home.y - (f * f * 6 + f) * r } : flight.at;
    const power = grown * weak * (rises ? 1 - f : 1);
    flare(layer, { ...at, w: r, turn: 0 }, GOLD, 0.17 * power, 13);
    layer.draw("sun", at.x, at.y, [r * 3.4, r * 3.4], { uColor: GOLD, uSize: r * 0.8 * grown * (1 + 0.05 * Math.sin(t * 5)), uPower: power, uSeed: this.seed });
    if (this.slight)
      times(3, () => layer.speck({ kind: Math.random() < 0.5 ? "glint" : "ember", x: at.x + rand(-0.5, 0.5) * r, y: at.y + rand(-0.5, 0.5) * r, vx: rand(-30, 30), vy: rand(-30, 30), drag: 1.4, life: rand(0.25, 0.55), size: rand(3, 8), grown: 2, tint: GOLD }));
    else if (!flying)
      times(gathers(flight) ? 3 : 1, () => {
        const a = rand(0, Math.PI * 2);
        const far = rand(2, 4.4) * r;
        const life = rand(0.35, 0.55);
        layer.speck({ kind: Math.random() < 0.5 ? "glint" : "ember", x: at.x + Math.cos(a) * far, y: at.y + Math.sin(a) * far, vx: (-Math.cos(a) * far) / life, vy: (-Math.sin(a) * far) / life, drag: 0.8, life, size: rand(4, 9), grown: 2, tint: GOLD });
      });
    else if (this.to) shaft(layer, this.to, clamp(f ** 1.6 * 1.05), 0.35 + 0.65 * f, 0.5, this.seed);
  }
}

/** From the top of the page down to the foot of a card. `wide` is a share of its width. */
function shaft(layer: Layer, at: Box, down: number, power: number, wide: number, seed: number) {
  const foot = at.y + extent(at)[1] * 1.06;
  const half: [number, number] = [at.w * 1.7, (foot + 30) / 2];
  layer.draw("shaft", at.x, foot - half[1], half, { uColor: GOLD, uHalf_: half, uDown: down, uPower: power, uWide: extent(at)[0] * 2 * wide, uSeed: seed });
}

/** The shaft stands on what it hits, and light runs out over the table. */
class Judgement implements Effect {
  private begun: number;
  private seed = Math.random();

  constructor(
    { layer }: Scene,
    private struck: Struck,
  ) {
    this.begun = layer.now;
    const { x, y, w } = struck.at;
    const k = (w * struck.size) / 100;
    times(Math.round((struck.deed === "harm" ? 64 : 34) * struck.share), (i) => {
      const a = rand(0, Math.PI * 2);
      const speed = rand(140, 760) * k;
      layer.speck({ kind: i % 4 ? "spark" : "glint", x, y, vx: Math.cos(a) * speed, vy: Math.sin(a) * speed * 0.8, drag: rand(2.8, 4.6), fall: 60, life: rand(0.4, 1), size: (i % 4 ? rand(0.9, 1.8) : rand(7, 14)) * k, grown: 0.6, tint: GOLD });
    });
  }

  frame(now: number, layer: Layer) {
    const t = now - this.begun;
    const { at, deed, gone, share, size } = this.struck;
    const { x, y } = at;
    const w = at.w * size;
    const k = w / 100;
    const strong = (deed === "harm" ? 1 : 0.6) * share;
    const left = 1 - clamp((t - 0.12) / 0.62);
    flare(layer, at, GOLD, 0.26 * strong * Math.exp(-t * 4.5));
    if (left > 0 && size === 1) shaft(layer, at, 1.1, (1.25 * strong * left) ** 1.2, 0.62 * (0.55 + 0.45 * left), this.seed);
    if (t < 0.5) layer.draw("ring", x, y, [w * 2.6, w * 2.6], { uColor: GOLD.map((c) => c * share), uReach: w * 2.6, uAge: t / 0.5, uStart: 0.1, uCard: [0, 0], uCardTurn: 0, uSeed: this.seed });
    const half = extent(at);
    layer.draw("shine", x, y, [half[0] + 40, half[1] + 40], { uColor: GOLD, uCard: half, uRound: at.w * 0.05, uRim: strong * Math.exp(-t * (gone ? 9 : 3.4)), uGleam: 0, uFlash: 0.6 * strong * Math.exp(-t * 10) });
    if (t < 0.5) times(2, () => layer.speck({ kind: Math.random() < 0.5 ? "glint" : "ember", x: x + rand(-0.6, 0.6) * w, y: y + rand(-0.8, 0.8) * w, vx: rand(-14, 14) * k, vy: rand(20, 80) * k, drag: 0.8, life: rand(0.6, 1.1), size: rand(4, 9) * k, grown: 2, tint: GOLD, stray: 10 }));
    return t < 0.95;
  }
}

/** What helps comes from above as well: the shaft that fell on it dies away softly. */
class Grace extends Bless {
  protected more(layer: Layer, t: number, age: number) {
    super.more(layer, t, age);
    shaft(layer, this.at, 1.1, 0.9 * (1 - clamp(age / 0.75)) ** 1.6, 0.5 + 0.15 * age, 0.4);
  }
}

const FLIGHT = 0.34;
/** The card turns to light from its foot upwards, and that rises. */
const ascend = (scene: Scene, card: Remains, wait: number, lasts: number, over?: () => void) => {
  // Its foot as it shows on the screen.
  const down = Math.PI / 2 - (card.box.turn * Math.PI) / 180;
  return new Dissolve(scene, card, {
    wait,
    lasts,
    map: burnMap(0.5 + Math.cos(down) * 3, 0.5 + Math.sin(down) * 3, Math.random()),
    edge: GOLD,
    turns: [255, 226, 150],
    many: 60,
    drift: (box, gone) => ({ ...box, y: box.y - box.w * 0.12 * gone }),
    shed: (layer, x, y, k) => layer.speck({ kind: Math.random() < 0.3 ? "glint" : "ember", x, y, vx: rand(-26, 26) * k, vy: rand(-260, -70) * k, drag: 1, fall: -50, life: rand(0.6, 1.5), size: rand(3, 8) * k, grown: 1.5, tint: GOLD, stray: 12 }),
    over,
  });
};
const judgement = (scene: Scene, struck: Struck) => new Judgement(scene, struck);
export const HOLY: Magic = {
  flight: FLIGHT,
  jolt: 6,
  gather: (scene, from, slight) => new Dawn(scene, from, slight),
  spend: (scene, card) => ascend(scene, card, 0, 0.5),
  strike: { ...gentle(GOLD, "ember"), harm: judgement, banish: judgement, help: (scene, struck) => (struck.size < 1 ? new Bless(scene, struck.at, dimmed(GOLD, struck), "ember") : new Grace(scene, struck.at, GOLD, "ember")) },
  slay: (scene, card, { wait, over }) => ascend(scene, card, wait, 0.85, over),
};
