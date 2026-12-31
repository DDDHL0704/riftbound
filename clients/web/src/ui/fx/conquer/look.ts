import { clamp, mix, out, radians, ramp, rand, times, type Scene } from "../kit";
import type { Effect, Rgb } from "../layer";
import { HEAD } from "../shaders";

type Point = { x: number; y: number };
/** A middle, and half the width and height around it. */
type Area = Point & { half: [number, number] };
/** A battlefield and the card in it, which is not in its middle where there is little room. */
export type Field = Area & { card: Area };

/** Each side's own colour (styles/base.css: brass, glacier), as light. */
export const SIDE = { me: [1.25, 0.8, 0.28] as Rgb, opp: [0.3, 0.82, 1.3] as Rgb };

/** A pillar of light crossing a battlefield to the right, and what it leaves lit behind it. */
export const PILLAR = `${HEAD}
uniform vec3 uColor;
uniform vec2 uField;
uniform float uBeam, uOn, uWake, uUnit;
void main() {
  vec2 p = vP / uUnit, size = uField / uUnit;
  float x = p.x - uBeam / uUnit;
  // Light streams up in it, in strands.
  float strands = cloud2(vec2(p.x * .011 + uSeed, p.y * .0011 + uTime * 1.1));
  float body = exp(-x * x / 26.) * 2. + exp(-x * x / 700.) * (.25 + 1.3 * smoothstep(.36, .72, strands)) + exp(-abs(x) / 50.) * .3 * smoothstep(150., 60., abs(x));
  // It reaches out over both ends of the battlefield, and thins out there.
  float ends = smoothstep(size.y + 96., size.y - 60., abs(p.y));
  float behind = max(-x, 0.) / size.x;
  float passed = smoothstep(-2., 6., -x);
  float off = outside(p, size, 14.);
  // The ground it has passed: drawn out along its way, brightest right behind it.
  float drawn = smoothstep(.42, .8, cloud(vec2(p.x * .0009 - uTime * .12, p.y * .0072 + uSeed))) + .6 * smoothstep(.5, .85, cloud2(vec2(p.x * .0016 - uTime * .2, p.y * .017)));
  float ground = smoothstep(1., -1., off) * (exp(-behind * 2.6) * (.12 + .75 * drawn) + .05);
  float rim = (exp(-abs(off) / 1.6) * 1.1 + exp(-abs(off) / 9.) * .3) * exp(-behind * .55);
  o = vec4(uColor * (body * ends * uOn + (ground + rim) * passed * uWake), 0.);
}`;

/** A light flying along a curve (`uA` to `uC`, bent towards `uB`), drawn out from `uTail` to `uHead`, both from 0 to 1. */
export const STREAK = `${HEAD}
uniform vec3 uColor;
uniform vec2 uA, uB, uC;
uniform float uHead, uTail, uWide;
vec2 on(float t) { return mix(mix(uA, uB, t), mix(uB, uC, t), t); }
void main() {
  // The nearest place of the curve: first roughly, then closer in on it.
  float at = uHead, least = 1e9;
  for (int i = 0; i <= 10; i++) {
    float t = mix(uTail, uHead, float(i) / 10.);
    vec2 q = on(t) - vP;
    float d = dot(q, q);
    if (d < least) { least = d; at = t; }
  }
  float step_ = (uHead - uTail) / 20.;
  for (int i = 0; i < 5; i++) {
    vec2 a = on(max(at - step_, uTail)) - vP, b = on(min(at + step_, uHead)) - vP;
    float da = dot(a, a), db = dot(b, b);
    if (min(da, db) < least) { at = da < db ? max(at - step_, uTail) : min(at + step_, uHead); least = min(da, db); }
    else step_ *= .5;
  }
  float d = sqrt(least);
  float along = clamp((at - uTail) / max(uHead - uTail, .001), 0., 1.);
  float wide = uWide * mix(.2, 1., along * along);
  float torn = .55 + .9 * smoothstep(.3, .75, cloud(vec2(at * 1.7 - uTime * .8, d * .004 + uSeed)));
  float strand = exp(-pow(d / (wide * .32), 2.)) * 1.9 + exp(-d / wide) * .55 * torn;
  float head = length(vP - on(uHead));
  o = vec4(uColor * (strand * pow(along, 1.5) + exp(-pow(head / (uWide * .9), 2.)) * 2.6 + exp(-head / (uWide * 2.6)) * .5), 0.);
}`;

/** How long the pillar takes to cross, and when it is over the middle: it comes in fast and slows down. */
const CROSS = 0.62;
/** At this time it is at the card, and what it tells is told. */
export const MIDDLE = CROSS * (1 - 0.5 ** (1 / 3));
/** What it lit glows on for so long. */
const AFTER = 0.75;

/** A battlefield is conquered: a pillar of light in its new side's colour crosses it, away from the score column, where the point goes. */
export class Pillar implements Effect {
  private begun: number;
  private color: Rgb;
  private told = false;
  private field: Field;
  private last: number;

  constructor(
    private scene: Scene,
    /** Where it is now: the rows of a small screen change their height with the turn and with what can be done in it. */
    private place: () => Field,
    mine: boolean,
    private crossed: () => void,
    wait: number,
  ) {
    this.begun = scene.layer.now + wait;
    this.color = mine ? SIDE.me : SIDE.opp;
    this.field = place();
    this.last = -this.reach;
  }

  private get unit() {
    return clamp(this.field.half[0] / 218);
  }
  /** From this far outside to as far outside on the other side. */
  private get reach() {
    return this.field.half[0] * 1.06;
  }

  frame(now: number) {
    const t = now - this.begun;
    if (t < 0) return true;
    this.field = this.place();
    const { x, y, half, card } = this.field;
    const { layer, camera } = this.scene;
    const { color, unit } = this;
    const beam = mix(-this.reach, this.reach, out(t / CROSS));
    if (!this.told && t >= MIDDLE) {
      this.told = true;
      camera.jolt(x, y, 4);
      layer.speck({ kind: "glint", x: card.x, y: card.y, vx: 0, vy: 0, life: 0.5, size: card.half[0] * 0.9, grown: card.half[0] * 0.3, tint: color });
      this.crossed();
    }
    const on = ramp(t, 0, 0.05) * (1 - ramp(t, CROSS * 0.5, CROSS * 0.86));
    const wake = ramp(t, 0, 0.1) * (1 - ramp(t, CROSS * 0.8, CROSS + AFTER));
    layer.draw("pillar", x, y, [half[0] + 160 * unit, half[1] + 96 * unit], { uColor: color, uField: half, uBeam: beam, uOn: on, uWake: wake, uUnit: unit });
    const reach = half[0] * 1.2;
    layer.draw("light", x + beam, y, [reach, reach], { uColor: color.map((c) => c * 0.3 * on), uReach: reach });
    if (on > 0.05) this.shed(beam);
    return t < CROSS + AFTER;
  }

  /** What it stirs up on its way rises: as many for each stretch, however fast it goes. */
  private shed(beam: number) {
    const { layer } = this.scene;
    const { x, y, half } = this.field;
    const { color, unit } = this;
    const from = this.last;
    this.last = beam;
    times(Math.round((Math.abs(beam - from) / this.reach) * 60), (i) =>
      layer.speck({
        kind: i % 4 ? "ember" : i % 8 ? "spark" : "glint",
        x: x + mix(from, beam, Math.random()) + rand(-6, 6) * unit,
        y: y + rand(-1, 1) * half[1],
        vx: rand(10, 90) * unit,
        vy: -rand(40, 260) * unit,
        drag: rand(1.6, 3),
        fall: -30,
        life: rand(0.4, 1.15),
        size: (i % 4 ? rand(2.5, 6) : i % 8 ? 1.1 : rand(6, 12)) * unit,
        grown: 1,
        tint: color,
        stray: 8,
      }),
    );
  }
}

/** A battlefield is held: the light its card stands in swells once and dies down. */
export class Guard implements Effect {
  private begun: number;
  private color: Rgb;
  private told = false;

  constructor(
    private scene: Scene,
    private place: () => Field,
    mine: boolean,
    private shown: () => void,
  ) {
    this.begun = scene.layer.now;
    this.color = mine ? SIDE.me : SIDE.opp;
  }

  frame(now: number) {
    const t = now - this.begun;
    const { x, y, half: card } = this.place().card;
    const { layer } = this.scene;
    const { color } = this;
    if (!this.told) {
      this.told = true;
      this.shown();
      times(26, (i) => {
        const side = i % 2 ? 1 : -1;
        layer.speck({ kind: i % 5 ? "ember" : "glint", x: x + side * card[0] * rand(0.4, 1.15), y: y + card[1] * rand(0.2, 1.1), vx: side * rand(2, 22), vy: -rand(40, 130), drag: 1.4, fall: -20, life: rand(0.6, 1.3), wait: rand(0, 0.25), size: rand(3, 6), grown: 1, tint: color, stray: 10 });
      });
    }
    const swell = ramp(t, 0, 0.16) * (1 - ramp(t, 0.3, 0.95));
    const reach = card[0] * 2.6;
    layer.draw("light", x, y, [reach, reach], { uColor: color.map((c) => c * 0.3 * swell), uReach: reach });
    // Its rim alone: the words of the turn's banner lie over its face.
    layer.draw("shine", x, y, [card[0] + 60, card[1] + 60], { uColor: color, uCard: card, uRound: 9, uRim: swell, uGleam: 0, uFlash: 0 });
    if (t < 0.7) layer.draw("ring", x, y, [reach, reach], { uColor: color.map((c) => c * 0.6), uCard: card, uCardTurn: 0, uReach: reach, uAge: t / 0.7, uStart: 0.42, uSeed: 0.37 });
    return t < 0.95;
  }
}

/** A point: light leaves the battlefield, runs along the score column and strikes the number. */
export class Streak implements Effect {
  private begun: number;
  private color: Rgb;
  private there = false;
  private from!: Point;
  private bend!: Point;

  constructor(
    private scene: Scene,
    /** Asked for as it leaves. */
    private source: () => Point,
    private to: Point,
    mine: boolean,
    /** When it leaves and when it gets there, in seconds from now. */
    private leaves: number,
    private lands: number,
    private struck: () => void,
  ) {
    this.begun = scene.layer.now;
    this.color = mine ? SIDE.me : SIDE.opp;
  }

  private leave() {
    const { to } = this;
    const from = (this.from = this.source());
    // First across to the column, then along it.
    this.bend = { x: mix(to.x, from.x, 0.06), y: mix(from.y, to.y, 0.12) };
  }

  private at(k: number): Point {
    const { from: a, bend: b, to: c } = this;
    const one = (of: "x" | "y") => mix(mix(a[of], b[of], k), mix(b[of], c[of], k), k);
    return { x: one("x"), y: one("y") };
  }

  frame(now: number) {
    const t = now - this.begun;
    const { layer } = this.scene;
    const flight = this.lands - this.leaves;
    const gone = t - this.leaves;
    if (gone < 0) return true;
    if (!this.from) this.leave();
    const { color, from, to, bend } = this;
    if (t >= this.lands && !this.there) {
      this.there = true;
      this.burst();
      this.struck();
    }
    const k = clamp(gone / flight);
    const head = k ** 1.35;
    // What it draws after itself runs into the number, too.
    const tail = Math.min(1, Math.max(0, k * 1.3 - 0.58) + Math.max(0, gone - flight) * 5);
    if (tail < 1) {
      const pad = 60;
      const [x0, x1] = [Math.min(from.x, to.x, bend.x) - pad, Math.max(from.x, to.x, bend.x) + pad];
      const [y0, y1] = [Math.min(from.y, to.y, bend.y) - pad, Math.max(from.y, to.y, bend.y) + pad];
      const [x, y] = [(x0 + x1) / 2, (y0 + y1) / 2];
      const own = (p: Point) => [p.x - x, p.y - y];
      layer.draw("streak", x, y, [(x1 - x0) / 2, (y1 - y0) / 2], { uColor: color, uA: own(from), uB: own(bend), uC: own(to), uHead: head, uTail: tail, uWide: this.there ? 9 * (1 - tail) + 2 : 13 });
    }
    if (!this.there) {
      const p = this.at(head);
      times(3, (i) => layer.speck({ kind: i ? "ember" : "spark", x: p.x + rand(-5, 5), y: p.y + rand(-5, 5), vx: rand(-46, 46), vy: rand(-46, 46), drag: 2.4, fall: 50, life: rand(0.3, 0.8), size: i ? rand(2.5, 5) : 1, grown: 0.8, tint: color }));
    }
    const since = t - this.lands;
    if (since >= 0) {
      const left = 1 - clamp(since / 0.55);
      layer.draw("light", to.x, to.y, [170, 170], { uColor: color.map((c) => c * 1.1 * left * left), uReach: 170 });
      layer.draw("ring", to.x, to.y, [120, 120], { uColor: color, uCard: [0, 0], uCardTurn: 0, uReach: 120, uAge: 1 - left, uStart: 0.12, uSeed: 0.61 });
    }
    return since < 0.55;
  }

  /** Away from the edge of the screen the column lies at. */
  private burst() {
    const { layer } = this.scene;
    const { to, color } = this;
    times(46, (i) => {
      const a = radians(rand(-105, 105));
      const speed = rand(60, 420);
      layer.speck({ kind: i % 3 ? "spark" : i % 6 ? "ember" : "glint", x: to.x, y: to.y, vx: Math.cos(a) * speed, vy: Math.sin(a) * speed, drag: rand(2.6, 4.4), fall: 60, life: rand(0.3, 0.8), size: i % 3 ? rand(0.8, 1.5) : rand(3, 8), grown: 0.6, tint: color });
    });
  }
}
