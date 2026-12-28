import { Haze } from "./haze";
import { clamp, EMBER, HOT, out, place, radians, ramp, rand, RATIO, times, type Box, type Scene } from "./kit";
import type { Effect, Layer } from "./layer";
import type { Remains } from "./remains";
import { HEAD } from "./shaders";

/*
 * A card that burns away. The pictures of cards come from a server that does not let a page read them, so WebGL cannot
 * have them; an ordinary canvas can still draw them. So the card is drawn there and cut by a map of when the fire comes
 * to each place, and the glowing edge is drawn over it from the same map (BURN): the two meet exactly.
 */

/**
 * What burns on a card: a bright line where it is being eaten away, sparks behind that, and flames rising from it.
 * `uMap` says when the fire comes to each place of the card (burnMap), `uGone` how far it is; the card itself is cut by
 * the same map, so the line lies on its edge.
 */
export const BURN = `${HEAD}
uniform sampler2D uMap;
uniform vec2 uCard;
uniform float uCardTurn, uGone, uTall;
/** How long until the fire is here: below 0 it has passed. Far off the card, never. */
float until(vec2 p) {
  float c = cos(-uCardTurn), s = sin(-uCardTurn);
  vec2 at = (mat2(c, s, -s, c) * p) / uCard * .5 + .5;
  if (min(at.x, at.y) < 0. || max(at.x, at.y) > 1.) return 9.;
  return texture(uMap, at).r - uGone;
}
float front(vec2 p) {
  float u = until(p);
  return u > 8. ? 0. : exp(-pow(max(u, 0.) / .05, 2.)) * smoothstep(-.17, -.005, u);
}
void main() {
  float live = smoothstep(0., .06, uGone) * (1. - smoothstep(1., 1.16, uGone));
  float u = until(vP);
  float line = 0.;
  if (u < 8.) {
    line = exp(-pow(u / .016, 2.)) * 1.25 + exp(-pow(max(u, 0.) / .06, 2.)) * smoothstep(-.02, .0, u) * .42;
    float bits = smoothstep(.62, .8, cloud2(vP * .021 + uSeed));
    line += bits * smoothstep(-.3, -.01, u) * step(u, 0.) * .85;
  }
  float tongue = 0.;
  // Each pixel looks from a little elsewhere, or the steps would show.
  float shift = fract(52.98 * fract(dot(gl_FragCoord.xy, vec2(.0671, .00584))));
  for (int i = 0; i < 16; i++) {
    float k = (float(i) + shift) / 16.;
    float sway = (cloud(vec2(vP.x * .006 + uSeed, vP.y * .0045 + uTime * .75 + k * .12)) - .5) * 46. * k;
    tongue = max(tongue, front(vP + vec2(sway, k * uTall)) * (1. - k * .92));
  }
  float lick = cloud(vec2(vP.x * .011 + uSeed, vP.y * .0068 + uTime * 1.05)) * .6 + cloud2(vec2(vP.x * .017, vP.y * .01 + uTime * 1.5)) * .4;
  float heat = smoothstep(.25, 1.1, tongue * (.2 + lick * 1.5)) * .95;
  o = vec4((flame(heat) + flame(line)) * live, 0.);
}`;

/** The map's own size; it is stretched over the card. */
export const MAP_W = 96;
export const MAP_H = 134;

/** Smooth random hills, 0 to 1. */
function hills(seed: number) {
  const at = (x: number, y: number) => {
    const n = Math.sin(x * 127.1 + y * 311.7 + seed * 74.7) * 43758.5453;
    return n - Math.floor(n);
  };
  const ease = (t: number) => t * t * (3 - 2 * t);
  return (x: number, y: number) => {
    const [i, j] = [Math.floor(x), Math.floor(y)];
    const [u, v] = [ease(x - i), ease(y - j)];
    const top = at(i, j) + (at(i + 1, j) - at(i, j)) * u;
    const foot = at(i, j + 1) + (at(i + 1, j + 1) - at(i, j + 1)) * u;
    return top + (foot - top) * v;
  };
}

/** One stretch of rough ground for all cards, made once: each burns over a part of it. Making it anew for every card would hold up the page when several burn at once. */
const SPARE = 160;
const GROUND_W = MAP_W + SPARE;
let ground: Float32Array | null = null;
export function makeGround() {
  if (ground) return ground;
  const rough = hills(7);
  ground = new Float32Array(GROUND_W * (MAP_H + SPARE));
  for (let at = 0; at < ground.length; at++) {
    const [u, v] = [(at % GROUND_W) / MAP_W, Math.floor(at / GROUND_W) / MAP_W];
    for (let k = 0, many = 3.2, share = 0.425; k < 4; k++, many *= 2.1, share *= 0.55) ground[at] += rough(u * many + k * 9, v * many + k * 5) * share;
  }
  return ground;
}

/** When the fire comes to each place, from 0 (where it was lit, at `x`, `y` of the card's width and height) to 1 (the last bit left). `seed`, 0 to 1, is the ground it burns over. */
export function burnMap(x: number, y: number, seed: number): Float32Array {
  const rough = makeGround();
  const from = Math.floor(seed * SPARE) * GROUND_W + Math.floor(((seed * 61) % 1) * SPARE);
  const map = new Float32Array(MAP_W * MAP_H);
  let [least, most] = [Infinity, -Infinity];
  for (let j = 0; j < MAP_H; j++)
    for (let i = 0; i < MAP_W; i++) {
      const [across, down] = [(i + 0.5) / MAP_W - x, (j + 0.5 - y * MAP_H) / MAP_W];
      const n = Math.sqrt(across * across + down * down) + rough[from + j * GROUND_W + i];
      map[j * MAP_W + i] = n;
      if (n < least) least = n;
      if (n > most) most = n;
    }
  for (let i = 0; i < map.length; i++) map[i] = (map[i] - least) / (most - least);
  return map;
}

/** The card's picture on a canvas of its own size, less what has burnt. */
export class PaperCard {
  readonly canvas = document.createElement("canvas");
  private map2 = Object.assign(document.createElement("canvas"), { width: MAP_W, height: MAP_H });
  private pixels = new ImageData(MAP_W, MAP_H);

  constructor(
    private image: HTMLImageElement,
    private w: number,
    private round: number,
    private map: Float32Array,
  ) {
    const sharp = Math.min(window.devicePixelRatio, 2);
    Object.assign(this.canvas, { width: Math.round(w * sharp), height: Math.round((w * MAP_H * sharp) / MAP_W) });
    for (let i = 0; i < this.map.length; i++) this.pixels.data.set([16, 8, 6], i * 4);
    this.draw(-1);
  }

  /** `gone` is how far the fire is on the map. */
  draw(gone: number) {
    const { width, height } = this.canvas;
    const c = this.canvas.getContext("2d")!;
    c.globalCompositeOperation = "source-over";
    c.clearRect(0, 0, width, height);
    c.save();
    c.beginPath();
    c.roundRect(0, 0, width, height, (this.round * width) / this.w);
    c.clip();
    // As object-fit: cover does.
    const { naturalWidth: iw, naturalHeight: ih } = this.image;
    if (iw) {
      const k = Math.max(width / iw, height / ih);
      c.drawImage(this.image, (width - iw * k) / 2, (height - ih * k) / 2, iw * k, ih * k);
    }
    c.restore();
    if (gone < 0) return;
    // Scorched ahead of the fire, then cut where it has been.
    this.layer(c, "source-atop", (until) => (until > 0.15 ? 0 : 0.92 * clamp(1 - until / 0.15) ** 1.4), gone);
    this.layer(c, "destination-in", (until) => clamp(until / 0.014 + 0.5), gone);
  }

  private layer(c: CanvasRenderingContext2D, how: GlobalCompositeOperation, alpha: (until: number) => number, gone: number) {
    const { data } = this.pixels;
    for (let i = 0; i < this.map.length; i++) data[i * 4 + 3] = 255 * alpha(this.map[i] - gone);
    this.map2.getContext("2d")!.putImageData(this.pixels, 0, 0);
    c.globalCompositeOperation = how;
    c.imageSmoothingQuality = "high";
    c.drawImage(this.map2, 0, 0, this.canvas.width, this.canvas.height);
  }
}

type Burning = {
  /** Seconds until it catches fire, and how long it burns. */
  wait: number;
  lasts: number;
  /** Where it is lit, in shares of its width and height. */
  lit: readonly [number, number];
  /** It moves up by so much while it burns. */
  lift?: number;
  over?: () => void;
};

/** A card that is no longer on the board burns away where it lay, from where it was hit. */
export class Burn implements Effect {
  private begun: number;
  private el = document.createElement("div");
  private paper: PaperCard;
  private map: Float32Array;
  private picture: WebGLTexture;
  private seed = Math.random();
  private blow: [number, number] = [0, 0];
  private air: Haze;
  private cooled = false;

  constructor(
    private scene: Scene,
    private card: Remains,
    private how: Burning,
  ) {
    const { layer, cards } = scene;
    this.begun = layer.now + how.wait;
    this.map = burnMap(how.lit[0], how.lit[1], this.seed);
    this.picture = layer.picture(this.map, MAP_W);
    this.paper = new PaperCard(card.image, card.box.w, card.round, this.map);
    this.el.className = "gpufx__card";
    this.el.style.width = `${card.box.w}px`;
    this.air = new Haze(cards, layer);
    this.el.append(this.paper.canvas);
    cards.append(this.el, ...(card.marks ? [card.marks] : []));
    this.move(card.box);
  }

  /** Its numbers stay upright on a card that lies on its side. */
  private move(at: Box) {
    place(this.el, at);
    if (this.card.marks) place(this.card.marks, { ...at, turn: 0 });
  }

  /** The way of the blow that lit it: the card gives way. */
  hit(dx: number, dy: number) {
    this.blow = [dx, dy];
  }

  frame(now: number, layer: Layer) {
    const t = now - this.begun;
    if (t < 0) return true;
    const { box, marks } = this.card;
    const { lasts, lift = 0 } = this.how;
    const back = Math.exp(-t * 7) * Math.sin(Math.min(t * 16, Math.PI * 3)) * 15;
    const at = { ...box, x: box.x + this.blow[0] * back, y: box.y + this.blow[1] * back - lift * out(t / lasts), turn: box.turn + this.blow[0] * back * 0.35 };
    const gone = 1.18 * clamp(t / lasts) ** 1.15;
    const half: [number, number] = [box.w / 2, (box.w * RATIO) / 2];
    const turn = radians(at.turn);
    if (gone < 1.18) {
      this.move(at);
      this.paper.draw(gone);
      this.air.show(at.x, at.y - box.w * 0.5, box.w * 2, box.w * 2.4, now, Math.sin(clamp(gone) * Math.PI));
      if (marks) marks.style.opacity = String(1 - ramp(t, 0.18, 0.5));
      if (t < 0.4) layer.draw("shine", at.x, at.y, [half[0] + 40, half[1] + 40], { uColor: [1.5, 0.72, 0.26], uCard: half, uRound: this.card.round, uRim: 0.55 * Math.exp(-t * 9), uGleam: 0, uFlash: 0 }, turn);
      const tall = box.w * 0.46;
      const [w, h] = [Math.max(...half) + tall, Math.max(...half) + tall];
      layer.draw("light", at.x, at.y, [box.w * 2.6, box.w * 2.6], { uColor: [0.36, 0.14, 0.03].map((c) => c * Math.sin(clamp(gone) * Math.PI)), uReach: box.w * 2.6 });
      layer.draw("burn", at.x, at.y, [w, h], { uMap: this.picture, uCard: half, uCardTurn: turn, uGone: gone, uTall: tall, uSeed: this.seed });
      this.shed(layer, at, gone);
      return true;
    }
    if (!this.cooled) {
      this.cooled = true;
      this.how.over?.();
      if (!lift) this.leave(layer, box);
    }
    return false;
  }

  /** Embers and ash come off where the fire is now. */
  private shed(layer: Layer, at: Box, gone: number) {
    const [c, s] = [Math.cos(radians(at.turn)), Math.sin(radians(at.turn))];
    const k = at.w / 100;
    times(26, () => {
      const i = Math.floor(Math.random() * this.map.length);
      if (Math.abs(this.map[i] - gone) > 0.03) return;
      const [u, v] = [((i % MAP_W) / MAP_W - 0.5) * at.w, (Math.floor(i / MAP_W) / (this.map.length / MAP_W) - 0.5) * at.w * RATIO];
      const [x, y] = [at.x + u * c - v * s, at.y + u * s + v * c];
      const ash = Math.random() < 0.24;
      layer.speck({ kind: ash ? "ash" : "ember", x, y, vx: rand(-46, 46) * k, vy: rand(-170, -40) * k, drag: 0.9, fall: ash ? -24 : -70, life: rand(0.7, 1.9), size: ash ? rand(2, 5) * k : rand(3, 7.5) * k, grown: ash ? 1.5 : 2, tint: Math.random() < 0.4 ? HOT : EMBER, stray: 24 });
    });
  }

  /** A few embers glow on where it lay. */
  private leave(layer: Layer, { x, y, w }: Box) {
    times(26, () =>
      layer.speck({ kind: "ember", x: x + rand(-0.42, 0.42) * w, y: y + rand(-0.3, 0.6) * w, vx: rand(-6, 6), vy: rand(-22, 2), drag: 0.8, fall: -7, life: rand(0.7, 2.1), size: rand(3, 7) * (w / 100), grown: 1.5, tint: EMBER, stray: 9 }),
    );
  }

  end() {
    this.el.remove();
    this.card.marks?.remove();
    this.air.remove();
    this.scene.layer.drop(this.picture);
    if (!this.cooled) this.how.over?.();
  }
}
