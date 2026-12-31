import { drawCard, leap, mix, place, radians, ramp, rand, RATIO, times, type Box, type Scene } from "./kit";
import type { Effect, Layer, Rgb } from "./layer";
import type { Remains } from "./remains";

/*
 * A card that breaks to pieces. WebGL cannot have its picture (burn.ts), so the pieces are cut out of it once and then
 * drawn on an ordinary canvas, each where it is now.
 */

type Point = { x: number; y: number };
type Piece = {
  /** Its outline around its middle, on the card as it stands upright, and where its picture lies on the sheet. */
  outline: Path2D;
  middle: Point;
  sheet: { x: number; y: number; w: number; h: number; left: number; top: number };
  vx: number;
  vy: number;
  spin: number;
  /** It tumbles around this line, so fast. */
  axis: number;
  tumble: number;
  /** Seconds until it comes loose, and until it is gone. */
  wait: number;
  life: number;
};
type Breaking = {
  /** Seconds until it is hit, Infinity where only the blow tells. */
  wait: number;
  /** Until then it runs so far at those who hit it, upwards if this is below 0. */
  leap?: number;
  /** Where the blow comes from; without, it breaks from its middle. */
  from?: Point;
  /** The light on its edges. */
  edge: Rgb;
  pieces: number;
  /** How hard it bursts, 1 on the whole, and how fast the pieces fall. */
  speed: number;
  fall?: number;
  /** How long its pieces last, 1 on the whole. */
  lasts?: number;
  /** Seconds that cracks run over it before it comes apart. */
  crack?: number;
  over?: () => void;
};

/** The pieces may fly so many card widths from the middle. */
const ROOM = 2.3;
const css = ([r, g, b]: Rgb, alpha: number) => `rgb(${[r, g, b].map((c) => Math.round(255 * (1 - Math.exp(-c * 1.6)))).join(" ")} / ${alpha})`;

/** Cuts a card of `w` by `h` around its middle into pieces, smaller ones where it is hit: what lies nearest to one of some points is one piece. */
export function cutUp(w: number, h: number, hit: Point, many: number): Point[][] {
  const seeds = Array.from({ length: many }, (_, i) => {
    const near = i < many * 0.45;
    const [x, y] = near ? [hit.x + rand(-0.32, 0.32) * w, hit.y + rand(-0.32, 0.32) * w] : [rand(-0.5, 0.5) * w, rand(-0.5, 0.5) * h];
    return { x: Math.max(-w / 2, Math.min(w / 2, x)), y: Math.max(-h / 2, Math.min(h / 2, y)) };
  });
  return seeds
    .map((a) => {
      let shape: Point[] = [{ x: -w / 2, y: -h / 2 }, { x: w / 2, y: -h / 2 }, { x: w / 2, y: h / 2 }, { x: -w / 2, y: h / 2 }];
      for (const b of seeds) {
        if (a === b) continue;
        // How far beyond the line halfway between the two.
        const off = (p: Point) => (p.x - (a.x + b.x) / 2) * (b.x - a.x) + (p.y - (a.y + b.y) / 2) * (b.y - a.y);
        shape = shape.flatMap((p, i) => {
          const next = shape[(i + 1) % shape.length];
          const [d, e] = [off(p), off(next)];
          const cut = d > 0 !== e > 0 ? [{ x: mix(p.x, next.x, d / (d - e)), y: mix(p.y, next.y, d / (d - e)) }] : [];
          return d > 0 ? cut : [p, ...cut];
        });
      }
      return shape;
    })
    .filter((shape) => shape.length > 2);
}

/** A card that is no longer on the board breaks to pieces where it lay. */
export class Shatter implements Effect {
  private begun: number;
  private canvas = document.createElement("canvas");
  private pen: CanvasRenderingContext2D;
  private sheet = document.createElement("canvas");
  private whole = document.createElement("canvas");
  private sharp = Math.min(window.devicePixelRatio, 2);
  private pieces: Piece[] = [];
  private broken = false;
  private free = false;
  private crack: number;
  private blow: [number, number] = [0, 0];

  constructor(
    private scene: Scene,
    private card: Remains,
    private how: Breaking,
  ) {
    const { layer, cards } = scene;
    this.begun = layer.now + how.wait;
    this.crack = how.crack ?? 0.1;
    const { box, marks } = card;
    this.canvas.className = "gpufx__shards";
    const size = Math.round(box.w * ROOM * 2);
    this.canvas.style.width = `${size}px`;
    this.canvas.width = this.canvas.height = Math.round(size * this.sharp);
    // Without it there is nothing to draw with, and the page is left as it is.
    const pen = this.canvas.getContext("2d");
    if (!pen) throw new Error("no canvas for the pieces");
    this.pen = pen;
    this.cut();
    cards.append(this.canvas, ...(marks ? [marks] : []));
    place(this.canvas, { ...box, turn: 0 });
    if (marks) place(marks, { ...box, turn: 0 });
    this.draw(-1);
  }

  /** Cuts all pieces out of the picture onto one sheet. */
  private cut() {
    const { card, how, sharp } = this;
    const { box, image, round } = card;
    const [w, h] = [box.w, box.w * RATIO];
    const picture = Object.assign(this.whole, { width: Math.round(w * sharp), height: Math.round(h * sharp) });
    drawCard(picture.getContext("2d")!, image, picture.width, picture.height, round * sharp);
    // The side the blow comes from, on the card as it stands upright.
    const a = how.from ? Math.atan2(how.from.y - box.y, how.from.x - box.x) - radians(box.turn) : 0;
    const hit = how.from ? { x: Math.cos(a) * w * 0.26, y: Math.sin(a) * h * 0.26 } : { x: 0, y: 0 };
    const shapes = cutUp(w, h, hit, how.pieces);
    let [x, y, row] = [0, 0, 0];
    const wide = Math.ceil(w * 3);
    const spots = shapes.map((shape) => {
      const [xs, ys] = [shape.map((p) => p.x), shape.map((p) => p.y)];
      const [left, top] = [Math.min(...xs), Math.min(...ys)];
      const [sw, sh] = [Math.ceil(Math.max(...xs) - left) + 2, Math.ceil(Math.max(...ys) - top) + 2];
      if (x + sw > wide) [x, y, row] = [0, y + row, 0];
      const spot = { x, y, w: sw, h: sh, left, top };
      x += sw;
      row = Math.max(row, sh);
      return spot;
    });
    Object.assign(this.sheet, { width: wide * sharp, height: (y + row) * sharp });
    const c = this.sheet.getContext("2d")!;
    this.pieces = shapes.map((shape, i) => {
      const spot = spots[i];
      c.setTransform(sharp, 0, 0, sharp, (spot.x - spot.left + 1) * sharp, (spot.y - spot.top + 1) * sharp);
      const cut = new Path2D();
      shape.forEach((p, n) => cut[n ? "lineTo" : "moveTo"](p.x, p.y));
      cut.closePath();
      c.save();
      c.clip(cut);
      c.drawImage(picture, -w / 2, -h / 2, w, h);
      // It has some thickness: light on its edge.
      c.strokeStyle = "rgb(255 255 255 / 0.35)";
      c.lineWidth = 1.6;
      c.stroke(cut);
      c.restore();
      const middle = { x: shape.reduce((s, p) => s + p.x, 0) / shape.length, y: shape.reduce((s, p) => s + p.y, 0) / shape.length };
      const outline = new Path2D();
      shape.forEach((p, n) => outline[n ? "lineTo" : "moveTo"](p.x - middle.x, p.y - middle.y));
      outline.closePath();
      const away = Math.hypot(middle.x - hit.x, middle.y - hit.y) / w;
      const way = Math.atan2(middle.y - hit.y, middle.x - hit.x) + radians(box.turn) + rand(-0.4, 0.4);
      const speed = (w / 100) * how.speed * rand(150, 420) * (1.25 - 0.4 * Math.min(away, 1));
      return { outline, middle, sheet: spot, vx: Math.cos(way) * speed, vy: Math.sin(way) * speed, spin: rand(-5, 5), axis: rand(0, Math.PI), tumble: rand(5, 13), wait: away * 0.05, life: rand(0.55, 0.95) * (how.lasts ?? 1) };
    });
  }

  /** The way of the blow that breaks it: the pieces go on with it. */
  hit(dx: number, dy: number) {
    this.blow = [dx, dy];
    if (this.begun === Infinity) this.begun = this.scene.layer.now;
  }

  frame(now: number, layer: Layer) {
    const t = now - this.begun;
    if (t < 0) {
      this.run(1 + t / this.how.wait);
      return true;
    }
    const { box, marks } = this.card;
    if (marks) marks.style.opacity = String(1 - ramp(t, this.crack, this.crack + 0.16));
    if (!this.broken) this.run(1);
    if (!this.broken && t > this.crack) this.burst(layer, { ...box, y: box.y + (this.how.leap ?? 0) });
    if (!this.free && t > 0.34) {
      this.free = true;
      this.how.over?.();
    }
    return this.draw(t);
  }

  /** `k` from 0 to 1. The pieces fly from where that ends. */
  private run(k: number) {
    if (!this.how.leap) return;
    const { box, marks } = this.card;
    const at = { ...box, y: box.y + this.how.leap * leap(k), turn: 0 };
    place(this.canvas, at);
    if (marks) place(marks, at);
  }

  private burst(layer: Layer, { x, y, w }: Box) {
    this.broken = true;
    const k = (w / 100) * this.how.speed;
    times(46, (i) => {
      const a = rand(0, Math.PI * 2);
      const speed = rand(120, 760) * k;
      const from = rand(0.1, 0.5) * w;
      layer.speck({ kind: i % 4 ? "spark" : "glint", x: x + Math.cos(a) * from, y: y + Math.sin(a) * from, vx: Math.cos(a) * speed + this.blow[0] * 140 * k, vy: Math.sin(a) * speed + this.blow[1] * 140 * k, drag: rand(2.4, 4.4), fall: 460, life: rand(0.35, 0.9) * (this.how.lasts ?? 1), size: (i % 4 ? rand(0.8, 1.7) : rand(5, 10)) * (w / 100), grown: 0.5, tint: this.how.edge });
    });
  }

  /** False once nothing of it is left. */
  private draw(t: number) {
    const { canvas, pen: c, sharp, how, card } = this;
    const turn = radians(card.box.turn);
    const [cos, sin] = [Math.cos(turn), Math.sin(turn)];
    const k = card.box.w / 100;
    const fall = (how.fall ?? 620) * k;
    c.setTransform(1, 0, 0, 1, 0, 0);
    c.clearRect(0, 0, canvas.width, canvas.height);
    // Until it is hit it is in one piece: the light on the edges of the pieces would show where it is going to break.
    if (t < 0) {
      c.setTransform(sharp, 0, 0, sharp, canvas.width / 2, canvas.height / 2);
      c.rotate(turn);
      c.drawImage(this.whole, -card.box.w / 2, (-card.box.w * RATIO) / 2, card.box.w, card.box.w * RATIO);
      return true;
    }
    let left = false;
    for (const p of this.pieces) {
      const age = t - this.crack - p.wait;
      const flown = Math.max(age, 0);
      if (flown >= p.life) continue;
      left = true;
      const slow = (1 - Math.exp(-1.7 * flown)) / 1.7;
      const at = {
        x: p.middle.x * cos - p.middle.y * sin + (p.vx + this.blow[0] * 190 * k) * slow,
        y: p.middle.x * sin + p.middle.y * cos + (p.vy + this.blow[1] * 190 * k) * slow + (fall * flown * flown) / 2,
      };
      const show = () => {
        c.setTransform(sharp, 0, 0, sharp, canvas.width / 2, canvas.height / 2);
        c.translate(at.x, at.y);
        c.rotate(turn + p.spin * flown);
        c.rotate(p.axis);
        c.scale(1, 0.62 + 0.38 * Math.cos(p.tumble * flown));
        c.rotate(-p.axis);
      };
      show();
      c.globalAlpha = 1 - ramp(flown, p.life * 0.5, p.life);
      const { x, y, w, h, left: l, top } = p.sheet;
      c.drawImage(this.sheet, x * sharp, y * sharp, w * sharp, h * sharp, l - 1 - p.middle.x, top - 1 - p.middle.y, w, h);
      // It glows where it has cracked, and that dies away.
      const glow = t < this.crack ? t / this.crack : Math.exp(-flown * 4.5);
      if (glow < 0.03) continue;
      c.globalCompositeOperation = "lighter";
      for (const [wide, alpha] of [[5, 0.22], [1.5, 0.95]]) {
        c.strokeStyle = css(how.edge, glow * alpha);
        c.lineWidth = wide * Math.max(k, 0.7);
        c.stroke(p.outline);
      }
      c.globalCompositeOperation = "source-over";
    }
    return left;
  }

  end() {
    this.canvas.remove();
    this.card.marks?.remove();
    if (!this.free) this.how.over?.();
  }
}
