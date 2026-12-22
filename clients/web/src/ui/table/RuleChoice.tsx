import { useMemo, useState } from "react";
import { client } from "../../net/client";
import { cardName, paymentChoiceLabel } from "../../game/cards";
import { traitColor } from "../../game/actions";
import { itself, wayOut, type RuleChoiceParts } from "../../game/ruleChoice";
import type { Choice, GameObject } from "../../game/types";
import { Card, type HoverHandler } from "../Card";
import type { PointedLink } from "./hooks";

type Props = {
  parts: RuleChoiceParts;
  paymentId: unknown;
  paymentWindow: unknown;
  objects: Record<string, GameObject>;
  onHover: HoverHandler;
  badges?: Map<string, number>;
  link?: PointedLink;
};

/**
 * A rule choice laid out by what each option does: the cards to pick one of, each unit about to be destroyed beside
 * what saves it, the amounts as one row of numbers, options that do the same to several runes or units as those cards
 * under one line, the effect's own options as buttons, and paying with a chosen colour folded away. Every click answers
 * the server's question at once, as a click on the table does; recycling a rune for the pool makes the server ask
 * again with the larger pool.
 */
export function RuleChoiceBody({ parts, paymentId, paymentWindow, objects, onHover, badges, link }: Props) {
  const [sent, setSent] = useState<string | null>(null);
  const send = (id: string) => {
    if (sent != null) return;
    setSent(id);
    void client.submit({ cmdType: "PAY_COST", paymentId, paymentWindow, paymentChoiceIds: [id] }).then((r) => {
      if (!r?.accepted) setSent(null);
    });
  };
  const linked = (id: string) => (link?.from === "board" && link.id === id ? "linked" : null);
  const isRune = (o: GameObject) => o.tags.includes("CARD_TYPE:RUNE");
  const cards = (options: { choice: Choice; object: GameObject }[], verb?: string) => (
    <div className={`choices${options.every((o) => isRune(o.object)) ? "" : " choices--cards"}`}>
      {options.map(({ choice, object }) => {
        const rune = isRune(object);
        return (
          <span key={choice.id} className="choices__slot" data-link-id={object.objectId}>
            <Card
              // The viewer's own standby cards are picked by their faces.
              object={{ ...object, isFaceDown: false }}
              size={rune ? "rune" : "board"}
              marks={[sent === choice.id ? "selected" : "legal", linked(object.objectId)]}
              onClick={() => send(choice.id)}
              // Enlarged, a rune says nothing more and covers the others; holding it on touch still opens it.
              onHover={rune ? () => onHover(null) : onHover}
              title={verb}
              // Runes that look alike are alike; other cards are told apart by the number they carry on the table.
              badge={rune ? undefined : badges?.get(object.objectId)}
              animate={false}
            />
          </span>
        );
      })}
    </div>
  );
  // The answers first, then the runes or units that get more to answer with, and giving up last.
  const declines = parts.rest.filter((c) => wayOut(c.id));
  const answers = parts.rest.filter((c) => !declines.includes(c));
  const button = (c: Choice, label = paymentChoiceLabel(c.id, c.label, objects)) => (
    <button key={c.id} className={`btn btn--wide${declines.includes(c) || itself(c) ? "" : " btn--primary"}`} disabled={sent != null} onClick={() => send(c.id)}>
      {label}
    </button>
  );
  const group = (g: RuleChoiceParts["groups"][number]) => (
    <div key={g.verb} className="panel__group">
      <p className="small muted">{g.verb}</p>
      {cards(g.options, g.verb)}
    </div>
  );
  const tapped = parts.more.filter((c) => c.id.startsWith("TAP_RUNE:"));
  const otherWays = parts.more.filter((c) => !tapped.includes(c));

  return (
    <div className="panel rulechoice">
      {parts.cards.length > 0 && cards(parts.cards)}
      {parts.rescues.map(({ unit, answers: saves, groups }) => (
        <div key={unit.objectId} className="rescue">
          <span className="choices__slot" data-link-id={unit.objectId}>
            <Card
              object={unit}
              marks={[linked(unit.objectId)]}
              onHover={onHover}
              badge={badges?.get(unit.objectId)}
              animate={false}
            />
          </span>
          <div className="panel">
            {saves.filter((c) => !itself(c)).map((c) => button(c, c.label))}
            {groups.map(group)}
            {saves.filter(itself).map((c) => button(c, c.label))}
          </div>
        </div>
      ))}
      {parts.amounts.length > 0 && (
        <div className="choices choices--numbers">
          {parts.amounts.map(({ n, choice }) => (
            <button key={choice.id} className={`btn${sent === choice.id ? " btn--primary" : ""}`} disabled={sent != null} onClick={() => send(choice.id)} title={choice.label}>
              {n}
            </button>
          ))}
        </div>
      )}
      {parts.long ? <NameSearch options={answers} objects={objects} sent={sent} onPick={send} /> : answers.map((c) => button(c))}
      {parts.groups.map(group)}
      {declines.map((c) => button(c))}
      {parts.more.length > 0 && (
        <details className="rulechoice__more">
          <summary className="small">其他支付方式</summary>
          {otherWays.length > 0 && (
            <div className="choices">
              {otherWays.map((c) => (
                <button key={c.id} className="chip" disabled={sent != null} onClick={() => send(c.id)} title={c.label}>
                  {colourLabel(c)}
                </button>
              ))}
            </div>
          )}
          {tapped.length > 0 && (
            <>
              <p className="small muted">横置符文，每枚 +1 法力</p>
              {cards(
                tapped.flatMap((c) => {
                  const object = objects[c.objectIds?.[0] ?? c.id.slice("TAP_RUNE:".length)];
                  return object ? [{ choice: c, object }] : [];
                }),
                "横置这枚符文，+1 法力",
              )}
            </>
          )}
        </details>
      )}
    </div>
  );
}

/**
 * Hundreds of names to declare one of (every spell name, every attribute): sorted by pinyin, searched by typing, the
 * ones already seen in this game first, and confirmed with a button so a slip while scrolling sends nothing.
 */
function NameSearch({ options, objects, sent, onPick }: { options: Choice[]; objects: Record<string, GameObject>; sent: string | null; onPick: (id: string) => void }) {
  const [query, setQuery] = useState("");
  const [picked, setPicked] = useState<Choice | null>(null);
  const sorted = useMemo(() => [...options].sort((a, b) => a.label.localeCompare(b.label, "zh-Hans-CN")), [options]);
  // A spell's name or a unit's attribute that a card on the table, in a graveyard or in hand already shows.
  const seen = useMemo(() => {
    const shown = new Set(Object.values(objects).flatMap((o) => [...(o.cardNo ? [cardName(o.cardNo)] : []), ...o.tags.map((t) => t.replace(/^HERO:/, ""))]));
    return sorted.filter((c) => shown.has(c.label));
  }, [sorted, objects]);
  const q = query.trim();
  const shown = q ? sorted.filter((c) => c.label.includes(q)) : sorted;
  const chip = (c: Choice) => (
    <button key={c.id} className={`chip${picked?.id === c.id ? " chip--on" : ""}`} disabled={sent != null} onClick={() => setPicked(c)}>
      {c.label}
    </button>
  );
  return (
    <>
      <input
        className="input"
        type="search"
        autoFocus
        placeholder="搜索名称"
        value={query}
        onChange={(e) => setQuery(e.target.value)}
        onKeyDown={(e) => {
          if (e.key === "Enter" && shown.length === 1) setPicked(shown[0]);
        }}
      />
      {!q && seen.length > 0 && (
        <div className="panel__group">
          <p className="small muted">本局出现过</p>
          <div className="choices">{seen.map(chip)}</div>
        </div>
      )}
      <div className="choices rulechoice__names">{shown.length ? shown.map(chip) : <p className="small muted">没有这个名称</p>}</div>
      <button className="btn btn--wide btn--primary" disabled={!picked || sent != null} onClick={() => picked && onPick(picked.id)}>
        {picked ? `确认：${picked.label}` : "确认"}
      </button>
    </>
  );
}

/** "SPEND_POWER:red:2" reads 红色 2 点; the split and typed-amount options keep the server's words. */
function colourLabel(c: Choice) {
  const m = /^SPEND_POWER:([^:]+):(\d+)$/.exec(c.id);
  return m ? `${traitColor(m[1])} ${m[2]} 点` : c.id === "SPEND_POWER:ALLOCATE" ? "按颜色分配" : c.label;
}
