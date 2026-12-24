import { useEffect, useState } from "react";
import { client } from "../../net/client";
import { choiceObjectIds, enabledCandidate, isRecycle, isTap } from "../../game/actions";
import { cardName, nameObjectIds, paymentChoiceLabel } from "../../game/cards";
import { namePlayers } from "../../game/players";
import { needsLayout, plainDecline, ruleChoiceParts, wayOut } from "../../game/ruleChoice";
import type { Choice, GameObject, Prompt } from "../../game/types";
import { Card, type HoverHandler } from "../Card";
import type { PointedLink } from "./hooks";
import { RuleChoiceBody } from "./RuleChoice";

/** A choice naming something on the table (a battlefield, a unit) reads as that card; a base as 基地. */
function choiceText(c: Choice, objects: Record<string, GameObject>) {
  if (c.id === "BASE" || c.id.startsWith("BASE:")) return "基地";
  // The server's label says what the option does (恢复 X, 抵挡伤害（剩余 2 点）); only a bare card number or
  // object id is swapped for the card's name.
  const cardNumber = /^[A-Z]{2,4}·\S+$/.test(c.label);
  if (c.label && c.label !== c.id && !objects[c.label] && !cardNumber) return nameObjectIds(c.label, objects);
  const o = [...(c.objectIds ?? []), c.id, c.id.split(":").pop() ?? ""].map((id) => objects[id]).find((x) => x?.cardNo);
  return o ? cardName(o.cardNo) : cardNumber ? cardName(c.label) : c.label;
}

/**
 * A payment the server asks for: what it takes and the runes that can cover it, or which of its options is taken. A
 * choice midway through an effect comes the same way and costs nothing by itself.
 */
export function PayPanel({
  prompt,
  kind,
  objects,
  pool,
  onHover,
  badges,
  link,
}: {
  prompt: Prompt | null;
  /** Which question a rule choice is. */
  kind?: string | null;
  objects: Record<string, GameObject>;
  pool?: { mana: number; power: number };
  onHover: HoverHandler;
  badges?: Map<string, number>;
  link?: PointedLink;
}) {
  const cand = enabledCandidate(prompt, "PAY_COST");
  const [recycles, setRecycles] = useState<string[]>([]);
  const [picked, setPicked] = useState<string | null>(null);
  useEffect(() => {
    setRecycles([]);
    setPicked(null);
  }, [prompt?.promptId]);
  if (!cand) return null;
  const md = cand.metadata ?? {};
  if (md.serverPaymentState === "WAIT") return null;
  // A choice midway through an effect, offered as one flat list: laid out by what each option does.
  const ruleChoice = md.paymentWindow === "RULE_REPLACEMENT";
  const steps = (cand.selectionSteps ?? []).map((s) => (ruleChoice ? { ...s, choices: namePlayers(plainDecline(s.choices, kind, objects), client.state) } : s));
  if (ruleChoice && steps.length === 1) {
    const parts = ruleChoiceParts(steps[0].choices, objects, kind);
    if (needsLayout(parts))
      return (
        <RuleChoiceBody
          key={prompt?.promptId}
          parts={parts}
          paymentId={md.paymentId}
          paymentWindow={md.paymentWindow}
          objects={objects}
          onHover={onHover}
          badges={badges}
          link={link}
        />
      );
  }
  const tableObject = (c: Choice) =>
    choiceObjectIds(c)
      .map((id) => objects[id])
      .find((o) => o?.cardNo && o.tags.some((t) => t === "CARD_TYPE:RUNE" || t === "CARD_TYPE:UNIT"));
  // Cards only when every option does the same thing to its own rune or unit. Two options on one card (keep or
  // banish it) or different verbs stay buttons that say what they do, and so does what is left of a rule choice: shown as
  // cards, targets to put back or to take out (恢复, 移除) would look alike.
  const options = (steps[0]?.choices ?? []).filter((c: Choice) => !wayOut(c.id));
  const optionObjects = options.map((c) => tableObject(c)?.objectId);
  const verbs = new Set(options.map((c) => (c.id.includes(":") ? c.id.split(":")[0] : "")));
  const cardOptions =
    !ruleChoice && options.length > 0 && verbs.size === 1 && optionObjects.every(Boolean) && new Set(optionObjects).size === options.length
      ? options
      : [];
  const chosen = cardOptions.length === 1 ? cardOptions[0].id : picked;
  const spend: Choice[] = md.paymentChoices ?? [];
  const resources: Choice[] = steps.length ? steps.slice(1).flatMap((s) => s.choices as Choice[]) : md.paymentResourceChoices ?? [];
  const recycleOptions = resources.filter((c, i) => isRecycle(c.id) && resources.findIndex((x) => x.id === c.id) === i);
  // Each option of a rule choice can be paid as it stands and says what it costs, and the server takes exactly one:
  // nothing is worked out from the pool, and no rune is tapped or recycled on top of it.
  const cost = ruleChoice ? undefined : (md.cost as { mana?: number; power?: number; powerByTrait?: Record<string, number> } | undefined);
  const decline = (id: string) => client.submit({ cmdType: "PAY_COST", paymentId: md.paymentId, paymentWindow: md.paymentWindow, paymentChoiceIds: [id] });
  // The pay command itself taps runes for mana the pool lacks.
  const tapChoices = [...resources, ...((md.paymentResourceChoices ?? []) as Choice[])].map((c) => c.id).filter((id, i, all) => isTap(id) && all.indexOf(id) === i);
  const missingMana = Math.max(0, (cost?.mana ?? 0) - (pool?.mana ?? 0));
  const canTap = tapChoices.length >= missingMana;
  // Power the pool lacks is covered by recycling runes in the same payment; pick the unpicked ones.
  const missingPower = Math.max(0, (cost?.power ?? 0) - (pool?.power ?? 0) - recycles.length);
  const extraRecycles = recycleOptions.map((c) => c.id).filter((id) => !recycles.includes(id)).slice(0, missingPower);
  const canPay = canTap && extraRecycles.length >= missingPower;
  const pay = (ids: string[]) =>
    client.submit({ cmdType: "PAY_COST", paymentId: md.paymentId, paymentWindow: md.paymentWindow, paymentChoiceIds: [...tapChoices.slice(0, missingMana), ...ids, ...recycles, ...extraRecycles] });
  const payLabel = (base: string) => {
    const pre = [missingMana > 0 && `横置 ${missingMana} 枚符文`, missingPower > 0 && `回收 ${missingPower} 枚符文`].filter(Boolean).join("、");
    return pre ? `${pre}并${base}` : base;
  };
  const toggle = (id: string) => setRecycles((cur) => (cur.includes(id) ? cur.filter((x) => x !== id) : [...cur, id]));

  return (
    <div className="panel">
      {cost && (cost.mana || cost.power) ? (
        <p className="small">
          需要支付
          {cost.mana ? <span className="sym sym--mana">{cost.mana}</span> : null}
          {cost.power ? ` ${cost.power} 符能` : ""}
          {pool && <span className="muted">（法力池：{pool.mana} 法力，{pool.power} 符能）</span>}
        </p>
      ) : null}
      {!canPay && <p className="small warn">{canTap ? "符能不足，可回收的符文也不够" : "法力不足，可用的未横置符文也不够"}，只能选择放弃。</p>}
      {recycleOptions.length > 0 && (
        <div className="panel__group">
          <p className="small">可回收符文来支付符能：</p>
          <div className="choices">
            {recycleOptions.map((c) => (
              <label key={c.id} className="chip chip--toggle">
                <input type="checkbox" checked={recycles.includes(c.id)} onChange={() => toggle(c.id)} />
                {paymentChoiceLabel(c.id, c.label, objects)}
              </label>
            ))}
          </div>
        </div>
      )}
      {cardOptions.length > 0 && (
        <div className="choices choices--cards">
          {cardOptions.map((c: Choice) => {
            const o = tableObject(c)!;
            return (
              <span key={c.id} className="choices__slot">
                <Card
                  object={o}
                  size="board"
                  marks={chosen === c.id ? ["selected"] : ["legal"]}
                  onClick={() => setPicked(c.id)}
                  onHover={onHover}
                  title={c.label}
                />
              </span>
            );
          })}
        </div>
      )}
      {steps.length ? (
        <div className="tempo">
          {cardOptions.length > 0 && (
            <button className="btn btn--wide btn--primary" disabled={!chosen || !canPay} onClick={() => chosen && void pay([chosen])}>
              {payLabel("确认")}
            </button>
          )}
          {steps[0].choices.filter((c) => !cardOptions.includes(c)).map((c) => (
            <button
              key={c.id}
              className={`btn btn--wide${wayOut(c.id) ? "" : " btn--primary"}`}
              disabled={!wayOut(c.id) && !canPay}
              onClick={() => void (wayOut(c.id) ? decline(c.id) : pay([c.id]))}
            >
              {wayOut(c.id) ? c.label : payLabel(choiceText(c, objects))}
            </button>
          ))}
        </div>
      ) : (
        <button className="btn btn--primary btn--wide" disabled={!canPay} onClick={() => void pay(spend.map((c) => c.id))}>
          {payLabel(spend.length ? spend.map((c) => c.label).join("，") : "确认支付")}
        </button>
      )}
    </div>
  );
}
