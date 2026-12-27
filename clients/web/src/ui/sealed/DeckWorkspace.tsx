import { useEffect, useMemo, useRef, useState, type FocusEvent, type MouseEvent, type ReactNode } from "react";
import { createPortal } from "react-dom";
import { smallArt } from "../../game/art";
import { cardInfo, cardName, COLOR_HEX, isNeutralColor, useCards } from "../../game/cards";
import { RUNES } from "../../game/decks";
import { SEALED_MAIN_MIN, type SealedDeck } from "../../game/sealed";
import { CostCurve } from "../DeckPreview";
import { PowerTable } from "../PowerTable";
import { cardKey, DOMAIN_NAME, DOMAINS, deckRows, type DeckRow, type PoolKind, type WorkspaceView } from "./model";

type Peek = { onMouseEnter: (e: MouseEvent<HTMLElement>) => void; onMouseLeave: () => void; onFocus: (e: FocusEvent<HTMLElement>) => void; onBlur: () => void };

/** What the workspace may do to the deck; the builder owns the rules and the undo history. */
export type DeckOps = {
  editable: boolean;
  fieldsEditable: boolean;
  /** How many legends of the pool the deck may name besides its own. */
  extraAllowance: number;
  removeLegend: () => void;
  removeExtraLegend: (no: string) => void;
  removeChampion: () => void;
  removeField: (index: number) => void;
  removeMain: (printings: string[]) => void;
  addMain: (key: string) => void;
  canAddMain: (key: string) => boolean;
  removeRune: (printings: string[]) => void;
  /** Takes out every card of a trait. */
  removeTrait: (trait: string) => void;
  clear: () => void;
  showKind: (kind: PoolKind) => void;
  bind: (no: string) => Peek;
  peekRow: (no: string | null, el: HTMLElement | null) => void;
  clearPeek: () => void;
};

type History = { canUndo: boolean; canRedo: boolean; undo: () => void; redo: () => void };

const VIEWS: [WorkspaceView, string][] = [
  ["list", "列表"],
  ["cards", "卡图"],
  ["stats", "统计"],
];

const TYPES: [string, (category: string) => boolean][] = [
  ["单位", (c) => c.includes("单位")],
  ["法术", (c) => c.includes("法术")],
  ["装备", (c) => c.includes("装备")],
];

/**
 * The deck being built: how full each part is and its cost curve, always in view, then the deck itself as a list,
 * as cards or as numbers, and the submit controls. A narrow screen stacks the deck under the pool, so while the
 * pool is in view the counts sit in a bar at the bottom that opens to the curve, the traits and the undo buttons.
 */
export function DeckWorkspace({
  deck,
  fields,
  view,
  onView,
  traits,
  traitLimit,
  history,
  ops,
  children,
}: {
  deck: SealedDeck;
  fields: number;
  view: WorkspaceView;
  onView: (v: WorkspaceView) => void;
  traits: string[];
  /** How many traits this pool's decks may use: three, or more for a draft that cannot fill a deck in three. */
  traitLimit: number;
  history: History;
  ops: DeckOps;
  children: ReactNode;
}) {
  const cards = useCards();
  const main = useMemo(() => deckRows(deck.mainDeck, cardKey), [deck.mainDeck, cards]); // eslint-disable-line react-hooks/exhaustive-deps
  const runes = useMemo(() => deckRows(deck.runeDeck, cardName), [deck.runeDeck, cards]); // eslint-disable-line react-hooks/exhaustive-deps
  const champion = deck.championCardNo;
  const extraLegends = deck.additionalLegendCardNos ?? [];

  const slots: [PoolKind, string, string, "ok" | "short" | ""][] = [
    ["legend", "传奇", `${deck.legendCardNo ? 1 : 0}/1`, deck.legendCardNo ? "ok" : ""],
    ["champion", "英雄", `${champion ? 1 : 0}/1`, champion ? "ok" : ""],
    ["main", "主牌", `${deck.mainDeck.length}/${SEALED_MAIN_MIN}+`, deck.mainDeck.length >= SEALED_MAIN_MIN ? "ok" : "short"],
    ["field", "战场", `${deck.battlefields.length}/${fields}`, deck.battlefields.length === fields ? "ok" : "short"],
    ["rune", "符文", `${deck.runeDeck.length}/${RUNES}`, deck.runeDeck.length === RUNES ? "ok" : "short"],
  ];
  // Without a legend or a champion each game starts with one more card drawn on the first turn.
  const optionalNote = "可不选 · 缺一个每局首回合多抽 1 张";

  // A click that takes out the last copy removes the element under the pointer, which never reports leaving.
  const removing = (n: number, act: () => void) => () => {
    if (n <= 1) ops.clearPeek();
    act();
  };
  const mainOff = !ops.editable;

  const face = (no: string, key: string, onClick: () => void, off: boolean, extra = "") => {
    const info = cardInfo(no);
    return (
      <button key={key} className={`sb__card sb__card--deck${extra}`} aria-disabled={off || undefined} aria-label={`移出 ${cardName(no)}`} onClick={off ? undefined : removing(1, onClick)} {...ops.bind(no)}>
        {info?.image ? <img src={smallArt(info.image)} alt="" loading="lazy" /> : <span className="sb__fallback">{cardName(no)}</span>}
      </button>
    );
  };
  const slot = (kind: PoolKind, key: string, extra = "") => (
    <button key={key} className={`sb__slot-empty${extra}`} aria-label={`选择${slots.find((s) => s[0] === kind)?.[1]}`} disabled={mainOff && kind !== "field"} onClick={() => ops.showKind(kind)} />
  );
  const tile = (r: DeckRow, onRemove: (nos: string[]) => void, extra = "") => (
    <button
      key={r.key}
      className={`sb__card sb__card--deck${extra}${r.nos.includes(champion) ? " is-chosen" : ""}`}
      aria-disabled={mainOff || undefined}
      aria-label={`移出一张 ${cardName(r.face)}，现有 ${r.n} 张`}
      onClick={mainOff ? undefined : removing(r.n, () => onRemove(r.nos))}
      {...ops.bind(r.face)}
    >
      {cardInfo(r.face)?.image ? <img src={smallArt(cardInfo(r.face)!.image!)} alt="" loading="lazy" /> : <span className="sb__fallback">{cardName(r.face)}</span>}
      {r.n > 1 && <b className="sb__n">×{r.n}</b>}
    </button>
  );

  const empty = !deck.legendCardNo && !extraLegends.length && !champion && !deck.mainDeck.length && !deck.battlefields.length && !deck.runeDeck.length;

  const listRow = (no: string, key: string, n: number, onRemove: () => void, off: boolean, lead: ReactNode, opts: { note?: string; plus?: () => void; chosen?: boolean } = {}) => (
    <li key={key} className={opts.chosen ? "is-chosen" : ""}>
      <button className="sb__row" aria-disabled={off || undefined} aria-label={`移出一张 ${cardName(no)}`} onClick={off ? undefined : removing(n, onRemove)} {...ops.bind(no)}>
        <span className="sb__lead">{lead}</span>
        <span className="sb__name">
          {cardName(no)}
          {opts.note && <em className="muted"> {opts.note}</em>}
        </span>
        {n > 1 && <span className="sb__count">×{n}</span>}
      </button>
      {opts.plus && (
        <button className="sb__plus" aria-label={`再加一张 ${cardName(no)}`} onClick={opts.plus}>
          +
        </button>
      )}
    </li>
  );
  const dots = (no: string) => (
    <span className="sb__dots">
      {(cardInfo(no)?.colors ?? []).filter((c) => !isNeutralColor(c)).map((c) => (
        <i key={c} style={{ background: COLOR_HEX[c] }} />
      ))}
    </span>
  );

  // The power table reports the card under the pointer by number only; peek beside the row it came from.
  const hovered = useRef<HTMLElement | null>(null);

  // The bottom bar stands in for the counts and the submit controls only while neither is on screen.
  const head = useRef<HTMLDivElement>(null);
  const foot = useRef<HTMLDivElement>(null);
  const [inView, setInView] = useState(true);
  const [dockOpen, setDockOpen] = useState(false);
  useEffect(() => {
    const seen = new Map<Element, boolean>();
    const watch = new IntersectionObserver((entries) => {
      for (const e of entries) seen.set(e.target, e.isIntersecting);
      setInView([...seen.values()].some(Boolean));
    });
    for (const el of [head.current, foot.current]) if (el) watch.observe(el);
    return () => watch.disconnect();
  }, []);

  const slotRow = (fromDock: boolean) => (
    <div className="sb__slots">
      {slots.map(([kind, label, count, state]) => (
        <button
          key={kind}
          className={`sb__slot${state ? ` is-${state}` : ""}`}
          title={kind === "legend" || kind === "champion" ? optionalNote : undefined}
          onClick={() => {
            ops.showKind(kind);
            // The pool's filters are at the top of the page; show the pool the count now filters.
            if (fromDock) window.scrollTo({ top: 0, behavior: "smooth" });
          }}
        >
          <span>{label}</span>
          <b>{count}</b>
        </button>
      ))}
    </div>
  );
  const traitRow = (
    <div className="sealed__traits" role="group" aria-label={`特性 ${traits.length} / ${traitLimit}`}>
      <span className="muted small">特性</span>
      {traits.map((t) => {
        const label = mainOff ? DOMAIN_NAME[t] : `移出所有含${DOMAIN_NAME[t]}的牌`;
        return (
          <button key={t} className="sealed__trait" title={label} aria-label={label} disabled={mainOff} onClick={() => ops.removeTrait(t)}>
            <i style={{ background: COLOR_HEX[t] }}>
              <svg viewBox="0 0 10 10" width="8" height="8" aria-hidden="true">
                <path d="m1.5 1.5 7 7m0-7-7 7" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" />
              </svg>
            </i>
          </button>
        );
      })}
      <b className={traits.length > traitLimit ? "is-over" : ""}>
        {traits.length}/{traitLimit}
      </b>
    </div>
  );

  const historyRow = (
    <div className="sb__history">
      <button aria-label="撤销" title="撤销 (⌘Z / Ctrl+Z)" disabled={!history.canUndo} onClick={history.undo}>
        <TurnIcon />
      </button>
      <button aria-label="重做" title="重做 (⇧⌘Z / Ctrl+Y)" disabled={!history.canRedo} onClick={history.redo}>
        <TurnIcon flip />
      </button>
      <button className="sb__clear" aria-label="清空卡组" title="清空卡组" disabled={mainOff || empty} onClick={ops.clear}>
        清空
      </button>
    </div>
  );

  return (
    <aside className="db__side sb__deck">
      <div className="sb__head" ref={head}>
        {slotRow(false)}
        <CostCurve cards={deck.mainDeck} />
      </div>
      <div className="sb__tools">
        {traitRow}
        <div className="sb__toolset">
          <div className="sb__views" role="tablist">
            {VIEWS.map(([id, label]) => (
              <button key={id} role="tab" aria-selected={view === id} className={view === id ? "is-on" : ""} onClick={() => (onView(id), ops.clearPeek())}>
                {label}
              </button>
            ))}
          </div>
          {historyRow}
        </div>
      </div>

      <div className="sb__view">
        {view === "cards" && (
          <div className="sb__cards">
            <div className="sb__band">
              {deck.legendCardNo ? face(deck.legendCardNo, "legend", ops.removeLegend, mainOff) : slot("legend", "legend")}
              {champion ? face(champion, "champion", ops.removeChampion, mainOff, " is-chosen") : slot("champion", "champion")}
              {/* Three battlefields take a row of their own; a best-of-three game's one sits beside the legend and champion. */}
              <div className={`sb__fields${fields === 1 ? " sb__fields--one" : ""}`}>
                {Array.from({ length: Math.max(fields, deck.battlefields.length) }, (_, i) =>
                  deck.battlefields[i]
                    ? face(deck.battlefields[i], `field-${i}`, () => ops.removeField(i), !ops.fieldsEditable, " sb__card--field")
                    : slot("field", `field-${i}`),
                )}
              </div>
            </div>
            {(extraLegends.length > 0 || (ops.extraAllowance > 0 && !mainOff)) && (
              <div className="sb__deckgrid">
                {extraLegends.map((no) => face(no, no, () => ops.removeExtraLegend(no), mainOff))}
                {extraLegends.length < ops.extraAllowance && !mainOff && (
                  <button className="sb__slot-empty" title="额外传奇" aria-label="选择额外传奇" onClick={() => ops.showKind("legend")} />
                )}
              </div>
            )}
            {main.length > 0 && <div className="sb__deckgrid">{main.map((r) => tile(r, ops.removeMain))}</div>}
            {runes.length > 0 && <div className="sb__deckgrid sb__deckgrid--runes">{runes.map((r) => tile(r, ops.removeRune))}</div>}
          </div>
        )}

        {view === "list" &&
          (empty ? (
            <p className="muted small">还没有选牌。</p>
          ) : (
            <div className="sb__list">
              {(deck.legendCardNo || extraLegends.length > 0 || champion || deck.battlefields.length > 0) && (
                <ul>
                  {deck.legendCardNo && listRow(deck.legendCardNo, "legend", 1, ops.removeLegend, mainOff, dots(deck.legendCardNo), { note: "传奇" })}
                  {extraLegends.map((no) => listRow(no, no, 1, () => ops.removeExtraLegend(no), mainOff, dots(no), { note: "额外传奇" }))}
                  {champion && listRow(champion, "champion", 1, ops.removeChampion, mainOff, cardInfo(champion)?.cost ?? "–", { note: "英雄", chosen: true })}
                  {deck.battlefields.map((no, i) => listRow(no, `field-${i}`, 1, () => ops.removeField(i), !ops.fieldsEditable, <i className="sb__glyph-field" />))}
                </ul>
              )}
              {main.length > 0 && (
                <ul>
                  {main.map((r) =>
                    listRow(r.face, r.key, r.n, () => ops.removeMain(r.nos), mainOff, cardInfo(r.face)?.cost ?? "–", {
                      chosen: r.nos.includes(champion),
                      plus: !mainOff && ops.canAddMain(r.key) ? () => ops.addMain(r.key) : undefined,
                    }),
                  )}
                </ul>
              )}
              {runes.length > 0 && <ul>{runes.map((r) => listRow(r.face, r.key, r.n, () => ops.removeRune(r.nos), mainOff, dots(r.face)))}</ul>}
            </div>
          ))}

        {view === "stats" && (
          <div className="sb__stats" onMouseOver={(e) => (hovered.current = (e.target as HTMLElement).closest("li, summary"))}>
            <Breakdown deck={deck} />
            <PowerTable deck={deck} onPeek={(no) => ops.peekRow(no, hovered.current)} />
          </div>
        )}
      </div>

      <div className="sb__foot" ref={foot}>
        {children}
      </div>
      {!inView &&
        createPortal(
          <div className={`sb__dock${dockOpen ? " is-open" : ""}`}>
            {dockOpen && (
              <div className="sb__dock-more">
                <CostCurve cards={deck.mainDeck} />
                <div className="sb__tools">
                  {traitRow}
                  {historyRow}
                </div>
              </div>
            )}
            <div className="sb__dock-row">
              {slotRow(true)}
              <button className="sb__dock-toggle" aria-expanded={dockOpen} aria-label={dockOpen ? "收起费用曲线" : "展开费用曲线"} onClick={() => setDockOpen(!dockOpen)}>
                <svg viewBox="0 0 20 20" width="16" height="16" aria-hidden="true" style={dockOpen ? { transform: "rotate(180deg)" } : undefined}>
                  <path d="m5 12.5 5-5 5 5" fill="none" stroke="currentColor" strokeWidth="1.8" strokeLinecap="round" strokeLinejoin="round" />
                </svg>
              </button>
            </div>
          </div>,
          document.body,
        )}
    </aside>
  );
}

/** Main-deck copies by type and by domain; a card of two domains counts in both. */
function Breakdown({ deck }: { deck: SealedDeck }) {
  const cards = useCards();
  const { types, domains } = useMemo(() => {
    const types = TYPES.map(([label]) => [label, 0] as [string, number]);
    const domains = new Map<string, number>();
    for (const no of deck.mainDeck) {
      const c = cardInfo(no);
      const t = TYPES.findIndex(([, test]) => test(c?.category ?? ""));
      if (t >= 0) types[t][1]++;
      for (const color of c?.colors ?? []) if (!isNeutralColor(color)) domains.set(color, (domains.get(color) ?? 0) + 1);
    }
    return { types, domains };
  }, [deck.mainDeck, cards]); // eslint-disable-line react-hooks/exhaustive-deps
  const peak = Math.max(1, ...domains.values());
  return (
    <>
      <p className="sb__types">
        {types.map(([label, n]) => (
          <span key={label}>
            {label} <b>{n}</b>
          </span>
        ))}
      </p>
      {domains.size > 0 && (
        <ul className="sb__domains">
          {DOMAINS.filter((d) => domains.has(d)).map((d) => (
            <li key={d} title={DOMAIN_NAME[d]}>
              <i style={{ background: COLOR_HEX[d] }} />
              <span className="sb__track">
                <span style={{ width: `${(domains.get(d)! / peak) * 100}%`, background: COLOR_HEX[d] }} />
              </span>
              <b>{domains.get(d)}</b>
            </li>
          ))}
        </ul>
      )}
    </>
  );
}

function TurnIcon({ flip }: { flip?: boolean }) {
  return (
    <svg viewBox="0 0 20 20" width="16" height="16" aria-hidden="true" style={flip ? { transform: "scaleX(-1)" } : undefined}>
      <path d="M7.5 4.5 3.5 8.5l4 4" fill="none" stroke="currentColor" strokeWidth="1.8" strokeLinecap="round" strokeLinejoin="round" />
      <path d="M4 8.5h7.5a5 5 0 0 1 0 10H9" fill="none" stroke="currentColor" strokeWidth="1.8" strokeLinecap="round" />
    </svg>
  );
}
