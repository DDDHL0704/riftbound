import { useMemo, useState } from "react";
import { client } from "../../net/client";
import { cardName, paymentChoiceLabel } from "../../game/cards";
import { traitColor } from "../../game/actions";
import { itself, wayOut, type Row, type RuleChoiceParts } from "../../game/ruleChoice";
import type { Choice, GameObject } from "../../game/types";
import { Card, type HoverHandler } from "../Card";
import type { PointedLink } from "./hooks";
import { ruleAnswer } from "./payment";

type Props = {
  parts: RuleChoiceParts;
  objects: Record<string, GameObject>;
  onHover: HoverHandler;
  badges?: Map<string, number>;
  link?: PointedLink;
};

/**
 * A rule choice laid out by what each option does: the cards to pick one of, each unit about to be destroyed beside
 * what saves it, the amounts as one row of numbers, options that do the same to several runes or units as those cards
 * under one line, the effect's own options as buttons, and paying with a chosen colour folded away. Every click answers
 * the server's question at once, as a click on the table does; a rune for the pool makes the server ask again with the
 * larger pool, and one tapped to be recycled answers that question too.
 */
export function RuleChoiceBody({ parts, objects, onHover, badges, link }: Props) {
  const [sent, setSent] = useState<string | null>(null);
  // A rune may be tapped for one of several things, so what comes after tells its cards apart.
  const click = (id: string, then?: string) => (then ? `${id} ${then}` : id);
  const send = async (id: string, then?: string) => {
    const answer = ruleAnswer(client.state.prompt, id);
    if (sent != null || !answer) return;
    setSent(click(id, then));
    const receipt = await client.submit(answer);
    if (!receipt?.accepted) return setSent(null);
    // The question is a new one by now, and what it offers decides whether the rune can still go.
    const next = then && ruleAnswer(client.state.prompt, then);
    if (next) await client.submit(next);
  };
  const linked = (id: string) => (link?.from === "board" && link.id === id ? "linked" : null);
  const isRune = (o: GameObject) => o.tags.includes("CARD_TYPE:RUNE");
  const cards = (options: Row["options"], verb?: string) => (
    <div className={`choices${options.every((o) => isRune(o.object)) ? "" : " choices--cards"}`}>
      {options.map(({ choice, object, then }) => {
        const rune = isRune(object);
        return (
          <span key={choice.id} className="choices__slot" data-link-id={object.objectId}>
            <Card
              // The viewer's own standby cards are picked by their faces.
              object={{ ...object, isFaceDown: false }}
              size={rune ? "rune" : "board"}
              marks={[sent === click(choice.id, then?.id) ? "selected" : "legal", linked(object.objectId)]}
              onClick={() => void send(choice.id, then?.id)}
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
    <button key={c.id} className={`btn btn--wide${declines.includes(c) || itself(c) ? "" : " btn--primary"}`} disabled={sent != null} onClick={() => void send(c.id)}>
      {label}
    </button>
  );
  const group = (g: Row) => {
    // Only one unit to save needs no name.
    const unit = parts.rescues.length > 1 && g.unit && `${cardName(g.unit.cardNo)} ${badges?.get(g.unit.objectId) ?? ""}`.trimEnd() + "：";
    return (
      <div key={`${g.unit?.objectId ?? ""}${g.verb}`} className="panel__group">
        <p className="small muted">{unit}{g.verb}</p>
        {cards(g.options, g.verb)}
      </div>
    );
  };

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
            <button key={choice.id} className={`btn${sent === choice.id ? " btn--primary" : ""}`} disabled={sent != null} onClick={() => void send(choice.id)} title={choice.label}>
              {n}
            </button>
          ))}
        </div>
      )}
      {parts.long ? <NameSearch options={answers} objects={objects} sent={sent} onPick={(id) => void send(id)} /> : answers.map((c) => button(c))}
      {parts.groups.map(group)}
      {declines.map((c) => button(c))}
      {parts.more.length + parts.moreRows.length > 0 && (
        <details className="rulechoice__more">
          <summary className="small">其他支付方式</summary>
          {parts.more.length > 0 && (
            <div className="choices">
              {parts.more.map((c) => (
                <button key={c.id} className="chip" disabled={sent != null} onClick={() => void send(c.id)} title={c.label}>
                  {colourLabel(c)}
                </button>
              ))}
            </div>
          )}
          {parts.moreRows.map(group)}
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
