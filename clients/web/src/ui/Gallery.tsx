import { useEffect, useMemo, useState } from "react";
import { cardInfo, loadCards, useCards, useCatalogStatus } from "../game/cards";
import { cardPrintings, catalogCards, searchCards } from "../game/cardSearch";
import { loadPreviewSets, type PreviewSet } from "../game/previewCards";
import type { CardInfo } from "../game/types";
import { PeekImage } from "./Card";
import { DomainFilter, fitsDomains } from "./DomainFilter";
import { CardText } from "./table/CardSearch";
import { Art } from "./Art";

/*
 * The card gallery opened from the lobby: every card in the public catalog once, narrowed by words, set, type and
 * domain, with the chosen card large beside the grid together with its text and keyword reminders. A set Riot has
 * only previewed gets its own chip after the released ones; its cards show nowhere else.
 */

/** The sets in release order, by the prefix of the card number (OGN·001/298, UNL-001/219). */
const MAIN_SETS: [string, string][] = [
  ["OGN", "起源"],
  ["SFD", "铸魂淬炼"],
  ["UNL", "破限"],
  ["VEN", "化神争锋"],
  ["RAD", "辉耀群星"],
];
const setOf = (no: string) => /^[A-Za-z0-9]+/.exec(no)?.[0] ?? "";
// 其他 holds the rest: the trial decks (OGS), gift boxes and event cards.
type SetChip = { label: string; fits: (no: string) => boolean; order?: string; preview?: PreviewSet };
const SETS: SetChip[] = [
  { label: "全部", fits: () => true },
  ...MAIN_SETS.map(([prefix, name], i): SetChip => ({ label: name, fits: (no) => setOf(no) === prefix, order: `第 ${i + 1} 弹` })),
  { label: "其他", fits: (no) => !MAIN_SETS.some(([prefix]) => setOf(no) === prefix) },
];
const NUMERAL = ["", "一", "二", "三", "四", "五", "六", "七", "八", "九", "十"];
const previewChip = (set: PreviewSet): SetChip => ({ label: `第${NUMERAL[set.number] ?? set.number}弹（预览）`, fits: () => true, preview: set });

/** A preview card matches words in its (English) name, type or text. */
const previewHit = (c: CardInfo, words: string) => !words || [c.name, c.sub, c.category, c.effect].some((t) => t?.toLowerCase().includes(words));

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

/** `preview` opens on that preview set's chip once the preview sets have loaded (the lobby's link to them). */
export function Gallery({ onClose, preview }: { onClose: () => void; preview?: string }) {
  const cards = useCards();
  const catalog = useCatalogStatus();
  const [query, setQuery] = useState("");
  const [set, setSet] = useState(0);
  const [kind, setKind] = useState(0);
  const [domains, setDomains] = useState<string[]>([]);
  const [shown, setShown] = useState(PAGE);
  const [open, setOpen] = useState<string | null>(null);
  const [previews, setPreviews] = useState<PreviewSet[]>([]);
  useEffect(() => {
    let live = true;
    void loadPreviewSets().then((sets) => {
      if (!live) return;
      setPreviews(sets);
      // Preview chips follow the released sets, which end with 其他.
      const at = sets.findIndex((s) => s.code === preview);
      if (at >= 0) setSet(SETS.length - 1 + at);
    });
    return () => {
      live = false;
    };
  }, [preview]);
  // Preview sets sit after the released ones, before 其他.
  const chips = useMemo(() => [...SETS.slice(0, -1), ...previews.map(previewChip), SETS[SETS.length - 1]], [previews]);
  const chip = chips[set] ?? chips[0];
  // The cards the grid and the peek read: the catalog, or the chosen preview set's own cards.
  const pool = chip.preview?.cards ?? cards;

  const printings = useMemo(() => cardPrintings(cards), [cards]);
  const list = useMemo(() => {
    if (chip.preview) {
      const words = query.trim().toLowerCase();
      const own = chip.preview.cards;
      return Object.keys(own)
        .filter((no) => KINDS[kind][1](own[no]) && fitsDomains(own[no], domains, true) && previewHit(own[no], words))
        .sort((a, b) => (own[a].sort ?? 0) - (own[b].sort ?? 0));
    }
    const searched = query.trim() !== "";
    const base = searched ? searchCards(cards, query, Number.MAX_SAFE_INTEGER).hits : catalogCards(cards);
    const sort = (no: string) => cards[no]?.sort ?? 1e9;
    // A domain shows the cards of that colour, multicoloured ones included.
    const fits = base.filter((no) => {
      const c = cards[no];
      return c && KINDS[kind][1](c) && fitsDomains(c, domains, true);
    });
    if (!set) return fits;
    // A card printed again in the chosen set shows that printing, in the set's own order unless searched.
    const inSet = fits.flatMap((no) => {
      const own = (printings.get(no) ?? [no]).filter(chip.fits);
      return own.length ? [own.reduce((a, b) => (sort(b) < sort(a) ? b : a))] : [];
    });
    return searched ? inSet : inSet.sort((a, b) => sort(a) - sort(b));
  }, [cards, printings, query, set, chip, kind, domains]);

  useEffect(() => {
    setShown(PAGE);
    setOpen(null);
  }, [query, set, kind, domains]);

  useEffect(() => {
    const onKey = (e: KeyboardEvent) => e.key === "Escape" && onClose();
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [onClose]);

  const current = open ?? list[0] ?? null;
  const info = chip.preview ? (current ? pool[current] : undefined) : cardInfo(current);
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
        <div className="gallery__kinds" role="radiogroup" aria-label="系列">
          {chips.map(({ label, order }, i) => (
            <button key={label} role="radio" aria-checked={set === i} title={order} className={`chip${set === i ? " chip--on" : ""}`} onClick={() => setSet(i)}>
              {label}
            </button>
          ))}
        </div>
        <div className="gallery__kinds" role="radiogroup" aria-label="类型">
          {KINDS.map(([label], i) => (
            <button key={label} role="radio" aria-checked={kind === i} className={`chip${kind === i ? " chip--on" : ""}`} onClick={() => setKind(i)}>
              {label}
            </button>
          ))}
        </div>
        <DomainFilter value={domains} onChange={setDomains} />
        {(catalog === "ready" || chip.preview) && <span className="muted small gallery__count">{list.length} 张</span>}
      </div>
      <div className="gallery__body">
        <div>
          {list.length ? (
            <ul className="gallery__grid">
              {list.slice(0, shown).map((no) => {
                const c = pool[no];
                return (
                  <li key={no}>
                    <button className={`gallery__card${no === current ? " is-on" : ""}`} title={c.name} onClick={() => setOpen(no)}>
                      {c.image ? <Art src={c.image} alt={c.name} lazy fallback={<span>{c.name}</span>} /> : <span>{c.name}</span>}
                    </button>
                  </li>
                );
              })}
            </ul>
          ) : catalog === "failed" && !chip.preview ? (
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
            <PeekImage key={current} cardNo={current} info={info} className="cardsearch__art" />
            <h2>
              {info.name}
              {chip.preview && (
                <span className="gallery__preview" title="美服公布的预览卡，还不能组卡和对战">
                  预览
                </span>
              )}
            </h2>
            {facts.length > 0 && <p className="muted small">{facts.join("，")}</p>}
            <CardText cardNo={current} info={info} />
          </aside>
        )}
      </div>
    </main>
  );
}
