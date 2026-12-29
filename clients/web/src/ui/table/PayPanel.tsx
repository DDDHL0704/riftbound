import { useEffect, useState } from "react";
import { client } from "../../net/client";
import { choiceObjectIds, enabledCandidate } from "../../game/actions";
import { cardName, nameObjectIds, paymentChoiceLabel } from "../../game/cards";
import { namePlayers } from "../../game/players";
import { exhaustedToPay, needsLayout, plainDecline, ruleChoiceParts, wayOut } from "../../game/ruleChoice";
import type { Choice, GameObject, Prompt, SnapshotPlayer, StackItem } from "../../game/types";
import { Card, type HoverHandler } from "../Card";
import type { PointedLink } from "./hooks";
import { duePayment, payCommand, pickedShort, runeOf, runesInWords, runesOffered, toggleRune } from "./payment";
import { costInWords } from "./pick";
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
  player,
  stack = [],
  onHover,
  badges,
  link,
}: {
  prompt: Prompt | null;
  /** Which question a rule choice is. */
  kind?: string | null;
  objects: Record<string, GameObject>;
  player?: SnapshotPlayer;
  stack?: StackItem[];
  onHover: HoverHandler;
  badges?: Map<string, number>;
  link?: PointedLink;
}) {
  const cand = enabledCandidate(prompt, "PAY_COST");
  /** The runes to recycle, once the player picks among them. */
  const [runes, setRunes] = useState<string[] | null>(null);
  const [picked, setPicked] = useState<string | null>(null);
  useEffect(() => {
    setRunes(null);
    setPicked(null);
  }, [prompt?.promptId]);
  if (!cand) return null;
  const md = cand.metadata ?? {};
  if (md.serverPaymentState === "WAIT") return null;
  // A choice midway through an effect, offered as one flat list: laid out by what each option does.
  const ruleChoice = md.paymentWindow === "RULE_REPLACEMENT";
  const steps = (cand.selectionSteps ?? []).map((s) => (ruleChoice ? { ...s, choices: namePlayers(plainDecline(s.choices, kind, objects), client.state) } : s));
  if (ruleChoice && steps.length === 1) {
    const parts = ruleChoiceParts(steps[0].choices, objects, kind, md.cost?.mana);
    if (needsLayout(parts))
      return (
        <RuleChoiceBody
          key={prompt?.promptId}
          parts={parts}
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
  const due = duePayment(prompt, player, objects);
  const { cost, pool } = due;
  const price = costInWords(cost, "");
  const recycled = runes ?? due.first;
  const unpaid = due.short || pickedShort(due, recycled);
  // Which rune goes only matters between colors, and between one that is ready and one that is not.
  const isTapped = (id: string) => Boolean(objects[runeOf(id)]?.isExhausted);
  const kindOf = (id: string) => `${due.traits[id]}${isTapped(id)}`;
  const offered = runesOffered(due, kindOf);
  const alike = new Set(offered.map(kindOf)).size < 2;
  const moreSkills = enabledCandidate(prompt, "LEGEND_ACT") ?? enabledCandidate(prompt, "ACTIVATE_ABILITY");
  const decline = (id: string) => client.submit({ cmdType: "PAY_COST", ...due.payment, paymentChoiceIds: [id] });
  const pay = (answers: string[]) => client.submit(payCommand(due, answers, recycled));
  const payLabel = (base: string) => {
    const pre = due.short ? "" : runesInWords(due, recycled);
    return pre ? `${pre}并${base}` : base;
  };
  const exhausted = exhaustedToPay(md, stack);
  // The server's words for paying leave colors out, or give them as codes. They leave out the card exhausted for it too,
  // and call it "支付 0 符能" where nothing is paid.
  const answerText = (c: Choice) => {
    const paying = /^PAY$|^SPEND_/.test(c.id);
    if (paying && exhausted) return `${price && `支付 ${price}，`}横置「${cardName(exhausted)}」`;
    if (paying && price) return `支付 ${price}`;
    return c.id === "PAY" && c.label === "支付 0 符能" ? "发动" : choiceText(c, objects);
  };

  return (
    <div className="panel">
      {price && (
        <p className="small">
          需要支付
          {cost.mana ? <span className="sym sym--mana">{cost.mana}</span> : null} {costInWords({ ...cost, mana: 0 }, "")}
          <span className="muted">
            （法力池：{pool.mana} 法力，{costInWords({ powerByTrait: pool.powerByTrait, genericPower: pool.power }, "0 符能")}）
          </span>
        </p>
      )}
      {due.short && <p className="small warn">{due.short}，{moreSkills ? "先用技能补上，或者放弃" : "只能选择放弃"}。</p>}
      {!due.short && due.count > 0 && !alike && offered.length > due.count && (
        <div className="panel__group">
          <p className="small">可回收符文来支付符能：</p>
          <div className="choices">
            {offered.map((id) => (
              <label key={id} className="chip chip--toggle">
                <input type="checkbox" checked={recycled.includes(id)} onChange={() => setRunes(toggleRune(due, recycled, id))} />
                {paymentChoiceLabel(id, "", objects)}
                {isTapped(id) && "（已横置）"}
              </label>
            ))}
          </div>
          {unpaid && <p className="small warn">{unpaid}。</p>}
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
            <button className="btn btn--wide btn--primary" disabled={!chosen || Boolean(unpaid)} onClick={() => chosen && void pay([chosen])}>
              {payLabel("确认")}
            </button>
          )}
          {steps[0].choices.filter((c) => !cardOptions.includes(c) && !(due.covered && c.id === "UNABLE_TO_PAY")).map((c) => (
            <button
              key={c.id}
              className={`btn btn--wide${wayOut(c.id) ? "" : " btn--primary"}`}
              disabled={!wayOut(c.id) && Boolean(unpaid)}
              onClick={() => void (wayOut(c.id) ? decline(c.id) : pay([c.id]))}
            >
              {wayOut(c.id) ? c.label : payLabel(answerText(c))}
            </button>
          ))}
        </div>
      ) : (
        <button className="btn btn--primary btn--wide" disabled={Boolean(unpaid)} onClick={() => void pay(spend.map((c) => c.id))}>
          {payLabel(price ? `支付 ${price}` : spend.map((c) => c.label).join("，") || "确认支付")}
        </button>
      )}
    </div>
  );
}
