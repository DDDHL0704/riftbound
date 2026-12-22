import { Component, useEffect, useState, type CSSProperties } from "react";
import { motion } from "motion/react";
import { client, type EventBatch } from "../net/client";
import { cardInfo } from "../game/cards";
import { FLIGHT_S, flightDelay, planFlights, type Flight, type Spot } from "../game/flights";
import { motionSpeed } from "../game/motion";
import type { PlayRecord } from "../game/plays";
import { cue } from "../game/sound";
import type { Snapshot } from "../game/types";
import { Art } from "./Art";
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
type Mark = { id: number; at: Pos; kind: "clash" | "conquer" | "hold"; mine: boolean; text: string };

let seq = 0;
const vars = (v: Record<string, string | number>) => v as CSSProperties;

function centre(el: Element | null | undefined): Pos | null {
  const r = el?.getBoundingClientRect();
  return r && r.width ? { x: r.left + r.width / 2, y: r.top + r.height / 2 } : null;
}
const byOid = (id: unknown) => (typeof id === "string" ? document.querySelector(`[data-oid="${CSS.escape(id)}"]`) : null);

/** Restarts a one-shot CSS animation class on an element. */
function flash(el: Element | null, cls: string, ms: number, style?: Record<string, string>) {
  if (!(el instanceof HTMLElement)) return;
  el.classList.remove(cls);
  for (const [k, v] of Object.entries(style ?? {})) el.style.setProperty(k, v);
  void el.offsetWidth;
  el.classList.add(cls);
  setTimeout(() => el.classList.remove(cls), ms);
}

export function Stage({ meId }: { meId: string }) {
  const [bolts, setBolts] = useState<Bolt[]>([]);
  const [marks, setMarks] = useState<Mark[]>([]);

  useEffect(() => {
    let lastSeq = client.state.eventBatches.at(-1)?.seq ?? 0;
    // Measured in the store listener, before React renders the snapshot that moves the cards.
    const unsubscribe = client.subscribe(() => {
      const fresh = client.state.eventBatches.filter((b) => b.seq > lastSeq);
      if (!fresh.length) return;
      lastSeq = fresh[fresh.length - 1].seq;
      const nextBolts: Bolt[] = [];
      const nextMarks: Mark[] = [];
      for (const e of fresh.flatMap((b) => b.events)) {
        const p = e.payload ?? {};
        if (e.kind === "STACK_ITEM_ADDED") {
          const targets = (Array.isArray(p.targetObjectIds) ? p.targetObjectIds : p.targetObjectId ? [p.targetObjectId] : []) as string[];
          if (!targets.length) continue;
          const mine = p.controllerId === meId;
          // A spell from the opponent's hidden hand starts from their side of the table.
          const from = centre(byOid(p.sourceObjectId)) ?? centre(document.querySelector(mine ? ".hand" : ".opp-hand"));
          if (!from) continue;
          targets.forEach((t, i) => {
            const to = centre(byOid(t));
            if (to && Math.hypot(to.x - from.x, to.y - from.y) > 30) nextBolts.push({ id: ++seq, from, to, mine, delay: i * 0.08 });
          });
        } else if (e.kind === "BATTLE_DECLARED") {
          const field = byOid(p.battlefieldId);
          const at = centre(field);
          const mine = p.playerId === meId;
          if (at) nextMarks.push({ id: ++seq, at, kind: "clash", mine, text: "交战" });
          flash(field, "stage-clash", 900);
          // Attackers lunge toward the rift: the player's from below, the opponent's from above.
          for (const id of (p.attackerObjectIds as string[] | undefined) ?? []) flash(byOid(id), "stage-lunge", 650, { "--lunge": mine ? "-16px" : "16px" });
          for (const id of (p.defenderObjectIds as string[] | undefined) ?? []) flash(byOid(id), "stage-brace", 650);
        } else if (e.kind === "BATTLEFIELD_CONQUERED" || e.kind === "BATTLEFIELD_HELD") {
          const field = byOid(p.battlefieldObjectId ?? p.battlefieldId);
          const at = centre(field);
          const mine = p.playerId === meId;
          const conquer = e.kind === "BATTLEFIELD_CONQUERED";
          if (at) nextMarks.push({ id: ++seq, at, kind: conquer ? "conquer" : "hold", mine, text: conquer ? "征服" : "据守" });
          flash(field?.querySelector(".field__card") ?? null, conquer ? "stage-flip" : "stage-hold", 1000, { "--side": mine ? "var(--brass)" : "var(--glacier)" });
        }
      }
      if (nextBolts.length) {
        setBolts((cur) => [...cur, ...nextBolts]);
        const ids = new Set(nextBolts.map((b) => b.id));
        setTimeout(() => setBolts((cur) => cur.filter((b) => !ids.has(b.id))), 1300);
      }
      if (nextMarks.length) {
        setMarks((cur) => [...cur, ...nextMarks]);
        const ids = new Set(nextMarks.map((m) => m.id));
        setTimeout(() => setMarks((cur) => cur.filter((m) => !ids.has(m.id))), 1600);
      }
    });
    return () => {
      unsubscribe();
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

/** A card's place on the screen: its centre, the width it is drawn at, and how far it is turned (a fanned hand, an exhausted card). */
type Box = Pos & { w: number; turn: number };
type Leaving = Flight & { start: Box };
/** `slot` is what the card lands in or on; `wait` holds it back at the start, in seconds. */
type Flying = Leaving & { id: number; slot: HTMLElement; end: Box; wait: number; ends: number };

/** What stands at a spot now: a card on the table or in the hand, one back of a face-down hand, or a pile. */
const standing = (spot: Spot) =>
  (spot.at === "card"
    ? byOid(spot.id)
    : spot.at === "back"
      ? document.querySelectorAll(`[data-hand="${CSS.escape(spot.player)}"] > .opp-hand__card`)[spot.index]
      : document.querySelector(`[data-pile="${spot.at}:${CSS.escape(spot.player)}"]`)) as HTMLElement | null | undefined;

const turnOf = (el: Element | null | undefined) => {
  if (!el) return 0;
  const m = new DOMMatrix(getComputedStyle(el).transform);
  return (Math.atan2(m.b, m.a) * 180) / Math.PI;
};

function boxOf(el: HTMLElement): Box | null {
  const at = centre(el);
  if (!at) return null;
  // A replay's board is scaled down on a narrow screen. A gear tag or a pile's link is no card: its height is the width.
  const board = el.closest<HTMLElement>(".board");
  const zoom = board ? board.getBoundingClientRect().width / board.offsetWidth : 1;
  return { ...at, w: Math.min(el.offsetWidth, el.offsetHeight) * zoom, turn: turnOf(el) + turnOf(el.parentElement?.closest(".hand__card")) };
}

type FlightsProps = {
  snapshot: Snapshot;
  meId: string;
  /** What led to this board: the live table's running list, or one frame of a replay or a watch with its place as `seq`. */
  batches: EventBatch[];
  /** Frames can be stepped back through and skipped: cards fly only to the one right after the frame on screen, and silently. */
  frames?: boolean;
  /** The opening or the mulligan covers the table and deals its own cards. */
  quiet?: boolean;
};

/**
 * Cards drawn, discarded, returned to a hand or recycled fly from where they were to where they went (which ones, and
 * which side up, is game/flights.ts). The card itself is in its new place at once: a drawn one waits in the hand
 * unseen, but it can already be played. A class, as only getSnapshotBeforeUpdate still sees the old board at the
 * moment the new one replaces it.
 */
export class Flights extends Component<FlightsProps, { flying: Flying[] }> {
  state = { flying: [] as Flying[] };
  /** The last batch that is on the board; at the start all of them are history. */
  private seen = this.props.batches.at(-1)?.seq ?? 0;
  private frame = 0;

  getSnapshotBeforeUpdate(prev: FlightsProps): Leaving[] | null {
    const { snapshot, meId, batches, frames, quiet } = this.props;
    // Events come ahead of the board they lead to: they wait for it.
    if (snapshot === prev.snapshot) return null;
    const fresh = batches.filter((b) => b.seq > this.seen);
    const follows = !frames || batches[0]?.seq === this.seen + 1;
    this.seen = batches.at(-1)?.seq ?? this.seen;
    if (!follows || quiet || prev.quiet || document.hidden) return null;
    return planFlights(prev.snapshot, snapshot, fresh.flatMap((b) => b.events), meId).flatMap((flight) => {
      const el = standing(flight.from);
      // A card leaves from where it shows, raised under the pointer or not.
      const start = el && boxOf(el.querySelector<HTMLElement>(":scope > .card-slot > .card") ?? el);
      return start ? [{ ...flight, start }] : [];
    });
  }

  componentDidUpdate(_prev: FlightsProps, _state: unknown, leaving: Leaving[] | null) {
    if (leaving?.length) this.launch(leaving);
  }

  componentWillUnmount() {
    cancelAnimationFrame(this.frame);
  }

  private launch(leaving: Leaving[]) {
    const draws = leaving.filter((f) => f.from.at === "deck");
    if (draws.length && !this.props.frames) cue(draws.some((f) => f.to.at === "card") ? "draw" : "draw-opp");
    if (motionSpeed() === "off") return;
    // With reduced motion the new cards of a hand fade in where they are, and nothing flies (stage.css).
    const still = matchMedia("(prefers-reduced-motion: reduce)").matches;
    const landing = leaving.flatMap((f, i) => {
      const el = standing(f.to);
      return el ? [{ ...f, slot: el.closest<HTMLElement>(".hand__card") ?? el, wait: still ? 0 : flightDelay(i, leaving.length) }] : [];
    });
    hideUntilLanded(landing.filter((f) => f.to.at === "card" || f.to.at === "back"));
    if (still) return;
    const now = performance.now();
    const flying = landing.flatMap((f) => {
      const end = boxOf(f.slot);
      return end ? [{ ...f, id: ++seq, end, ends: now + (f.wait + FLIGHT_S) * 1000 + 200 }] : [];
    });
    this.setState((s) => ({ flying: [...s.flying, ...flying] }));
    this.frame ||= requestAnimationFrame(this.follow);
  }

  /**
   * Runs while cards fly. One that has landed, or whose card has left its place again, goes; the others aim for where
   * their place is now, as a hand makes room and lies flat once it is long.
   */
  private follow = (now: number) => {
    const { flying } = this.state;
    const next = flying.flatMap((f) => {
      const at = now < f.ends && f.slot.isConnected ? centre(f.slot) : null;
      if (!at) return [];
      return [Math.hypot(at.x - f.end.x, at.y - f.end.y) < 1 ? f : { ...f, end: boxOf(f.slot)! }];
    });
    if (next.length < flying.length || next.some((f, i) => f !== flying[i])) this.setState({ flying: next });
    this.frame = next.length ? requestAnimationFrame(this.follow) : 0;
  };

  render() {
    if (!this.state.flying.length) return null;
    return (
      <div className="stage" aria-hidden>
        {this.state.flying.map((f) => (
          <FlyingCard key={f.id} flight={f} />
        ))}
      </div>
    );
  }
}

/** The cards are in place already: they stay unseen until their flights end (stage.css, .is-landing). */
function hideUntilLanded(cards: { slot: HTMLElement; wait: number }[]) {
  // A back that stays while others come and go can be landed on again, which has to start over.
  const again = cards.filter(({ slot }) => slot.classList.contains("is-landing"));
  for (const { slot } of again) slot.classList.remove("is-landing");
  if (again.length) void document.body.offsetWidth;
  for (const { slot, wait } of cards) {
    slot.style.setProperty("--fly", `${FLIGHT_S}s`);
    slot.style.setProperty("--wait", `${wait}s`);
    // It stays on: taking it off again would let the hand's own deal-in play.
    slot.classList.add("is-landing");
  }
}

function FlyingCard({ flight: f }: { flight: Flying }) {
  // Drawn at the larger of its two sizes and scaled down at the other end, so it is never blown up.
  const w = Math.max(f.start.w, f.end.w);
  const dx = f.start.x - f.end.x;
  const dy = f.start.y - f.end.y;
  // It rises a little towards the middle of the table on the way.
  const lift = Math.min(40, Math.hypot(dx, dy) * 0.12) * (f.start.y + f.end.y > window.innerHeight ? -1 : 1);
  const piled = (s: Spot) => s.at === "graveyard" || s.at === "banished";
  const image = cardInfo(f.cardNo)?.image;
  return (
    <span
      className={`flight${w < 60 ? " flight--small" : ""}`}
      style={vars({
        left: `${f.end.x}px`,
        top: `${f.end.y}px`,
        "--w": `${w}px`,
        "--fly": `${FLIGHT_S}s`,
        "--wait": `${f.wait}s`,
        "--dx": `${dx}px`,
        "--dy": `${dy}px`,
        "--lift": `${lift}px`,
        "--s0": f.start.w / w,
        "--s1": f.end.w / w,
        "--r0": `${f.start.turn}deg`,
        "--r1": `${f.end.turn}deg`,
        "--y0": f.shownFrom ? "0deg" : "180deg",
        "--y1": f.shownTo ? "0deg" : "180deg",
        "--o0": piled(f.from) ? 0 : 1,
        "--o1": f.to.at === "card" || f.to.at === "back" ? 1 : 0,
      })}
    >
      <span className="flight__shown">
        <span className="flight__card">
          {f.cardNo && <span className="flight__face">{image && <Art src={image} className="card__art" fallback={null} />}</span>}
          {!(f.shownFrom && f.shownTo) && <span className="flight__back" />}
        </span>
      </span>
      {f.to.at === "card" && <i className="flight__glow" />}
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
        if (!record || !cardNo) return null;
        const pile = countOf(side === "me") > 1;
        return (
          <motion.button
            type="button"
            key={side + record.id}
            className={`lastplayed__card lastplayed__card--${side}${record.id === newest ? " is-newest" : ""}${pile ? " is-pile" : ""}`}
            initial={{ opacity: 0, scale: 0.8 }}
            animate={{ opacity: 1, scale: 1 }}
            onMouseEnter={(e) => onHover(cardNo, undefined, e.currentTarget.getBoundingClientRect())}
            onMouseLeave={() => onHover(null)}
            onClick={(e) => {
              e.stopPropagation();
              onHover(null);
              onOpen(side);
            }}
            title={side === "opp" ? `对手本局出牌（${SHORTCUTS.plays.label}）` : "你本局出牌"}
            data-card-no={cardNo}
          >
            <img src={cardInfo(cardNo)?.image} alt={cardInfo(cardNo)?.name ?? ""} />
          </motion.button>
        );
      })}
    </div>
  );
}
