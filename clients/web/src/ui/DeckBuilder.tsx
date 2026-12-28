import { useEffect, useMemo, useRef, useState } from "react";
import { cardInfo, cardName, useCards } from "../game/cards";
import { PeekImage } from "./Card";
import { DomainFilter, fitsDomains, legendDomains } from "./DomainFilter";
import {
  checkDeck, copyLimit, deleteDeck, extraLegendAllowance, FIELDS, fitsLegend, fitsSection, isBanned,
  MAIN_CATEGORIES, MAIN_MIN, removeMisplaced, RUNES, saveDeck, versionKey, versionOf, withChampion, type CustomDeck,
} from "../game/decks";
import { CopyDeckButton } from "./DeckShelf";
import { SIDEBOARD_MAX } from "../game/opening";
import type { CardInfo } from "../game/types";
import { PowerTable } from "./PowerTable";
import { Art } from "./Art";

type Tab = "legend" | "champion" | "fields" | "runes" | "main" | "side";
const TABS: [Tab, string][] = [
  ["legend", "传奇"],
  ["champion", "英雄"],
  ["fields", "战场"],
  ["runes", "符文"],
  ["main", "主牌"],
  ["side", "备牌"],
];
const KINDS: [string, (c: CardInfo) => boolean][] = [
  ["全部", () => true],
  ["单位", (c) => c.category.includes("单位")],
  ["法术", (c) => c.category.includes("法术")],
  ["装备", (c) => c.category.includes("装备")],
];

/** One printing per card: alternate arts share a name and subtitle. */
function printings(cards: Record<string, CardInfo>, keep: (c: CardInfo) => boolean, key: (c: CardInfo) => string) {
  const best = new Map<string, string>();
  for (const [no, c] of Object.entries(cards)) {
    if (!c?.category || !keep(c)) continue;
    const k = key(c);
    const cur = best.get(k);
    if (!cur || (c.sort ?? 1e9) < (cards[cur].sort ?? 1e9)) best.set(k, no);
  }
  return [...best.values()].sort((a, b) => (cards[a].cost ?? 0) - (cards[b].cost ?? 0) || cards[a].name.localeCompare(cards[b].name, "zh"));
}

/**
 * Full-screen editor for a custom deck; every change is kept in this browser as it is made. `onClose` leaves the deck
 * saved as it is and the player's chosen deck as it was; `onUse` also makes this deck the one to play. While something is
 * still missing the button for that says what, in red; until then the counts are enough (P1-02).
 */
export function DeckBuilder({ initial, onClose, onUse }: { initial: CustomDeck; onClose: () => void; onUse: () => void }) {
  const cards = useCards();
  const [deck, setDeck] = useState(initial);
  const [tab, setTab] = useState<Tab>(initial.legendCardNo ? "main" : "legend");
  const [query, setQuery] = useState("");
  const [kind, setKind] = useState(0);
  const [domains, setDomains] = useState<string[]>([]);
  const [peek, setPeek] = useState<string | null>(null);
  const [deleting, setDeleting] = useState(false);
  const tabs = useRef<HTMLElement>(null);
  useEffect(() => {
    // Moving to the next step can select a tab outside the visible strip on a phone.
    const strip = tabs.current;
    if (strip && strip.scrollWidth > strip.clientWidth) {
      strip.querySelector('[aria-selected="true"]')?.scrollIntoView({ block: "nearest", inline: "nearest" });
    }
  }, [tab]);

  // A copied deck is kept as soon as it opens, so closing without edits still leaves it in the list.
  useEffect(() => {
    if (initial.legendCardNo) saveDeck(initial);
  }, [initial]);

  // A new legend drops the cards that no longer fit; the deck from before stays one press away until the next edit.
  const [dropped, setDropped] = useState<{ before: CustomDeck; count: number } | null>(null);
  const update = (next: CustomDeck) => {
    setDeck(next);
    saveDeck(next);
    setDropped(null);
  };
  const legend = cardInfo(deck.legendCardNo);
  const { misplaced, short, wrong } = useMemo(() => checkDeck(deck), [deck, cards]);
  const ready = !misplaced.length && !short.length && !wrong.length;
  // The player wanted to play it as it is: what is missing shows in red until nothing is.
  const [refused, setRefused] = useState(false);
  if (refused && ready) setRefused(false);
  const problems = refused ? [...short, ...wrong] : wrong;
  const shown = misplaced.length + problems.length;
  const box = useRef<HTMLUListElement>(null);
  useEffect(() => {
    // On a phone the list stands below the cards.
    if (refused) box.current?.scrollIntoView({ block: "nearest" });
  }, [refused]);

  const legends = useMemo(() => printings(cards, (c) => c.category === "传奇", (c) => `${c.name}|${c.hero}`), [cards]);
  const champions = useMemo(
    () => printings(cards, (c) => c.category === "英雄单位" && Boolean(legend) && c.hero === legend!.hero, versionKey),
    [cards, legend],
  );
  const fields = useMemo(() => printings(cards, (c) => c.category === "战场", (c) => c.name).filter((no) => fitsSection("战场", no) && fitsLegend(no, deck.legendCardNo)), [cards, deck.legendCardNo]);
  const runes = useMemo(() => printings(cards, (c) => c.category === "符文", (c) => c.name).filter((no) => fitsLegend(no, deck.legendCardNo)), [cards, deck.legendCardNo]);
  const pool = useMemo(
    () =>
      printings(cards, (c) => MAIN_CATEGORIES.has(c.category), versionKey).filter((no) => {
        const c = cards[no];
        if (!fitsSection("主牌", no, c)) return false;
        if (!fitsLegend(no, deck.legendCardNo)) return false;
        if (c.category.startsWith("专属") && c.hero !== legend?.hero) return false;
        if (!KINDS[kind][1](c)) return false;
        // A dot picked on the legend tab may be outside this legend's colours; only its own count here.
        if (!fitsDomains(c, domains.filter((d) => legendDomains(legend).includes(d)))) return false;
        const q = query.trim();
        return !q || c.name.includes(q) || (c.effect ?? "").includes(q) || (c.tag ?? "").includes(q);
      }),
    [cards, deck.legendCardNo, legend, kind, query, domains],
  );

  // Counts go by card name, as the copy limit does; the limit covers main deck and sideboard together.
  const side = useMemo(() => deck.sideboard ?? [], [deck.sideboard]);
  const byName = useMemo(() => {
    const m = new Map<string, number>();
    for (const no of [...deck.mainDeck, ...side]) m.set(cardName(no), (m.get(cardName(no)) ?? 0) + 1);
    return m;
  }, [deck.mainDeck, side, cards]); // eslint-disable-line react-hooks/exhaustive-deps
  const countIn = (list: string[], no: string) => list.filter((x) => cardName(x) === cardName(no)).length;
  const countVersion = (list: string[], no: string) => list.filter((x) => versionOf(x) === versionOf(no)).length;
  const full = (no: string) => (byName.get(cardName(no)) ?? 0) >= copyLimit(no);

  const addMain = (no: string) => {
    if (full(no) || !fitsSection("主牌", no)) return;
    update({ ...deck, mainDeck: [...deck.mainDeck, no] });
  };
  const addSide = (no: string) => {
    if (full(no) || side.length >= SIDEBOARD_MAX || !fitsSection("备牌", no)) return;
    update({ ...deck, sideboard: [...side, no] });
  };
  const removeFrom = (field: "mainDeck" | "runeDeck" | "sideboard", no: string) => {
    const list = [...(deck[field] ?? [])];
    // Remove the last copy of this card (runes: of this name), but never the champion's required copy.
    const same = field === "runeDeck" ? (x: string) => cardName(x) === cardName(no) : (x: string) => versionOf(x) === versionOf(no);
    for (let i = list.length - 1; i >= 0; i--) {
      if (!same(list[i])) continue;
      if (field === "mainDeck" && list[i] === deck.championCardNo && list.filter((x) => x === deck.championCardNo).length === 1) continue;
      list.splice(i, 1);
      break;
    }
    update({ ...deck, [field]: list });
  };
  const chooseLegend = (no: string) => {
    const same = cardInfo(no)?.hero === legend?.hero;
    const old = same ? -1 : deck.mainDeck.indexOf(deck.championCardNo);
    // A different legend brings different colours: keep only what still fits.
    const keep = (x: string) => fitsLegend(x, no);
    const next = {
      ...deck,
      legendCardNo: no,
      championCardNo: same ? deck.championCardNo : "",
      mainDeck: deck.mainDeck.filter((x, i) => keep(x) && i !== old),
      sideboard: side.filter(keep),
      runeDeck: deck.runeDeck.filter(keep),
      battlefields: deck.battlefields.filter(keep),
    };
    update(next);
    const size = (d: CustomDeck) => d.mainDeck.length + (d.sideboard?.length ?? 0) + d.runeDeck.length + d.battlefields.length;
    const count = size(deck) - size(next);
    if (count > 0) setDropped({ before: deck, count });
    setTab(same ? "main" : "champion");
  };
  const chooseChampion = (no: string) => {
    const next = withChampion(deck, no);
    if (next !== deck) update(next);
    setTab(deck.battlefields.length < FIELDS ? "fields" : "main");
  };
  const extraLegends = deck.additionalLegendCardNos ?? [];
  const extraAllowance = extraLegendAllowance(deck);
  const toggleExtraLegend = (no: string) => {
    const has = extraLegends.includes(no);
    if (!has && (extraLegends.length >= extraAllowance || extraLegends.some((x) => cardName(x) === cardName(no)))) return;
    update({ ...deck, additionalLegendCardNos: has ? extraLegends.filter((x) => x !== no) : [...extraLegends, no] });
  };
  // The grid shows one printing per battlefield name; the deck may hold another (a preconstructed or imported list
  // can carry OGN·278/298 where the grid shows 278a), so a tile stands for whichever printing of its name is in.
  const fieldIn = (no: string) => deck.battlefields.find((x) => x === no || cardName(x) === cardName(no));
  const toggleField = (no: string) => {
    const has = fieldIn(no);
    if (!has && deck.battlefields.length >= FIELDS) return;
    update({ ...deck, battlefields: has ? deck.battlefields.filter((x) => x !== has) : [...deck.battlefields, no] });
  };

  const tile = (no: string, opts: { on?: boolean; count?: number; onClick: () => void; onMinus?: () => void; dim?: boolean }) => {
    const c = cardInfo(no);
    const banned = isBanned(no);
    return (
      <div key={no} className={`db__tile${opts.on ? " is-on" : ""}${opts.dim || banned ? " is-dim" : ""}`} onMouseEnter={() => setPeek(no)} onMouseLeave={() => setPeek(null)}>
        <button className="db__art" onClick={banned && !opts.on ? undefined : opts.onClick} onContextMenu={(e) => (e.preventDefault(), opts.onMinus?.())} title={c?.name}>
          {c?.image ? <Art src={c.image} alt={c.name} lazy fallback={<span>{c.name}</span>} /> : <span>{c?.name ?? no}</span>}
          {opts.count ? <b className="db__count">×{opts.count}</b> : null}
          {banned && <em className="db__ban">禁卡</em>}
        </button>
        {opts.onMinus && opts.count ? (
          <button className="db__minus" onClick={opts.onMinus} aria-label={`移除一张 ${c?.name}`}>
            −
          </button>
        ) : null}
      </div>
    );
  };

  const counts = {
    legend: legend ? 1 : 0,
    champion: deck.championCardNo ? 1 : 0,
    fields: deck.battlefields.length,
    runes: deck.runeDeck.length,
    main: deck.mainDeck.length,
    side: side.length,
  };
  // The sideboard is optional, so its tab shows how full it is but never turns green.
  const need: Record<Tab, number> = { legend: 1, champion: 1, fields: FIELDS, runes: RUNES, main: MAIN_MIN, side: SIDEBOARD_MAX };
  const done = (id: Tab) => (id === "side" ? false : id === "runes" || id === "fields" ? counts[id] === need[id] : counts[id] >= need[id]);

  return (
    <main className="db">
      <header className="db__head">
        <button className="btn btn--ghost" onClick={onClose}>
          返回
        </button>
        <input className="input db__name" value={deck.name} maxLength={30} onChange={(e) => update({ ...deck, name: e.target.value })} aria-label="卡组名称" />
        {dropped ? (
          <span className="db__status db__status--note" role="status">
            移除了 {dropped.count} 张不符合新传奇的牌
            <button className="btn btn--ghost btn--small" onClick={() => update(dropped.before)}>
              撤销
            </button>
          </span>
        ) : (
          <span className="db__status" role="status">
            {shown ? `还有 ${shown} 处未完成` : ""}
          </span>
        )}
        <button className="btn btn--primary" onClick={() => (ready ? onUse() : setRefused(true))}>
          用这套出战
        </button>
        <CopyDeckButton deck={deck} />
        <button
          className={`btn btn--ghost db__delete${deleting ? " is-armed" : ""}`}
          onBlur={() => setDeleting(false)}
          onClick={() => {
            // Deleting asks twice: the first press only arms the button.
            if (!deleting) return setDeleting(true);
            deleteDeck(deck.id);
            onClose();
          }}
        >
          {deleting ? "再按一次删除" : "删除"}
        </button>
      </header>

      <div className="db__body">
        <section className="db__pick">
          <nav ref={tabs} className="db__tabs" role="tablist">
            {TABS.map(([id, label]) => (
              <button
                key={id}
                role="tab"
                aria-selected={tab === id}
                className={`db__tab${tab === id ? " is-on" : ""}`}
                disabled={id !== "legend" && !legend}
                onClick={() => setTab(id)}
              >
                {label}
                <small className={done(id) ? "is-ok" : refused && id !== "side" ? "is-short" : ""}>
                  {counts[id]}/{need[id]}
                </small>
              </button>
            ))}
          </nav>

          {tab === "legend" && (
            <>
              <div className="db__filters">
                <DomainFilter value={domains} onChange={setDomains} />
              </div>
              <div className="db__grid db__grid--wide">
                {legends.filter((no) => fitsDomains(cards[no], domains, true)).map((no) => tile(no, { on: no === deck.legendCardNo, onClick: () => chooseLegend(no) }))}
              </div>
            </>
          )}
          {tab === "legend" && (extraAllowance > 0 || extraLegends.length > 0) && (
            <>
              <p className="muted small">
                额外登记的传奇（最多 {extraAllowance} 名，名称各不相同，可不选）：已选 {extraLegends.length} 名。点击切换。
              </p>
              <div className="db__grid db__grid--wide">
                {legends
                  .filter((no) => cardName(no) !== cardName(deck.legendCardNo))
                  .map((no) =>
                    tile(no, {
                      on: extraLegends.includes(no),
                      dim: !extraLegends.includes(no) && (extraLegends.length >= extraAllowance || extraLegends.some((x) => cardName(x) === cardName(no))),
                      onClick: () => toggleExtraLegend(no),
                    }),
                  )}
              </div>
            </>
          )}
          {tab === "champion" && (
            <div className="db__grid db__grid--wide">
              {champions.length ? champions.map((no) => tile(no, { on: versionOf(no) === versionOf(deck.championCardNo), onClick: () => chooseChampion(no) })) : <p className="muted">先选择传奇。</p>}
            </div>
          )}
          {tab === "fields" && (
            <>
              <div className="db__grid db__grid--wide">
                {fields.map((no) => tile(no, { on: Boolean(fieldIn(no)), dim: !fieldIn(no) && deck.battlefields.length >= FIELDS, onClick: () => toggleField(no) }))}
              </div>
            </>
          )}
          {tab === "runes" && (
            <>
              <div className="db__grid">
                {runes.map((no) =>
                  tile(no, {
                    count: countIn(deck.runeDeck, no),
                    dim: deck.runeDeck.length >= RUNES,
                    onClick: () => deck.runeDeck.length < RUNES && update({ ...deck, runeDeck: [...deck.runeDeck, no] }),
                    onMinus: () => removeFrom("runeDeck", no),
                  }),
                )}
              </div>
            </>
          )}
          {(tab === "main" || tab === "side") && (
            <>
              <div className="db__filters">
                <input className="input" placeholder="搜索卡名、效果或标签" value={query} onChange={(e) => setQuery(e.target.value)} />
                <DomainFilter value={domains} onChange={setDomains} domains={legendDomains(legend)} />
                {KINDS.map(([label], i) => (
                  <button key={label} className={`chip${kind === i ? " chip--on" : ""}`} onClick={() => setKind(i)}>
                    {label}
                  </button>
                ))}
                <span className="muted small">
                  {tab === "main" ? "点击添加，右键或点「−」移除；同名最多 3 张，备牌也算在内。" : `只在三局两胜和城市赛房间登记，最多 ${SIDEBOARD_MAX} 张，可以和主牌堆一换一。`}
                </span>
              </div>
              <div className="db__grid">
                {pool.map((no) =>
                  tab === "main"
                    ? tile(no, { count: countVersion(deck.mainDeck, no), dim: full(no), onClick: () => addMain(no), onMinus: () => removeFrom("mainDeck", no) })
                    : tile(no, { count: countVersion(side, no), dim: full(no) || side.length >= SIDEBOARD_MAX, onClick: () => addSide(no), onMinus: () => removeFrom("sideboard", no) }),
                )}
              </div>
            </>
          )}
        </section>

        <aside className="db__side">
          {shown > 0 && (
            <ul ref={box} className="db__problems">
              {misplaced.map((issue) => (
                <li key={issue.field + issue.no}>
                  {issue.message}
                  <button className="btn btn--small" onClick={() => update(removeMisplaced(deck, issue))}>移除一张</button>
                </li>
              ))}
              {problems.map((p) => (
                <li key={p}>{p}</li>
              ))}
            </ul>
          )}
          <DeckList
            deck={deck}
            onPeek={setPeek}
            main={{ onAdd: addMain, onRemove: (no) => removeFrom("mainDeck", no) }}
            side={{ onAdd: addSide, onRemove: (no) => removeFrom("sideboard", no) }}
          />
        </aside>
      </div>
      {peek && <PeekImage cardNo={peek} className="db__peek" follow="pointed" />}
    </main>
  );
}

type Steps = { onAdd: (no: string) => void; onRemove: (no: string) => void };

/** One row per card (name and subtitle), cheapest first. */
function rowsOf(list: string[]) {
  const m = new Map<string, { no: string; n: number }>();
  for (const no of list) {
    const key = versionOf(no);
    const cur = m.get(key);
    m.set(key, { no: cur?.no ?? no, n: (cur?.n ?? 0) + 1 });
  }
  return [...m.values()].sort((a, b) => (cardInfo(a.no)?.cost ?? 0) - (cardInfo(b.no)?.cost ?? 0));
}

function DeckList({ deck, onPeek, main, side }: { deck: CustomDeck; onPeek: (no: string | null) => void; main: Steps; side: Steps }) {
  const mainRows = useMemo(() => rowsOf(deck.mainDeck), [deck.mainDeck]);
  // Two versions of one name in a list read apart by their subtitles.
  const shared = (rows: { no: string }[]) => new Set(rows.map((r) => cardName(r.no)).filter((name, i, all) => all.indexOf(name) !== i));
  const sideRows = useMemo(() => rowsOf(deck.sideboard ?? []), [deck.sideboard]);
  const group = (title: string, total: number, rows: { no: string; n: number }[], steps: Steps, twice = shared(rows)) => (
    <>
      <h4>
        {title} <span className="muted">{total}</span>
      </h4>
      <ul>
        {rows.map(({ no, n }) => (
          <li key={no} onMouseEnter={() => onPeek(no)} onMouseLeave={() => onPeek(null)}>
            <span className="dp__cost">{cardInfo(no)?.cost ?? "–"}</span>
            <span className="dp__name">
              {cardName(no)}
              {twice.has(cardName(no)) && cardInfo(no)?.sub && <span className="muted"> · {cardInfo(no)!.sub}</span>}
              {steps === main && versionOf(no) === versionOf(deck.championCardNo) && <em className="muted"> 英雄</em>}
            </span>
            <button className="db__step" onClick={() => steps.onRemove(no)} aria-label="减少">
              −
            </button>
            <span className="dp__count">{n}</span>
            <button className="db__step" onClick={() => steps.onAdd(no)} aria-label="增加">
              +
            </button>
          </li>
        ))}
      </ul>
    </>
  );
  return (
    <div className="db__list">
      <p className="small">
        <span className="muted">传奇</span> {cardName(deck.legendCardNo) || "—"}{deck.additionalLegendCardNos?.length ? ` ＋ ${deck.additionalLegendCardNos.map((no) => cardName(no)).join("、")}` : ""} · <span className="muted">英雄</span> {deck.championCardNo ? cardName(deck.championCardNo) : "—"}
      </p>
      <p className="small">
        <span className="muted">战场</span> {deck.battlefields.map((no) => cardName(no)).join("、") || "—"}
      </p>
      <PowerTable deck={deck} onPeek={onPeek} />
      {group("主牌", deck.mainDeck.length, mainRows, main)}
      {sideRows.length > 0 && group("备牌", sideRows.reduce((a, r) => a + r.n, 0), sideRows, side)}
    </div>
  );
}
