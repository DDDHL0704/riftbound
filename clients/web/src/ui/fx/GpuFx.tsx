import { Component, createRef } from "react";
import { gameOver } from "../../game/endReason";
import { onEffectsChange } from "../../game/motion";
import type { Prompt, Snapshot } from "../../game/types";
import type { EventBatch } from "../../net/client";
import { Fallen } from "./battle/start";
import { Camera } from "./camera";
import { Conquests } from "./conquer/start";
import { Arrivals } from "./entrance/small";
import { Entrances } from "./entrance/start";
import { Gear } from "./gear/start";
import { claim, gpuFx, gpuWanted, setGpuReady, wipeBlows } from "./gpu";
import { Haze } from "./haze";
import type { Kind } from "./kind";
import type { Scene } from "./kit";
import { Legends } from "./legend/start";
import { Layer } from "./layer";
import { Neighbours } from "./neighbours";
import { Pace, usualGap } from "./pace";
import { Skills } from "./skill/start";
import { Spells } from "./spell/start";

type Props = {
  snapshot: Snapshot;
  meId: string;
  batches: EventBatch[];
  prompt: Prompt | null;
  /** The player is choosing among cards. */
  choosing?: boolean;
  /** A command is on its way to the server. */
  pending: boolean;
  /** The opening or the mulligan covers the table, or the server cannot be reached: what came in until then is past. */
  quiet?: boolean;
  /** Which game this is: one in which the device could not keep up is played out without the layer. */
  game: string;
};

/** What starts the effects on the new board, one of each kind. */
type Start = ReturnType<Kind["before"]>;

/** What makes the table draw something new, which a weak phone is late with. A drag, a pointer or a clock has it drawn again as it is. */
const NEWS = ["snapshot", "batches", "prompt", "pending"] as const;

/** What this device has shown it can do, for as long as the page is open: it does not start over with every table. */
const device = { able: true, spare: false, offIn: "" };

/**
 * Effects drawn by the graphics card over the table. Each kind of them finds its own moments and shows them (kind.ts); this
 * holds the layer they are drawn on. Purely decorative, like all in Stage.tsx: the board is in its new state at once and
 * can be played on while they run.
 */
export class GpuFx extends Component<Props> {
  private host = createRef<HTMLDivElement>();
  private cards = createRef<HTMLDivElement>();
  private scene: Scene | null = null;
  private pace: Pace | null = null;
  private starting = 0;
  private unsubscribe = () => {};
  private seen = this.props.batches.at(-1)?.seq ?? 0;
  private neighbours = new Neighbours();
  private spells = new Spells(this.neighbours);
  /** In this order they start, and are drawn. */
  private kinds: Kind[] = [new Entrances(), new Arrivals(), this.spells, new Skills(this.neighbours), new Fallen(this.neighbours), new Gear(this.neighbours, this.spells), new Conquests(), new Legends()];

  componentDidMount() {
    document.addEventListener("visibilitychange", this.hidden);
    for (const act of ["pointerdown", "keydown"]) document.addEventListener(act, this.used, true);
    document.addEventListener("pointermove", this.dragged, true);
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
    for (const act of ["pointerdown", "keydown"]) document.removeEventListener(act, this.used, true);
    document.removeEventListener("pointermove", this.dragged, true);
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
      for (const kind of this.kinds) kind.ready?.();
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
      const pace = (this.pace = new Pace(usualGap(gaps)));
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
    this.drop();
  };

  /** All that plays ends now, with everything in its place. `past`: what has come in is never told, and what is up already goes, too. */
  private finish(past = false) {
    if (past) {
      this.seen = this.props.batches.at(-1)?.seq ?? this.seen;
      wipeBlows();
    }
    for (const kind of this.kinds) kind.finish?.(past);
    this.scene?.layer.stop();
  }

  private hidden = () => document.hidden && this.finish(true);

  private drop() {
    this.scene?.layer.dispose();
    this.scene = null;
    setGpuReady(false);
  }

  private used = () => {
    for (const kind of this.kinds) kind.used?.();
  };
  private dragged = (e: PointerEvent) => void (e.buttons && this.used());

  getSnapshotBeforeUpdate(prev: Props): Start[] | "stop" | null {
    const { snapshot, meId, batches, quiet, game } = this.props;
    // Events come ahead of the board they lead to: they wait for it.
    if (snapshot === prev.snapshot && !quiet) return null;
    const fresh = batches.filter((b) => b.seq > this.seen);
    this.seen = batches.at(-1)?.seq ?? this.seen;
    if (quiet || game !== prev.game || fresh.some((b) => b.events.some((e) => e.kind === "MATCH_REWOUND"))) return "stop";
    const plans = fresh.map((b) => claim(b, meId));
    return this.kinds.map((kind) => kind.before(plans, prev.snapshot, snapshot, this.scene));
  }

  componentDidUpdate(prev: Props, _state: unknown, starts: Start[] | "stop" | null) {
    if (NEWS.some((name) => this.props[name] !== prev[name])) this.pace?.table(performance.now());
    if (starts === "stop") this.finish(true);
    else if (starts)
      try {
        // Without the layer, or at the end of the game, what happened is told at once.
        if (this.scene && gpuFx() && !gameOver(this.props.snapshot)) for (const start of starts) start(this.scene);
        else this.finish();
      } catch (why) {
        this.fail(why);
      }
    if (this.props.choosing) for (const kind of this.kinds) kind.asked?.();
    this.prepare();
  }

  render() {
    return (
      <div className="gpufx" ref={this.host} aria-hidden>
        <div className="gpufx__cards" ref={this.cards} />
      </div>
    );
  }
}
