import type { Snapshot } from "../../../game/types";
import { unitOn } from "../../Stage";
import type { Kind } from "../kind";
import { rand, times, type Scene } from "../kit";
import type { Rgb } from "../layer";
import type { Held, Neighbours, Rows } from "../neighbours";
import type { Moments } from "../plan";
import { remains } from "../remains";
import { Shatter } from "../shatter";

const STEEL: Rgb = [0.95, 1.05, 1.3];
/** So many cards break at a time, each on a canvas of its own until its last piece is gone; more of them only vanish in a burst. */
const BREAKING = { full: 6, spare: 3 };

/** Units that fall in battle break to pieces at once. */
export class Fallen implements Kind {
  private breaking: Shatter[] = [];

  constructor(private neighbours: Neighbours) {}

  before(plans: Moments[], _was: Snapshot, _now: Snapshot, scene: Scene | null) {
    this.neighbours.before(scene);
    const rows: Rows = new Map();
    const cards = plans
      .flatMap((p) => p.fallen)
      .flatMap((id) => {
        const el = unitOn(id);
        const card = remains(scene, el);
        if (!el || !card) return [];
        this.neighbours.note(rows, el);
        return [{ card, theirs: !!el.closest(".field__row--opp") }];
      });
    return (scene: Scene) => {
      const { layer, camera } = scene;
      const held: Held = { cards: new Set(), rows: new Map(), going: 0 };
      for (const { card, theirs } of cards) {
        const { x, y, w } = card.box;
        this.breaking = layer.playing(this.breaking);
        if (this.breaking.length >= BREAKING[layer.spare ? "spare" : "full"]) {
          times(16, () => {
            const a = rand(0, Math.PI * 2);
            const speed = rand(1.5, 5) * w;
            layer.speck({ kind: "spark", x, y, vx: Math.cos(a) * speed, vy: Math.sin(a) * speed, drag: 3.4, fall: 420, life: rand(0.3, 0.7), size: rand(0.9, 1.8) * (w / 100), grown: 0.5, tint: STEEL });
          });
          continue;
        }
        held.going++;
        const over = () => {
          if (!--held.going) this.neighbours.release(held);
        };
        // The blow comes from across the battlefield.
        const down = theirs ? -1 : 1;
        const pieces = new Shatter(scene, card, { wait: 0, from: { x, y: y - down * w }, edge: STEEL, pieces: 18, speed: 0.9, over });
        pieces.hit(0, down);
        layer.play(pieces);
        this.breaking.push(pieces);
      }
      if (cards.length) camera.jolt(cards[0].card.box.x, cards[0].card.box.y, 5);
      if (held.going) this.neighbours.hold(held, rows);
      this.neighbours.check();
    };
  }
}
