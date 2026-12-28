import { flightTime } from "../../../game/flights";
import { motionSpeed } from "../../../game/motion";
import { boxOf, byOid } from "../../Stage";
import { inPlay } from "../board";
import type { Kind } from "../kind";
import { mix, rand, times, type Box, type Scene } from "../kit";
import type { Effect, Layer, Rgb } from "../layer";
import type { Moments } from "../plan";
import { extent } from "../spell/landing";
import type { Color } from "../spell/plan";

/*
 * Units that come into play without the big entrance: nearly half of all that is played. A short ring of light in the
 * unit's own color and a little dust as its card comes down, and the table stays still. The unit shows all the while.
 */

const HUES: Record<Color, Rgb> = {
  red: [1.5, 0.24, 0.14],
  orange: [1.5, 0.6, 0.14],
  yellow: [1.35, 1.02, 0.32],
  green: [0.34, 1.2, 0.46],
  blue: [0.26, 0.66, 1.9],
  purple: [0.78, 0.3, 1.65],
};
/** Tokens have no color. */
const PLAIN: Rgb = [0.8, 0.84, 0.92];
const DUST: Rgb = [0.44, 0.39, 0.36];

const LASTS = 0.36;
/** Seconds until a card is down: one from one's own hand glides there, whatever 动画速度 says (Card.tsx, SPRING). */
const GLIDE = 0.2;
/** One that was nowhere to be seen drops on its place from a little above it (polish.css, arrive-pop). */
const DROP = 0.13;
/** Several at once come down one after the other, a crowd closer together. */
const apart = (i: number, n: number) => i * Math.min(0.08, 0.3 / n);

/** Small units entering. */
export class Arrivals implements Kind {
  /** Those that have not lit up yet, by their timer. */
  private coming = new Map<number, HTMLElement>();

  before(plans: Moments[]) {
    const arrived = plans.flatMap((p) => p.arrived).map((unit) => ({ ...unit, seen: Boolean(byOid(unit.id)) }));
    return (scene: Scene) => {
      const rate = motionSpeed() === "fast" ? 2 : 1;
      arrived.forEach(({ id, colors, turned, seen }, i) => {
        const place = inPlay(id);
        if (!place) return;
        // In the stead of the frame that spreads from every card that is new on the board. For good, or it would come after.
        place.dataset.lit = "";
        const slot = () => {
          const el = inPlay(id);
          const at = el && boxOf(el);
          return at && scene.camera.still(at);
        };
        const down = seen && !turned ? GLIDE : (turned ? flightTime({ revealed: true }) : DROP) / rate;
        // Not before: the page is busy with the new board, and there is nothing to be seen yet.
        const timer = window.setTimeout(
          () => {
            this.coming.delete(timer);
            if (inPlay(id)) scene.layer.play(new Arrival(scene.layer.now, slot, colors.length ? colors.map((c) => HUES[c]) : [PLAIN], arrived.length > 1 ? 0.7 : 1));
          },
          (down + apart(i, arrived.length) / rate) * 1000,
        );
        this.coming.set(timer, place);
      });
    };
  }

  finish() {
    for (const [timer, place] of this.coming) {
      clearTimeout(timer);
      // Without its light it has the frame of every new card.
      delete place.dataset.lit;
    }
    this.coming.clear();
  }
}

class Arrival implements Effect {
  private struck = false;
  private seed = Math.random();

  constructor(
    private begun: number,
    /** Where the unit is now; null once it is not in play any more. */
    private slot: () => Box | null,
    private hues: Rgb[],
    /** How bright: together several are no more than one. */
    private strong: number,
  ) {}

  frame(now: number, layer: Layer) {
    const t = now - this.begun;
    const at = this.slot();
    if (!at || t >= LASTS) return false;
    const card = extent(at);
    if (!this.struck) {
      this.struck = true;
      this.dust(layer, at, card);
    }
    const age = t / LASTS;
    const lit = (hue: Rgb, by: number) => hue.map((c) => c * by * this.strong);
    const hue = this.hues[0];
    const wide = mix(card[0], card[1], 0.5) + at.w * 0.8;
    layer.draw("ring", at.x, at.y, [wide, wide], { uColor: lit(hue, 0.75), uReach: wide, uAge: age, uStart: 0.3, uCard: card, uCardTurn: 0, uSeed: this.seed });
    layer.draw("shine", at.x, at.y, [card[0] + 50, card[1] + 50], { uColor: lit(hue, 1), uCard: card, uRound: at.w * 0.05, uRim: 0.5 * Math.exp(-t * 9) * (1 - age), uGleam: 0, uFlash: 0 });
    return true;
  }

  /** From its edge, away from its middle. */
  private dust(layer: Layer, at: Box, [hw, hh]: [number, number]) {
    const k = at.w / 100;
    times(Math.round(16 * this.strong), (i) => {
      const a = rand(0, Math.PI * 2);
      const [cx, cy] = [Math.cos(a), Math.sin(a)];
      const edge = Math.min(hw / Math.max(Math.abs(cx), 0.01), hh / Math.max(Math.abs(cy), 0.01));
      const [x, y] = [at.x + cx * edge, at.y + cy * edge];
      if (i % 3 === 0) layer.speck({ kind: "smoke", x, y, vx: cx * rand(50, 120) * k, vy: cy * rand(40, 100) * k, drag: 5, life: rand(0.28, 0.4), size: 7 * k, grown: rand(16, 26) * k, tint: DUST });
      else layer.speck({ kind: "spark", x, y, vx: cx * rand(140, 420) * k, vy: cy * rand(140, 420) * k, drag: 6, life: rand(0.18, 0.36), size: rand(0.8, 1.4), tint: this.hues[i % this.hues.length] });
    });
  }
}
