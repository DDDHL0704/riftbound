import { Component, createRef } from "react";
import { cardInfo } from "../../game/cards";
import { gameOver } from "../../game/endReason";
import type { Snapshot } from "../../game/types";
import type { EventBatch } from "../../net/client";
import { boxOf, byOid } from "../Stage";
import { Camera } from "./camera";
import { Blast, Burn, Entrance, Fireball, FLIGHT, type Box, type Remains, type Scene } from "./effects";
import { gpuFx, setGpuReady } from "./gpu";
import { Haze } from "./haze";
import { Layer } from "./layer";
import { planMoments, type Cast, type Moments } from "./plan";

type Props = {
  snapshot: Snapshot;
  meId: string;
  batches: EventBatch[];
  /** The opening or the mulligan covers the table. */
  quiet?: boolean;
};

/** What the old board had where something happens: cards that leave it, and the places of those beside them. */
type Before = {
  moments: Moments;
  from: Map<string, Box>;
  remains: Map<string, Remains>;
  beside: { el: HTMLElement; x: number; y: number }[];
};

/** What stands on a unit in the corners of its card. */
const NUMBERS = ".card__power, .card__damage, .card__boon, .card__empower, .card__stun";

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
  private entrances = new Map<string, Entrance>();
  private balls = new Map<string, { from: Box; ball: Fireball }>();
  /** Cards kept where they were, until the one that left has burnt. */
  private held = new Set<HTMLElement>();

  componentDidMount() {
    // Making the shaders ready takes the page's time once: not while the table is being put up.
    const start = () => {
      const layer = Layer.create(this.host.current!);
      if (!layer) return;
      // The browser makes the filter ready when it first shows: that is a moment to be had now, not in mid-flight.
      const air = new Haze(this.cards.current!);
      air.show(1, 1, 2, 2, 0, 0);
      setTimeout(() => air.remove(), 200);
      this.scene = { layer, camera: new Camera(layer, this.cards.current!), cards: this.cards.current! };
      setGpuReady(true);
      layer.canvas.addEventListener("webglcontextlost", () => setGpuReady(false));
    };
    this.starting = window.setTimeout(start, 300);
  }

  componentWillUnmount() {
    clearTimeout(this.starting);
    setGpuReady(false);
    this.scene?.layer.dispose();
    this.release();
  }

  getSnapshotBeforeUpdate(prev: Props): Before | "stop" | null {
    const { snapshot, meId, batches, quiet } = this.props;
    // Events come ahead of the board they lead to: they wait for it.
    if (snapshot === prev.snapshot) return null;
    const events = batches.filter((b) => b.seq > this.seen).flatMap((b) => b.events);
    this.seen = batches.at(-1)?.seq ?? this.seen;
    if (!this.scene) return null;
    if (!gpuFx() || quiet || gameOver(snapshot) || events.some((e) => e.kind === "MATCH_REWOUND")) return "stop";
    const moments = planMoments(events, meId);
    if (!Object.values(moments).some((m) => m.length)) return null;
    const from = new Map([...moments.shown, ...moments.entered, ...moments.cast].map((c) => [c.id, this.handBox(c)]));
    const remains = new Map<string, Remains>();
    const beside: Before["beside"] = [];
    for (const id of [...moments.cast.map((c) => c.id), ...moments.hits.filter((h) => h.killed).map((h) => h.target)]) {
      const el = byOid(id);
      const left = el && this.remains(el);
      if (left) remains.set(id, left);
    }
    for (const { target, killed } of moments.hits)
      if (killed && remains.has(target))
        for (const el of byOid(target)?.parentElement?.querySelectorAll<HTMLElement>(":scope > .obj") ?? []) if (el.dataset.oid !== target && !beside.some((b) => b.el === el)) beside.push({ el, ...this.place(el) });
    return { moments, from, remains, beside };
  }

  componentDidUpdate(_prev: Props, _state: unknown, before: Before | "stop" | null) {
    if (before === "stop") {
      this.scene?.layer.stop();
      this.entrances.clear();
      this.balls.clear();
      return this.release();
    }
    if (before) this.show(this.scene!, before);
  }

  private show(scene: Scene, { moments, from, remains, beside }: Before) {
    const { layer } = scene;
    // The opponent's card is shown large beside the table while it is on the chain (Spotlight): only its landing is for here.
    for (const c of moments.shown) if (c.mine) this.enter(scene, c, from.get(c.id)!);
    for (const c of moments.entered) {
      const slot = () => {
        const el = byOid(c.id);
        const at = el && boxOf(el);
        return at && scene.camera.still(at);
      };
      const place = byOid(c.id);
      if (!place) continue;
      // The unit itself is there and can be used, only not seen yet.
      place.dataset.entering = "";
      const landed = () => void delete place.dataset.entering;
      if (!this.entrances.get(c.id)?.land(slot, landed)) this.enter(scene, c, from.get(c.id)!).land(slot, landed);
      this.entrances.delete(c.id);
    }
    for (const c of moments.cast) {
      const at = from.get(c.id)!;
      const left = remains.get(c.id);
      if (left) layer.play(new Burn(scene, left, { wait: 0, lasts: 0.5, lit: [0.5, 0], lift: left.box.w * 0.5 }));
      this.balls.set(c.id, { from: at, ball: this.ball(scene, at) });
    }
    for (const { source, mine, target, killed } of moments.hits) {
      const left = killed ? remains.get(target) : undefined;
      const el = byOid(target);
      const at = left?.box ?? (el && boxOf(el) && scene.camera.still(boxOf(el)!));
      if (!at) continue;
      const cast = this.balls.get(source) ?? { from: this.handBox({ id: source, cardNo: "", mine }), ball: null };
      // Lit where the ball comes in, which is from the caster's side.
      const burn = left && new Burn(scene, left, { wait: FLIGHT, lasts: 1.7, lit: lit(left.box, cast.from), over: () => this.release() });
      const hit = (dx: number, dy: number) => {
        layer.play(new Blast(scene, at, dx, dy));
        burn?.hit(dx, dy);
      };
      if (!cast.ball?.loose(at, hit)) this.ball(scene, cast.from).loose(at, hit);
      if (burn) layer.play(burn);
    }
    for (const h of moments.hits) this.balls.delete(h.source);
    this.hold(beside);
  }

  private enter(scene: Scene, { id, cardNo }: Cast, from: Box) {
    const entrance = new Entrance(scene, cardInfo(cardNo)?.image ?? "", from);
    this.entrances.set(id, entrance);
    scene.layer.play(entrance);
    return entrance;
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

  private remains(el: HTMLElement): Remains | null {
    const image = el.querySelector<HTMLImageElement>(":scope > .card-slot > .card > .card__art");
    const slot = el.querySelector<HTMLElement>(":scope > .card-slot");
    const box = boxOf(el);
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
    this.release();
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
