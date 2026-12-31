import { clamp, mix, rand, times, type Box, type Scene } from "../kit";
import type { Effect, Layer, Rgb } from "../layer";
import { HEAD } from "../shaders";
import { Shatter } from "../shatter";
import { Bless, dimmed, flare, gentle } from "./landing";
import type { Magic, Struck } from "./magic";
import { gathers, Thrown, type Flying } from "./thrown";

/** A boulder with faces cut flat, glowing where it has cracked. `uRoll` is how far it has turned. */
export const BOULDER = `${HEAD}
uniform float uSize, uRoll, uPower, uHeat;
vec3 rand3(float n) { return fract(sin(vec3(n * 12.99, n * 78.23, n * 37.72) + uSeed * 9.) * 43758.5453); }
void main() {
  vec2 q = vP / uSize;
  float c = cos(uRoll), s = sin(uRoll);
  vec2 p = mat2(c, s, -s, c) * q;
  // The front of a solid between flat planes: the face that is hit first from the front.
  float deep = 9., second = 9.;
  vec3 face = vec3(0., 0., 1.);
  float rim = -9.;
  for (int i = 0; i < 18; i++) {
    vec3 n = normalize(rand3(float(i) + 1.) * 2. - 1.);
    float far = .74 + .2 * rand3(float(i) + 40.).x;
    if (abs(n.z) < .12) { rim = max(rim, dot(p, normalize(n.xy)) - far); continue; }
    if (n.z < 0.) n = -n;
    float z = (far - dot(p, n.xy)) / n.z;
    if (z < deep) { second = deep; deep = z; face = n; } else second = min(second, z);
  }
  float out_ = max(max(length(p) - .97, rim), -deep);
  float body = smoothstep(.03, -.03, out_);
  vec3 n = vec3(mat2(c, -s, s, c) * face.xy, face.z);
  float light = max(dot(n, normalize(vec3(-.45, -.75, .6))), 0.);
  float grit = cloud2(p * .5 + uSeed) - .5;
  vec3 stone = vec3(.46, .3, .17) * (.2 + light * 1.05 + grit * .3);
  float crack = exp(-(second - deep) * 26.) * smoothstep(.35, .7, cloud(p * .4 + uSeed * 3.));
  float halo = exp(-max(length(q) - .8, 0.) * 3.2) * .14 * (1. - body);
  o = vec4((stone * body + vec3(1.9, .72, .12) * (crack * body * uHeat + halo * uHeat)) * uPower, body * uPower);
}`;

/** Cracks in the table that glow and cool down; they run out from the middle. `uAge` goes from 0 to 1. */
export const CRACKS = `${HEAD}
uniform float uReach, uAge;
void main() {
  vec2 q = vP / uReach;
  float d = length(q);
  float a = atan(q.y, q.x) / 6.2832;
  float grown = 1. - exp(-14. * uAge);
  float line = 0.;
  for (int i = 0; i < 9; i++) {
    float n = fract(sin(float(i) * 91.7 + uSeed * 57.) * 43758.5453);
    float at = (float(i) + n * .8) / 9.;
    float bend = (cloud(vec2(d * .9 + n * 7., uSeed + float(i) * .13)) - .5) * .22;
    float off = abs(fract(a - at + bend + .5) - .5) * 6.2832 * d;
    float long_ = (.5 + .5 * n) * grown;
    line = max(line, smoothstep(.02 * (1. - d / long_) + .002, 0., off) * step(d, long_));
  }
  float hot = exp(-uAge * 5.);
  float left = 1. - smoothstep(.55, 1., uAge);
  float dark = line * .75 * left;
  o = vec4(vec3(1.9, .62, .1) * line * hot * 1.3 + vec3(.03, .018, .01) * dark, dark);
}`;

const AMBER: Rgb = [1.5, 0.66, 0.16];
const STONES: readonly Rgb[] = [[0.36, 0.25, 0.16], [0.27, 0.19, 0.13], [0.45, 0.32, 0.2]];
const stone = (): Rgb => STONES[Math.floor(Math.random() * STONES.length)];
const DUST: Rgb = [0.46, 0.34, 0.22];

/** Stones that come together to a boulder, which is hurled. */
class Boulder extends Thrown {
  constructor(scene: Scene, from: Box, slight?: boolean) {
    super(scene, from, FLIGHT, slight);
  }

  protected show(layer: Layer, flight: Flying) {
    const { t, f, at, last, step, grown, weak } = flight;
    const { r } = this;
    const flying = f > 0;
    const [dx, dy] = [at.x - last.x, at.y - last.y];
    // It comes closer in the middle of its way: larger, its shade further off.
    const high = flying ? Math.sin(Math.min(f ** 1.75, 1) * Math.PI) : 0;
    const size = r * 1.25 * (0.3 + 0.7 * grown) * (1 + high * 0.5);
    flare(layer, { ...at, w: r, turn: 0 }, AMBER, 0.12 * grown * weak, 10);
    if (!flying)
      times(gathers(flight) ? 2 : 0, () => {
        const a = rand(0, Math.PI * 2);
        const far = rand(2, 4) * r;
        const life = rand(0.22, 0.36);
        layer.speck({ kind: "stone", x: at.x + Math.cos(a) * far, y: at.y + Math.sin(a) * far, vx: (-Math.cos(a) * far) / life, vy: (-Math.sin(a) * far) / life, drag: 0.6, life, size: rand(3, 9), tint: stone() });
      });
    else {
      const many = Math.max(1, Math.round(step / 14));
      times(many, (i) => {
        const [x, y] = [mix(last.x, at.x, i / many), mix(last.y, at.y, i / many)];
        layer.speck({ kind: "smoke", x: x + rand(-0.5, 0.5) * r, y: y + rand(-0.5, 0.5) * r, vx: rand(-20, 20), vy: rand(-20, 20), drag: 1.6, life: rand(0.4, 0.7), size: r * 0.6, grown: r * 1.5, tint: DUST });
        if (Math.random() < 0.7) layer.speck({ kind: "stone", x: x + rand(-0.8, 0.8) * r, y: y + rand(-0.8, 0.8) * r, vx: (dx / step || 0) * rand(60, 260) + rand(-70, 70), vy: (dy / step || 0) * rand(60, 260) + rand(-70, 70), drag: 1.6, fall: 420, life: rand(0.4, 0.7), size: rand(2, 6), tint: stone() });
      });
    }
    layer.draw("boulder", at.x, at.y, [size * 2, size * 2], { uSize: size, uRoll: this.seed * 6 + (flying ? f * 5 : t * 0.5), uPower: clamp(grown * 1.4) * weak, uHeat: 0.55 + 0.25 * Math.sin(t * 9), uSeed: this.seed });
  }
}

/** The boulder strikes: it goes to pieces, dust rolls over the table, and that has cracked. */
class Crash implements Effect {
  private begun: number;
  private seed = Math.random();

  constructor(
    { layer }: Scene,
    private struck: Struck,
  ) {
    this.begun = layer.now;
    const { at, dx, dy, deed, share, size } = struck;
    const { x, y } = at;
    const w = at.w * size;
    const k = w / 100;
    const hard = (deed === "harm" ? 1 : 0.4) * share;
    times(Math.round(38 * hard), (i) => {
      const a = rand(0, Math.PI * 2);
      const speed = rand(140, 620) * k;
      layer.speck({ kind: "stone", x: x + Math.cos(a) * w * 0.15, y: y + Math.sin(a) * w * 0.15, vx: Math.cos(a) * speed + dx * 130 * k, vy: Math.sin(a) * speed + dy * 130 * k - 190 * k, drag: rand(0.9, 1.8), fall: 1050 * k, life: rand(0.6, 1.05), size: (i < 9 ? rand(9, 16) : rand(2.5, 7)) * k, tint: stone() });
    });
    times(Math.round(26 * hard), (i) => {
      const a = (i / 26) * Math.PI * 2 + rand(-0.1, 0.1);
      const speed = rand(230, 420) * k;
      layer.speck({ kind: "smoke", x: x + Math.cos(a) * w * 0.2, y: y + Math.sin(a) * w * 0.2, vx: Math.cos(a) * speed, vy: Math.sin(a) * speed * 0.8, drag: 3.4, fall: -20, life: rand(0.7, 1.25), size: 22 * k, grown: rand(60, 100) * k, tint: DUST });
    });
    times(Math.round(40 * hard), () => {
      const a = rand(0, Math.PI * 2);
      const speed = rand(160, 700) * k;
      layer.speck({ kind: "spark", x, y, vx: Math.cos(a) * speed, vy: Math.sin(a) * speed - 60 * k, drag: rand(2.6, 4), fall: 500, life: rand(0.3, 0.75), size: rand(0.9, 1.8) * k, grown: 0.5, tint: AMBER });
    });
  }

  frame(now: number, layer: Layer) {
    const t = now - this.begun;
    const { at, deed, share, size } = this.struck;
    const { x, y } = at;
    const w = at.w * size;
    flare(layer, at, AMBER, 0.32 * share * Math.exp(-t * 7));
    if (deed === "harm" && t < 1.1) layer.draw("cracks", x, y, [w * 1.5, w * 1.5], { uReach: w * 1.5, uAge: t / 1.1, uSeed: this.seed });
    if (t < 0.4) layer.draw("ring", x, y, [w * 2.2, w * 2.2], { uColor: [0.4, 0.21, 0.08], uReach: w * 2.2, uAge: t / 0.4, uStart: 0.12, uCard: [0, 0], uCardTurn: 0, uSeed: this.seed });
    return t < 1.1;
  }
}

const FLIGHT = 0.46;
const crash = (scene: Scene, struck: Struck) => new Crash(scene, struck);
export const ROCK: Magic = {
  flight: FLIGHT,
  jolt: 13,
  gather: (scene, from, slight) => new Boulder(scene, from, slight),
  spend: (scene, card) => new Shatter(scene, card, { wait: 0, edge: AMBER, pieces: 10, speed: 0.5, fall: 300 }),
  strike: { ...gentle(AMBER, "stone", stone), harm: crash, banish: crash, help: (scene, struck) => new Bless(scene, struck.at, dimmed(AMBER, struck), "ember") },
  // Fewer and heavier pieces.
  slay: (scene, card, { from, wait, over }) => new Shatter(scene, card, { wait, from, edge: AMBER, pieces: 11, speed: 0.75, fall: 1250, crack: 0.04, over }),
};
