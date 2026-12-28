import type { Snapshot } from "../../../game/types";
import { boxOf, byOid, unitOn } from "../../Stage";
import { chainBox, handBox, lies, still } from "../board";
import { Burn, makeGround } from "../burn";
import { tellBlow } from "../gpu";
import type { Kind } from "../kind";
import type { Box, Scene } from "../kit";
import { Neighbours, type Held, type Rows } from "../neighbours";
import type { Cast, Moments } from "../plan";
import { remains, Stand, type Remains } from "../remains";
import { Blast, Fireball, FLIGHT } from "./fire";
import type { Hit } from "./plan";

/** Damage that is dealt already, but told only when the fire gets there. */
type Due = {
  /** Where the unit was seen last, if it was: that is where it is told, wherever the unit goes. */
  at: Box | null;
  /** Where it lay once it was hit. Not there any more, or killed: `left`. */
  lies: string;
  left: boolean;
  ball?: Fireball;
};
/** What the old board had where something happens. */
type Before = { cast: Cast[]; hits: Hit[]; from: Map<string, Box>; kept: Map<string, Remains>; rows: Rows };

/** So many cards burn at a time; more of them only break apart. */
const BURNING = { full: 4, spare: 2 };

/** Whether it is gone from where it was hit once that is over: destroyed, or brought back to its base instead. */
const leaves = ({ target, killed }: Hit, was: Snapshot, now: Snapshot) => killed || lies(was, target) !== lies(now, target);

/** Spells that deal damage: a ball gathers as one is cast and flies as it resolves. */
export class Spells implements Kind {
  private scene: Scene | null = null;
  /** Balls not yet thrown. */
  private balls = new Map<string, { from: Box; ball: Fireball }>();
  /** What is on its way to a unit. */
  private flying = new Map<Hit, Due>();
  private neighbours = new Neighbours();
  private burning = 0;

  ready() {
    makeGround();
  }

  before(plans: Moments[], was: Snapshot, now: Snapshot, scene: Scene | null) {
    this.scene = scene;
    this.neighbours.before(scene);
    const cast = plans.flatMap((p) => p.cast);
    const hits = plans.flatMap((p) => p.hits);
    const before: Before = { cast, hits, from: new Map(cast.map((c) => [c.id, handBox(scene, c)])), kept: new Map(), rows: new Map() };
    for (const { id } of cast) {
      const left = remains(scene, byOid(id));
      if (left) before.kept.set(id, left);
    }
    for (const hit of hits) {
      const { source, target } = hit;
      if (!before.from.has(source)) before.from.set(source, chainBox(scene));
      const el = unitOn(target);
      const at = el && boxOf(el);
      const left = leaves(hit, was, now);
      this.flying.set(hit, { at: at && still(scene, at), lies: lies(now, target), left });
      if (!at || !left) continue;
      const card = hit.killed && remains(scene, el);
      if (card) before.kept.set(target, card);
      this.neighbours.note(before.rows, el);
    }
    return (scene: Scene) => {
      this.moved(now);
      this.show(scene, before);
      this.neighbours.check();
      this.spent(now);
    };
  }

  finish(past: boolean) {
    if (past) this.flying.clear();
    for (const hit of this.flying.keys()) this.tell(hit);
    this.balls.clear();
  }

  /** A unit that has gone elsewhere since is not hit there: that is told now, where it stood. */
  private moved(now: Snapshot) {
    for (const [hit, due] of this.flying) {
      if (due.left || lies(now, hit.target) === due.lies) continue;
      due.left = true;
      due.ball?.leave();
      this.tell(hit);
    }
  }

  /** The ball of a spell that is no longer on the chain, and has not been thrown, goes out. What became of the spell may be hidden. */
  private spent(now: Snapshot) {
    for (const [id, { ball }] of this.balls) {
      if (now.stack.some((item) => item.sourceObjectId === id)) continue;
      if (ball.waits()) ball.leave();
      this.balls.delete(id);
    }
  }

  /** Numbers, sounds and all: once for each hit, now. */
  private tell(hit: Hit, burnt = false) {
    const due = this.flying.get(hit);
    if (!due) return;
    this.flying.delete(hit);
    tellBlow({ at: due.at && this.edge(due.at), unit: due.left ? null : hit.target, damage: hit.damage, killed: hit.killed, burnt });
  }

  private show(scene: Scene, { cast, hits, from, kept, rows }: Before) {
    const { layer, camera } = scene;
    for (const c of cast) {
      const at = from.get(c.id)!;
      const left = kept.get(c.id);
      if (left) layer.play(new Burn(scene, left, { wait: 0, lasts: 0.5, lit: [0.5, 0], lift: left.box.w * 0.5 }));
      this.balls.set(c.id, { from: at, ball: this.ball(scene, at) });
    }
    const held: Held = { cards: new Set(), rows: new Map(), going: 0 };
    let shaken = false;
    const starts = new Map<string, { from: Box; ball: Fireball | null }>();
    for (const hit of hits) {
      const due = this.flying.get(hit)!;
      if (!due.at) {
        this.tell(hit);
        continue;
      }
      const waiting = this.balls.get(hit.source);
      if (!starts.has(hit.source)) starts.set(hit.source, waiting?.ball.waits() ? waiting : { from: from.get(hit.source)!, ball: null });
      const start = starts.get(hit.source)!;
      // It may be moved along by others while the ball is in the air.
      const where = () => {
        const el = due.left ? null : unitOn(hit.target);
        const now = el && boxOf(el);
        return (due.at = now ? camera.still(now) : due.at!);
      };
      const gone = due.left ? this.goes(scene, kept.get(hit.target), start.from, held) : null;
      const struck = (box: Box, dx: number, dy: number) => {
        layer.play(new Blast(scene, box, dx, dy));
        // Once for all that is hit together.
        if (!shaken) camera.jolt(box.x, box.y, 7);
        shaken = true;
        gone?.hit(dx, dy);
        this.tell(hit, gone instanceof Burn);
      };
      // The one that waited flies at the first of them.
      const ball = start.ball?.waits() ? start.ball : this.ball(scene, start.from);
      due.ball = ball.loose(where, struck);
    }
    if (held.going) this.neighbours.hold(held, rows);
  }

  /** How a card that is gone from there goes: it burns, or stands until it is hit and breaks. Without a picture, and of a unit that lives on elsewhere, only its place stays until then. */
  private goes(scene: Scene, left: Remains | undefined, from: Box, held: Held) {
    held.going++;
    const over = () => {
      if (!--held.going) this.neighbours.release(held);
    };
    if (left && this.burning < BURNING[scene.layer.spare ? "spare" : "full"]) {
      // Lit where the ball comes in, which is from the caster's side.
      const burn = new Burn(scene, left, { wait: FLIGHT, lasts: 1.7, lit: lit(left.box, from), over: () => (this.burning--, over()) });
      this.burning++;
      scene.layer.play(burn);
      return burn;
    }
    const stand = new Stand(scene, left ?? null, over);
    scene.layer.play(stand);
    return stand;
  }

  /** Where a unit's numbers rise, on the screen: at its upper edge, so that both they and the fire can be seen. */
  private edge({ x, y, w, turn }: Box) {
    const h = Math.abs(Math.sin((turn * Math.PI) / 180)) > 0.5 ? w : w * 1.4;
    return { x, y: y - h * 0.28 + (this.scene?.layer.scrolled ?? 0) };
  }

  private ball(scene: Scene, from: Box) {
    const ball = new Fireball(scene, from);
    scene.layer.play(ball);
    return ball;
  }
}

/** Where on a card the fire starts: the edge that faces where the ball came from, in shares of its width and height. */
function lit({ x, y, turn }: Box, from: Box): [number, number] {
  const a = Math.atan2(from.y - y, from.x - x) - (turn * Math.PI) / 180;
  return [0.5 + Math.cos(a) * 0.32, 0.5 + Math.sin(a) * 0.3];
}
