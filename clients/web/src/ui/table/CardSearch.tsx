import { useEffect, useMemo, useRef, useState } from "react";
import { createPortal } from "react-dom";
import { cardInfo, keywordReminder, tokenizeEffect, useCards } from "../../game/cards";
import { searchCards } from "../../game/cardSearch";
import { EffectText, PeekImage } from "../Card";
import { pressed, SHORTCUTS } from "./shortcuts";

/*
 * Look up any card mid-match: ⌘K / Ctrl+K or "/" opens the search over the public catalog. ↑↓ (or the pointer)
 * picks a result and shows it large beside the list; Enter or a click pins it in the rail and closes the search,
 * Esc closes it. Only the catalog is searched, never the match, so nothing hidden can show up here.
 */

/** Rendered results; more matches ask for another word instead of a longer list. */
const SHOWN = 60;

/** A card's full text, its CN erratum mark, and the reminder text of the keywords it uses. */
export function CardText({ cardNo }: { cardNo: string }) {
  const info = cardInfo(cardNo);
  if (!info?.effect) return null;
  const keywords = [...new Set(tokenizeEffect(info.effect).flatMap((t) => (t.kind === "keyword" ? [t.text] : [])))]
    .map((k) => ({ k, text: keywordReminder(k) }))
    .filter((g): g is { k: string; text: string } => Boolean(g.text) && !info.effect!.includes(`（${g.text}）`));
  return (
    <>
      <p className="cardtext">
        {info.errata && <b className="cardtext__errata">中国区勘误</b>}
        <EffectText text={info.effect} />
      </p>
      {keywords.length > 0 && (
        <dl className="cardtext__gloss">
          {keywords.map((g) => (
            <div key={g.k}>
              <dt>{g.k}</dt>
              <dd>
                <EffectText text={g.text} />
              </dd>
            </div>
          ))}
        </dl>
      )}
    </>
  );
}

function Thumb({ cardNo }: { cardNo: string }) {
  const info = cardInfo(cardNo);
  if (!info?.image) return <span className="cardsearch__thumb" />;
  return (
    <span className={`cardsearch__thumb${info.category === "战场" ? " cardsearch__thumb--landscape" : ""}`}>
      <img src={info.image} alt="" loading="lazy" decoding="async" draggable={false} />
    </span>
  );
}

export function CardSearch({ onPin, onClose }: { onPin: (cardNo: string) => void; onClose: () => void }) {
  const cards = useCards();
  const [query, setQuery] = useState("");
  const [active, setActive] = useState(0);
  const { hits, total } = useMemo(() => searchCards(cards, query, SHOWN), [cards, query]);
  const list = useRef<HTMLUListElement>(null);
  const live = useRef({ hits, active, onPin, onClose });
  live.current = { hits, active, onPin, onClose };

  // While open the keys belong to the search: letters go to its field, and none of them reach the table's hotkeys
  // (Esc would also cancel a half-built play, Space would pass).
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      e.stopPropagation();
      if (e.isComposing) return;
      const { hits, active, onPin, onClose } = live.current;
      if (pressed(e, SHORTCUTS.cancel) || ((e.metaKey || e.ctrlKey) && pressed(e, SHORTCUTS.search))) {
        e.preventDefault();
        onClose();
      } else if ((e.key === "ArrowDown" || e.key === "ArrowUp") && hits.length) {
        e.preventDefault();
        setActive((active + (e.key === "ArrowDown" ? 1 : hits.length - 1)) % hits.length);
      } else if (pressed(e, SHORTCUTS.confirm) && hits[active]) {
        e.preventDefault();
        onPin(hits[active]);
      }
    };
    window.addEventListener("keydown", onKey, true);
    return () => window.removeEventListener("keydown", onKey, true);
  }, []);

  useEffect(() => {
    list.current?.children[active]?.scrollIntoView({ block: "nearest" });
  }, [active, hits]);

  const shown = hits[active];
  const info = cardInfo(shown);
  return createPortal(
    <div className="cardsearch" onClick={onClose}>
      <div className={`cardsearch__box${hits.length ? " has-hits" : ""}`} role="dialog" aria-label={SHORTCUTS.search.does} onClick={(e) => e.stopPropagation()}>
        <div className="cardsearch__side">
          <input
            className="cardsearch__input"
            autoFocus
            value={query}
            placeholder="卡名、卡牌文本、类型或领域"
            aria-controls="cardsearch-results"
            onChange={(e) => {
              setQuery(e.target.value);
              setActive(0);
            }}
          />
          {query.trim() && !hits.length && <p className="cardsearch__none">没有匹配的卡牌</p>}
          {hits.length > 0 && (
            <ul className="cardsearch__list" id="cardsearch-results" role="listbox" ref={list}>
              {hits.map((no, i) => {
                const c = cardInfo(no)!;
                return (
                  <li
                    key={no}
                    role="option"
                    aria-selected={i === active}
                    className={`cardsearch__item${i === active ? " is-active" : ""}`}
                    // Moving, not entering: a list scrolled under a still pointer keeps the keyboard's choice.
                    onMouseMove={() => i !== active && setActive(i)}
                    onClick={() => onPin(no)}
                  >
                    <Thumb cardNo={no} />
                    <span className="cardsearch__name">
                      {c.name}
                      <small>{[c.sub, c.category].filter(Boolean).join(" · ")}</small>
                    </span>
                  </li>
                );
              })}
            </ul>
          )}
          {total > hits.length && <p className="cardsearch__more">还有 {total - hits.length} 张，多输入几个字缩小范围</p>}
        </div>
        {shown && info && (
          <div className="cardsearch__peek">
            {/* Keyed: a reused image would keep the last card's picture beside this card's text until it loads. */}
            <PeekImage key={shown} cardNo={shown} className="cardsearch__art" />
            <CardText cardNo={shown} />
          </div>
        )}
      </div>
    </div>,
    document.body,
  );
}

/**
 * The card pinned from the search, at the top of the rail until unpinned. Its image previews it large on hover through
 * the table's shared card-name hover (`data-card-no`).
 */
export function PinnedCard({ cardNo, onUnpin }: { cardNo: string; onUnpin: () => void }) {
  const info = cardInfo(cardNo);
  if (!info) return null;
  return (
    <section className="pinned" aria-label={info.name}>
      <span className={`pinned__art${info.category === "战场" ? " pinned__art--landscape" : ""}`} data-card-no={cardNo}>
        {info.image && <img src={info.image} alt={info.name} draggable={false} />}
      </span>
      <div className="pinned__body">
        <h3 className="pinned__name">
          {info.name}
          {info.sub && <small>{info.sub}</small>}
        </h3>
        <CardText cardNo={cardNo} />
      </div>
      <button className="pinned__close" onClick={onUnpin} aria-label="取消固定" title="取消固定">
        <svg viewBox="0 0 16 16" width="12" height="12" aria-hidden fill="none" stroke="currentColor" strokeWidth="1.6" strokeLinecap="round">
          <path d="M4 4l8 8M12 4l-8 8" />
        </svg>
      </button>
    </section>
  );
}
