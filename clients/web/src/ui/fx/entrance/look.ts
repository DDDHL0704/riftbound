import { fetchOriginal, smallArt } from "../../../game/art";
import { clamp, inOut, mix, out, place, radians, ramp, rand, RATIO, times, type Box, type Scene } from "../kit";
import type { Effect, Layer, Rgb } from "../layer";
import { HEAD } from "../shaders";

/** Beams from behind a card, which hides their root. */
export const RAYS = `${HEAD}
uniform vec3 uColor;
uniform vec2 uCard;
uniform float uReach, uCardTurn, uRound;
void main() {
  float d = length(vP) / uReach;
  vec2 way = vP / max(length(vP), 1.);
  float wide = cloud(way * .21 + vec2(uTime * .035, uSeed));
  float thin = cloud2(way * .43 - vec2(uSeed, uTime * .05));
  float beam = pow(smoothstep(.42, .86, wide), 1.6) * 1.1 + pow(smoothstep(.5, .92, thin), 2.) * .8;
  float c = cos(-uCardTurn), s = sin(-uCardTurn);
  float off = outside(mat2(c, s, -s, c) * vP, uCard, uRound);
  float fall = pow(max(1. - d, 0.), 1.7);
  float veil = exp(-max(off, 0.) / (uReach * .16));
  o = vec4(uColor * (beam * fall * 1.7 + veil * .4) * smoothstep(-1., 2., off), 0.);
}`;

const GOLD: Rgb = [1.25, 0.78, 0.3];
const PALE: Rgb = [1.3, 1.08, 0.72];

const RISE = 0.36;
/** From the burst of light to the moment it strikes the table. */
const SHOWN = 0.62;
const WIND_UP = 0.13;
const FALL = 0.13;
const DOWN = SHOWN + WIND_UP;

/**
 * It rises out of the hand to the middle of the table, large; light breaks out from behind it, and it slams down into
 * its place. When something else happens it falls right away, and once the player does something it is down.
 */
export class Entrance implements Effect {
  private begun: number;
  private burst: number;
  private struck = false;
  private el = document.createElement("div");
  private top: Box;
  private base: number;
  private opened = false;
  /** Where the card is, and how large. */
  private at: Box;
  private scale: number;
  /** Where it falls from. */
  private from: Box;
  private high = 1.1;
  /** How much closer the table is than at rest. */
  private near = 0;

  constructor(
    private scene: Scene,
    image: string,
    private hand: Box,
    /** Where the unit is now; null once it is not in play any more. */
    private slot: () => Box | null,
    private landed: () => void,
  ) {
    this.begun = scene.layer.now;
    this.burst = this.begun + RISE - 0.04;
    // Large, but with room above and below, and not over the hand.
    const w = Math.min(window.innerHeight * 0.3, window.innerWidth * 0.2);
    const board = document.querySelector(".fields")?.getBoundingClientRect() ?? new DOMRect(0, 0, window.innerWidth, window.innerHeight);
    const middle = scene.camera.still({ x: board.x + board.width / 2, y: board.y + board.height * 0.52 });
    this.top = { x: mix(hand.x, middle.x, 0.6), y: middle.y, w, turn: 0 };
    this.from = { ...this.top, y: this.top.y - 22, turn: -4 };
    this.base = w;
    this.at = hand;
    this.scale = hand.w / w;
    this.el.className = "gpufx__card";
    this.el.style.width = `${w}px`;
    const picture = document.createElement("img");
    picture.src = smallArt(image);
    fetchOriginal(image, () => (picture.src = image));
    this.el.append(picture);
    scene.cards.append(this.el);
    place(this.el, hand, this.scale);
    this.gather();
  }

  /** Something else is to be seen: it falls into its place now, from wherever it is. */
  hurry() {
    const { now } = this.scene.layer;
    if (now - this.burst >= SHOWN) return;
    this.from = this.at;
    this.high = this.scale;
    this.burst = now - DOWN;
    this.opened = true;
  }

  /** The player is about to use the table: the unit itself shows this very moment. Nothing shakes under the pointer. */
  land() {
    const end = this.slot();
    if (this.struck || !end) return;
    this.burst = this.scene.layer.now - DOWN - FALL;
    this.touchDown();
    this.dust(end);
  }

  private touchDown() {
    this.struck = true;
    this.el.remove();
    this.landed();
  }

  /** Light streams in from all sides. */
  private gather() {
    const { layer } = this.scene;
    const { x, y, w } = this.top;
    times(70, (i) => {
      const a = rand(0, Math.PI * 2);
      const r = rand(1.1, 2) * w;
      const life = rand(0.3, 0.5);
      const speed = (r / life) * 1.15;
      layer.speck({ kind: i % 3 ? "ember" : "spark", x: x + Math.cos(a) * r, y: y + Math.sin(a) * r, vx: -Math.cos(a) * speed, vy: -Math.sin(a) * speed, drag: 1.2, life, wait: rand(0, 0.34), size: i % 3 ? rand(3, 7) : 1.3, tint: GOLD });
    });
  }

  private open() {
    const { layer } = this.scene;
    const { x, y, w } = this.top;
    const h = w * RATIO;
    times(130, () => {
      // From the card's outline, away from its middle.
      const a = rand(0, Math.PI * 2);
      const [cx, cy] = [Math.cos(a), Math.sin(a)];
      const edge = Math.min(w / 2 / Math.max(Math.abs(cx), 0.01), h / 2 / Math.max(Math.abs(cy), 0.01));
      const speed = rand(260, 1150) * (w / 260);
      layer.speck({ kind: "spark", x: x + cx * edge * 0.9, y: y + cy * edge * 0.9, vx: cx * speed, vy: cy * speed, drag: rand(2.4, 4.2), fall: 130, life: rand(0.45, 1), size: rand(0.9, 1.9), grown: 0.5, tint: Math.random() < 0.4 ? PALE : GOLD });
    });
    times(70, () => {
      const a = rand(0, Math.PI * 2);
      const speed = rand(60, 420) * (w / 260);
      layer.speck({ kind: Math.random() < 0.35 ? "glint" : "ember", x: x + Math.cos(a) * w * 0.4, y: y + Math.sin(a) * h * 0.4, vx: Math.cos(a) * speed, vy: Math.sin(a) * speed - 30, drag: 1.9, fall: 46, life: rand(0.9, 2.1), size: rand(5, 12), grown: rand(3, 7), tint: GOLD, stray: 16 });
    });
  }

  private dust(at: Box) {
    const { layer } = this.scene;
    const k = at.w / 100;
    const lying = Math.abs(Math.sin(radians(at.turn))) > 0.7;
    const [hw, hh] = lying ? [(at.w * RATIO) / 2, at.w / 2] : [at.w / 2, (at.w * RATIO) / 2];
    times(110, (i) => {
      const a = rand(0, Math.PI * 2);
      const [cx, cy] = [Math.cos(a), Math.sin(a)];
      const edge = Math.min(hw / Math.max(Math.abs(cx), 0.01), hh / Math.max(Math.abs(cy), 0.01));
      const [x, y] = [at.x + cx * edge, at.y + cy * edge];
      if (i % 4 === 0) layer.speck({ kind: "smoke", x, y, vx: cx * rand(90, 260) * k, vy: cy * rand(70, 200) * k, drag: 3.4, life: rand(0.5, 1), size: 12 * k, grown: rand(34, 60) * k, tint: [0.34, 0.27, 0.24] });
      else layer.speck({ kind: i % 4 === 1 ? "ember" : "spark", x, y, vx: cx * rand(160, 760) * k, vy: cy * rand(160, 620) * k - 40, drag: rand(3, 5), fall: 240, life: rand(0.4, 0.95), size: i % 4 === 1 ? rand(4, 9) : rand(0.9, 1.7), tint: i % 3 ? GOLD : PALE, stray: 6 });
    });
  }

  frame(now: number, layer: Layer) {
    const { camera } = this.scene;
    const t = now - this.begun;
    const b = now - this.burst;
    const hit = DOWN + FALL;
    const end = this.slot();
    if (!end) return false;
    if (b >= 0 && !this.opened) {
      this.opened = true;
      this.open();
    }

    // Where the card is.
    const float = Math.sin(t * 5) * 3;
    let at: Box = this.top;
    let scale = 1;
    if (b < SHOWN) {
      const k = out(t / RISE);
      const kick = b > 0 ? 0.07 * Math.exp(-b * 9) + 0.03 * ramp(b, 0, SHOWN) : 0;
      at = { x: mix(this.hand.x, this.top.x, k), y: mix(this.hand.y, this.top.y, k) + float * k, w: 0, turn: mix(this.hand.turn, 0, k) - Math.sin(k * Math.PI) * 5 };
      scale = mix(this.hand.w / this.base, 1, k) + kick;
    } else if (b < DOWN) {
      const k = inOut((b - SHOWN) / WIND_UP);
      at = { ...this.top, y: this.top.y + float - 22 * k, turn: -4 * k };
      scale = 1.03 + 0.07 * k;
    } else {
      const k = clamp((b - DOWN) / FALL) ** 2.2;
      at = { x: mix(this.from.x, end.x, k), y: mix(this.from.y, end.y, k), w: 0, turn: mix(this.from.turn, end.turn, k) };
      scale = mix(this.high, end.w / this.base, k);
    }
    this.at = at;
    this.scale = scale;
    const card: [number, number] = [(this.base * scale) / 2, (this.base * scale * RATIO) / 2];
    const turn = radians(at.turn);
    const round = 0.05 * this.base * scale;

    if (!this.struck && b < hit) {
      place(this.el, at, scale);
      const lit = b > 0 ? 1 : 0.35 * ramp(t, 0.1, RISE);
      const going = 1 - ramp(b, SHOWN + WIND_UP * 0.5, hit);
      this.near = 0.045 * ramp(t, 0, RISE + 0.25);
      camera.look(end.x, end.y, 1 + this.near);
      layer.cover("shade", { uEye: [at.x - window.innerWidth / 2, at.y - window.innerHeight / 2], uDark: 0.5 * ramp(t, 0.02, RISE) * mix(0.45, 1, going), uReach: this.base * 1.9 });
      const reach = window.innerHeight * mix(0.36, 0.72, b > 0 ? out(b / 0.3) : 0);
      const beams = lit * going * (b > 0 ? 0.6 + 0.55 * Math.exp(-b * 7) : 1);
      layer.draw("rays", at.x, at.y, [reach, reach], { uColor: GOLD.map((c) => c * beams), uCard: card, uReach: reach, uCardTurn: turn, uRound: round, uSeed: 0.31 });
      if (b > 0 && b < 0.6) layer.draw("ring", at.x, at.y, [this.base * 2.4, this.base * 2.4], { uColor: GOLD, uReach: this.base * 2.4, uAge: b / 0.6, uStart: 0.24, uCard: card, uCardTurn: turn, uSeed: 0.2 });
      layer.draw("shine", at.x, at.y, [card[0] + 40, card[1] + 40], { uColor: PALE, uCard: card, uRound: round, uRim: 0.25 + 0.5 * lit, uGleam: b > 0 ? clamp(b / 0.46) : 0, uFlash: b > 0 ? 0.42 * Math.exp(-b * 8) : 0 }, turn);
      return true;
    }
    if (!this.struck) {
      this.touchDown();
      camera.jolt(end.x, end.y, 9);
      this.dust(end);
    }
    const a = b - hit;
    camera.look(end.x, end.y, 1 + this.near * (1 - out(a / 0.4)));
    const flat: [number, number] = [end.w / 2, (end.w * RATIO) / 2];
    const wide = end.w * 3.2;
    if (a < 0.4) layer.cover("shade", { uEye: [end.x - window.innerWidth / 2, end.y - window.innerHeight / 2], uDark: 0.28 * (1 - ramp(a, 0, 0.4)), uReach: this.base * 1.9 });
    layer.draw("light", end.x, end.y, [wide * 1.5, wide * 1.5], { uColor: GOLD.map((c) => c * 0.24 * (1 - clamp(a / 0.7)) ** 2), uReach: wide * 1.5 });
    if (a < 0.55) layer.draw("ring", end.x, end.y, [wide, wide], { uColor: GOLD, uReach: wide, uAge: a / 0.55, uStart: 0.2, uCard: flat, uCardTurn: radians(end.turn), uSeed: 0.7 });
    layer.draw("shine", end.x, end.y, [flat[0] + 40, flat[1] + 40], { uColor: GOLD, uCard: flat, uRound: 7, uRim: 0.95 * Math.exp(-a * 5.5), uGleam: 0, uFlash: 0.2 * Math.exp(-a * 24) }, radians(end.turn));
    return a < 1;
  }

  end() {
    this.el.remove();
    // Its unit may be gone before it lands: the table must not stay where the camera has brought it.
    this.scene.camera.look(this.top.x, this.top.y, 1);
    if (!this.struck) this.landed();
  }
}
