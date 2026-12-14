import { useEffect, useMemo, useState } from "react";
import { cardInfo, loadCards, useCards, useCatalogStatus } from "../game/cards";
import { catalogCards, searchCards } from "../game/cardSearch";
import type { CardInfo } from "../game/types";
import { PeekImage } from "./Card";
import { DomainFilter, fitsDomains } from "./DomainFilter";
import { CardText } from "./table/CardSearch";
import { Art } from "./Art";

/*
 * The card gallery opened from the lobby: every card in the public catalog once, narrowed by words, type and
 * domain, with the chosen card large beside the grid together with its text and keyword reminders.
 */

const KINDS: [string, (c: CardInfo) => boolean][] = [
  ["全部", () => true],
  ["传奇", (c) => c.category === "传奇"],
  ["单位", (c) => c.category.includes("单位")],
  ["法术", (c) => c.category.includes("法术")],
  ["装备", (c) => c.category.includes("装备")],
  ["战场", (c) => c.category === "战场"],
  ["符文", (c) => c.category === "符文"],
];

// The grid grows a page at a time, so the first paint does not ask for a thousand images.
const PAGE = 96;

export function Gallery({ onClose }: { onClose: () => void }) {
  const cards = useCards();
  const catalog = useCatalogStatus();
  const [query, setQuery] = useState("");
  const [kind, setKind] = useState(0);
  const [domains, setDomains] = useState<string[]>([]);
  const [shown, setShown] = useState(PAGE);
  const [open, setOpen] = useState<string | null>(null);

  const list = useMemo(() => {
    const base = query.trim() ? searchCards(cards, query, Number.MAX_SAFE_INTEGER).hits : catalogCards(cards);
    // A domain shows the cards of that colour, multicoloured ones included.
    return base.filter((no) => {
      const c = cards[no];
      return c && KINDS[kind][1](c) && fitsDomains(c, domains, true);
    });
  }, [cards, query, kind, domains]);

  useEffect(() => {
    setShown(PAGE);
    setOpen(null);
  }, [query, kind, domains]);

  useEffect(() => {
    const onKey = (e: KeyboardEvent) => e.key === "Escape" && onClose();
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [onClose]);

  const current = open ?? list[0] ?? null;
  const info = cardInfo(current);
  const facts = info ? [info.sub, info.category, info.cost != null ? `${info.cost} 费` : null, info.power != null ? `${info.power} 战力` : null].filter(Boolean) : [];

  return (
    <main className="gallery">
      <header className="gallery__bar">
        <h1 className="gallery__title">卡牌图鉴</h1>
        <input
          className="input gallery__search"
          autoFocus
          value={query}
          onChange={(e) => setQuery(e.target.value)}
          placeholder="卡名、卡牌文本、类型或领域"
          aria-label="搜索卡牌"
        />
        <button className="btn btn--ghost" onClick={onClose}>
          返回大厅
        </button>
      </header>
      <div className="gallery__filters">
        <div className="gallery__kinds" role="radiogroup" aria-label="类型">
          {KINDS.map(([label], i) => (
            <button key={label} role="radio" aria-checked={kind === i} className={`chip${kind === i ? " chip--on" : ""}`} onClick={() => setKind(i)}>
              {label}
            </button>
          ))}
        </div>
        <DomainFilter value={domains} onChange={setDomains} />
        {catalog === "ready" && <span className="muted small gallery__count">{list.length} 张</span>}
      </div>
      <div className="gallery__body">
        <div>
          {list.length ? (
            <ul className="gallery__grid">
              {list.slice(0, shown).map((no) => {
                const c = cards[no];
                return (
                  <li key={no}>
                    <button className={`gallery__card${no === current ? " is-on" : ""}`} title={c.name} onClick={() => setOpen(no)}>
                      {c.image ? <Art src={c.image} alt={c.name} lazy fallback={<span>{c.name}</span>} /> : <span>{c.name}</span>}
                    </button>
                  </li>
                );
              })}
            </ul>
          ) : catalog === "failed" ? (
            <p className="muted">
              卡牌目录没有读到。{" "}
              <button className="btn btn--ghost" onClick={loadCards}>
                重试
              </button>
            </p>
          ) : catalog === "loading" ? null : (
            <p className="muted">没有符合条件的卡牌。</p>
          )}
          {shown < list.length && (
            <button className="btn gallery__more" onClick={() => setShown((n) => n + PAGE)}>
              再显示 {Math.min(PAGE, list.length - shown)} 张
            </button>
          )}
        </div>
        {current && info && (
          <aside className="gallery__peek" aria-live="polite">
            {/* Keyed: a reused image would keep the last card's picture beside this card's text until it loads. */}
            <PeekImage key={current} cardNo={current} className="cardsearch__art" />
            <h2>{info.name}</h2>
            {facts.length > 0 && <p className="muted small">{facts.join("，")}</p>}
            <CardText cardNo={current} />
          </aside>
        )}
      </div>
    </main>
  );
}
