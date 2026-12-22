import type { ReactNode } from "react";
import { cardInfo, cardName, COLOR_HEX } from "../game/cards";
import type { LogPayment, LogRef, PaidRune } from "../game/logFacts";
import type { GameObject } from "../game/types";
import { Art } from "./Art";
import { RuneGlyph } from "./LogIcon";

type Known = { cardNo: string; objectId?: string };

/**
 * A crop of the card's art in front of its name. Battlefields are stored upright with their art lying on its
 * side, so theirs is turned to read. A card the viewer may not see is only ever its back.
 */
export function CardThumb({ cardNo }: { cardNo: string | null }) {
  if (!cardNo) return <span className="log__thumb card__back" />;
  const info = cardInfo(cardNo);
  if (!info?.image) return null;
  return (
    <span className={`log__thumb${info.category.startsWith("战场") ? " log__thumb--field" : ""}`}>
      <Art src={info.image} fallback={null} lazy />
    </span>
  );
}

function CardName({ card, children }: { card: Known; children: ReactNode }) {
  return (
    <span className="cardref log__card" data-card-no={card.cardNo} data-object-id={card.objectId}>
      <CardThumb cardNo={card.cardNo} />
      {children}
    </span>
  );
}

const escape = (s: string) => s.replace(/[.*+?^${}()|[\]\\]/g, "\\$&");

/**
 * A record line with every card it names shown as art plus name, previewing the card on hover. Names come from
 * the cards the event refers to, then from 「name」 marks matched against the table. Only a name already in the
 * text gets art: the event's references are not redacted for every hidden zone, so art for a card the words leave
 * out could tell more than the words. A face-down card the event involves shows its back, before 背面待命牌 when
 * the line says so.
 */
export function LogText({ text, refs, byName }: { text: string; refs?: LogRef[]; byName: Map<string, { cardNo: string; objectId: string }> }) {
  const own = new Map<string, Known>();
  for (const r of refs ?? []) if (r.cardNo && !own.has(cardName(r.cardNo))) own.set(cardName(r.cardNo), { cardNo: r.cardNo, objectId: r.objectId });
  const hidden = refs?.some((r) => r.hidden);
  const names = [...own.keys()].filter((n) => n.length > 0).sort((a, b) => b.length - a.length).map(escape);
  const marks = ["「[^」]+」", ...names, ...(hidden ? ["背面待命牌"] : [])];
  const parts = text.split(new RegExp(`(${marks.join("|")})`));
  let backShown = false;
  const out = parts.map((part, i) => {
    if (i % 2 === 0) return part;
    if (part === "背面待命牌") {
      backShown = true;
      return (
        <span key={i} className="log__card">
          <CardThumb cardNo={null} />
          {part}
        </span>
      );
    }
    const name = part.startsWith("「") ? part.slice(1, -1) : part;
    const card = own.get(name) ?? byName.get(name);
    return card ? (
      <CardName key={i} card={card}>
        {name}
      </CardName>
    ) : (
      part
    );
  });
  return (
    <>
      {out}
      {hidden && !backShown && <CardThumb cardNo={null} />}
    </>
  );
}

/** Cards a reveal showed, by art and name. */
export function RevealedCards({ cards }: { cards: string[] }) {
  return (
    <>
      ：
      {cards.map((no, i) => (
        <span key={i}>
          {i > 0 && "、"}
          <CardName card={{ cardNo: no }}>{cardName(no)}</CardName>
        </span>
      ))}
    </>
  );
}

function Runes({ runes, objects }: { runes: PaidRune[]; objects: Record<string, GameObject> }) {
  return (
    <span className="log__runes">
      {runes.map((r, i) => {
        const no = r.cardNo ?? (r.objectId ? objects[r.objectId]?.cardNo : undefined) ?? undefined;
        const info = cardInfo(no);
        return <RuneGlyph key={i} color={info?.colors[0]} title={info?.name} />;
      })}
    </span>
  );
}

/** Whether a payment has anything to itemise; a cost paid with nothing (or only other costs) keeps its own words. */
export function itemised(pay: LogPayment | undefined): pay is LogPayment {
  return Boolean(pay && (pay.mana > 0 || Object.keys(pay.power).length || pay.experience > 0 || pay.tapped.length || pay.recycled.length));
}

/**
 * A payment as its cost and how it was paid: 支付 ② ◆ — 横置 ◆◆ · 回收 ◆. Each rune is drawn in its domain's colour.
 */
export function PaymentText({ pay, objects }: { pay: LogPayment; objects: Record<string, GameObject> }) {
  const power = Object.entries(pay.power).flatMap(([trait, n]) => Array.from({ length: n }, () => trait));
  const ways = [
    pay.tapped.length > 0 && (
      <span key="tap">
        横置
        <Runes runes={pay.tapped} objects={objects} />
      </span>
    ),
    pay.recycled.length > 0 && (
      <span key="recycle">
        回收
        <Runes runes={pay.recycled} objects={objects} />
      </span>
    ),
  ].filter(Boolean);
  return (
    <span className="log__pay">
      支付
      {(pay.mana > 0 || (!power.length && !pay.experience)) && <span className="sym sym--mana">{pay.mana}</span>}
      {power.map((trait, i) => (
        <span key={i} className="sym sym--power" style={{ background: trait ? COLOR_HEX[trait] : undefined }} />
      ))}
      {pay.experience > 0 && <span className="log__xp">经验 {pay.experience}</span>}
      {ways.length > 0 && <span className="log__dash">—</span>}
      {ways.map((w, i) => (
        <span key={i}>
          {i > 0 && <span className="log__dot">·</span>}
          {w}
        </span>
      ))}
    </span>
  );
}
