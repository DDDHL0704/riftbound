import { Component, createRef } from "react";
import { cardInfo } from "../../game/cards";
import { gameOver } from "../../game/endReason";
import type { Snapshot } from "../../game/types";
import type { EventBatch } from "../../net/client";
import { boxOf, byOid, unitOn } from "../Stage";
import { Camera } from "./camera";
import { Blast, Burn, Entrance, Fireball, FLIGHT, type Box, type Remains, type Scene } from "./effects";
import { gpuFx, gpuWanted, setGpuReady } from "./gpu";
import { Haze } from "./haze";
import { Layer } from "./layer";
import { Pace, usualGap } from "./pace";
import { planMoments, type Cast, type Moments } from "./plan";

type Props = {
  snapshot: Snapshot;
  meId: string;
  batches: EventBatch[];
  /** The opening or the mulligan covers the table. */
  quiet?: boolean;
  /** Which game this is: one in which the device could not keep up is played out without the layer. */
  game: string;
};

/** What the old board had where something happens: cards that leave it, and the places of those beside them. */
type Before = {
  moments: Moments;
  from: Map<string, Box>;
  places: Map<string, Box>;
  remains: Map<string, Remains>;
  beside: { el: HTMLElement; x: number; y: number }[];
};

/** What stands on a unit in the corners of its card. */
const NUMBERS = ".card__power, .card__damage, .card__boon, .card__empower, .card__stun";

/** What this device has shown it can do, for as long as the page is open: it does not start over with every table. */
const device = { able: true, spare: false, slowIn: "" };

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
  private seen = this.props.batches.at(-1)?.seq ?? 0;
  /** Big units whose cards are still in the air, and balls of fire not yet thrown. */
  private landing = new Map<string, { card: Entrance; place: HTMLElement }>();
  private balls = new Map<string, { from: Box; ball: Fireball }>();
  /** Cards kept where they were, until the one that left has burnt. */
  private held = new Set<HTMLElement>();

  componentDidMount() {
    document.addEventListener("visibilitychange", this.clear);
    for (const act of ["pointerdown", "keydown"]) document.addEventListener(act, this.hurry, true);
    this.prepare();
  }

  componentWillUnmount() {
    document.removeEventListener("visibilitychange", this.clear);
    for (const act of ["pointerdown", "keydown"]) document.removeEventListener(act, this.hurry, true);
    clearTimeout(this.starting);
    this.starting = 0;
    this.drop();
  }

  /** Makes the layer, unless there is one or it is not wanted. That takes the page's time once: not while the table is being put up. */
  private prepare() {
    if (this.scene || this.starting || !gpuWanted() || !device.able || device.slowIn === this.props.game) return;
    this.starting = window.setTimeout(() => {
      this.starting = 0;
      const layer = Layer.create(this.host.current!);
      if (!layer) return void (device.able = false);
      const cards = this.cards.current!;
      layer.spare = device.spare;
      // The browser makes the filter ready when it first shows: that is a moment to be had now, not in mid-flight.
      const air = new Haze(cards, layer);
      air.show(1, 1, 2, 2, 0, 0);
      setTimeout(() => air.remove(), 200);
      this.scene = { layer, camera: new Camera(layer, cards), cards };
      // A phone may take the graphics card away from a page that was in the background: the next board makes it anew.
      layer.canvas.addEventListener("webglcontextlost", () => this.scene?.layer === layer && this.drop());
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
      layer.onFrame = (gap) => {
        if (!pace.late(gap)) return;
        if (layer.spare) {
          device.slowIn = this.props.game;
          this.drop();
        } else device.spare = layer.spare = true;
      };
    };
    requestAnimationFrame(count);
  }

  /** All that plays ends now, with everything in its place. */
  private clear = () => {
    this.scene?.layer.stop();
    for (const { place } of this.landing.values()) delete place.dataset.entering;
    this.landing.clear();
    this.balls.clear();
    this.release();
  };

  private drop() {
    this.clear();
    this.scene?.layer.dispose();
    this.scene = null;
    setGpuReady(false);
  }

  /** What comes next does not wait for a card that is still in the air. */
  private hurry = () => {
    for (const { card } of this.landing.values()) card.hurry();
  };

  getSnapshotBeforeUpdate(prev: Props): Before | "stop" | null {
    const { snapshot, meId, batches, quiet, game } = this.props;
    // Events come ahead of the board they lead to: they wait for it.
    if (snapshot === prev.snapshot) return null;
    const events = batches.filter((b) => b.seq > this.seen).flatMap((b) => b.events);
    this.seen = batches.at(-1)?.seq ?? this.seen;
    if (!this.scene) return null;
    if (!gpuFx() || quiet || game !== prev.game || gameOver(snapshot) || events.some((e) => e.kind === "MATCH_REWOUND")) return "stop";
    const moments = planMoments(events, meId);
    if (!moments.any) return null;
    const { camera } = this.scene;
    const from = new Map([...moments.entered, ...moments.cast].map((c) => [c.id, this.handBox(c)]));
    const places = new Map<string, Box>();
    const remains = new Map<string, Remains>();
    const beside: Before["beside"] = [];
    for (const { id } of moments.cast) {
      const left = this.remains(byOid(id));
      if (left) remains.set(id, left);
    }
    for (const { target, killed } of moments.hits) {
      const el = unitOn(target);
      const at = el && boxOf(el);
      if (!at) continue;
      places.set(target, camera.still(at));
      const left = killed && this.remains(el);
      if (!left) continue;
      remains.set(target, left);
      for (const near of el.parentElement?.querySelectorAll<HTMLElement>(":scope > .obj") ?? []) if (near !== el && !beside.some((b) => b.el === near)) beside.push({ el: near, ...this.place(near) });
    }
    return { moments, from, places, remains, beside };
  }

  componentDidUpdate(_prev: Props, _state: unknown, before: Before | "stop" | null) {
    if (before === "stop") this.clear();
    else if (before) this.show(this.scene!, before);
    // A unit that moves on before its card is down stands in an element of its own there.
    for (const [id, to] of this.landing) {
      const now = unitOn(id);
      if (now && now !== to.place) this.arriving(id, to.card, now);
    }
    this.prepare();
  }

  private show(scene: Scene, { moments, from, places, remains, beside }: Before) {
    const { layer, camera } = scene;
    this.hurry();
    this.release();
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
    for (const { source, mine, target } of moments.hits) {
      let at = places.get(target);
      if (!at) continue;
      const left = unitOn(target) ? undefined : remains.get(target);
      const cast = this.balls.get(source) ?? { from: this.handBox({ id: source, cardNo: "", mine }), ball: null };
      // One that lives on may move while the ball is in the air.
      const where = () => {
        const el = left ? null : unitOn(target);
        const now = el && boxOf(el);
        return (at = now ? camera.still(now) : at!);
      };
      // Lit where the ball comes in, which is from the caster's side.
      const burn = left && new Burn(scene, left, { wait: FLIGHT, lasts: 1.7, lit: lit(left.box, cast.from), over: () => this.release() });
      const hit = (box: Box, dx: number, dy: number) => {
        layer.play(new Blast(scene, box, dx, dy));
        burn?.hit(dx, dy);
      };
      if (!cast.ball?.loose(where, hit)) this.ball(scene, cast.from).loose(where, hit);
      if (burn) layer.play(burn);
    }
    // The ball of a spell that hit nothing goes out.
    for (const id of moments.done) {
      this.balls.get(id)?.ball.leave();
      this.balls.delete(id);
    }
    this.hold(beside);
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
    return this.scene!.camera.still(card ? at : { ...at, w: 70 });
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
    return { box: this.scene!.camera.still(box), image, round: parseFloat(getComputedStyle(image).borderTopLeftRadius), marks };
  }

  private place(el: HTMLElement) {
    const { x, y } = el.getBoundingClientRect();
    return this.scene!.camera.still({ x, y });
  }

  /** The cards beside one that burns do not move into its place before it is gone. */
  private hold(beside: Before["beside"]) {
    for (const { el, x, y } of beside) {
      if (!el.isConnected) continue;
      const now = this.place(el);
      if (Math.hypot(x - now.x, y - now.y) < 1) continue;
      el.style.transition = "none";
      el.style.translate = `${x - now.x}px ${y - now.y}px`;
      this.held.add(el);
    }
  }
  private release() {
    for (const el of this.held) {
      el.style.transition = "translate 0.28s ease-out";
      el.style.translate = "0px 0px";
      el.addEventListener("transitionend", () => ["transition", "translate"].forEach((p) => el.style.removeProperty(p)), { once: true });
    }
    this.held.clear();
  }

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
