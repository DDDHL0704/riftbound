import { Component, createRef } from "react";
import { cardInfo } from "../../game/cards";
import { gameOver } from "../../game/endReason";
import { onEffectsChange } from "../../game/motion";
import type { Snapshot } from "../../game/types";
import type { EventBatch } from "../../net/client";
import { boxOf, byOid, centre, unitOn } from "../Stage";
import { makeGround } from "./burn";
import { Camera } from "./camera";
import { Blast, Burn, Entrance, Fireball, FLIGHT, Stand, type Box, type Remains, type Scene } from "./effects";
import { claim, gpuFx, gpuWanted, setGpuReady, tellBlow, wipeBlows } from "./gpu";
import { Haze } from "./haze";
import { Layer } from "./layer";
import { Pace, usualGap } from "./pace";
import type { Cast, Hit, Moments } from "./plan";

type Props = {
  snapshot: Snapshot;
  meId: string;
  batches: EventBatch[];
  /** The opening or the mulligan covers the table, or the server cannot be reached: what came in until then is past. */
  quiet?: boolean;
  /** Which game this is: one in which the device could not keep up is played out without the layer. */
  game: string;
};

/** What the old board had where something happens: cards that leave it, and the places of all in the same row. */
type Before = {
  moments: Pick<Moments, "entered" | "cast" | "hits">;
  from: Map<string, Box>;
  places: Map<string, Box>;
  remains: Map<string, Remains>;
  rows: Map<HTMLElement, Map<HTMLElement, Place>>;
};
type Place = { x: number; y: number };
/** Damage that is dealt already, but told only when the fire gets there. */
type Due = {
  /** Where the unit was seen last, if it was: that is where it is told, wherever the unit goes. */
  at: Box | null;
  /** Where it lay once it was hit. Not there any more, or killed: `left`. */
  lies: string;
  left: boolean;
  ball?: Fireball;
};
/** Cards kept where they were, until all that go beside them are gone; and what lies in each of their rows in the meantime. */
type Held = { cards: Set<HTMLElement>; rows: Map<HTMLElement, HTMLElement[]>; going: number };

/** What stands on a unit in the corners of its card. */
const NUMBERS = ".card__power, .card__damage, .card__boon, .card__empower, .card__stun";
/** So many cards burn at a time; more of them only break apart. */
const BURNING = { full: 4, spare: 2 };

/** What this device has shown it can do, for as long as the page is open: it does not start over with every table. */
const device = { able: true, spare: false, offIn: "" };

const inRow = (row: HTMLElement) => [...row.querySelectorAll<HTMLElement>(":scope > .obj")];

/** Where a card lies by the rules, wherever that is on the screen. */
function lies({ players }: Snapshot, id: string) {
  for (const { objects } of Object.values(players)) if (objects[id]) return `${objects[id].location?.zone} ${objects[id].location?.battlefieldObjectId ?? ""}`;
  return "";
}
/** Whether it is gone from where it was hit once that is over: destroyed, or brought back to its base instead. */
const leaves = ({ target, killed }: Hit, was: Snapshot, now: Snapshot) => killed || lies(was, target) !== lies(now, target);

/**
 * Effects drawn by the graphics card over the table: a big unit entering, a fire spell and what it hits, a card burning
 * away. Which events they are is plan.ts, what they look like effects.ts. Purely decorative, like all in Stage.tsx: the
 * board is in its new state at once and can be played on while they run.
 */
export class GpuFx extends Component<Props> {
  private host = createRef<HTMLDivElement>();
  private cards = createRef<HTMLDivElement>();
  private scene: Scene | null = null;
  private starting = 0;
  private unsubscribe = () => {};
  private seen = this.props.batches.at(-1)?.seq ?? 0;
  /** Big units whose cards are still in the air, and balls of fire not yet thrown. */
  private landing = new Map<string, { card: Entrance; place: HTMLElement }>();
  private balls = new Map<string, { from: Box; ball: Fireball }>();
  /** What is on its way to a unit. */
  private flying = new Map<Hit, Due>();
  private held = new Set<Held>();
  /** Where the held ones stood before the board changed again. */
  private stood = new Map<HTMLElement, Place>();
  private burning = 0;

  componentDidMount() {
    document.addEventListener("visibilitychange", this.hidden);
    for (const act of ["pointerdown", "keydown"]) document.addEventListener(act, this.land, true);
    // Switched off, or less motion asked for: that counts from now on, not from the next thing that happens.
    this.unsubscribe = onEffectsChange(() => {
      if (gpuWanted()) return this.prepare();
      this.finish();
      this.drop();
    });
    this.prepare();
  }

  componentWillUnmount() {
    document.removeEventListener("visibilitychange", this.hidden);
    for (const act of ["pointerdown", "keydown"]) document.removeEventListener(act, this.land, true);
    this.unsubscribe();
    clearTimeout(this.starting);
    this.starting = 0;
    this.finish(true);
    this.drop();
  }

  /** Makes the layer, unless there is one or it is not wanted. That takes the page's time once: not while the table is being put up. */
  private prepare() {
    if (this.scene || this.starting || !gpuWanted() || !device.able || device.offIn === this.props.game) return;
    this.starting = window.setTimeout(() => {
      this.starting = 0;
      if (!gpuWanted()) return;
      const layer = Layer.create(this.host.current!);
      if (!layer) return void (device.able = false);
      const cards = this.cards.current!;
      layer.spare = device.spare;
      layer.onFail = this.fail;
      // The browser makes the filter ready when it first shows: that is a moment to be had now, not in mid-flight.
      const air = new Haze(cards, layer);
      air.show(1, 1, 2, 2, 0, 0.01);
      setTimeout(() => air.remove(), 200);
      makeGround();
      this.scene = { layer, camera: new Camera(layer, cards), cards };
      // A phone may take the graphics card away from a page.
      layer.canvas.addEventListener("webglcontextlost", () => this.scene?.layer === layer && this.fail("context lost"));
      setGpuReady(true);
      this.watch(layer);
    }, 300);
  }

  /** Too slow for all of it: first less of it, and if that does not help this game goes on without. It never goes back up. */
  private watch(layer: Layer) {
    const gaps: number[] = [];
    let last = 0;
    const count = (now: number) => {
      if (last) gaps.push(now - last);
      last = now;
      if (gaps.length < 15) return void requestAnimationFrame(count);
      const pace = new Pace(usualGap(gaps));
      layer.onFrame = (gap, at) => {
        if (!pace.late(gap, at)) return;
        if (layer.spare) this.fail("too slow");
        else device.spare = layer.spare = true;
      };
    };
    requestAnimationFrame(count);
  }

  /** This game goes on without the layer. */
  private fail = (why: unknown) => {
    console.warn("[effects] off for this game:", why);
    device.offIn = this.props.game;
    device.spare = true;
    this.finish();
    this.burning = 0;
    this.drop();
  };

  /**
   * All that plays ends now, with everything in its place. Damage still on its way is told where it was to hit, unless
   * that is `past`: the game went back, was left or lost its connection, or nobody saw the page. Then what has come in is
   * never told, and what is up already goes, too.
   */
  private finish(past = false) {
    if (past) {
      this.seen = this.props.batches.at(-1)?.seq ?? this.seen;
      this.flying.clear();
      wipeBlows();
    }
    for (const hit of this.flying.keys()) this.tell(hit);
    this.scene?.layer.stop();
    for (const { place } of this.landing.values()) delete place.dataset.entering;
    this.landing.clear();
    this.balls.clear();
    for (const held of this.held) this.release(held);
  }

  private hidden = () => document.hidden && this.finish(true);

  private drop() {
    this.scene?.layer.dispose();
    this.scene = null;
    setGpuReady(false);
  }

  /** The player uses the table: no unit may be there without being seen. */
  private land = () => {
    for (const { card } of this.landing.values()) card.land();
  };

  getSnapshotBeforeUpdate(prev: Props): Before | "stop" | null {
    const { snapshot, meId, batches, quiet, game } = this.props;
    // Events come ahead of the board they lead to: they wait for it.
    if (snapshot === prev.snapshot && !quiet) return null;
    this.stood = new Map([...this.held].flatMap((h) => [...h.cards]).map((el) => [el, this.place(el)]));
    const fresh = batches.filter((b) => b.seq > this.seen);
    this.seen = batches.at(-1)?.seq ?? this.seen;
    if (quiet || game !== prev.game || fresh.some((b) => b.events.some((e) => e.kind === "MATCH_REWOUND"))) return "stop";
    const plans = fresh.map((b) => claim(b, meId));
    if (!plans.some((p) => p.any)) return null;
    const moments = { entered: plans.flatMap((p) => p.entered), cast: plans.flatMap((p) => p.cast), hits: plans.flatMap((p) => p.hits) };
    const from = new Map([...moments.entered, ...moments.cast].map((c) => [c.id, this.handBox(c)]));
    const places = new Map<string, Box>();
    const remains = new Map<string, Remains>();
    const rows: Before["rows"] = new Map();
    for (const { id } of moments.cast) {
      const left = this.remains(byOid(id));
      if (left) remains.set(id, left);
    }
    for (const hit of moments.hits) {
      const { source, target } = hit;
      if (!from.has(source)) from.set(source, this.chain());
      const el = unitOn(target);
      const at = el && boxOf(el);
      if (!at) continue;
      places.set(target, this.still(at));
      if (!leaves(hit, prev.snapshot, snapshot)) continue;
      const left = hit.killed && this.remains(el);
      if (left) remains.set(target, left);
      const row = el.parentElement!;
      if (!rows.has(row)) rows.set(row, new Map(inRow(row).map((card) => [card, this.place(card)])));
    }
    return { moments, from, places, remains, rows };
  }

  componentDidUpdate(prev: Props, _state: unknown, before: Before | "stop" | null) {
    const { snapshot } = this.props;
    const over = gameOver(snapshot);
    if (before === "stop") this.finish(true);
    else if (over) this.finish();
    // A unit that has gone elsewhere since is not hit there: that is told now, where it stood.
    for (const [hit, due] of this.flying) {
      if (due.left || lies(snapshot, hit.target) === due.lies) continue;
      due.left = true;
      due.ball?.leave();
      this.tell(hit);
    }
    if (before && before !== "stop") {
      for (const hit of before.moments.hits) this.flying.set(hit, { at: before.places.get(hit.target) ?? null, lies: lies(snapshot, hit.target), left: leaves(hit, prev.snapshot, snapshot) });
      try {
        // Without the layer, or at the end of the game, what happened is told at once.
        if (this.scene && gpuFx() && !over) this.show(this.scene, before);
        else this.finish();
      } catch (why) {
        this.fail(why);
      }
    }
    if (snapshot !== prev.snapshot) this.unhold();
    // The ball of a spell that is no longer on the chain, and has not been thrown, goes out. What became of the spell may be hidden.
    for (const [id, { ball }] of this.balls) {
      if (snapshot.stack.some((item) => item.sourceObjectId === id)) continue;
      if (ball.waits()) ball.leave();
      this.balls.delete(id);
    }
    // A unit that moves on before its card is down stands in an element of its own there.
    for (const [id, to] of this.landing) {
      const now = unitOn(id);
      if (now && now !== to.place) this.arriving(id, to.card, now);
    }
    this.prepare();
  }

  /** Numbers, sounds and all: once for each hit, now. */
  private tell(hit: Hit, burnt = false) {
    const due = this.flying.get(hit);
    if (!due) return;
    this.flying.delete(hit);
    tellBlow({ at: due.at && this.edge(due.at), unit: due.left ? null : hit.target, damage: hit.damage, killed: hit.killed, burnt });
  }

  private show(scene: Scene, { moments, from, remains, rows }: Before) {
    const { layer, camera } = scene;
    // What comes next does not wait for a card that is still in the air.
    for (const { card } of this.landing.values()) card.hurry();
    moments.entered.forEach((c, i) => {
      const place = unitOn(c.id);
      if (!place) return;
      const slot = () => {
        const el = unitOn(c.id);
        const at = el && boxOf(el);
        return at && camera.still(at);
      };
      const landed = () => {
        delete this.landing.get(c.id)?.place.dataset.entering;
        this.landing.delete(c.id);
      };
      const entrance = new Entrance(scene, cardInfo(c.cardNo)?.image ?? "", from.get(c.id)!, slot, landed);
      layer.play(entrance);
      this.arriving(c.id, entrance, place);
      // Of several at once the first has the stage.
      if (i) entrance.hurry();
    });
    for (const c of moments.cast) {
      const at = from.get(c.id)!;
      const left = remains.get(c.id);
      if (left) layer.play(new Burn(scene, left, { wait: 0, lasts: 0.5, lit: [0.5, 0], lift: left.box.w * 0.5 }));
      this.balls.set(c.id, { from: at, ball: this.ball(scene, at) });
    }
    const held: Held = { cards: new Set(), rows: new Map(), going: 0 };
    let shaken = false;
    const starts = new Map<string, { from: Box; ball: Fireball | null }>();
    for (const hit of moments.hits) {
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
      const gone = due.left ? this.goes(scene, remains.get(hit.target), start.from, held) : null;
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
    if (held.going) this.hold(held, rows);
  }

  /** How a card that is gone from there goes: it burns, or stands until it is hit and breaks. Without a picture, and of a unit that lives on elsewhere, only its place stays until then. */
  private goes(scene: Scene, left: Remains | undefined, from: Box, held: Held) {
    held.going++;
    const over = () => {
      if (!--held.going) this.release(held);
    };
    if (left && this.burning < BURNING[scene.layer.spare ? "spare" : "full"]) {
      this.burning++;
      // Lit where the ball comes in, which is from the caster's side.
      const burn = new Burn(scene, left, { wait: FLIGHT, lasts: 1.7, lit: lit(left.box, from), over: () => (this.burning--, over()) });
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

  /** The unit itself is there and can be used, only not seen yet. */
  private arriving(id: string, card: Entrance, place: HTMLElement) {
    delete this.landing.get(id)?.place.dataset.entering;
    place.dataset.entering = "";
    this.landing.set(id, { card, place });
  }

  private ball(scene: Scene, from: Box) {
    const ball = new Fireball(scene, from);
    scene.layer.play(ball);
    return ball;
  }

  /** Where a card was in its player's hand; the opponent's come from the middle of theirs. */
  private handBox({ id, mine }: Cast): Box {
    const card = byOid(id);
    const el = card ?? document.querySelector<HTMLElement>(mine ? ".hand" : ".opp-hand");
    const at = (el && boxOf(el)) ?? { x: window.innerWidth / 2, y: mine ? window.innerHeight : 0, w: 0, turn: 0 };
    return this.still(card ? at : { ...at, w: 70 });
  }

  /** Where the chain shows its cards: a spell that has been there so long that its ball went out flies from there. */
  private chain(): Box {
    const pile = document.querySelector<HTMLElement>(".chainchip__pile");
    const middle = centre(document.querySelector(".fields")) ?? { x: window.innerWidth / 2, y: window.innerHeight / 2 };
    return this.still((pile && boxOf(pile)) ?? { ...middle, w: 70, turn: 0 });
  }

  private remains(el: HTMLElement | null): Remains | null {
    const image = el?.querySelector<HTMLImageElement>(":scope > .card-slot > .card > .card__art");
    const slot = el?.querySelector<HTMLElement>(":scope > .card-slot");
    const box = el && boxOf(el);
    if (!image?.naturalWidth || !slot || !box) return null;
    const marks = document.createElement("div");
    marks.className = "gpufx__marks";
    Object.assign(marks.style, { width: `${slot.offsetWidth}px`, height: `${slot.offsetHeight}px` });
    for (const number of slot.querySelectorAll<HTMLElement>(NUMBERS)) {
      const copy = number.cloneNode(true) as HTMLElement;
      // Its size may come from where it was.
      const { minWidth, height, fontSize } = getComputedStyle(number);
      Object.assign(copy.style, { minWidth, height, fontSize });
      marks.append(copy);
    }
    return { box: this.still(box), image, round: parseFloat(getComputedStyle(image).borderTopLeftRadius), marks };
  }

  private place(el: HTMLElement) {
    const { x, y } = el.getBoundingClientRect();
    return this.still({ x, y });
  }
  private still = <P extends { x: number; y: number; w?: number }>(at: P) => this.scene?.camera.still(at) ?? at;

  /** The cards beside one that burns do not move into its place before it is gone. */
  private hold(held: Held, rows: Before["rows"]) {
    for (const [row, places] of rows) {
      const cards = inRow(row);
      // One that came at the same time stands in their way.
      if (cards.some((el) => !places.has(el))) continue;
      held.rows.set(row, cards);
      for (const el of cards) {
        // The last to hold a card has it.
        for (const other of this.held) other.cards.delete(el);
        this.keep(el, places.get(el)!);
        held.cards.add(el);
      }
    }
    this.held.add(held);
  }
  /** A card more or less in a row, and those held there would lie over others: they go to their own places now. */
  private unhold() {
    for (const { cards, rows } of this.held)
      for (const [row, had] of rows) {
        const now = inRow(row);
        if (now.length === had.length && now.every((el) => had.includes(el))) continue;
        rows.delete(row);
        const free = now.filter((el) => cards.delete(el));
        for (const el of free) this.keep(el, this.stood.get(el)!);
        // They are seen there first, or there is nothing to move from.
        void row.offsetWidth;
        this.settle(free);
      }
  }
  private keep(el: HTMLElement, { x, y }: Place) {
    el.style.transition = "none";
    el.style.translate = "none";
    const now = this.place(el);
    el.style.translate = `${x - now.x}px ${y - now.y}px`;
  }
  private release(held: Held) {
    this.held.delete(held);
    this.settle(held.cards);
  }
  private settle(cards: Iterable<HTMLElement>) {
    for (const el of cards) {
      el.style.transition = "translate 0.28s ease-out";
      el.style.translate = "0px 0px";
      const done = () => !this.holds(el) && ["transition", "translate"].forEach((p) => el.style.removeProperty(p));
      // Nothing moves with animations off, or where it stood in its place already.
      const move = el.getAnimations().find((a) => a instanceof CSSTransition && a.transitionProperty === "translate");
      if (move) move.finished.then(done, done);
      else done();
    }
  }
  private holds = (el: HTMLElement) => [...this.held].some((h) => h.cards.has(el));

  render() {
    return (
      <div className="gpufx" ref={this.host} aria-hidden>
        <div className="gpufx__cards" ref={this.cards} />
      </div>
    );
  }
}

/** Where on a card the fire starts: the edge that faces where the ball came from, in shares of its width and height. */
function lit({ x, y, turn }: Box, from: Box): [number, number] {
  const a = Math.atan2(from.y - y, from.x - x) - (turn * Math.PI) / 180;
  return [0.5 + Math.cos(a) * 0.32, 0.5 + Math.sin(a) * 0.3];
}
