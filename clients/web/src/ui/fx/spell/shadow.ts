import { burnMap } from "../burn";
import { Dissolve } from "../dissolve";
import { clamp, inOut, mix, rand, times, type Box, type Scene } from "../kit";
import type { Effect, Layer, Rgb } from "../layer";
import type { Remains } from "../remains";
import { HEAD } from "../shaders";
import { Press, dimmed, flare, gentle } from "./landing";
import type { Magic, Struck } from "./magic";
import { gathers, Thrown, type Flying } from "./thrown";

/** A hole of shadow that draws everything in: black in the middle, violet arms around it. `uOpen` from 0 to 1; `uDark`: how much the arms hide. */
export const VORTEX = `${HEAD}
uniform float uReach, uOpen, uPower, uDark;
void main() {
  vec2 q = vP / uReach;
  float d = length(q) / max(uOpen, .001);
  float a = atan(q.y, q.x) / 6.2832;
  float turn = a - log(max(d, .02)) * .55 + uTime * .85;
  float arms = cloud(vec2(turn * 2., d * .3 + uTime * .3 + uSeed));
  float fine = cloud2(vec2(turn * 3., d * .55 + uTime * .42 + uSeed * 2.));
  float n = arms * .65 + fine * .35;
  float body = smoothstep(1., .45, d + (n - .5) * .9);
  float hole = smoothstep(.36, .2, d + (n - .5) * .25);
  float arm = pow(smoothstep(.42, .78, n), 1.5) * body * (1. - hole);
  float rim = exp(-pow((d - .33 - (n - .5) * .2) / .055, 2.));
  float dark = clamp(body * uDark + hole, 0., .94) * uPower;
  o = vec4((vec3(.78, .2, 1.75) * (arm * 1.15 + rim * .75) + vec3(.03, .008, .06) * body) * uPower, dark);
}`;

const VIOLET: Rgb = [0.72, 0.24, 1.6];
const SMOKE: Rgb = [0.085, 0.03, 0.15];

/** A vortex that gathers and flies on as a dark comet. */
class Gloom extends Thrown {
  constructor(scene: Scene, from: Box, slight?: boolean) {
    super(scene, from, FLIGHT, slight);
  }

  protected show(layer: Layer, flight: Flying) {
    const { f, at, last, step, grown, weak } = flight;
    const { r } = this;
    const flying = f > 0;
    const power = grown * weak;
    flare(layer, { ...at, w: r, turn: 0 }, VIOLET, 0.12 * power, 11);
    if (!flying)
      times(gathers(flight) ? 4 : 2, () => {
        const a = rand(0, Math.PI * 2);
        const far = rand(1.8, 3.8) * r;
        const life = rand(0.26, 0.42);
        // In, and round.
        const [vx, vy] = [(-Math.cos(a) - Math.sin(a) * 0.8) * far, (-Math.sin(a) + Math.cos(a) * 0.8) * far];
        const smoke = Math.random() < 0.4;
        layer.speck({ kind: smoke ? "smoke" : "ember", x: at.x + Math.cos(a) * far, y: at.y + Math.sin(a) * far, vx: vx / life, vy: vy / life, drag: 1.4, life, size: smoke ? r * 0.55 : rand(3, 6), grown: smoke ? r * 0.2 : 2, tint: smoke ? SMOKE : VIOLET });
      });
    else {
      const many = Math.max(1, Math.round(step / 6));
      const [ux, uy] = step > 0.5 ? [(at.x - last.x) / step, (at.y - last.y) / step] : [0, 0];
      times(many, (i) => {
        const [x, y] = [mix(last.x, at.x, i / many), mix(last.y, at.y, i / many)];
        layer.speck({ kind: "smoke", x: x + rand(-0.6, 0.6) * r, y: y + rand(-0.6, 0.6) * r, vx: -ux * 40 + rand(-30, 30), vy: -uy * 40 + rand(-30, 30), drag: 1.8, life: rand(0.35, 0.7), size: r * rand(0.8, 1.2), grown: r * rand(0.3, 1.6), tint: SMOKE });
        if (Math.random() < 0.7) layer.speck({ kind: "ember", x: x + rand(-0.8, 0.8) * r, y: y + rand(-0.8, 0.8) * r, vx: ux * rand(-40, 160), vy: uy * rand(-40, 160), drag: 2, life: rand(0.3, 0.7), size: rand(3, 6), grown: 2, tint: VIOLET, stray: 16 });
      });
    }
    layer.draw("vortex", at.x, at.y, [r * 3.2, r * 3.2], { uReach: r * 3.2, uOpen: 0.35 + 0.5 * grown, uPower: power, uDark: 0.72, uSeed: this.seed });
  }
}

/** The vortex opens over what it hits, draws in and closes. */
class Rift implements Effect {
  private begun: number;
  private seed = Math.random();
  private closed = false;

  constructor(
    { layer }: Scene,
    private struck: Struck,
  ) {
    this.begun = layer.now;
  }

  frame(now: number, layer: Layer) {
    const t = now - this.begun;
    const { at, deed, gone, share, size } = this.struck;
    // Where one only goes elsewhere, the others are not to be covered for long.
    const [wide, shut] = deed === "move" ? [1.05, 0.2] : [1.55, 0.36];
    // The card is to be seen as it goes in.
    const goes = gone && deed !== "move";
    const { x, y } = at;
    const w = at.w * size;
    const k = w / 100;
    const open = clamp(t / (goes ? 0.3 : 0.1)) * (1 - inOut((t - shut) / 0.24));
    flare(layer, at, VIOLET, 0.3 * share * (open + Math.exp(-Math.abs(t - shut - 0.24) * 14)));
    if (open > 0.01) {
      layer.draw("vortex", x, y, [w * wide, w * wide], { uReach: w * wide, uOpen: 0.3 + 0.6 * open, uPower: clamp(open * 1.6), uDark: goes ? 0.22 : 0.72, uSeed: this.seed });
      times(5, (i) => {
        const a = rand(0, Math.PI * 2);
        const far = rand(0.6, 1.2) * wide * w;
        const life = rand(0.2, 0.34);
        const smoke = i === 0;
        layer.speck({ kind: smoke ? "smoke" : i % 2 ? "spark" : "ember", x: x + Math.cos(a) * far, y: y + Math.sin(a) * far, vx: ((-Math.cos(a) - Math.sin(a) * 0.7) * far) / life, vy: ((-Math.sin(a) + Math.cos(a) * 0.7) * far) / life, drag: 1.6, life, size: smoke ? 26 * k : i % 2 ? rand(0.9, 1.5) * k : rand(4, 8) * k, grown: smoke ? 6 * k : 1, tint: smoke ? SMOKE : VIOLET });
      });
    } else if (t > shut && !this.closed) {
      this.closed = true;
      times(Math.round(46 * size), (i) => {
        const a = rand(0, Math.PI * 2);
        const speed = rand(140, 640) * k;
        layer.speck({ kind: i % 3 ? "spark" : "ember", x, y, vx: Math.cos(a) * speed, vy: Math.sin(a) * speed, drag: rand(2.6, 4.4), life: rand(0.35, 0.8), size: (i % 3 ? rand(0.9, 1.8) : rand(4, 9)) * k, grown: 1, tint: VIOLET, stray: 8 });
      });
      times(Math.round(9 * size), () => {
        const a = rand(0, Math.PI * 2);
        layer.speck({ kind: "smoke", x, y, vx: Math.cos(a) * 130 * k, vy: Math.sin(a) * 130 * k, drag: 2.4, life: rand(0.6, 1), size: 16 * k, grown: rand(46, 72) * k, tint: SMOKE });
      });
    }
    if (t > shut + 0.2 && t < shut + 0.58) layer.draw("ring", x, y, [w * 2, w * 2], { uColor: VIOLET.map((c) => c * share), uReach: w * 2, uAge: (t - shut - 0.2) / 0.38, uStart: 0.05, uCard: [0, 0], uCardTurn: 0, uSeed: this.seed });
    return t < shut + 0.63;
  }
}

const FLIGHT = 0.42;
/** The card is eaten away from its rim, and what is left of it is drawn into the middle. */
const swallow = (scene: Scene, card: Remains, wait: number, lasts: number, over?: () => void) => {
  const inwards = burnMap(0.5, 0.5, Math.random()).map((n) => 1 - n);
  return new Dissolve(scene, card, {
    wait,
    lasts,
    map: inwards,
    edge: VIOLET,
    turns: [16, 4, 30],
    many: 50,
    drift: (box, gone) => ({ ...box, turn: box.turn + 80 * gone ** 1.8, scale: 1 - 0.8 * gone ** 1.5 }),
    shed: (layer, x, y, k) => {
      const [dx, dy] = [card.box.x - x, card.box.y - y];
      const smoke = Math.random() < 0.4;
      layer.speck({ kind: smoke ? "smoke" : "ember", x, y, vx: dx * 2.2 - dy * 2.6 + rand(-20, 20), vy: dy * 2.2 + dx * 2.6 + rand(-20, 20), drag: 1.9, life: rand(0.35, 0.7), size: smoke ? 9 * k : rand(3, 7) * k, grown: smoke ? 20 * k : 1.5, tint: smoke ? SMOKE : VIOLET, stray: 8 });
    },
    over,
  });
};
const rift = (scene: Scene, struck: Struck) => new Rift(scene, struck);
export const SHADOW: Magic = {
  flight: FLIGHT,
  jolt: 5,
  gather: (scene, from, slight) => new Gloom(scene, from, slight),
  spend: (scene, card) => swallow(scene, card, 0, 0.5),
  strike: { ...gentle(VIOLET, "ember"), harm: rift, banish: rift, move: rift, weaken: (scene, struck) => new Press(scene, struck.at, dimmed(VIOLET, struck), "smoke", () => SMOKE) },
  slay: (scene, card, { wait, over }) => swallow(scene, card, wait, 0.62, over),
};
