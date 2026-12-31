import { MAP_W, PaperCard } from "./burn";
import { clamp, place, radians, ramp, RATIO, times, type Box, type Scene } from "./kit";
import type { Effect, Layer, Rgb } from "./layer";
import type { Remains } from "./remains";
import { HEAD } from "./shaders";

/** The light along the edge of a card that dissolves. `uMap` says when each place goes, as for one that burns (burn.ts, BURN). */
export const EDGE = `${HEAD}
uniform sampler2D uMap;
uniform vec3 uColor;
uniform vec2 uCard;
uniform float uCardTurn, uGone, uPower;
void main() {
  float c = cos(-uCardTurn), s = sin(-uCardTurn);
  vec2 at = (mat2(c, s, -s, c) * vP) / uCard * .5 + .5;
  if (min(at.x, at.y) < 0. || max(at.x, at.y) > 1.) discard;
  float u = texture(uMap, at).r - uGone;
  float bits = smoothstep(.56, .8, cloud2(vP * .024 + uSeed));
  float line = exp(-pow(u / .02, 2.)) * 1.5 + exp(-pow(max(u, 0.) / .11, 2.)) * smoothstep(-.02, 0., u) * .55;
  line += bits * smoothstep(-.24, -.01, u) * step(u, 0.) * .8;
  o = vec4(uColor * line * uPower * smoothstep(0., .06, uGone), 0.);
}`;

type Dissolving = {
  /** Seconds until it begins (Infinity: once it is hit), and how long it takes. */
  wait: number;
  lasts: number;
  /** When each place of the card goes, from 0 to 1 (burn.ts, burnMap). */
  map: Float32Array;
  edge: Rgb;
  /** What it turns to just ahead of that, 0 to 255. */
  turns: readonly [number, number, number];
  /** What comes off it where it goes: `k` is the card's width in hundreds of pixels. Called for a few places in each frame. */
  shed(layer: Layer, x: number, y: number, k: number): void;
  /** So many places a frame. */
  many?: number;
  /** How it moves meanwhile, `gone` from 0 to 1. */
  drift?(box: Box, gone: number): Box & { scale?: number };
  over?: () => void;
};

/** A card that is no longer on the board turns into something else, bit by bit, where it lay. */
export class Dissolve implements Effect {
  private begun: number;
  private el = document.createElement("div");
  private paper: PaperCard;
  private picture: WebGLTexture;
  private blow: [number, number] = [0, 0];
  private seed = Math.random();
  private free = false;

  constructor(
    private scene: Scene,
    private card: Remains,
    private how: Dissolving,
  ) {
    const { layer, cards } = scene;
    this.begun = layer.now + how.wait;
    this.picture = layer.picture(how.map, MAP_W);
    this.paper = new PaperCard(card.image, card.box.w, card.round, how.map, how.turns);
    this.el.className = "gpufx__card";
    this.el.style.width = `${card.box.w}px`;
    this.el.append(this.paper.canvas);
    cards.append(this.el, ...(card.marks ? [card.marks] : []));
    this.move(card.box);
  }

  private move(at: Box & { scale?: number }) {
    place(this.el, at, at.scale);
    if (this.card.marks) place(this.card.marks, { ...at, turn: 0 }, at.scale);
  }

  hit(dx: number, dy: number) {
    this.blow = [dx, dy];
    if (this.begun === Infinity) this.begun = this.scene.layer.now;
  }

  frame(now: number, layer: Layer) {
    const t = now - this.begun;
    if (t < 0) return true;
    const { how, card } = this;
    const gone = 1.12 * clamp(t / how.lasts);
    if (gone >= 1.12) return false;
    const back = Math.exp(-t * 7) * Math.sin(Math.min(t * 16, Math.PI * 3)) * 13;
    const box = { ...card.box, x: card.box.x + this.blow[0] * back, y: card.box.y + this.blow[1] * back };
    const at = { scale: 1, ...(how.drift?.(box, clamp(gone)) ?? box) };
    this.move(at);
    this.paper.draw(gone);
    if (card.marks) card.marks.style.opacity = String(1 - ramp(t, 0.1, 0.35));
    const half: [number, number] = [(at.w / 2) * at.scale, ((at.w * RATIO) / 2) * at.scale];
    const turn = radians(at.turn);
    const most = Math.hypot(...half);
    layer.draw("edge", at.x, at.y, [most, most], { uMap: this.picture, uColor: how.edge, uCard: half, uCardTurn: turn, uGone: gone, uPower: 1, uSeed: this.seed });
    const [c, s] = [Math.cos(turn), Math.sin(turn)];
    times(how.many ?? 26, () => {
      const i = Math.floor(Math.random() * how.map.length);
      if (Math.abs(how.map[i] - gone) > 0.035) return;
      const [u, v] = [((i % MAP_W) / MAP_W - 0.5) * 2 * half[0], (Math.floor(i / MAP_W) / (how.map.length / MAP_W) - 0.5) * 2 * half[1]];
      how.shed(layer, at.x + u * c - v * s, at.y + u * s + v * c, at.w / 100);
    });
    // Its place is free before the last of it has gone.
    if (!this.free && gone > 0.8) {
      this.free = true;
      how.over?.();
    }
    return true;
  }

  end() {
    this.el.remove();
    this.card.marks?.remove();
    this.scene.layer.drop(this.picture);
    if (!this.free) this.how.over?.();
  }
}
