import { COLOR_HEX } from "../../../game/cards";
import { clamp, mix, radians, ramp, rand, RATIO, times, type Box, type Scene } from "../kit";
import type { Effect, Rgb } from "../layer";
import { HEAD } from "../shaders";

/** A card's colours as light, each as bright as the others; a legend has two. */
export function lightOf(colors: string[]): [Rgb, Rgb] {
  const lights = (colors.length ? colors : ["neutral"]).map((color): Rgb => {
    const hex = parseInt((COLOR_HEX[color] ?? COLOR_HEX.neutral).slice(1), 16);
    const [r, g, b] = [hex >> 16, (hex >> 8) & 255, hex & 255].map((c) => (c / 255) ** 1.9);
    const most = Math.max(r, g, b) / 1.35;
    return [r / most, g / most, b / most];
  });
  return [lights[0], lights[1] ?? lights[0]];
}

/** Two lights chasing each other around a card, each drawing half a ring behind it, and the card's rim in both colours. */
export const HALO = `${HEAD}
uniform vec3 uColor, uOther;
uniform vec2 uCard;
uniform float uCardTurn, uRing, uSpun, uWide, uOn, uRim;
void main() {
  float d = length(vP), way = atan(vP.y, vP.x);
  // How far behind each of the two lights, as a share of a full turn; what is further behind lies further out.
  vec2 behind = fract(vec2(uSpun - way, uSpun - way + 3.14159) / 6.28318);
  vec2 off = d - uRing * (1. + .55 * behind);
  vec2 torn = .35 + 1.2 * smoothstep(.32, .74, vec2(cloud(vec2(behind.x * .9 + uSeed, d * .003)), cloud(vec2(behind.y * .9 - uSeed, d * .003))));
  vec2 wide = uWide * (1. - .6 * behind);
  vec2 line = (exp(-off * off / (wide * wide)) * 2.1 + exp(-abs(off) / (uWide * 3.2)) * .42) * torn * pow(1. - behind, vec2(1.9)) * smoothstep(0., .012, behind);
  vec2 head = uRing * vec2(cos(uSpun), sin(uSpun));
  vec2 near = vec2(length(vP - head), length(vP + head)) / uWide;
  line += exp(-near * near * .5) * 2.4 + exp(-near / 2.6) * .4;
  float c = cos(-uCardTurn), s = sin(-uCardTurn);
  float edge = outside(mat2(c, s, -s, c) * vP, uCard, 7.);
  float rim = exp(-abs(edge) / 1.8) * 1.5 + exp(-abs(edge) / (edge > 0. ? 10. : 3.)) * .5;
  vec3 both = mix(uColor, uOther, smoothstep(-.5, .5, sin(way - uSpun)));
  // It closes behind the card.
  o = vec4((uColor * line.x + uOther * line.y) * uOn * smoothstep(-1., 3., edge) + both * rim * uRim, 0.);
}`;

/** The ring has closed: it bursts. */
const CLOSED = 0.36;
const OVER = 1.2;

/** A legend acts: a ring of its colours closes in on the card, faster and faster, and bursts out from behind it. */
export class Halo implements Effect {
  private begun: number;
  private burst = false;
  private at: Box | null;

  constructor(
    private scene: Scene,
    private card: () => Box | null,
    private colors: [Rgb, Rgb],
    /** Its player chose to; one that was triggered comes along with something else, and stays smaller. */
    private chosen: boolean,
    wait: number,
  ) {
    this.begun = scene.layer.now + wait;
    this.at = card();
    if (this.at) this.gather(this.at, wait);
  }

  frame(now: number) {
    const t = now - this.begun;
    this.at = this.card() ?? this.at;
    if (!this.at || t > OVER) return false;
    if (t < 0) return true;
    const { x, y, w, turn } = this.at;
    const { layer, camera } = this.scene;
    const [one, two] = this.colors;
    const card: [number, number] = [w / 2, (w * RATIO) / 2];
    const lying = radians(turn);
    const size = this.chosen ? 1 : 0.72;

    const closing = clamp(t / CLOSED);
    const ring = mix(w * 1.7 * size, w * 0.42, closing ** 2.1);
    const on = ramp(t, 0, 0.1) * (1 - ramp(t, CLOSED - 0.02, CLOSED + 0.05));
    const rim = ramp(t, CLOSED * 0.35, CLOSED) * (1 - ramp(t, CLOSED + 0.12, OVER));
    layer.draw("halo", x, y, [w * 3.2, w * 3.2], { uColor: one, uOther: two, uCard: card, uCardTurn: lying, uRing: ring, uSpun: 2.4 + t * 5 + closing ** 2 * 5, uWide: (w / 84) * mix(5.5, 3.2, closing), uOn: on, uRim: rim, uSeed: 0.31 });
    if (t < CLOSED) return true;

    const b = t - CLOSED;
    if (!this.burst) {
      this.burst = true;
      this.open(this.at, size);
      if (this.chosen) camera.jolt(x, y, 3);
    }
    const flash = Math.exp(-b / 0.13);
    const reach = w * 3 * size;
    const beams = ramp(b, 0, 0.05) * (1 - ramp(b, 0.1, 0.62));
    [one, two].forEach((color, i) => {
      const lit = (k: number) => color.map((c) => c * k);
      const age = (b - i * 0.08) / 0.62;
      if (age > 0 && age < 1) layer.draw("ring", x, y, [reach, reach], { uColor: lit(1.25), uCard: card, uCardTurn: lying, uReach: reach, uAge: age, uStart: 0.2, uSeed: 0.2 + i * 0.41 });
      layer.draw("rays", x, y, [reach, reach], { uColor: lit(0.6 * beams * size), uCard: card, uReach: reach, uCardTurn: lying, uRound: 7, uSeed: 0.11 + i * 0.5 });
      // Each to its own side: on top of each other two colours are a third.
      const side = (i ? 1 : -1) * w * 0.55;
      layer.draw("light", x + side, y - side * 0.4, [w * 1.7, w * 1.7], { uColor: lit(0.55 * flash * size), uReach: w * 1.7 });
      layer.draw("shine", x, y, [card[1] + 20, card[1] + 20], { uColor: lit(1), uCard: card, uRound: 7, uRim: 0, uGleam: 0, uFlash: flash * 0.32 }, lying);
    });
    return true;
  }

  /** What is around is drawn in with the ring. */
  private gather({ x, y, w }: Box, wait: number) {
    times(this.chosen ? 46 : 24, (i) => {
      const a = rand(0, Math.PI * 2);
      const r = w * rand(1.2, 2.2);
      const life = rand(0.24, 0.36);
      const speed = (r / life) * 1.1;
      // Not straight in, but the way the ring turns.
      const way = a + Math.PI - 0.45;
      this.scene.layer.speck({ kind: i % 3 ? "ember" : "spark", x: x + Math.cos(a) * r, y: y + Math.sin(a) * r, vx: Math.cos(way) * speed, vy: Math.sin(way) * speed, drag: 1.2, life, wait: wait + rand(0, CLOSED - life), size: (i % 3 ? rand(2.5, 5) : 1.1) * (w / 84), tint: this.colors[i % 2] });
    });
  }

  private open({ x, y, w }: Box, size: number) {
    const k = w / 84;
    times(Math.round(120 * size), (i) => {
      const a = rand(0, Math.PI * 2);
      const [cx, cy] = [Math.cos(a), Math.sin(a)];
      const spark = i % 5 < 3;
      const speed = (spark ? rand(140, 620) : rand(40, 260)) * k * size;
      this.scene.layer.speck({ kind: spark ? "spark" : i % 5 === 3 ? "glint" : "ember", x: x + cx * w * 0.45, y: y + cy * w * 0.55, vx: cx * speed, vy: cy * speed, drag: rand(2.2, 3.8), fall: spark ? 90 : -20, life: spark ? rand(0.35, 0.8) : rand(0.6, 1.4), size: (spark ? rand(0.9, 1.6) : rand(4, 9)) * k, grown: spark ? 0.5 : 2, tint: this.colors[i % 2], stray: 10 });
    });
  }
}
