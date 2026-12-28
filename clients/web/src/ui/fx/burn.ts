/*
 * A card that burns away. The pictures of cards come from a server that does not let a page read them, so WebGL cannot
 * have them; an ordinary canvas can still draw them. So the card is drawn there and cut by a map of when the fire comes
 * to each place, and the glowing edge is drawn over it from the same map (shaders.ts, BURN): the two meet exactly.
 */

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

const clamp = (n: number) => Math.max(0, Math.min(1, n));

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
