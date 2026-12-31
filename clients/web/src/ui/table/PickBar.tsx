import { useEffect, useLayoutEffect, useRef, useState } from "react";
import { motion, useIsPresent } from "motion/react";
import { choiceObjectIds, conversionTaps, isAbility, manaCostAt, manaCostOn, needsLegend, type ActionStep, type ObjectAction } from "../../game/actions";
import { smallArt } from "../../game/art";
import { cardInfo, cardName, paymentChoiceLabel } from "../../game/cards";
import { namePlayers } from "../../game/players";
import type { Choice, GameObject } from "../../game/types";
import { client } from "../../net/client";
import { LenderBadge } from "./ActionMenu";
import { barPlaces, choosePlace, strayClicks, thingsToPick, type Place } from "./barSpot";
import type { PointedLink } from "./hooks";
import { Coach, useFirstTip } from "../Guide";
import {
  aheadStep,
  boonSteppers,
  chosenLegend,
  isRadioChoice,
  legendReady,
  legendRuneChoices,
  legendsOffered,
  neededPower,
  nothingToTake,
  offeredCosts,
  payingRecycles,
  paymentLine,
  pickDetail,
  targetCosts,
  targetTaken,
  type BoonCostGroup,
  type Pick,
} from "./pick";

type PickBarProps = {
  pick: Pick;
  /** Nothing can be sent just now: a command is on its way, or the seat is not back yet after a drop. */
  busy: boolean;
  /** The card being played or used; one an effect hands over may have no object on the table. */
  cardNo?: string;
  step?: ActionStep;
  choices: Choice[];
  otherActions: ObjectAction[];
  onOtherAction: (a: ObjectAction) => void;
  /** What moving the chosen units there costs, if anything. */
  moveFee: (destinationId: string) => string;
  objects: Record<string, GameObject>;
  /** Numbers for offered cards that look alike, the same on the board. */
  badges: Map<string, number>;
  link: PointedLink;
  onChoose: (id: string) => void;
  /** Absent when leaving this optional step empty would make no legal target combination. */
  onSkip?: () => void;
  onToggleCost: (id: string) => void;
  onSetCosts: (costs: string[]) => void;
  /** Chooses a legend payment, or none for the ordinary taps. */
  onLegend: (id: string | null) => void;
  onLegendRune: (id: string) => void;
  onConfirm: () => void;
  /** Takes back the answer to step k and every later one. */
  onBack: (k: number) => void;
  onCancel: () => void;
};

/** Hover-preview attributes for a choice that stands for a card on the table. */
function cardRefAttrs(id: string, objects: Record<string, GameObject>) {
  const o = objects[id] ?? objects[id.split(":").pop() ?? id];
  return o?.cardNo ? { "data-card-no": o.cardNo, "data-object-id": o.objectId } : {};
}

/** A choice by what it stands for: a card's name, or a base from the player's side (the server says "P1 的基地"). */
function choiceName(id: string, label: string, objects: Record<string, GameObject>) {
  if (id === "BASE" || id === `BASE:${client.state.handle}`) return "基地";
  if (id.startsWith("BASE:")) return "对方基地";
  const tail = id.split(":").pop() ?? id;
  const o = objects[id] ?? objects[tail];
  return o ? cardName(o.cardNo) : label;
}

/** Declares how much extra power to pay; the play's cost quote then asks for runes if the pool is short. */
function VariablePower({ prefix, chosen, onChange }: { prefix: string; chosen: string[]; onChange: (costs: string[]) => void }) {
  const current = chosen.find((c) => c.startsWith(prefix));
  const amount = current ? Number(current.slice(prefix.length)) : 0;
  const set = (n: number) => onChange([...chosen.filter((c) => !c.startsWith(prefix)), ...(n > 0 ? [prefix + n] : [])]);
  return (
    <p className="pickbar__hint pickbar__stepper">
      额外支付符能：
      <button className="chip" onClick={() => set(Math.max(0, amount - 1))} disabled={amount === 0} aria-label="减少">
        −
      </button>
      <b>{amount}</b>
      <button className="chip" onClick={() => set(amount + 1)} aria-label="增加">
        +
      </button>
    </p>
  );
}

/** Spends 0 to `maximumCount` boons of one unit ("BOON_PLAY_COST:<unit>:<count>"). */
function BoonStepper({ group, chosen, objects, onChange }: { group: BoonCostGroup; chosen: string[]; objects: Record<string, GameObject>; onChange: (costs: string[]) => void }) {
  const current = chosen.find((c) => c.startsWith(group.choicePrefix));
  const amount = current ? Number(current.slice(group.choicePrefix.length)) : 0;
  const set = (n: number) => {
    const rest = chosen.filter((c) => !c.startsWith(group.choicePrefix));
    onChange(n > 0 ? [...rest.filter((c) => !c.startsWith("TAP_RUNE:") && !c.startsWith("RECYCLE_RUNE:")), group.choicePrefix + n, ...rest.filter((c) => c.startsWith("TAP_RUNE:") || c.startsWith("RECYCLE_RUNE:"))] : rest);
  };
  return (
    <p className="pickbar__hint pickbar__stepper" {...cardRefAttrs(group.sourceObjectId, objects)}>
      消耗 {cardName(objects[group.sourceObjectId]?.cardNo)} 的增益：
      <button className="chip" onClick={() => set(Math.max(0, amount - 1))} disabled={amount === 0} aria-label="减少">
        −
      </button>
      <b>{amount}</b>
      <button className="chip" onClick={() => set(Math.min(group.maximumCount, amount + 1))} disabled={amount >= group.maximumCount} aria-label="增加">
        +
      </button>
      <span className="muted small">最多 {group.maximumCount}</span>
    </p>
  );
}

/**
 * The legend's payment (雷克顿): one sentence each for what it takes and gives. One the play cannot do without reads
 * as a plain line; otherwise the options exclude each other, and leaving them all off keeps the ordinary taps. One
 * that takes any runes lists them to pick, as clicking the runes on the board does.
 */
function LegendPayment({
  pick,
  objects,
  badges,
  onLegend,
  onLegendRune,
}: {
  pick: Pick;
  objects: Record<string, GameObject>;
  badges: Map<string, number>;
  onLegend: (id: string | null) => void;
  onLegendRune: (id: string) => void;
}) {
  const legends = legendsOffered(pick);
  const needed = needsLegend(pick.action, pick.sel);
  const chosen = chosenLegend(pick);
  const runes = legendRuneChoices(pick);
  const picked = pick.sel.legend ?? [];
  return (
    <>
      {needed && legends.length === 1 ? (
        <p className="pickbar__hint">{legends[0].label}</p>
      ) : (
        <div className="pickbar__choices">
          {legends.map((l) => (
            <label key={l.id} className="chip chip--toggle">
              <input type={needed ? "radio" : "checkbox"} checked={chosen?.id === l.id} onChange={() => onLegend(chosen?.id === l.id ? null : l.id)} />
              {l.label}
            </label>
          ))}
        </div>
      )}
      {runes.length > 0 && (
        <div className="pickbar__choices">
          {runes.map((c) => {
            const oid = c.id.split(":").pop() ?? c.id;
            return (
              <label key={c.id} className="chip chip--toggle" data-link-id={oid} {...cardRefAttrs(c.id, objects)}>
                <input type="checkbox" checked={picked.includes(c.id)} onChange={() => onLegendRune(c.id)} />
                {choiceName(c.id, c.label, objects)}
                {badges.has(oid) && <span className="chip__badge">{badges.get(oid)}</span>}
              </label>
            );
          })}
        </div>
      )}
    </>
  );
}

/**
 * Every step of the action in a row: answered steps show their answer and take it back on click, the current one
 * says what to pick, and so does one that may be answered first; later ones say what is still to come. A later step
 * that says the same as the one before it is left out (阿尔法突袭's second and third enemy). Each echo stands at the head of
 * its own steps, and taking it back gives it up. A single-step action shows just its step.
 */
function Trail({ pick, objects, onBack }: { pick: Pick; objects: Record<string, GameObject>; onBack: (k: number) => void }) {
  const steps = pick.action.steps;
  const trail = pick.trail ?? [];
  const ahead = aheadStep(pick);
  return (
    <ol className="pickbar__trail">
      {steps.map((s, i) => {
        if (i > pick.step)
          return s.label === steps[i - 1].label && s.role !== "repeat" ? null : (
            <li key={s.key} className={s === ahead ? "pickbar__now" : "pickbar__later"}>
              {s.label}
            </li>
          );
        if (i === pick.step)
          return (
            <li key={s.key} className="pickbar__now">
              {s.label}
            </li>
          );
        const id = trail[i];
        // A step left empty by itself had no choice to make, so there is nothing to show or take back.
        if (id === false) return null;
        const c = id ? namePlayers(s.choices, client.state).find((x) => x.id === id) : undefined;
        const oid = c ? choiceObjectIds(c).find((x) => objects[x]) : undefined;
        // What was paid or shown says what happens to it (摧毁友方单位：X), so it does not read as one more target.
        const name = s.role === "cost" || s.role === "show" ? paymentChoiceLabel : choiceName;
        return (
          <li key={s.key}>
            <button className="pickbar__done" onClick={() => onBack(i)} title="撤回这一步" data-back data-link-id={oid} {...(id ? cardRefAttrs(id, objects) : {})}>
              {s.role === "repeat" ? s.label : id ? name(id, c?.label ?? id, objects) : s.skipLabel ?? "不选"}
              <span aria-hidden>✕</span>
            </button>
          </li>
        );
      })}
    </ol>
  );
}

export function PickBar({ pick, busy, cardNo, step, choices, otherActions, onOtherAction, moveFee, objects, badges, link, onChoose, onSkip, onToggleCost, onSetCosts, onLegend, onLegendRune, onConfirm, onBack, onCancel }: PickBarProps) {
  const src = objects[pick.action.sourceObjectId];
  const info = cardInfo(cardNo);
  const moving = pick.action.cmdType === "MOVE_UNIT";
  const payment = paymentLine(pick);
  const recycles = neededPower(pick) > 0 || pick.handPicked || pick.ownRunes?.length ? payingRecycles(pick) : [];
  const [tip, dismissTip] = useFirstTip("recycle", !step && recycles.length > 0);
  // While it fades out after the prompt changed, its choices belong to a prompt that is gone.
  const leaving = !useIsPresent();
  const ref = useRef<HTMLDivElement>(null);
  const [place, setPlace] = useState<Place | null>(null);
  const [, remeasure] = useState(0);
  const [stray] = useState(strayClicks);
  useEffect(() => {
    const bar = ref.current;
    const board = bar?.offsetParent;
    if (!bar || !board) return;
    const resized = new ResizeObserver(() => remeasure((n) => n + 1));
    resized.observe(board);
    resized.observe(bar);
    return () => resized.disconnect();
  }, []);
  // Measured after every render: what can be picked, and the bar's own height, change with each answer.
  useLayoutEffect(() => {
    const bar = ref.current;
    const board = bar?.offsetParent;
    if (!bar || !board || leaving) return;
    const rect = (selector: string) => board.querySelector(selector)!.getBoundingClientRect();
    const all = board.getBoundingClientRect();
    const places = barPlaces(all, { hand: rect(".hand"), side: rect(".side--me"), runes: rect(".side--me .runezone"), fields: rect(".fields") }, bar.offsetHeight);
    const { now, later } = thingsToPick(board, pick.action.steps.slice(pick.step + 1));
    const boxes = places.map((p) => new DOMRect(all.left + p.left, all.top + p.top, p.width, bar.offsetHeight));
    const next = places[choosePlace(boxes, places.findIndex((p) => p.by === place?.by), now, later)];
    if (place?.by !== next.by || place.left !== next.left || place.top !== next.top || place.width !== next.width) setPlace(next);
  });
  return (
    <motion.div
      ref={ref}
      style={place ? { left: place.left, top: place.top, width: place.width } : undefined}
      className={leaving ? "pickbar pickbar--leaving" : "pickbar"}
      onClickCapture={(e) => {
        if (!stray(e.detail)) return;
        e.preventDefault();
        e.stopPropagation();
      }}
      onClick={(e) => e.stopPropagation()}
      role="dialog"
      aria-label="选择"
      initial={{ opacity: 0, y: 10 }}
      animate={{ opacity: 1, y: 0 }}
      exit={{ opacity: 0, y: 10 }}
      transition={{ duration: 0.16 }}
    >
      {info?.image && <img className="pickbar__thumb" src={smallArt(info.image)} alt="" data-card-no={cardNo} data-object-id={src?.objectId} />}
      <div className="pickbar__body">
        <p className="pickbar__title">
          <strong>{info?.name ?? cardName(cardNo)}</strong>
          <span>
            {pick.action.label}
            <LenderBadge action={pick.action} badges={badges} />
          </span>
          {pickDetail(pick) && <em className="pickbar__detail">{pickDetail(pick)}</em>}
        </p>
        {!moving && (pick.action.steps.length > 1 || pick.step > 0) ? (
          <Trail pick={pick} objects={objects} onBack={onBack} />
        ) : (
          step && !moving && <p className="pickbar__hint">{step.label}</p>
        )}
        {pick.action.staysOff && <p className="pickbar__hint">它现在是单位，付了费用也不会贴附</p>}
        {step ? (
          <>
            {moving && pick.group.length > 0 && <p className="pickbar__hint pickbar__hint--group">{pick.group.length + 1} 个单位一起移动</p>}
            {/* Keyed by step, so the next step's options come in fresh. */}
            <div className="pickbar__choices" key={pick.step}>
              {namePlayers(choices, client.state)
                .filter((c) => !targetTaken(pick, c.id) && !(step.role === "cost" && pick.sel.optionalCosts.includes(c.id)))
                .map((c) => {
                  // A chip for a card on the table marks that card while pointed at (data-link-id), and the other way round.
                  const oid = choiceObjectIds(c).find((id) => objects[id]);
                  const mana = step.role === "destination" ? manaCostAt(pick.action, c.id) : manaCostOn(pick.action, c.id);
                  const taps = conversionTaps(pick.action, c.id).length;
                  return (
                    <button
                      key={c.id}
                      className={`chip${oid && link?.from === "board" && link.id === oid ? " chip--linked" : ""}`}
                      onClick={() => onChoose(c.id)}
                      data-link-id={oid}
                      {...cardRefAttrs(c.id, objects)}
                    >
                      {choiceName(c.id, c.label, objects)}
                      {oid && badges.has(oid) && <span className="chip__badge">{badges.get(oid)}</span>}
                      {moving && moveFee(c.id) && <span className="chip__cost">{moveFee(c.id)}</span>}
                      {mana != null && <span className="chip__cost">{mana} 法力</span>}
                      {taps > 0 && <span className="chip__cost">横置 {taps} 枚符文</span>}
                      {/* 守门者马杜里: whether it would be moved there as things stand. Other reasons are not written for players. */}
                      {pick.action.requirement?.targetScope === "enemy-controlled-battlefield" && c.reason && <span className="muted small">{c.reason}</span>}
                    </button>
                  );
                })}
              {choices.length === 0 && step.role === "destination" && <span className="muted small">所选单位没有共同的目的地。</span>}
            </div>
            {otherActions.length > 0 && (
              <div className="pickbar__others">
                <span className="muted small">其他操作</span>
                {otherActions.map((a) => (
                  <button key={a.key} className="chip chip--quiet" onClick={() => onOtherAction(a)}>
                    {a.label}
                    <LenderBadge action={a} badges={badges} />
                    {a.detail && <span className="chip__cost">{a.detail}</span>}
                  </button>
                ))}
              </div>
            )}
          </>
        ) : (
          <>
            {legendsOffered(pick).length > 0 && <LegendPayment pick={pick} objects={objects} badges={badges} onLegend={onLegend} onLegendRune={onLegendRune} />}
            {nothingToTake(pick) && <p className="pickbar__hint">没有能选的目标</p>}
            {payment && <p className={`pickbar__hint${payment.short ? " pickbar__hint--warn" : ""}`}>{payment.text}</p>}
            {tip && <Coach text="还要付符能：勾选下面的符文把它回收，每枚得 1 点它颜色的符能。" onClose={dismissTip} />}
            {pick.action.variablePower && (
              <VariablePower prefix={pick.action.variablePower} chosen={pick.sel.optionalCosts} onChange={onSetCosts} />
            )}
            {boonSteppers(pick.action).map((g) => (
              <BoonStepper key={g.choicePrefix} group={g} chosen={pick.sel.optionalCosts} objects={objects} onChange={onSetCosts} />
            ))}
            {[...offeredCosts(pick), ...recycles].length > 0 && (
              <div className="pickbar__choices">
                {[...offeredCosts(pick), ...recycles].map((c) => (
                  <label key={c.id} className="chip chip--toggle">
                    <input type={isRadioChoice(pick.action, c.id) ? "radio" : "checkbox"} checked={pick.sel.optionalCosts.includes(c.id)} disabled={targetCosts(pick).includes(c.id)} onChange={() => onToggleCost(c.id)} />
                    {paymentChoiceLabel(c.id, c.label, objects)}
                  </label>
                ))}
              </div>
            )}
          </>
        )}
      </div>
      {/* Cancel and the one way forward (leave this step empty, or confirm) keep their places at the bar's right. */}
      <div className="pickbar__side">
        <button className="pickbar__cancel" onClick={onCancel} aria-label="取消选择">
          取消
        </button>
        {step
          ? !step.required &&
            onSkip && (
              <button className="btn btn--ghost btn--small" onClick={onSkip}>
                {step.skipLabel ?? "不选"}
              </button>
            )
          : (
            <button className="btn btn--primary btn--small" onClick={onConfirm} disabled={busy || payment?.short || !legendReady(pick)}>
              确认{isAbility(pick.action) ? "" : pick.action.label.split(" · ")[0]}
            </button>
          )}
      </div>
    </motion.div>
  );
}
