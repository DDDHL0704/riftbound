import { clamp, rand, times, type Box, type Scene } from "../kit";
import type { Effect, Layer, Rgb } from "../layer";
import { Shatter } from "../shatter";
import { extent, flare, gentle } from "../spell/landing";
import type { Magic, Struck } from "../spell/magic";
import { Thrown, type Flying } from "../spell/thrown";

/*
 * An ability without a color: that of a battlefield or a token, and of a card this player is not shown. Pale light, and
 * nothing that would tell which one it was.
 */

const PALE: Rgb = [0.92, 0.98, 1.12];

/** A small light with a tail. */
class Mote extends Thrown {
  constructor(scene: Scene, from: Box, slight?: boolean) {
    super(scene, from, FLIGHT, slight);
  }

  protected show(layer: Layer, { t, at, last, grown, weak }: Flying) {
    const { r } = this;
    const power = grown * weak;
    flare(layer, { ...at, w: r, turn: 0 }, PALE, 0.16 * power, 12);
    layer.draw("sun", at.x, at.y, [r * 2.6, r * 2.6], { uColor: PALE, uSize: r * 0.6 * grown * (1 + 0.05 * Math.sin(t * 9)), uPower: power, uSeed: this.seed });
    times(4, (i) => layer.speck({ kind: i ? "ember" : "glint", x: at.x + (last.x - at.x) * (i / 4) + rand(-0.3, 0.3) * r, y: at.y + (last.y - at.y) * (i / 4) + rand(-0.3, 0.3) * r, vx: rand(-24, 24), vy: rand(-24, 24), drag: 1.6, life: rand(0.2, 0.45), size: rand(3, 6), grown: 1, tint: PALE }));
  }
}

/** It bursts on the unit: a ring and a few sparks. */
class Burst implements Effect {
  private begun: number;
  private seed = Math.random();

  constructor(
    { layer }: Scene,
    private struck: Struck,
  ) {
    this.begun = layer.now;
    const { at, dx, dy, share, size } = struck;
    const k = (at.w * size) / 100;
    times(Math.round(60 * share), (i) => {
      const a = rand(0, Math.PI * 2);
      const speed = rand(140, 760) * k;
      layer.speck({ kind: i % 6 ? "spark" : "ember", x: at.x, y: at.y, vx: Math.cos(a) * speed + dx * 160 * k, vy: Math.sin(a) * speed + dy * 160 * k, drag: rand(3, 4.8), fall: 260, life: rand(0.3, 0.75), size: (i % 6 ? rand(0.9, 1.8) : rand(4, 8)) * k, grown: 0.5, tint: PALE });
    });
  }

  frame(now: number, layer: Layer) {
    const t = now - this.begun;
    const { at, gone, share, size } = this.struck;
    const w = at.w * size;
    const half = extent(at);
    flare(layer, at, PALE, 0.3 * share * Math.exp(-t * 7));
    if (t < 0.42) layer.draw("ring", at.x, at.y, [w * 2.3, w * 2.3], { uColor: PALE.map((c) => c * share), uReach: w * 2.3, uAge: t / 0.42, uStart: 0.1, uCard: [0, 0], uCardTurn: 0, uSeed: this.seed });
    layer.draw("shine", at.x, at.y, [half[0] + 40, half[1] + 40], { uColor: PALE, uCard: half, uRound: at.w * 0.05, uRim: size * Math.exp(-t * (gone ? 9 : 5)), uGleam: 0, uFlash: 0.7 * share * clamp(1 - t * 6) });
    return t < 0.7;
  }
}

const FLIGHT = 0.38;
const burst = (scene: Scene, struck: Struck) => new Burst(scene, struck);
export const PLAIN: Omit<Magic, "spend"> = {
  flight: FLIGHT,
  jolt: 6,
  gather: (scene, from, slight) => new Mote(scene, from, slight),
  strike: { ...gentle(PALE, "ember"), harm: burst, banish: burst },
  slay: (scene, card, { from, wait, over }) => new Shatter(scene, card, { wait, from, edge: PALE, pieces: 16, speed: 0.8, over }),
};
