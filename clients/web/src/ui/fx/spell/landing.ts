import { clamp, radians, rand, RATIO, times, type Box, type Scene } from "../kit";
import type { Effect, Layer, Rgb, Speck } from "../layer";
import { HEAD } from "../shaders";
import type { Struck } from "./magic";

/*
 * What a spell does to a unit that is not a blow, in the color of the spell: what helps rises up the card, what weakens
 * presses down on it. A blow shakes the table instead and flies apart; each color has its own.
 */

/** A wave of light that runs over a card, streaks behind it. `uUp` 1: from its foot upwards; -1: down, and it darkens what it has passed. `uAge` goes from 0 to 1. */
export const WAVE = `${HEAD}
uniform vec3 uColor;
uniform vec2 uCard;
uniform float uAge, uUp;
void main() {
  vec2 q = vP / uCard;
  float y = q.y * uUp;
  float at = mix(1.15, -2.1, 1. - pow(1. - uAge, 1.7));
  float behind = y - at + (cloud(vec2(q.x * .3 + uSeed, .3)) - .5) * .35;
  float over = smoothstep(1.35, 1., y);
  float side = smoothstep(1.16, .9, abs(q.x));
  float lanes = cloud2(vec2(q.x * .5 + uSeed, vP.y * .0011 + uTime * .22 * uUp));
  float streak = pow(smoothstep(.44, .82, lanes), 1.4);
  float trail = smoothstep(0., .1, behind) * exp(-max(behind, 0.) * 1.15);
  float line = exp(-pow(behind / .045, 2.));
  float left = 1. - smoothstep(.55, 1., uAge);
  float dark = uUp < 0. ? smoothstep(0., .3, behind) * smoothstep(1.04, .98, max(abs(q.x), abs(q.y))) * .5 * left : 0.;
  o = vec4(uColor * (trail * (.1 + streak * 1.25) + line * .8) * side * over * left + vec3(.01, .008, .02) * dark, dark);
}`;

/** Half of what a card takes up on the screen, lying on its side or not. */
export const extent = ({ w, turn }: Box): [number, number] => (Math.abs(Math.sin(radians(turn))) > 0.5 ? [(w * RATIO) / 2, w / 2] : [w / 2, (w * RATIO) / 2]);

abstract class Touch implements Effect {
  protected begun: number;
  private seed = Math.random();
  protected half: [number, number];

  constructor(
    { layer }: Scene,
    protected at: Box,
    protected color: Rgb,
    private lasts: number,
    private up: 1 | -1,
  ) {
    this.begun = layer.now;
    this.half = extent(at);
  }

  frame(now: number, layer: Layer) {
    const { at, color, half } = this;
    const t = now - this.begun;
    const age = t / this.lasts;
    if (age >= 1) return false;
    const tall = half[1] * (this.up > 0 ? 2.2 : 1.3);
    layer.draw("wave", at.x, at.y, [half[0] * 1.3, tall], { uColor: color, uCard: half, uAge: age, uUp: this.up, uSeed: this.seed });
    const rim = Math.sin(clamp(age * 1.25) * Math.PI);
    layer.draw("shine", at.x, at.y, [half[0] + 40, half[1] + 40], { uColor: color, uCard: half, uRound: at.w * 0.05, uRim: rim * (this.up > 0 ? 0.85 : 0.35), uGleam: this.up > 0 ? clamp(age * 1.6) : 0, uFlash: 0 });
    const glow = rim * (this.up > 0 ? 0.24 : 0.1);
    layer.draw("light", at.x, at.y, [at.w * 2.4, at.w * 2.4], { uColor: color.map((c) => c * glow), uReach: at.w * 2.4 });
    this.more(layer, t, age);
    return true;
  }

  protected abstract more(layer: Layer, t: number, age: number): void;
}

/** It gets better: light rises over the unit and takes sparks of the spell with it. */
export class Bless extends Touch {
  constructor(
    scene: Scene,
    at: Box,
    color: Rgb,
    private kind: Speck["kind"],
    private tint = () => color,
  ) {
    super(scene, at, color, 1, 1);
  }

  protected more(layer: Layer, _t: number, age: number) {
    if (age > 0.6) return;
    const { at, half } = this;
    const k = at.w / 100;
    times(2, () => {
      const x = rand(-1.05, 1.05);
      const glint = Math.random() > 0.6;
      layer.speck({ kind: glint ? "glint" : this.kind, x: at.x + x * half[0], y: at.y + rand(-0.2, 1) * half[1], vx: x * rand(0, 26) * k, vy: rand(-190, -80) * k, drag: 1.1, fall: -40, life: rand(0.6, 1.1), size: rand(4, 9) * k, grown: 2 * k, tint: glint ? this.color : this.tint(), stray: 8 });
    });
  }
}

/** It gets worse: it is pressed down, and what comes off it falls. */
export class Press extends Touch {
  constructor(
    scene: Scene,
    at: Box,
    color: Rgb,
    private kind: Speck["kind"],
    private tint = () => color,
  ) {
    super(scene, at, color, 0.9, -1);
  }

  protected more(layer: Layer, _t: number, age: number) {
    if (age > 0.5) return;
    const { at, half } = this;
    const k = at.w / 100;
    times(2, () => {
      const x = rand(-1, 1);
      layer.speck({ kind: this.kind, x: at.x + x * half[0], y: at.y + (age * 4 - 1) * half[1], vx: x * rand(0, 60) * k, vy: rand(20, 110) * k, drag: 1.4, fall: 260 * k, life: rand(0.4, 0.8), size: rand(1.5, 5) * k, grown: k, tint: this.tint(), stray: 3 });
    });
  }
}

/** It goes elsewhere: a breath of light where it lay. */
class Lift implements Effect {
  private begun: number;

  constructor(
    { layer }: Scene,
    private at: Box,
    private color: Rgb,
    kind: Speck["kind"],
    tint = () => color,
  ) {
    this.begun = layer.now;
    const half = extent(at);
    const k = at.w / 100;
    times(22, () => {
      const [x, y] = [rand(-1, 1), rand(-1, 1)];
      layer.speck({ kind: Math.random() < 0.3 ? "glint" : kind, x: at.x + x * half[0], y: at.y + y * half[1], vx: x * rand(30, 110) * k, vy: y * rand(20, 90) * k - 40 * k, drag: 1.8, fall: -30, life: rand(0.4, 0.9), size: rand(2, 6) * k, grown: 1.5 * k, tint: tint(), stray: 6 });
    });
  }

  frame(now: number, layer: Layer) {
    const t = now - this.begun;
    const half = extent(this.at);
    layer.draw("shine", this.at.x, this.at.y, [half[0] + 40, half[1] + 40], { uColor: this.color, uCard: half, uRound: this.at.w * 0.05, uRim: 0.7 * Math.exp(-t * 7), uGleam: 0, uFlash: 0.35 * Math.exp(-t * 14) });
    flare(layer, this.at, this.color, 0.14 * Math.exp(-t * 7), 3.4);
    return t < 0.6;
  }
}

/** Light on the table that dies away; `out` for how strong it still is. */
export function flare(layer: Layer, { x, y, w }: Box, color: Rgb, strength: number, reach = 5) {
  layer.draw("light", x, y, [w * reach, w * reach], { uColor: color.map((c) => c * strength), uReach: w * reach });
}

/** The light of an ability is weaker than that of a spell, on a card that is as large. */
export const dimmed = (color: Rgb, { size }: Struck): Rgb => [color[0] * size, color[1] * size, color[2] * size];

/** What most colors do alike, each in its own light. */
export const gentle = (color: Rgb, kind: Speck["kind"], tint?: () => Rgb) => ({
  weaken: (scene: Scene, struck: Struck) => new Press(scene, struck.at, dimmed(color, struck), kind, tint),
  move: (scene: Scene, struck: Struck) => new Lift(scene, struck.at, dimmed(color, struck), kind, tint),
  touch: (scene: Scene, struck: Struck) => new Lift(scene, struck.at, dimmed(color, struck), kind, tint),
  help: (scene: Scene, struck: Struck) => new Bless(scene, struck.at, dimmed(color, struck), kind, tint),
});
