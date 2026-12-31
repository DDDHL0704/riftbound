import { Component, useEffect, useState, type CSSProperties } from "react";
import { motion } from "motion/react";
import { client, type EventBatch } from "../net/client";
import { smallArt } from "../game/art";
import { cardInfo } from "../game/cards";
import { planChanges, planTable, type TableChange, type UnitChange } from "../game/changes";
import { gameOver } from "../game/endReason";
import { flightDelay, flightTime, planFlights, type Flight, type Spot } from "../game/flights";
import { motionSpeed } from "../game/motion";
import type { PlayRecord } from "../game/plays";
import { cue, dropPointCue } from "../game/sound";
import type { GameEvent, Snapshot } from "../game/types";
import { Art } from "./Art";
import { LANDS, pointsComing } from "./fx/conquer/score";
import { claim, onTold, onWipe } from "./fx/gpu";
import type { HoverHandler } from "./Card";
import { SHORTCUTS } from "./table/shortcuts";

/*
 * Staging for the moments that decide a match: a battle being declared, spells and abilities
 * flying to their targets, and a battlefield changing hands or being held; and for cards on their way
 * between the piles, the hands and the table. Purely decorative and driven by the server's events;
 * nothing here reads or changes game state.
 */

type Pos = { x: number; y: number };
type Bolt = { id: number; from: Pos; to: Pos; mine: boolean; delay: number };
type Mark = { id: number; field: string; at: Pos; kind: "clash" | "conquer" | "hold"; mine: boolean; text: string };

let seq = 0;
const vars = (v: Record<string, string | number>) => v as CSSProperties;

export function centre(el: Element | null | undefined): Pos | null {
  const r = el?.getBoundingClientRect();
  return r && r.width ? { x: r.left + r.width / 2, y: r.top + r.height / 2 } : null;
}
export const byOid = (id: unknown) => (typeof id === "string" ? document.querySelector<HTMLElement>(`[data-oid="${CSS.escape(id)}"]`) : null);
/**
 * Where a battlefield tells that it is held. That comes with the turn's banner, which lies across the middle of the table:
 * it goes right beside that, on the side of the player who has no unit there.
 */
export function heldAt(field: unknown, mine: boolean): Pos | null {
  const at = centre(byOid(field));
  const table = centre(document.querySelector(".board"));
  return at && table && { x: at.x, y: table.y + (mine ? -102 : 102) };
}
/** The stamp a battlefield gets as a battle for it begins, or as it changes hands or is held. */
export function markOf({ kind, payload: p = {} }: GameEvent, meId: string): Mark | null {
  const field = byOid(p.battlefieldObjectId ?? p.battlefieldId);
  const id = field?.dataset.oid ?? "";
  const mine = p.playerId === meId;
  const mark = (kind: Mark["kind"], text: string, at: Pos | null) => at && { id: ++seq, field: id, at, kind, mine, text };
  if (kind === "BATTLE_DECLARED") return mark("clash", "交战", centre(field));
  if (kind === "BATTLEFIELD_CONQUERED") return mark("conquer", "征服", centre(field));
  if (kind === "BATTLEFIELD_HELD") return mark("hold", "据守", heldAt(id, mine));
  return null;
}
/** The last one on each battlefield: on top of each other, as that of a battle and that of its outcome, they could not be read. */
export const lastMarks = (marks: Mark[]) => marks.filter((m) => !marks.some((later) => later.id > m.id && later.field === m.field));
/** A unit where it stands on the table, and not the same card in a hand or on a pile. */
export const unitOn = (id: unknown) => {
  const el = byOid(id);
  return el?.matches(".obj") && !el.closest(".hand__card") ? el : null;
};

const flashes = new WeakMap<Element, Map<string, number>>();
/** Restarts a one-shot CSS animation class on an element, for `ms` or for good; the same one again, before the first has ended, plays in full. */
export function flash(el: Element | null, cls: string, ms?: number, style?: Record<string, string>) {
  if (!(el instanceof HTMLElement)) return;
  const ends = flashes.get(el) ?? new Map<string, number>();
  clearTimeout(ends.get(cls));
  el.classList.remove(cls);
  for (const [k, v] of Object.entries(style ?? {})) el.style.setProperty(k, v);
  void el.offsetWidth;
  el.classList.add(cls);
  if (ms) flashes.set(el, ends.set(cls, window.setTimeout(() => el.classList.remove(cls), ms)));
}

export function Stage({ meId }: { meId: string }) {
  const [bolts, setBolts] = useState<Bolt[]>([]);
  const [marks, setMarks] = useState<Mark[]>([]);

  useEffect(() => {
    let lastSeq = client.state.eventBatches.at(-1)?.seq ?? 0;
    const stamp = (next: Mark[]) => {
      if (!next.length) return;
      setMarks((cur) => lastMarks([...cur, ...next]));
      const ids = new Set(next.map((m) => m.id));
      setTimeout(() => setMarks((cur) => cur.filter((m) => !ids.has(m.id))), 1600);
    };
    /** A battlefield changed hands or was held: its card turns over or lights up, too. */
    const taken = (event: GameEvent): Mark[] => {
      const mark = markOf(event, meId);
      if (!mark) return [];
      const card = byOid(mark.field)?.querySelector(".field__card") ?? null;
      if (mark.kind !== "clash") flash(card, mark.kind === "conquer" ? "stage-flip" : "stage-hold", 1000, { "--side": mark.mine ? "var(--brass)" : "var(--glacier)" });
      return [mark];
    };
    const unhear = onTold((event) => stamp(taken(event)));
    const unwipe = onWipe(() => {
      setMarks((cur) => (cur.length ? [] : cur));
      setBolts((cur) => (cur.length ? [] : cur));
    });
    // Measured in the store listener, before React renders the snapshot that moves the cards.
    const unsubscribe = client.subscribe(() => {
      const fresh = client.state.eventBatches.filter((b) => b.seq > lastSeq);
      if (!fresh.length) return;
      lastSeq = fresh[fresh.length - 1].seq;
      const nextBolts: Bolt[] = [];
      const nextMarks: Mark[] = [];
      // A spell gathers where it was cast and flies when it resolves (fx/spell).
      const fires = fresh.flatMap((b) => claim(b, meId).cast);
      // As one of an ability does (fx/skill).
      const aimed = (e: GameEvent) => fresh.some((b) => claim(b, meId).aimed.has(e));
      for (const e of fresh.flatMap((b) => b.events.filter((e) => !claim(b, meId).told.has(e)))) {
        const p = e.payload ?? {};
        if (e.kind === "STACK_ITEM_ADDED") {
          const targets = (Array.isArray(p.targetObjectIds) ? p.targetObjectIds : p.targetObjectId ? [p.targetObjectId] : []) as string[];
          if (!targets.length || fires.some((c) => c.id === p.sourceObjectId) || aimed(e)) continue;
          const mine = p.controllerId === meId;
          // A spell from the opponent's hidden hand starts from their side of the table.
          const from = centre(byOid(p.sourceObjectId)) ?? centre(document.querySelector(mine ? ".hand" : ".opp-hand"));
          if (!from) continue;
          targets.forEach((t, i) => {
            const to = centre(byOid(t));
            if (to && Math.hypot(to.x - from.x, to.y - from.y) > 30) nextBolts.push({ id: ++seq, from, to, mine, delay: i * 0.08 });
          });
        } else if (e.kind === "BATTLE_DECLARED") {
          const mine = p.playerId === meId;
          nextMarks.push(...taken(e));
          flash(byOid(p.battlefieldId), "stage-clash", 900);
          // The layer has them run into each other (fx/battle).
          if (fresh.some((b) => claim(b, meId).clashes.some((c) => c.field === p.battlefieldId))) continue;
          // Attackers lunge toward the rift: the player's from below, the opponent's from above.
          for (const id of (p.attackerObjectIds as string[] | undefined) ?? []) flash(byOid(id), "stage-lunge", 650, { "--lunge": mine ? "-16px" : "16px" });
          for (const id of (p.defenderObjectIds as string[] | undefined) ?? []) flash(byOid(id), "stage-brace", 650);
        } else nextMarks.push(...taken(e));
      }
      if (nextBolts.length) {
        setBolts((cur) => [...cur, ...nextBolts]);
        const ids = new Set(nextBolts.map((b) => b.id));
        setTimeout(() => setBolts((cur) => cur.filter((b) => !ids.has(b.id))), 1300);
      }
      stamp(nextMarks);
    });
    return () => {
      unsubscribe();
      unhear();
      unwipe();
    };
  }, [meId]);

  if (!bolts.length && !marks.length) return null;
  return (
    <div className="stage" aria-hidden>
      {bolts.map((b) => {
        const dx = b.to.x - b.from.x;
        const dy = b.to.y - b.from.y;
        return (
          <span
            key={b.id}
            className={`stage__bolt stage__bolt--${b.mine ? "me" : "opp"}`}
            style={vars({ left: `${b.from.x}px`, top: `${b.from.y}px`, "--dx": `${dx}px`, "--dy": `${dy}px`, "--angle": `${Math.atan2(dy, dx)}rad`, "--len": `${Math.hypot(dx, dy)}px`, "--delay": `${b.delay}s` })}
          >
            <i className="stage__trail" />
            <i className="stage__orb" />
            <i className="stage__hit" />
          </span>
        );
      })}
      {marks.map((m) => (
        <span key={m.id} className={`stage__mark stage__mark--${m.kind} stage__mark--${m.mine ? "me" : "opp"}`} style={{ left: m.at.x, top: m.at.y }}>
          {m.kind === "clash" && (
            <svg className="stage__blades" viewBox="0 0 100 100">
              <path d="M18 18 L70 70 M70 70 l8 -2 l-2 8 z M24 34 l10 -10" />
              <path d="M82 18 L30 70 M30 70 l-8 -2 l2 8 z M76 34 l-10 -10" />
            </svg>
          )}
          <b>{m.text}</b>
        </span>
      ))}
    </div>
  );
}

/**
 * A card's place on the screen: its centre, the width it is drawn at, how far it is turned (a fanned hand, an exhausted
 * card), and whether a card is drawn there at all (a pile's link and a gear's tag only stand for one).
 */
type Box = Pos & { w: number; turn: number; card: boolean };
type Leaving = Flight & { start: Box };
/** `slot` is what the card lands in or on, none when it stays where it turned over; `wait` holds it back at the start, in seconds. */
type Flying = Leaving & { id: number; slot: HTMLElement | null; end: Box; wait: number; ends: number };

/** What stands at a spot now: a card or a gear's tag, one back of a face-down hand, a standby card, all of a player's on a battlefield, or a pile. */
export function standing(spot: Spot) {
  const el = (selector: string) => document.querySelector<HTMLElement>(selector);
  switch (spot.at) {
    case "card":
      return byOid(spot.id);
    case "back":
      return document.querySelectorAll<HTMLElement>(`[data-hand="${CSS.escape(spot.player)}"] > .opp-hand__card`)[spot.index];
    case "slot":
      return el(`[data-slot="${CSS.escape(spot.id)}"]`);
    case "slots":
      return el(`[data-slot="${CSS.escape(spot.id)}"]`)?.parentElement;
    default:
      return el(`[data-pile="${spot.at}:${CSS.escape(spot.player)}"]`);
  }
}

const turnOf = (el: Element | null | undefined) => {
  if (!el) return 0;
  const m = new DOMMatrix(getComputedStyle(el).transform);
  return (Math.atan2(m.b, m.a) * 180) / Math.PI;
};

export function boxOf(place: HTMLElement): Box | null {
  // The card as it shows: raised under the pointer, or lying on its side in a place that is wider.
  const el = place.querySelector<HTMLElement>(":scope > .card-slot > .card") ?? place;
  const at = centre(el);
  if (!at) return null;
  // A replay's board is scaled down on a narrow screen, and the camera of the effects moves the parts of the table closer
  // (fx/camera.ts). A gear tag or a pile's link is no card: its height is the width.
  const board = el.closest<HTMLElement>(".board > .side, .field, .board");
  const zoom = board ? board.getBoundingClientRect().width / board.offsetWidth : 1;
  // Of several standby cards: the middle of them, as wide as one.
  const one = el.querySelector<HTMLElement>(":scope > .standby-hidden") ?? el;
  return {
    ...at,
    w: Math.min(one.offsetWidth, one.offsetHeight) * zoom,
    turn: turnOf(el) + turnOf(el.parentElement?.closest(".hand__card")),
    card: !el.matches(".piles__link, .obj__gear-item"),
  };
}

type FlightsProps = {
  snapshot: Snapshot;
  meId: string;
  /** What led to this board: the live table's running list, or one frame of a replay or a watch with its place as `seq`. */
  batches: EventBatch[];
  /** Frames can be stepped back through and skipped: cards fly only to the one right after the frame on screen, and silently. */
  frames?: boolean;
  /** This frame replaced the board (game/watch.ts): it counts as jumped to. */
  reset?: boolean;
  /** The opening or the mulligan covers the table and deals its own cards. */
  quiet?: boolean;
};

/** What one step gives to show: cards that go somewhere, units that changed where they stand (`lit`: the layer has a light of its own there), and the table around them. */
type Step = { leaving: Leaving[]; changes: UnitChange[]; lit: Set<string>; table: TableChange; chain: Pos | null };
/** A card that breaks apart on the chain. */
type Broken = Pos & { id: number; cardNo?: string; wait: number; ends: number };

/**
 * Cards drawn, discarded, returned to a hand or recycled fly from where they were to where they went, as does gear put
 * on a unit or taken off; a standby card turns over where it lay (which ones, and which side up, is game/flights.ts).
 * The card itself is in its new place at once: a drawn one waits in the hand unseen, but it can already be played. A
 * class, as only getSnapshotBeforeUpdate still sees the old board at the moment the new one replaces it.
 */
export class Flights extends Component<FlightsProps, { flying: Flying[]; broken: Broken[] }> {
  state = { flying: [] as Flying[], broken: [] as Broken[] };
  /** The last batch that is on the board; at the start all of them are history. */
  private seen = this.props.batches.at(-1)?.seq ?? 0;
  private frame = 0;

  getSnapshotBeforeUpdate(prev: FlightsProps): Step | "jump" | null {
    const { snapshot, meId, batches, frames, reset, quiet } = this.props;
    // Events come ahead of the board they lead to: they wait for it.
    if (snapshot === prev.snapshot) return null;
    const fresh = batches.filter((b) => b.seq > this.seen);
    const events = fresh.flatMap((b) => b.events);
    const follows = !frames || (!reset && batches[0]?.seq === this.seen + 1);
    this.seen = batches.at(-1)?.seq ?? this.seen;
    const over = gameOver(snapshot) && !gameOver(prev.snapshot);
    if (!follows || over || events.some((e) => e.kind === "MATCH_REWOUND")) return "jump";
    if (quiet || prev.quiet) return null;
    const table = planTable(prev.snapshot, snapshot, events);
    // The layer has a ring of its own for a legend (fx/legend).
    if (fresh.some((b) => claim(b, meId).any)) table.legends = [];
    // Nothing is drawn in a background tab, but it is heard, as is all else that happens there.
    if (document.hidden) return { leaving: [], changes: [], lit: new Set(), table, chain: null };
    const leaving = planFlights(prev.snapshot, snapshot, events, meId).flatMap((flight) => {
      const el = standing(flight.from);
      const start = el && boxOf(el);
      return start ? [{ ...flight, start }] : [];
    });
    // A replay and a watcher's table have no chain to point at: there it is the middle of the table.
    const chain = table.countered.length ? centre(document.querySelector(".chainchip__pile") ?? document.querySelector(".fields")) : null;
    const lit = new Set(fresh.flatMap((b) => claim(b, meId).acts.map((act) => act.target)));
    return { leaving, changes: planChanges(prev.snapshot, snapshot, events), lit, table, chain };
  }

  componentDidUpdate(_prev: FlightsProps, _state: unknown, step: Step | "jump" | null) {
    if (step === "jump") return this.clear();
    if (step?.leaving.length) this.launch(step.leaving);
    if (step?.changes.length) showChanges(step);
    if (step) this.showTable(step);
  }

  componentWillUnmount() {
    cancelAnimationFrame(this.frame);
  }

  /**
   * Another frame was jumped to, the game went back to an earlier position, or it is over: what is still in the air or
   * alight ends, and the cards that were to land show at once.
   */
  private clear() {
    dropPointCue();
    for (const { slot } of this.state.flying) for (const time of ["--fly", "--wait"]) slot?.style.setProperty(time, "0s");
    for (const cls of LIGHTS) for (const el of document.querySelectorAll(`.${cls}`)) el.classList.remove(cls);
    if (this.state.flying.length || this.state.broken.length) this.setState({ flying: [], broken: [] });
  }

  private launch(leaving: Leaving[]) {
    const draws = leaving.filter((f) => f.from.at === "deck");
    if (draws.length && !this.props.frames) cue(draws.some((f) => f.to.at === "card") ? "draw" : "draw-opp");
    if (motionSpeed() === "off") return;
    // With reduced motion the new cards of a hand fade in where they are, and nothing flies (stage.css).
    const still = matchMedia("(prefers-reduced-motion: reduce)").matches;
    const landing = leaving.flatMap((f, i) => {
      const stays = f.to === f.from;
      const el = stays ? null : standing(f.to);
      if (!stays && !el) return [];
      return [{ ...f, slot: el?.closest<HTMLElement>(".hand__card") ?? el ?? null, wait: still ? 0 : flightDelay(i, leaving.length) }];
    });
    hideUntilLanded(landing.flatMap((f) => (f.slot && (f.to.at === "card" || f.to.at === "back") ? [{ slot: f.slot, fly: flightTime(f), wait: f.wait }] : [])));
    if (still) return;
    const now = performance.now();
    const flying = landing.flatMap((f) => {
      const end = f.slot ? boxOf(f.slot) : f.start;
      return end ? [{ ...f, id: ++seq, end, ends: now + (f.wait + flightTime(f)) * 1000 + 200 }] : [];
    });
    this.setState((s) => ({ flying: [...s.flying, ...flying] }));
    this.frame ||= requestAnimationFrame(this.follow);
  }

  /** Around the cards: a countered one breaks on the chain, a legend that acts is ringed. Match point is only heard here; the score column shows it (ScoreSpine). */
  private showTable({ table: { countered, legends, point }, chain }: Step) {
    if (!this.props.frames) {
      if (countered.length) cue("counter");
      // It follows the point's own chime, which may still have to wait for its light.
      if (point.length) cue(point.includes(this.props.meId) ? "point" : "point-opp", point.some(pointsComing) ? LANDS / (motionSpeed() === "fast" ? 2 : 1) : 0);
    }
    if (motionSpeed() === "off" || matchMedia("(prefers-reduced-motion: reduce)").matches) return;
    legends.forEach((id, i) => flash(byOid(id), "fx-legend", 1000, { "--after": `${flightDelay(i, legends.length)}s` }));
    if (!chain) return;
    const now = performance.now();
    const broken = countered.map((cardNo, i) => ({ ...chain, cardNo, id: ++seq, wait: flightDelay(i, countered.length), ends: now + (flightDelay(i, countered.length) + BREAK_S) * 1000 + 200 }));
    this.setState((s) => ({ broken: [...s.broken, ...broken] }));
    this.frame ||= requestAnimationFrame(this.follow);
  }

  /**
   * Runs while cards fly or break. One that has landed, or whose card has left its place again, goes; the others aim for where
   * their place is now, as a hand makes room and lies flat once it is long.
   */
  private follow = (now: number) => {
    const { flying } = this.state;
    const next = flying.flatMap((f) => {
      const end = now >= f.ends ? null : f.slot ? f.slot.isConnected && boxOf(f.slot) : f.end;
      if (!end) return [];
      return [Math.hypot(end.x - f.end.x, end.y - f.end.y) < 1 ? f : { ...f, end }];
    });
    if (next.length < flying.length || next.some((f, i) => f !== flying[i])) this.setState({ flying: next });
    const whole = this.state.broken.filter((b) => now < b.ends);
    if (whole.length < this.state.broken.length) this.setState({ broken: whole });
    this.frame = next.length || whole.length ? requestAnimationFrame(this.follow) : 0;
  };

  render() {
    const { flying, broken } = this.state;
    if (!flying.length && !broken.length) return null;
    return (
      <div className="stage" aria-hidden>
        {flying.map((f) => (
          <FlyingCard key={f.id} flight={f} />
        ))}
        {broken.map((b) => (
          <BreakingCard key={b.id} card={b} />
        ))}
      </div>
    );
  }
}

/** Seconds a countered card takes to break apart. */
const BREAK_S = 0.6;
/** The pieces: their outline on the card, in percent, and the way each one goes. */
const PIECES = (() => {
  const [x, y] = [46, 42];
  const rim = [[0, 0], [38, 0], [100, 0], [100, 45], [100, 100], [55, 100], [0, 100], [0, 52]];
  return rim.map(([ax, ay], i) => {
    const [bx, by] = rim[(i + 1) % rim.length];
    const [dx, dy] = [(ax + bx) / 2 - x, ((ay + by) / 2 - y) * 1.4];
    return { clip: `polygon(${x}% ${y}%, ${ax}% ${ay}%, ${bx}% ${by}%)`, dx, dy, turn: (i % 2 ? 1 : -1) * (14 + i * 5) };
  });
})();

/** A spell or an ability that was countered: its card stands out from the chain and falls to pieces. */
function BreakingCard({ card: b }: { card: Broken }) {
  const image = cardInfo(b.cardNo)?.image;
  return (
    <span className="breaking" style={vars({ left: `${b.x}px`, top: `${b.y}px`, "--wait": `${b.wait}s` })}>
      {PIECES.map((p, i) => (
        <i key={i} className="breaking__bit" style={vars({ clipPath: p.clip, "--dx": `${p.dx}px`, "--dy": `${p.dy}px`, "--turn": `${p.turn}deg` })}>
          {image && <Art src={image} className="card__art" fallback={null} />}
        </i>
      ))}
    </span>
  );
}

const LIGHTS = ["fx-might", "fx-stun", "fx-boon", "fx-legend"];

/**
 * A unit's might goes up or down, or it is stunned or given a boon: shown on the unit itself (stage.css, .fx-might and
 * on), and on one that gear flies to when that has landed. Where the layer has its light only the number and the mark are.
 */
function showChanges({ changes, leaving, lit }: Step) {
  if (motionSpeed() === "off" || matchMedia("(prefers-reduced-motion: reduce)").matches) return;
  const geared = new Map(leaving.map((f, i) => [f.to.at === "card" && byOid(f.to.id)?.parentElement?.closest("[data-oid]"), flightDelay(i, leaving.length) + flightTime(f)]));
  changes.forEach((c, i) => {
    const unit = byOid(c.id);
    if (!unit) return;
    const wait = Math.max(flightDelay(i, changes.length), geared.get(unit) ?? 0);
    const show = (cls: string, style?: Record<string, string>) => flash(unit, cls, wait * 1000 + 700, { "--after": `${wait}s`, "--glow": lit.has(c.id) ? "none" : '""', ...style });
    if (c.might) show("fx-might", { "--by": `"${c.might > 0 ? "+" : "−"}${Math.abs(c.might)}"`, "--tone": `var(--might-${c.might > 0 ? "up" : "down"})` });
    if (c.stunned) show("fx-stun");
    if (c.boon) show("fx-boon");
  });
}

/** The cards are in place already: they stay unseen until their flights end (stage.css, .is-landing). */
function hideUntilLanded(cards: { slot: HTMLElement; fly: number; wait: number }[]) {
  for (const { slot, fly, wait } of cards) {
    // Then the class goes, or a unit could not lunge nor a gear tag pulse. A card in the hand keeps it: without it the hand's own deal-in would play.
    const ms = slot.matches(".hand__card") ? undefined : (wait + fly) * 1000 + 200;
    flash(slot, "is-landing", ms, { "--fly": `${fly}s`, "--wait": `${wait}s` });
  }
}

function FlyingCard({ flight: f }: { flight: Flying }) {
  // Drawn at the larger of its two sizes and scaled down at the other end, so it is never blown up.
  const w = Math.max(f.start.w, f.end.w);
  const dx = f.start.x - f.end.x;
  const dy = f.start.y - f.end.y;
  // It rises a little towards the middle of the table on the way.
  const lift = Math.min(40, Math.hypot(dx, dy) * 0.12) * (f.start.y + f.end.y > window.innerHeight ? -1 : 1);
  // The card in a hand or on the table takes over from the one that flew; a pile, a link and a tag have it fade out.
  const taken = f.slot?.matches(".hand__card, .opp-hand__card, .obj");
  const image = cardInfo(f.cardNo)?.image;
  return (
    <span
      className={`flight${w < 60 ? " flight--small" : ""}${f.revealed ? " flight--revealed" : ""}`}
      style={vars({
        left: `${f.end.x}px`,
        top: `${f.end.y}px`,
        "--w": `${w}px`,
        "--fly": `${flightTime(f)}s`,
        "--wait": `${f.wait}s`,
        "--dx": `${dx}px`,
        "--dy": `${dy}px`,
        "--lift": `${lift}px`,
        "--s0": f.start.w / w,
        "--s1": f.slot ? f.end.w / w : 1.15,
        "--r0": `${f.start.turn}deg`,
        "--r1": `${f.end.turn}deg`,
        "--y0": f.shownFrom ? "0deg" : "180deg",
        "--y1": f.shownTo ? "0deg" : "180deg",
        "--o0": f.start.card ? 1 : 0,
        "--o1": taken ? 1 : 0,
      })}
    >
      <span className="flight__shown">
        <span className="flight__card">
          {f.cardNo && <span className="flight__face">{image && <Art src={image} className="card__art" fallback={null} />}</span>}
          {!(f.shownFrom && f.shownTo) && <span className="flight__back" />}
        </span>
      </span>
      {f.slot?.matches(".hand__card") && <i className="flight__glow" />}
    </span>
  );
}

/**
 * The last card each player played, kept in the right-hand gutter, so a play that resolved while the player
 * looked away can still be read. The opponent's sits above, the player's below, the newer one in front; hovering
 * previews it, and clicking opens that side's plays this game. A card with earlier plays behind it shows a pile.
 */
export function LastPlayed({ meId, plays, onHover, onOpen }: { meId: string; plays: PlayRecord[]; onHover: HoverHandler; onOpen: (side: "opp" | "me") => void }) {
  const lastOf = (mine: boolean) => [...plays].reverse().find((r) => (r.playerId === meId) === mine && r.kind === "play" && cardInfo(r.cards[0]));
  const countOf = (mine: boolean) => plays.filter((r) => (r.playerId === meId) === mine).length;
  const opp = lastOf(false);
  const mine = lastOf(true);
  const newest = Math.max(opp?.id ?? 0, mine?.id ?? 0);
  return (
    <div className="lastplayed">
      {([["opp", opp], ["me", mine]] as const).map(([side, record]) => {
        const cardNo = record?.cards[0];
        const card = cardInfo(cardNo);
        if (!record || !cardNo) return null;
        const pile = countOf(side === "me") > 1;
        return (
          <motion.button
            type="button"
            key={side + record.id}
            className={`lastplayed__card lastplayed__card--${side}${record.id === newest ? " is-newest" : ""}${pile ? " is-pile" : ""}`}
            initial={{ opacity: 0, scale: 0.8 }}
            animate={{ opacity: 1, scale: 1 }}
            onMouseEnter={(e) => onHover(cardNo, undefined, e.currentTarget)}
            onMouseLeave={() => onHover(null)}
            onClick={(e) => {
              e.stopPropagation();
              onHover(null);
              onOpen(side);
            }}
            title={side === "opp" ? `对手本局出牌（${SHORTCUTS.plays.label}）` : "你本局出牌"}
            data-card-no={cardNo}
          >
            <img src={card?.image && smallArt(card.image)} alt={card?.name ?? ""} />
          </motion.button>
        );
      })}
    </div>
  );
}
