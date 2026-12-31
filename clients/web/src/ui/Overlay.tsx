import { useEffect, useLayoutEffect, useState } from "react";
import { AnimatePresence, motion } from "motion/react";
import { cardInfo } from "../game/cards";
import { Art, LargeArt } from "./Art";
import { SHORTCUTS } from "./table/shortcuts";
import { revealedCards } from "../game/reveal";
import { client } from "../net/client";
import { enabledCandidate } from "../game/actions";
import type { GameEvent, Prompt, Snapshot } from "../game/types";
import { cue } from "../game/sound";
import { rewoundTo } from "./Rewind";
import { chainTargets } from "../game/chainTargets";
import { Coach, useFirstTip } from "./Guide";
import { setStopAtEveryWindow, useStopAtEveryWindow } from "./table/hooks";
import { pointAt, pointsIn, TOP, type Point } from "./scoring";
import { flash, unitOn } from "./Stage";
import { pointSource } from "./fx/conquer/plan";
import { claim, onSound, onTold, setTeller, wasHeard, type Blow } from "./fx/gpu";
import type { Color } from "./fx/spell/plan";

const TEMPO: { action: string; label: string }[] = [
  { action: "PASS_PRIORITY", label: "让过" },
  { action: "PASS_FOCUS", label: "让过焦点" },
  { action: "PASS", label: "跳过" },
  { action: "END_TURN", label: "结束回合" },
];

export const TEMPO_ACTIONS = TEMPO.map((t) => t.action);

/** Tempo controls sit beside the board, where the eye already is, not up in the sidebar. */
type DockProps = {
  prompt: Prompt | null;
  pending: boolean;
  /** The end-turn press asks twice while something is left to do (see useSecondPress). */
  endTurn: { armed: boolean; press: () => void };
  /** The player must answer a response window; the pass button calls for attention. */
  respond?: boolean;
  /** Set while the opponent acts: the server's waiting message, shown where the buttons were. */
  waiting?: string;
};

/**
 * 手动让过 (#1237): for the rest of the match every window waits for the player's own pass, even with nothing to
 * respond with; the server then also opens a battle's response window it would otherwise skip, and the page stops
 * passing on its own. It stays in the dock while the opponent acts, so it can be set before the next window opens.
 */
function ManualPass({ prompt }: { prompt: Prompt | null }) {
  const on = useStopAtEveryWindow(prompt);
  return (
    <button
      className={`dock__manual${on ? " is-on" : ""}`}
      aria-pressed={on}
      title="开启后，本场每个响应窗口都停下，等你自己让过"
      onClick={() => void setStopAtEveryWindow(!on)}
    >
      手动让过
    </button>
  );
}

export function Dock({ prompt, pending, endTurn, respond, waiting }: DockProps) {
  const tempo = TEMPO.filter((t) => enabledCandidate(prompt, t.action));
  const [tip, dismissTip] = useFirstTip("respond", Boolean(respond) && waiting === undefined);
  const run = (action: string) => (action === "END_TURN" ? endTurn.press() : void client.submit({ cmdType: action }));
  const tap = enabledCandidate(prompt, "TAP_RUNE");
  const runes = (tap?.sources ?? []).map((s) => s.id).slice(0, Number(tap?.metadata?.maxBatchSize ?? 12));
  if (waiting !== undefined)
    return (
      <div className="dock" onClick={(e) => e.stopPropagation()}>
        <ManualPass prompt={prompt} />
        <p className="dock__wait">{waiting.startsWith("等待") ? waiting : "等待对手"}</p>
      </div>
    );
  return (
    <div className={`dock${respond ? " dock--respond" : ""}`} onClick={(e) => e.stopPropagation()}>
      {tip && <Coach text={`可以打出发光的牌或技能来应对，不应对就按「${tempo.at(-1)?.label ?? "让过"}」。`} onClose={dismissTip} />}
      <ManualPass prompt={prompt} />
      {runes.length >= 2 && (
        <button
          className="btn dock__runes"
          disabled={pending}
          title="一次横置所有未横置的符文"
          // The engine resolves a batch atomically: either every rune taps or none do.
          onClick={() => void client.submit({ cmdType: "TAP_RUNE", sourceObjectId: runes[0], sourceObjectIds: runes })}
        >
          全部横置 <b>+{runes.length}</b>
          <kbd>{SHORTCUTS.tapAll.label}</kbd>
        </button>
      )}
      {tempo.map((t, i) => {
        const primary = i === tempo.length - 1;
        const armed = t.action === "END_TURN" && endTurn.armed;
        return (
          <button
            key={t.action}
            className={`btn dock__tempo${primary ? " btn--primary" : ""}${armed ? " dock__tempo--armed" : ""}`}
            data-hotkey={primary ? "space" : undefined}
            disabled={pending}
            onClick={() => run(t.action)}
          >
            {armed ? "仍要结束" : t.label}
            {primary && <kbd>{SHORTCUTS.pass.label}</kbd>}
          </button>
        );
      })}
    </div>
  );
}

type Arrow = { key: string; d: string; mine: boolean; x2: number; y2: number };

/**
 * Draws a line from a chain entry in the sidebar to the objects it targets: for the entry that resolves next,
 * and for any entry under the pointer. Lines for every entry at once crossed each other into a tangle.
 *
 * While the chain is open the ends are measured every frame and drawn again only when one moved: a scroll, the
 * sidebar folding, or a card sliding to its new place all move them, and none reliably says when it is done
 * (AUD-051). An entry that names the same object twice (星落 on one unit) draws one line to it (AUD-052).
 */
export function ChainArrows({ snapshot, meId }: { snapshot: Snapshot; meId: string }) {
  const [arrows, setArrows] = useState<Arrow[]>([]);
  const [hovered, setHovered] = useState<string | null>(null);
  useEffect(() => {
    const over = (e: MouseEvent) => setHovered((e.target as Element | null)?.closest?.("[data-stack]")?.getAttribute("data-stack") ?? null);
    document.addEventListener("mouseover", over);
    return () => document.removeEventListener("mouseover", over);
  }, []);

  useLayoutEffect(() => {
    const stack = snapshot.stack ?? [];
    if (!stack.length) {
      setArrows((cur) => (cur.length ? [] : cur));
      return;
    }
    let frame = 0;
    let drawn = "";
    const measure = () => {
      const next: Arrow[] = [];
      for (const [i, item] of stack.entries()) {
        const id = String(item.stackItemId ?? "");
        if (i !== stack.length - 1 && id !== hovered) continue;
        // A target that no longer counts (back in hand, gone from play) gets no line (AUD-054).
        const targets = chainTargets(item).filter((t) => t.valid);
        const from = document.querySelector(`[data-stack="${CSS.escape(id)}"]`)?.getBoundingClientRect();
        if (!from || !targets.length) continue;
        for (const { id: t } of targets) {
          // Another entry of the chain is a row of the same list, reached around the list's edge.
          const row = document.querySelector(`[data-stack="${CSS.escape(t)}"]`)?.getBoundingClientRect();
          const to = row ?? document.querySelector(`[data-oid="${CSS.escape(t)}"]`)?.getBoundingClientRect();
          if (!to) continue;
          const x1 = from.left;
          const y1 = from.top + from.height / 2;
          const x2 = row ? to.left : to.left + to.width / 2;
          const y2 = to.top + to.height / 2;
          const bend = Math.min(160, Math.abs(x1 - x2) / 2);
          next.push({
            key: `${id}->${t}`,
            d: row
              ? `M ${x1} ${y1} C ${x1 - 44} ${y1}, ${x2 - 44} ${y2}, ${x2} ${y2}`
              : `M ${x1} ${y1} C ${x1 - bend} ${y1}, ${x2} ${y2 - bend * 0.6}, ${x2} ${y2}`,
            mine: item.controllerId === meId,
            x2,
            y2,
          });
        }
      }
      const shape = next.map((a) => `${a.key} ${a.d}`).join("|");
      if (shape !== drawn) {
        drawn = shape;
        setArrows(next);
      }
      frame = requestAnimationFrame(measure);
    };
    measure();
    return () => cancelAnimationFrame(frame);
  }, [snapshot, meId, hovered]);

  if (!arrows.length) return null;
  return (
    <svg className="arrows" aria-hidden>
      {arrows.map((a) => (
        <g key={a.key} className={a.mine ? "arrow--me" : "arrow--opp"}>
          <path d={a.d} />
          <circle cx={a.x2} cy={a.y2} r={7} />
        </g>
      ))}
    </svg>
  );
}

type Fx = { id: number; x: number; y: number; /** Over what a spell of this color does: it stands out from that. */ over?: Color; text: string; tone: "damage" | "destroy" | "score-me" | "score-opp" };
type Burst = { id: number; x: number; y: number; over?: Color; tone: "hit" | "destroy" | "score-me" | "score-opp" | "play"; bits: { dx: number; dy: number; s: number; d: number }[] };

/** Scatter of sparks for a burst; directions are spread evenly with a little jitter. */
function sparks(count: number, reach: number) {
  return Array.from({ length: count }, (_, i) => {
    const a = (i / count) * Math.PI * 2 + (Math.random() - 0.5) * 0.5;
    const r = reach * (0.55 + Math.random() * 0.45);
    return { dx: Math.cos(a) * r, dy: Math.sin(a) * r, s: 0.6 + Math.random() * 0.8, d: Math.random() * 0.08 };
  });
}

let fxSeq = 0;

/** Short-lived marks where events land: damage numbers, destroyed units, points scored. */
export function EventFx({ meId }: { meId: string }) {
  const [items, setItems] = useState<Fx[]>([]);
  const [bursts, setBursts] = useState<Burst[]>([]);

  useEffect(() => {
    // Batches that existed before this table mounted are history, not fresh feedback.
    let lastSeq = client.state.eventBatches.at(-1)?.seq ?? 0;
    // The scores before what comes in next: those of the board it finds, and what has come in since that.
    let board: Snapshot | null = null;
    let scores = new Map<string, number>();
    // Measure inside the store listener, before React renders: events often share a network
    // frame with the snapshot that removes destroyed units, and one render would apply both.
    const unsubscribe = client.subscribe(() => {
      const fresh = client.state.eventBatches.filter((b) => b.seq > lastSeq);
      if (!fresh.length) return;
      lastSeq = fresh[fresh.length - 1].seq;
      if (board !== client.state.snapshot) {
        board = client.state.snapshot;
        scores = new Map(Object.values(board?.players ?? {}).map((p) => [p.id, p.score]));
      }
      const points = pointsIn(fresh.flatMap((b) => b.events), scores);
      // What the layer draws brings its own feedback, when it gets there.
      const shown = fresh.map((b) => claim(b, meId));
      show(
        fresh.flatMap((b, i) => b.events.filter((e) => !shown[i].hitBy.has(e) && !shown[i].told.has(e))),
        shown.flatMap((s) => [...s.entered, ...s.arrived, ...s.cast, ...s.forged]),
        points,
        (e) => shown.some((s) => s.broken.has(e) || s.lit.has(e)),
      );
    });
    const tell = ({ at, unit, damage, killed, color, burnt }: Blow) => {
      if (damage) cue("hit");
      if (killed) cue("destroy");
      flash(unitOn(unit), "fx-hit", 520);
      if (!at) return;
      // Never off the top of the screen.
      const y = Math.max(at.y, 92);
      rise([...(damage ? [{ id: ++fxSeq, x: at.x, y, over: color, text: `−${damage}`, tone: "damage" as const }] : []), ...(killed ? [{ id: ++fxSeq, x: at.x, y: damage ? y - 56 : y, over: color, text: "摧毁", tone: "destroy" as const }] : [])]);
      if (killed && !burnt) burst([{ id: ++fxSeq, x: at.x, y, over: color, tone: "destroy", bits: sparks(16, 78) }]);
    };
    const wipe = () => {
      setItems((cur) => (cur.length ? [] : cur));
      setBursts((cur) => (cur.length ? [] : cur));
      for (const el of document.querySelectorAll(".fx-hit")) el.classList.remove("fx-hit");
    };
    setTeller({ tell, wipe });
    const sound = (e: GameEvent, point: Point | undefined) => {
      const p = e.payload ?? {};
      if (point) cue(point.player === meId ? "score-me" : "score-opp");
      if (e.kind === "CARD_PLAYED") cue(p.playerId === meId ? "play" : "play-opp");
      else if (e.kind === "DAMAGE_APPLIED" && Number(p.damage) > 0) cue("hit");
      else if (e.kind === "UNIT_DESTROYED") cue("destroy");
      else if (e.kind === "STACK_ITEM_ADDED" && (Array.isArray(p.targetObjectIds) ? p.targetObjectIds.length : p.targetObjectId))
        cue(p.controllerId === meId ? "cast" : "cast-opp");
      else if (e.kind === "BATTLE_DECLARED") cue("clash");
      else if (e.kind === "BATTLEFIELD_CONQUERED") cue(p.playerId === meId ? "conquer" : "conquer-opp");
      else if (e.kind === "BATTLEFIELD_HELD") cue("hold");
    };
    const rise = (next: Fx[]) => {
      if (!next.length) return;
      setItems((cur) => [...cur, ...next]);
      // Each batch removes only its own marks, so a quick follow-up batch can't cancel the cleanup.
      const ids = new Set(next.map((f) => f.id));
      setTimeout(() => setItems((cur) => cur.filter((f) => !ids.has(f.id))), 1500);
    };
    const burst = (booms: Burst[]) => {
      if (!booms.length) return;
      setBursts((cur) => [...cur, ...booms]);
      const done = new Set(booms.map((b) => b.id));
      setTimeout(() => setBursts((cur) => cur.filter((b) => !done.has(b.id))), 1100);
    };
    /** `breaks`: the unit's card is seen to break, or something is seen to hit it: only the number and the sound are left to tell. `lit`: the layer has its own light there. `from`: see tellEvent. */
    const show = (events: GameEvent[], casts: { id: string }[], points: Map<GameEvent, Point>, breaks: (e: GameEvent) => boolean, lit = false, from: { x: number; y: number } | null = null) => {
      const at = (...ids: unknown[]) => {
        for (const id of ids) {
          if (typeof id !== "string") continue;
          const r = document.querySelector(`[data-oid="${CSS.escape(id)}"]`)?.getBoundingClientRect();
          if (r) return { x: r.left + r.width / 2, y: r.top + r.height / 2 };
        }
        return null;
      };
      const next: Fx[] = [];
      const booms: Burst[] = [];
      const boom = (pos: { x: number; y: number } | null, tone: Burst["tone"], count: number, reach: number) => {
        if (pos && !lit) booms.push({ id: ++fxSeq, x: pos.x, y: pos.y, tone, bits: sparks(count, reach) });
      };
      const node = (id: unknown) => (typeof id === "string" ? document.querySelector(`[data-oid="${CSS.escape(id)}"]`) : null);
      const stacked = new Map<string, number>();
      const push = (key: string, pos: { x: number; y: number } | null, text: string, tone: Fx["tone"]) => {
        if (!pos) return;
        const n = stacked.get(key) ?? 0;
        stacked.set(key, n + 1);
        // The next one goes above the last, or below it where there is no room.
        const up = pos.y - n * 30 < TOP ? -1 : 1;
        next.push({ id: ++fxSeq, x: pos.x, y: pos.y - up * n * 30, text, tone });
      };
      for (const e of events) {
        const p = e.payload ?? {};
        const point = points.get(e);
        if (!wasHeard(e)) sound(e, point);
        if (e.kind === "DAMAGE_APPLIED" && Number(p.damage) > 0) {
          const pos = at(p.targetObjectId, p.battlefieldId);
          push(String(p.targetObjectId), pos, `−${p.damage}`, "damage");
          if (!breaks(e)) {
            boom(pos, "hit", 8, 42);
            flash(node(p.targetObjectId), "fx-hit", 520);
          }
        } else if (e.kind === "UNIT_DESTROYED") {
          const pos = at(p.targetObjectId);
          push(String(p.targetObjectId), pos, "摧毁", "destroy");
          if (!breaks(e)) boom(pos, "destroy", 16, 78);
        } else if (point) {
          const mine = point.player === meId;
          const tone = mine ? "score-me" : "score-opp";
          const place = pointAt(e, point.player, mine, lit, from);
          push(pointSource(p) || point.player, place && place.says, `+${point.amount} 分`, tone);
          boom(place && place.at, tone, 14, 70);
          boom(at(`score:${point.player}`), tone, 10, 40);
          flash(node(`score:${point.player}`), "fx-pop", 700);
        } else if (e.kind === "CARD_PLAYED" && p.playerId === meId && !p.playedFromStandby && !casts.some((c) => c.id === p.sourceObjectId)) {
          // A standby card turns over where it lay instead (Stage.tsx).
          boom(at(p.sourceObjectId), "play", 10, 54);
        }
      }
      burst(booms);
      rise(next);
    };
    const unhear = onTold((event, lit, from) => show([event], [], pointsIn([event], new Map()), () => false, lit, from));
    const unsound = onSound((event) => sound(event, pointsIn([event], new Map()).get(event)));
    return () => {
      unsubscribe();
      unhear();
      unsound();
      setTeller(null);
    };
  }, [meId]);

  if (!items.length && !bursts.length) return null;
  return (
    <div className="fx" aria-hidden>
      {bursts.map((b) => (
        <span key={b.id} className={`fx__burst fx__burst--${b.tone}`} data-over={b.over} style={{ left: b.x, top: b.y }}>
          <i className="fx__ring" />
          {b.bits.map((s, i) => (
            <i
              key={i}
              className="fx__spark"
              style={{ ["--dx" as string]: `${s.dx.toFixed(1)}px`, ["--dy" as string]: `${s.dy.toFixed(1)}px`, ["--s" as string]: s.s, ["--d" as string]: `${s.d}s` }}
            />
          ))}
        </span>
      ))}
      {items.map((f) => (
        <span key={f.id} className={`fx__item fx__item--${f.tone}`} data-over={f.over} style={{ left: f.x, top: f.y }}>
          {f.text}
        </span>
      ))}
    </div>
  );
}

type Revealed = { id: number; cards: string[]; verb: string };

/** Something the player is deciding right now: the decision box with content, or a half-built pick. */
const DECIDING = ".decide .decide__body > *, .pickbar";

/**
 * Cards revealed from a hidden zone (Teemo's five deck cards, a rune deck top, a hand) laid out large in the
 * middle of the table for both players (CN 425.1). They usually go back face down within the same resolution, so
 * the table never shows them otherwise. While the player has something to decide, the row waits small at the
 * board's right edge instead of covering it (styles: preview.css); a click brings it back to the middle, and a
 * click there puts it away. The record keeps the names.
 */
export function RevealShow({ meId }: { meId: string }) {
  const [shown, setShown] = useState<Revealed | null>(null);
  const [open, setOpen] = useState(false);
  useEffect(() => {
    let lastSeq = client.state.eventBatches.at(-1)?.seq ?? 0;
    let timer: ReturnType<typeof setTimeout> | undefined;
    const unsubscribe = client.subscribe(() => {
      const fresh = client.state.eventBatches.filter((b) => b.seq > lastSeq);
      if (!fresh.length) return;
      lastSeq = fresh[fresh.length - 1].seq;
      for (const e of fresh.flatMap((b) => b.events)) {
        const cards = revealedCards(e).filter((no) => cardInfo(no));
        if (!cards.length) continue;
        const owner = e.payload?.playerId;
        const where = e.kind === "HAND_REVEALED" ? "的手牌" : "展示";
        setShown({ id: ++spotSeq, cards, verb: `${owner === meId ? "你" : "对手"}${where}` });
        setOpen(false);
        clearTimeout(timer);
        // Long enough to read five cards; a click closes it sooner.
        timer = setTimeout(() => setShown(null), 3500 + cards.length * 700);
      }
    });
    return () => {
      unsubscribe();
      clearTimeout(timer);
    };
  }, [meId]);
  return (
    <AnimatePresence>
      {shown && (
        <motion.div
          key={shown.id}
          className={`reveal${open ? " is-open" : ""}`}
          role="status"
          aria-label={`${shown.verb}：${shown.cards.map((no) => cardInfo(no)?.name ?? no).join("、")}`}
          onClick={() => (open || !document.querySelector(DECIDING) ? setShown(null) : setOpen(true))}
          initial={{ opacity: 0, y: -16 }}
          animate={{ opacity: 1, y: 0 }}
          exit={{ opacity: 0, y: -10 }}
          transition={{ duration: 0.22 }}
        >
          <span className="spotlight__verb">{shown.verb}</span>
          <div className="reveal__cards">
            {shown.cards.map((no, i) => {
              const { name, image } = cardInfo(no)!;
              return (
                <motion.div
                  key={i}
                  data-card-no={no}
                  initial={{ opacity: 0, rotateY: 90 }}
                  animate={{ opacity: 1, rotateY: 0 }}
                  transition={{ delay: i * 0.08, duration: 0.25 }}
                >
                  {image ? <Art src={image} alt={name} fallback={name} /> : name}
                </motion.div>
              );
            })}
          </div>
        </motion.div>
      )}
    </AnimatePresence>
  );
}

type Shown = { id: number; cardNo: string; verb: string };
let spotSeq = 0;

/** When the opponent plays a card, show it large for a moment so the play is never missed. */
export function Spotlight({ meId }: { meId: string }) {
  const [shown, setShown] = useState<Shown | null>(null);
  useEffect(() => {
    let lastSeq = client.state.eventBatches.at(-1)?.seq ?? 0;
    let timer: ReturnType<typeof setTimeout> | undefined;
    const unsubscribe = client.subscribe(() => {
      const fresh = client.state.eventBatches.filter((b) => b.seq > lastSeq);
      if (!fresh.length) return;
      lastSeq = fresh[fresh.length - 1].seq;
      // A big unit is shown in the middle of the table as it enters (fx/entrance).
      const entered = fresh.flatMap((b) => claim(b, meId).entered);
      for (const e of fresh.flatMap((b) => b.events)) {
        const p = e.payload ?? {};
        const cardNo = typeof p.cardNo === "string" ? p.cardNo : undefined;
        if (e.kind !== "CARD_PLAYED" || !cardNo || p.playerId === meId || !cardInfo(cardNo) || entered.some((c) => c.id === p.sourceObjectId)) continue;
        setShown({ id: ++spotSeq, cardNo, verb: "对手打出" });
        clearTimeout(timer);
        timer = setTimeout(() => setShown(null), 1700);
      }
    });
    return () => {
      unsubscribe();
      clearTimeout(timer);
    };
  }, [meId]);
  const info = shown ? cardInfo(shown.cardNo) : undefined;
  return (
    <AnimatePresence>
      {shown && info?.image && (
        <motion.div
          key={shown.id}
          className="spotlight"
          initial={{ opacity: 0, x: -40, scale: 0.85, rotate: -4 }}
          animate={{ opacity: 1, x: 0, scale: 1, rotate: 0 }}
          exit={{ opacity: 0, x: 30, scale: 0.9 }}
          transition={{ type: "spring", stiffness: 300, damping: 24 }}
          aria-live="polite"
        >
          <span className="spotlight__verb">{shown.verb}</span>
          <LargeArt src={info.image} alt={info.name} />
        </motion.div>
      )}
    </AnimatePresence>
  );
}

type Rewound = { id: number; text: string };

/** Hour marks around the dial, every third one longer. */
const DIAL_TICKS = Array.from({ length: 36 }, (_, i) => {
  const a = (i / 36) * Math.PI * 2;
  const r1 = i % 3 ? 84 : 76;
  return { x1: Math.sin(a) * r1, y1: -Math.cos(a) * r1, x2: Math.sin(a) * 91, y2: -Math.cos(a) * 91, major: i % 3 === 0 };
});

/**
 * When both players agree to a rewind (ADR 0007) the table jumps back to an earlier position. For a moment a dial
 * turns backwards over the dimmed board, with one line saying where the game went back to, so neither player is
 * left wondering what just happened. It blocks nothing: any click puts it away and still reaches the table. Only
 * events that arrive while this table is open play it, and the server never resends old events, so a reload or a
 * reconnect does not replay a rewind. With reduced motion only the line shows (styles: preview.css).
 */
export function RewindFx({ meId }: { meId: string }) {
  const [shown, setShown] = useState<Rewound | null>(null);
  useEffect(() => {
    let lastSeq = client.state.eventBatches.at(-1)?.seq ?? 0;
    let timer: ReturnType<typeof setTimeout> | undefined;
    const unsubscribe = client.subscribe(() => {
      const fresh = client.state.eventBatches.filter((b) => b.seq > lastSeq);
      if (!fresh.length) return;
      lastSeq = fresh[fresh.length - 1].seq;
      for (const e of fresh.flatMap((b) => b.events)) {
        if (e.kind !== "MATCH_REWOUND") continue;
        const p = e.payload ?? {};
        // Read for the request both players had in front of them.
        const { rewindList } = client.state;
        const target = rewindList === "failed" ? undefined : rewindList?.targets.find((t) => t.step === p.targetStep);
        const text = target ? rewoundTo(target, meId) : typeof p.turnNumber === "number" ? `回到第 ${p.turnNumber} 回合` : "回到之前的局面";
        setShown({ id: ++spotSeq, text });
        cue("rewind");
        clearTimeout(timer);
        // The dial turns for 1.2 s; the line stays a little longer so it can be read.
        timer = setTimeout(() => setShown(null), 2000);
      }
    });
    return () => {
      unsubscribe();
      clearTimeout(timer);
    };
  }, [meId]);
  useEffect(() => {
    if (!shown) return;
    const close = () => setShown(null);
    window.addEventListener("pointerdown", close, true);
    return () => window.removeEventListener("pointerdown", close, true);
  }, [shown]);
  return (
    <AnimatePresence>
      {shown && (
        <motion.div
          key={shown.id}
          className="rewindfx"
          role="status"
          initial={{ opacity: 0 }}
          animate={{ opacity: 1 }}
          exit={{ opacity: 0 }}
          transition={{ duration: 0.25 }}
        >
          <div className="rewindfx__dial" aria-hidden>
            <i className="rewindfx__wave" />
            <i className="rewindfx__wave" />
            <svg className="rewindfx__face" viewBox="-100 -100 200 200">
              <circle r="99" />
              {DIAL_TICKS.map((t, i) => (
                <line key={i} className={t.major ? "is-major" : undefined} x1={t.x1} y1={t.y1} x2={t.x2} y2={t.y2} />
              ))}
            </svg>
            <i className="rewindfx__trail" />
            <svg className="rewindfx__hand" viewBox="-100 -100 200 200">
              <line x1="0" y1="10" x2="0" y2="-66" />
              <circle r="5" />
            </svg>
          </div>
          <p className="rewindfx__to">{shown.text}</p>
        </motion.div>
      )}
    </AnimatePresence>
  );
}
