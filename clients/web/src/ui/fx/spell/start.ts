import type { Snapshot } from "../../../game/types";
import { boxOf, byOid, unitOn } from "../../Stage";
import { besideBox, chainBox, handBox, lies, standbyBox, still } from "../board";
import { makeGround } from "../burn";
import { wornBox } from "../gear/worn";
import { tellBlow } from "../gpu";
import type { Kind } from "../kind";
import type { Box, Scene } from "../kit";
import type { Held, Neighbours, Rows } from "../neighbours";
import type { Moments } from "../plan";
import { remains, Stand, type Remains } from "../remains";
import { FIRE } from "./fire";
import { HOLY } from "./holy";
import { LIGHTNING } from "./lightning";
import type { Dying, Magic } from "./magic";
import { named, type Color, type Hit, type SpellMoments } from "./plan";
import { ROCK } from "./rock";
import { SHADOW } from "./shadow";
import type { Thrown } from "./thrown";
import { WIND } from "./wind";

const MAGIC: Record<Color, Magic> = { red: FIRE, blue: LIGHTNING, green: WIND, orange: ROCK, purple: SHADOW, yellow: HOLY };

/** What a spell did already, but is seen and told only when it gets there. */
type Due = {
  /** Where the unit was seen last, if it was: that is where it is told, wherever the unit goes. */
  at: Box | null;
  /** Where it lay once it was hit. Not there any more, or killed: `left`. */
  lies: string;
  left: boolean;
  ball?: Thrown;
};
/** What the old board had where something happens. */
type Before = { cast: SpellMoments["cast"]; hits: Hit[]; from: Map<string, Box>; kept: Map<string, Remains>; rows: Rows };

/** So many cards are seen to go at a time, each on a canvas of its own; more of them only vanish in a burst. */
const DYING = { full: 4, spare: 2 };

/** A card that was moved has glided to its new place by then (Card.tsx). */
const GLIDE = 0.3;

/** Whether it is gone from where it was hit once that is over: destroyed, or brought back to its base instead. One that the spell itself has moved is hit in its new place. */
const leaves = ({ target, killed, led }: Hit, was: Snapshot, now: Snapshot) => killed || (led || lies(was, target)) !== lies(now, target);

/** Spells that do something to units: it gathers as one is cast, and goes there as it resolves. */
export class Spells implements Kind {
  private scene: Scene | null = null;
  /** Balls not yet thrown. */
  private balls = new Map<string, { from: Box; ball: Thrown }>();
  /** What is on its way to a unit. */
  private flying = new Map<Hit, Due>();

  constructor(private neighbours: Neighbours) {}

  ready() {
    makeGround();
  }

  before(plans: Moments[], was: Snapshot, now: Snapshot, scene: Scene | null) {
    this.scene = scene;
    this.neighbours.before(scene);
    const cast = plans.flatMap((p) => p.cast);
    const hits = named(plans.flatMap((p) => p.hits), was, now);
    const before: Before = { cast, hits, from: new Map(cast.map((c) => [c.id, (c.revealed && standbyBox(scene, was, c.revealed)) ?? handBox(scene, c)])), kept: new Map(), rows: new Map() };
    for (const { id, revealed } of cast) {
      // One played from standby is seen to turn over where it lay (Stage.tsx).
      const left = !revealed && remains(scene, byOid(id));
      if (left) before.kept.set(id, left);
    }
    for (const hit of hits) {
      const { source, target } = hit;
      if (!before.from.has(source)) before.from.set(source, chainBox(scene));
      const el = unitOn(target);
      const at = el && boxOf(el);
      const left = leaves(hit, was, now);
      // Moved there and gone again at once: the new board does not show it there.
      const there = el && left && hit.led && hit.deed !== "move" ? besideBox(scene, hit.led, el) : null;
      this.flying.set(hit, { at: there ?? (at ? still(scene, at) : wornBox(scene, target)), lies: lies(now, target), left });
      if (!at || !left) continue;
      const card = (hit.killed || hit.banished) && remains(scene, el, there);
      if (card) before.kept.set(target, card);
      if (!there) this.neighbours.note(before.rows, el);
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

  /** Seconds until a spell gets to a card, from when it is shown; 0 with nothing on its way there: its ball had gone out by then. */
  arrives(target: string) {
    for (const [hit, { ball }] of this.flying) if (ball && hit.target === target) return MAGIC[hit.color].flight;
    return 0;
  }

  /** Numbers, sounds and all: once for each hit, now. */
  private tell(hit: Hit, burnt = false) {
    const due = this.flying.get(hit);
    if (!due) return;
    this.flying.delete(hit);
    if (!hit.damage && !hit.killed) return;
    tellBlow({ at: due.at && this.edge(due.at), unit: due.left ? null : hit.target, damage: hit.damage, killed: hit.killed, color: hit.color, burnt });
  }

  private show(scene: Scene, { cast, hits, from, kept, rows }: Before) {
    const { layer, camera } = scene;
    for (const c of cast) {
      const at = from.get(c.id)!;
      const left = kept.get(c.id);
      if (left) layer.play(MAGIC[c.color].spend(scene, left));
      this.balls.set(c.id, { from: at, ball: this.gather(scene, c.color, at) });
    }
    const held: Held = { cards: new Set(), rows: new Map(), going: 0 };
    let shaken = false;
    const starts = new Map<string, { from: Box; ball: Thrown | null }>();
    for (const hit of hits) {
      const due = this.flying.get(hit)!;
      if (!due.at) {
        this.tell(hit);
        continue;
      }
      const magic = MAGIC[hit.color];
      const waiting = this.balls.get(hit.source);
      if (!starts.has(hit.source)) starts.set(hit.source, waiting?.ball.waits() ? waiting : { from: from.get(hit.source)!, ball: null });
      const start = starts.get(hit.source)!;
      // Without a ball that waits for it there is nothing to see of it: it had its effect before (曼舞手雷 as it is played again).
      if (hit.deed === "touch" && !start.ball) {
        this.flying.delete(hit);
        continue;
      }
      const share = hits.filter((h) => h.source === hit.source).length ** -0.5;
      const struck = (at: Box, dx: number, dy: number, gone?: Dying | null) => {
        layer.play(magic.strike[hit.deed](scene, { at, from: start.ball?.home ?? start.from, dx, dy, deed: hit.deed, gone: due.left, share }));
        // Once for all that is hit together.
        if (hit.deed === "harm" && !shaken) camera.jolt(at.x, at.y, magic.jolt);
        if (hit.deed === "harm") shaken = true;
        gone?.hit(dx, dy);
        this.tell(hit, gone !== undefined && !(gone instanceof Stand));
      };
      // It is on its way already: that begins as the spell takes hold of it. A ball that flies at another one goes on.
      if (hit.deed === "move" || hit.deed === "banish") {
        if (start.ball?.waits()) start.ball.leave();
        struck(due.at, 0, 0, hit.banished ? this.goes(scene, magic, kept.get(hit.target), start.from, held, 0) : undefined);
        continue;
      }
      // It may be moved along by others while the ball is in the air.
      const where = () => {
        const el = due.left ? null : unitOn(hit.target);
        const now = el && boxOf(el);
        return (due.at = now ? camera.still(now) : due.at!);
      };
      const gone = due.left ? this.goes(scene, magic, kept.get(hit.target), start.ball?.home ?? start.from, held) : undefined;
      // The one that waited flies at the first of them.
      const ball = start.ball?.waits() ? start.ball : this.gather(scene, hit.color, start.from);
      due.ball = ball.loose(where, (at, dx, dy) => struck(at, dx, dy, gone), hit.led && !due.left ? GLIDE : 0);
    }
    if (held.going) this.neighbours.hold(held, rows);
  }

  /** How a card that is gone from there goes: as the color of the spell has it, or it stands until it is hit and vanishes. Without a picture, and of a unit that lives on elsewhere, only its place stays until then. */
  private goes(scene: Scene, { slay, flight }: Magic, left: Remains | undefined, from: { x: number; y: number }, held: Held, wait = flight): Dying {
    held.going++;
    const over = () => {
      if (!--held.going) this.neighbours.release(held);
    };
    if (left && scene.layer.playing(this) < DYING[scene.layer.spare ? "spare" : "full"]) {
      const card = slay(scene, left, { from, wait, over });
      scene.layer.play(card, { by: this });
      return card;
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

  private gather(scene: Scene, color: Color, from: Box) {
    const ball = MAGIC[color].gather(scene, from);
    scene.layer.play(ball);
    return ball;
  }
}
