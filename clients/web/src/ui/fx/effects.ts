import type { Camera } from "./camera";
import { fetchOriginal, smallArt } from "../../game/art";
import { burnMap, MAP_W, PaperCard } from "./burn";
import { Haze } from "./haze";
import type { Effect, Layer, Rgb } from "./layer";

/*
 * What there is to see: a big card entering, a ball of fire and what it hits, and a card burning away. Each runs on the
 * layer's clock, page elements and light alike, so a card and the light on it move in the same frame.
 */

/** A card's place on the page: its middle, how wide it is drawn and how far it is turned, in degrees. */
export type Box = { x: number; y: number; w: number; turn: number };
/** `cards` holds the page elements that belong to effects; it lies below the light. */
export type Scene = { layer: Layer; camera: Camera; cards: HTMLElement };

const RATIO = 1.398;
const GOLD: Rgb = [1.25, 0.78, 0.3];
const PALE: Rgb = [1.3, 1.08, 0.72];
const EMBER: Rgb = [1.5, 0.52, 0.12];
const HOT: Rgb = [1.7, 0.95, 0.35];

const clamp = (n: number) => Math.max(0, Math.min(1, n));
const mix = (a: number, b: number, k: number) => a + (b - a) * k;
const out = (t: number) => 1 - (1 - clamp(t)) ** 3;
const inOut = (t: number) => ((t = clamp(t)), t * t * (3 - 2 * t));
/** Up from 0 to 1 between `a` and `b`. */
const ramp = (t: number, a: number, b: number) => inOut((t - a) / (b - a));
const rand = (a: number, b: number) => a + Math.random() * (b - a);
const times = (n: number, make: (i: number) => void) => {
  for (let i = 0; i < n; i++) make(i);
};
const radians = (degrees: number) => (degrees * Math.PI) / 180;

/** Puts a page element where the effect has its card. */
function place(el: HTMLElement, { x, y, turn }: Box, scale = 1) {
  el.style.transform = `translate(${x}px, ${y}px) translate(-50%, -50%) rotate(${turn}deg) scale(${scale})`;
}

// ---------- a big card enters ----------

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
    /** Where the unit is now; null once it is gone. */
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

// ---------- fire ----------

/** Seconds a ball of fire is on its way. */
export const FLIGHT = 0.42;
const GATHER = 0.42;
/** So long it waits for the spell to resolve before it goes out; the one that flies then comes from the chain. */
const PATIENCE = 1.5;
/** How long it takes to go out. */
const OUT = 0.3;

/** A ball of fire that gathers over the card it was cast from, waits for the spell to resolve and flies at its target. */
export class Fireball implements Effect {
  private begun: number;
  private loosed = Infinity;
  private target: (() => Box) | null = null;
  private to: Box | null = null;
  private home: { x: number; y: number };
  private last: { x: number; y: number } | null = null;
  private hit = (_at: Box, _dx: number, _dy: number) => {};
  private seed = Math.random();
  private r: number;
  private air: Haze;
  /** From when on it goes out. */
  private left: number;

  constructor(
    private scene: Scene,
    from: Box,
  ) {
    this.begun = scene.layer.now;
    this.left = this.begun + PATIENCE;
    this.air = new Haze(scene.cards, scene.layer);
    this.r = Math.max(from.w, 84) * 0.3;
    // Over the card, towards the table.
    const up = from.y > window.innerHeight / 2 ? -1 : 1;
    this.home = { x: from.x, y: from.y + up * (from.w * RATIO * 0.5 + this.r * 1.7) };
  }

  /** It can still be thrown. */
  waits() {
    return !this.target && this.scene.layer.now <= this.left;
  }

  /** Lets it fly to where its target is; `hit` is told where that was and from where the ball came. */
  loose(target: () => Box, hit: (at: Box, dx: number, dy: number) => void) {
    this.target = target;
    this.to = target();
    this.hit = hit;
    this.loosed = this.scene.layer.now;
    this.left = Infinity;
    return this;
  }

  /** It hits nothing: the spell was countered, or its target has gone elsewhere, be it while the ball is in the air. One that has not been seen yet never is. */
  leave() {
    this.left = this.last ? Math.min(this.left, this.scene.layer.now) : -Infinity;
  }

  /** Its way: up out of the hand and round in a bow. `k` from 0 to 1. */
  private way(k: number) {
    const { home, to } = this;
    const bend = { x: mix(home.x, to!.x, 0.32) + (home.y - to!.y) * 0.16, y: mix(home.y, to!.y, 0.62) };
    const [a, b, c] = [(1 - k) ** 2, 2 * k * (1 - k), k * k];
    return { x: a * home.x + b * bend.x + c * to!.x, y: a * home.y + b * bend.y + c * to!.y };
  }

  frame(now: number, layer: Layer) {
    const t = now - this.begun;
    const f = (now - this.loosed) / FLIGHT;
    const { r } = this;
    const grown = Math.max(out(t / GATHER), f > 0 ? clamp(f * 4) : 0);
    const weak = 1 - clamp((now - this.left) / OUT);
    if (weak <= 0) return false;
    if (this.target && weak === 1) this.to = this.target();
    if (f >= 1) {
      if (weak < 1) return false;
      const to = this.to!;
      const before = this.way(0.92);
      const d = Math.hypot(to.x - before.x, to.y - before.y) || 1;
      this.hit(to, (to.x - before.x) / d, (to.y - before.y) / d);
      return false;
    }
    const flying = f > 0;
    // It draws back a touch, then goes faster and faster.
    const at = flying ? this.way(Math.max(0, f ** 1.75)) : { x: this.home.x, y: this.home.y + Math.sin(t * 6) * 3 };
    const last = this.last ?? at;
    const [dx, dy] = [at.x - last.x, at.y - last.y];
    const step = Math.hypot(dx, dy);
    this.last = at;

    this.air.show(at.x - dx * 1.5, at.y - dy * 1.5 - (flying ? 0 : r), r * 11, r * 11, now, grown * weak);

    const angle = flying && step > 0.5 ? Math.atan2(dy, dx) : -Math.PI / 2;
    const tail = flying ? mix(2.2, 6.5, clamp(f * 1.4)) : 2;
    const size = r * grown * (flying ? 1 : 0.86 + 0.06 * Math.sin(t * 21));
    layer.draw("light", at.x, at.y, [r * 13, r * 13], { uColor: [0.34 * grown * weak, 0.13 * grown * weak, 0.03 * grown * weak], uReach: r * 13 });
    if (!flying)
      times(t < GATHER ? 5 : 2, () => {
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
    return true;
  }

  end() {
    this.air.remove();
  }

  private ball(layer: Layer, x: number, y: number, long: number, size: number, tail: number, angle: number, shift: number, heat: number) {
    layer.draw("ball", x, y, [long + size, size * 2.6], { uSize: size, uTail: tail, uHeat: heat, uSeed: this.seed, uAhead: shift }, angle);
  }
}

/** The burst where the fire hits. */
export class Blast implements Effect {
  private begun: number;
  private seed = Math.random();

  constructor(
    scene: Scene,
    private at: Box,
    dx: number,
    dy: number,
  ) {
    const { layer } = scene;
    this.begun = layer.now;
    const { x, y, w } = at;
    const k = w / 100;
    times(120, (i) => {
      // More of it goes on the way the ball was going.
      const a = rand(0, Math.PI * 2);
      const speed = rand(150, 900) * k;
      const [vx, vy] = [Math.cos(a) * speed + dx * 170 * k, Math.sin(a) * speed + dy * 170 * k];
      if (i < 78) layer.speck({ kind: "spark", x, y, vx, vy, drag: rand(2.8, 4.6), fall: 320, life: rand(0.4, 1), size: rand(1, 2.1) * k, grown: 0.5, tint: i % 3 ? HOT : EMBER });
      else if (i < 104) layer.speck({ kind: "ember", x, y, vx: vx * 0.5, vy: vy * 0.5 - 50, drag: 2, fall: -30, life: rand(0.8, 1.8), size: rand(4, 9) * k, grown: 3, tint: EMBER, stray: 26 });
      else layer.speck({ kind: "fire", x: x + Math.cos(a) * w * 0.2, y: y + Math.sin(a) * w * 0.2, vx: vx * 0.42, vy: vy * 0.42 - 30, drag: 3.6, fall: -120, life: rand(0.35, 0.7), size: rand(18, 34) * k, grown: rand(8, 18) * k, tint: [0.3, 0.3, 0.3] });
    });
    times(12, () => {
      const a = rand(0, Math.PI * 2);
      layer.speck({ kind: "smoke", x: x + Math.cos(a) * w * 0.3, y: y + Math.sin(a) * w * 0.3, vx: Math.cos(a) * 90 * k, vy: Math.sin(a) * 70 * k - 40, drag: 2.2, fall: -40, wait: rand(0.08, 0.25), life: rand(0.8, 1.4), size: 24 * k, grown: rand(60, 95) * k, tint: [0.07, 0.055, 0.06] });
    });
  }

  frame(now: number, layer: Layer) {
    const t = now - this.begun;
    const { x, y, w } = this.at;
    const glow = Math.exp(-t * 5.5);
    layer.draw("light", x, y, [w * 5, w * 5], { uColor: [0.55 * glow, 0.21 * glow, 0.05 * glow], uReach: w * 5 });
    if (t < 0.8) layer.draw("boom", x, y, [w * 1.55, w * 1.55], { uReach: w * 1.55, uAge: t / 0.8, uSeed: this.seed });
    if (t < 0.5) layer.draw("ring", x, y, [w * 2.7, w * 2.7], { uColor: [1.2, 0.62, 0.24], uReach: w * 2.7, uAge: t / 0.5, uStart: 0.1, uCard: [0, 0], uCardTurn: 0, uSeed: this.seed });
    return t < 1;
  }
}

/** What is kept of a card that is gone from the board: its picture, and the numbers on it. */
export type Remains = { box: Box; image: HTMLImageElement; round: number; marks?: HTMLElement };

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

/** A card that is no longer on the board stands where it lay until it is hit; one without a picture only keeps its place. */
export class Stand implements Effect {
  private el = document.createElement("div");
  private struck = false;

  constructor(
    { cards }: Scene,
    private card: Remains | null,
    private over: () => void,
  ) {
    if (!card) return;
    this.el.className = "gpufx__card is-standing";
    this.el.style.width = `${card.box.w}px`;
    const picture = document.createElement("img");
    picture.src = card.image.currentSrc;
    this.el.append(picture);
    cards.append(this.el, ...(card.marks ? [card.marks] : []));
    place(this.el, card.box);
    if (card.marks) place(card.marks, { ...card.box, turn: 0 });
  }

  hit() {
    this.struck = true;
  }

  frame() {
    return !this.struck;
  }

  end() {
    this.el.remove();
    this.card?.marks?.remove();
    this.over();
  }
}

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
