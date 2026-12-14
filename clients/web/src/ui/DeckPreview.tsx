import { useEffect, useMemo, useState, type FocusEvent, type MouseEvent } from "react";
import { createPortal } from "react-dom";
import { cardInfo, cardName, useCards } from "../game/cards";
import { HoverPreview } from "./Card";
import { Art } from "./Art";

/** What a deck preview needs; a preconstructed deck, a sealed draft and a registered match deck all fit. */
export type PreviewDeck = {
  name?: string;
  description?: string;
  legendCardNo: string;
  championCardNo: string;
  mainDeck: string[];
  runeDeck: string[];
  battlefields: string[];
  additionalLegendCardNos?: string[];
  sideboard?: string[];
};

/** Sections of the main deck, in the order a player reads a list. */
const SECTIONS: [string, (category: string) => boolean][] = [
  ["单位", (c) => c.includes("单位")],
  ["法术", (c) => c.includes("法术")],
  ["装备", (c) => c.includes("装备")],
];

type Row = { no: string; n: number };

/** One row per card, or per name with `byName`: the rune deck mixes printings of the same rune. */
function countRows(list: string[], byName = false): Row[] {
  const rows = new Map<string, Row>();
  for (const no of list) {
    const key = byName ? cardName(no) : no;
    const row = rows.get(key);
    if (row) row.n++;
    else rows.set(key, { no, n: 1 });
  }
  return [...rows.values()]
    .sort((a, b) => (cardInfo(a.no)?.cost ?? 99) - (cardInfo(b.no)?.cost ?? 99) || cardName(a.no).localeCompare(cardName(b.no), "zh"));
}

/**
 * The large image beside the card under the pointer or keyboard focus. It sits beside the whole preview, level
 * with the card, so it never covers the rest of the deck. It is portalled to the body so a transformed dialog
 * around the preview cannot shift it, and it closes as soon as anything scrolls.
 */
function useCardPeek() {
  const [hover, setHover] = useState<{ cardNo: string; rect: DOMRect } | null>(null);
  useEffect(() => {
    if (!hover) return;
    const clear = () => setHover(null);
    window.addEventListener("scroll", clear, true);
    return () => window.removeEventListener("scroll", clear, true);
  }, [hover]);
  const show = (cardNo: string) => (e: MouseEvent<HTMLElement> | FocusEvent<HTMLElement>) => {
    const card = e.currentTarget.getBoundingClientRect();
    const panel = e.currentTarget.closest(".dp")?.getBoundingClientRect() ?? card;
    setHover({ cardNo, rect: new DOMRect(panel.left, card.top, panel.width, card.height) });
  };
  const hide = () => setHover(null);
  const bind = (cardNo: string) => ({ onMouseEnter: show(cardNo), onMouseLeave: hide, onFocus: show(cardNo), onBlur: hide });
  const preview = hover && createPortal(<HoverPreview key={hover.cardNo} cardNo={hover.cardNo} rect={hover.rect} />, document.body);
  return { bind, preview };
}

/** Main-deck copies by cost, 0 to 7+. */
export function CostCurve({ cards: list }: { cards: string[] }) {
  const cards = useCards(); // costs arrive after the first render
  const curve = useMemo(() => {
    const bins = Array.from({ length: 8 }, () => 0);
    for (const no of list) bins[Math.min(7, cardInfo(no)?.cost ?? 0)]++;
    return bins;
  }, [list, cards]); // eslint-disable-line react-hooks/exhaustive-deps
  const peak = Math.max(1, ...curve);
  return (
    <div className="dp__curve" aria-label="费用曲线">
      {curve.map((n, cost) => (
        <div key={cost} className="dp__bar" title={`${cost === 7 ? "7+" : cost} 费：${n} 张`}>
          <span style={{ height: `${(n / peak) * 100}%` }}>{n > 0 && <b>{n}</b>}</span>
          <small>{cost === 7 ? "7+" : cost}</small>
        </div>
      ))}
    </div>
  );
}

/**
 * Every card of a deck, as cards: legend, champion and battlefields in one band, the cost curve, then the main
 * deck by type and the runes, each card once with its number of copies. In a game, `left` gives how many copies
 * of each main-deck card are still in the deck; a card with none left fades.
 */
export function DeckPreview({ deck, left, className }: { deck: PreviewDeck; left?: Map<string, number>; className?: string }) {
  const cards = useCards(); // names, costs and images arrive after the first render
  const { bind, preview } = useCardPeek();
  const rows = useMemo(() => countRows(deck.mainDeck), [deck.mainDeck, cards]); // eslint-disable-line react-hooks/exhaustive-deps
  const runes = useMemo(() => countRows(deck.runeDeck, true), [deck.runeDeck, cards]); // eslint-disable-line react-hooks/exhaustive-deps
  const side = useMemo(() => countRows(deck.sideboard ?? []), [deck.sideboard]);
  const sections: [string, Row[]][] = [
    ...SECTIONS.map(([title, test]): [string, Row[]] => [title, rows.filter((r) => test(cardInfo(r.no)?.category ?? ""))]),
    ["其他", rows.filter((r) => !SECTIONS.some(([, test]) => test(cardInfo(r.no)?.category ?? "")))],
    ["符文", runes],
    ["备牌", side],
  ];
  const band = [deck.legendCardNo, ...(deck.additionalLegendCardNos ?? []), deck.championCardNo].filter(Boolean);

  const face = (no: string, key: string) => {
    const info = cardInfo(no);
    const landscape = info?.category === "战场";
    return (
      <figure key={key} className={`dp__card${landscape ? " dp__card--field" : ""}`} tabIndex={0} aria-label={cardName(no)} {...bind(no)}>
        {info?.image ? <Art src={info.image} lazy fallback={<span className="dp__fallback">{cardName(no)}</span>} /> : <span className="dp__fallback">{cardName(no)}</span>}
      </figure>
    );
  };

  const tile = ({ no, n }: Row, inDeck: boolean) => {
    const rest = inDeck && left ? (left.get(no) ?? n) : undefined;
    const badge = n < 2 ? null : rest !== undefined ? `${rest}/${n}` : `×${n}`;
    return (
      <figure
        key={no}
        className={`dp__card${rest === 0 ? " is-out" : ""}`}
        tabIndex={0}
        aria-label={`${cardName(no)} ${rest !== undefined ? `剩 ${rest}/${n}` : `${n} 张`}`}
        {...bind(no)}
      >
        {cardInfo(no)?.image ? <Art src={cardInfo(no)!.image!} lazy fallback={<span className="dp__fallback">{cardName(no)}</span>} /> : <span className="dp__fallback">{cardName(no)}</span>}
        {badge && <b className="dp__n">{badge}</b>}
      </figure>
    );
  };

  return (
    <aside className={`dp${className ? ` ${className}` : ""}`} aria-label={deck.name ? `卡组预览：${deck.name}` : "卡组预览"}>
      {(deck.name || deck.description) && (
        <header className="dp__head">
          {deck.name && <h3 className="dp__title">{deck.name}</h3>}
          {deck.description && <p className="dp__desc">{deck.description}</p>}
        </header>
      )}
      {(band.length > 0 || deck.battlefields.length > 0) && (
        <div className="dp__band">
          {band.map((no, i) => face(no, `band-${i}`))}
          {deck.battlefields.map((no, i) => face(no, `field-${i}`))}
        </div>
      )}
      {deck.mainDeck.length > 0 && <CostCurve cards={deck.mainDeck} />}
      {sections.map(
        ([title, items]) =>
          items.length > 0 && (
            <section className="dp__group" key={title}>
              <h4>
                {title} <span className="muted">{items.reduce((a, r) => a + r.n, 0)}</span>
              </h4>
              <div className="dp__grid">{items.map((r) => tile(r, title !== "符文" && title !== "备牌"))}</div>
            </section>
          ),
      )}
      {preview}
    </aside>
  );
}
