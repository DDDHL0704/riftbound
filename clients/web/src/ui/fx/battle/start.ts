import type { Snapshot } from "../../../game/types";
import { boxOf, unitOn } from "../../Stage";
import { lies, still } from "../board";
import type { Kind } from "../kind";
import { rand, times, type Box, type Scene } from "../kit";
import type { Rgb } from "../layer";
import type { Held, Neighbours, Rows } from "../neighbours";
import type { Moments } from "../plan";
import { remains, type Remains } from "../remains";
import { Shatter } from "../shatter";
import { extent } from "../spell/landing";
import { Charge, MEET } from "./charge";
import { Blow, force, Meeting } from "./look";
import type { Fighter } from "./plan";

const STEEL: Rgb = [0.95, 1.05, 1.3];
/** So many cards break at a time, each on a canvas of its own until its last piece is gone; more of them only vanish in a burst. */
const BREAKING = { full: 6, spare: 3 };

/** One of a battle where it stood in it. `reach`: so far it runs at the others, upwards if that is below 0. */
type Stood = Fighter & { el: HTMLElement; box: Box; card: Remains | null; reach: number; side: 1 | -1 };
type Met = { stood: Stood[]; at: Box; wide: number; power: number };

/** Two sides that run into each other, and the units that fall: they break to pieces. */
export class Fallen implements Kind {
  /** Those whose likeness is still at it, while the cards themselves are back in the base unseen. */
  private away = new Set<Charge>();

  constructor(private neighbours: Neighbours) {}

  before(plans: Moments[], was: Snapshot, _now: Snapshot, scene: Scene | null) {
    this.neighbours.before(scene);
    const rows: Rows = new Map();
    // Only those that stand there: several steps can come at once, and one of them may have brought a unit there.
    const met = plans.flatMap((p) => p.clashes).flatMap(({ field, fighters }) => meet(scene, fighters.filter((f) => lies(was, f.id) === field)) ?? []);
    const reach = new Map(met.flatMap((m) => m.stood.map((s) => [s.id, s.reach])));
    const fallen = plans.flatMap((p) => p.fallen);
    const cards = fallen.flatMap((id) => {
      const el = unitOn(id);
      const card = remains(scene, el);
      if (!el || !card) return [];
      this.neighbours.note(rows, el);
      return [{ card, theirs: isTheirs(el), reach: reach.get(id) }];
    });
    return (scene: Scene) => {
      const { layer, camera } = scene;
      for (const m of met) {
        for (const s of m.stood.filter((s) => !fallen.includes(s.id))) this.stand(scene, s);
        layer.play(new Meeting(scene, m.at, m.wide, m.power, MEET));
      }
      const held: Held = { cards: new Set(), rows: new Map(), going: 0 };
      for (const { card, theirs, reach } of cards) {
        const { x, y, w } = card.box;
        const wait = reach === undefined ? 0 : MEET;
        if (layer.playing(this) >= BREAKING[layer.spare ? "spare" : "full"]) {
          times(16, () => {
            const a = rand(0, Math.PI * 2);
            const speed = rand(1.5, 5) * w;
            layer.speck({ kind: "spark", x, y, vx: Math.cos(a) * speed, vy: Math.sin(a) * speed, drag: 3.4, fall: 420, wait, life: rand(0.3, 0.7), size: rand(0.9, 1.8) * (w / 100), grown: 0.5, tint: STEEL });
          });
          continue;
        }
        held.going++;
        const over = () => {
          if (!--held.going) this.neighbours.release(held);
        };
        // The blow comes from across the battlefield.
        const down = theirs ? -1 : 1;
        const pieces = new Shatter(scene, card, { wait, leap: reach, crack: reach === undefined ? undefined : 0.03, from: { x, y: y - down * w }, edge: STEEL, pieces: 18, speed: 0.9, over });
        pieces.hit(0, down);
        layer.play(pieces, { by: this });
      }
      if (cards.length && !met.length) camera.jolt(cards[0].card.box.x, cards[0].card.box.y, 5);
      if (held.going) this.neighbours.hold(held, rows);
      this.neighbours.check();
    };
  }

  /** No unit may be there without being seen as the player reaches for the cards, or has to choose among them. */
  used() {
    for (const charge of this.away) charge.land();
    this.away.clear();
  }
  asked() {
    this.used();
  }

  /** One that does not fall runs at the others as well, and it is seen what that did to it. */
  private stand(scene: Scene, { id, el, box, card, reach, side, damage, kept, spared }: Stood) {
    const now = unitOn(id);
    // Put away among others or taken from the board since: there is nothing to see it on.
    if (!now || (now !== el && !card)) return;
    const charge = new Charge(scene, now, now === el ? null : card, box, reach);
    scene.layer.play(charge);
    if (now !== el) this.away.add(charge);
    if (damage || kept || spared) scene.layer.play(new Blow(scene, () => charge.at(), side, damage, kept, MEET));
  }
}

const isTheirs = (el: Element) => !!el.closest(".field__row--opp");

/** Where all of them stand, and where that makes them meet. Null if one side cannot be seen. */
function meet(scene: Scene | null, fighters: Fighter[]): Met | null {
  const seen = fighters.flatMap((f) => {
    const el = unitOn(f.id);
    const at = el && boxOf(el);
    if (!at) return [];
    const box = still(scene, at);
    // The side of it that faces the others.
    const side: 1 | -1 = isTheirs(el) ? 1 : -1;
    return [{ ...f, el, box, side, card: remains(scene, el), edge: box.y + side * extent(box)[1] }];
  });
  const [theirs, mine] = [1, -1].map((side) => seen.filter((s) => s.side === side));
  if (!theirs.length || !mine.length) return null;
  const line = (Math.max(...theirs.map((s) => s.edge)) + Math.min(...mine.map((s) => s.edge))) / 2;
  const xs = seen.map((s) => s.box.x);
  const [left, right] = [Math.min(...xs), Math.max(...xs)];
  const { w } = seen[0].box;
  return {
    // They do not quite get there: the battlefield lies between them.
    stood: seen.map((s) => ({ ...s, reach: Math.max(-w * 0.55, Math.min(w * 0.55, (line - s.edge) * 0.85)) })),
    at: { x: (left + right) / 2, y: line, w, turn: 0 },
    wide: right - left,
    power: force(seen.reduce((sum, s) => sum + s.damage, 0) / 2),
  };
}
