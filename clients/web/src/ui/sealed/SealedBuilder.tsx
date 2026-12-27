import { useEffect, useMemo, useRef, useState, type FocusEvent, type MouseEvent } from "react";
import { createPortal } from "react-dom";
import { AnimatePresence, motion } from "motion/react";
import { client } from "../../net/client";
import { enabledCandidate } from "../../game/actions";
import { smallArt } from "../../game/art";
import { BLANK_BATTLEFIELD, cardInfo, cardName, COLOR_HEX, useCards } from "../../game/cards";
import { extraLegendAllowance, MAIN_CATEGORIES, RUNES } from "../../game/decks";
import {
  basicRunePrintings,
  breaksTraits,
  deckTraits,
  emptySealedDeck,
  evenRunes,
  fieldsNeeded,
  fieldUsesLeft,
  fitExtraLegends,
  poolCounts,
  sealedProblems,
  traitLimit,
  usedCounts,
  withoutTrait,
  type DeckLock,
  type SealedDeck,
} from "../../game/sealed";
import type { CardInfo, Prompt, SealedPool } from "../../game/types";
import { sameAsSubmitted } from "../../game/matchDeck";
import { HoverPreview } from "../Card";
import { DomainFilter, fitsDomains } from "../DomainFilter";
import { DeckWorkspace, type DeckOps } from "./DeckWorkspace";
import { byCost, byPrinting, CARD_TYPES, cardKey, DOMAIN_NAME, DOMAIN_ORDER, DOMAINS, domainOf, POOL_KINDS, type PoolKind, type WorkspaceView } from "./model";
import { useDeckHistory } from "./useDeckHistory";

type Action = "legend" | "champion" | "main" | "field" | "rune";

/** One tile of the pool: every printing of a card, with what a click on it would do. */
type PoolEntry = {
  key: string;
  face: string;
  printings: string[];
  action: Action;
  /** Copies not yet in the deck; Infinity for runes and the blank battlefield. */
  left: number;
  total: number;
  chosen: boolean;
  /** Copies of it the deck holds, shown on the card; a legend shows only as chosen. */
  picked: number;
  /** A best-of-three battlefield already named in an earlier game. */
  spent: boolean;
  blocked: boolean;
  /** Adding it would take the deck past the trait limit; still allowed, as the server only checks on submit. */
  warn: boolean;
};

const VIEW_KEY = "riftbound.web.sealed.view";
const readView = (): WorkspaceView => {
  try {
    const v = localStorage.getItem(VIEW_KEY);
    return v === "list" || v === "stats" ? v : "cards";
  } catch {
    return "cards";
  }
};

type BuilderProps = {
  pool: SealedPool;
  bestOf: number;
  deck: SealedDeck;
  lock: DeckLock;
  onChange: (deck: SealedDeck) => void;
  prompt: Prompt | null;
  pending: boolean;
  submitted: boolean;
  /** The deck the server holds for this seat, offered back when the deck on screen has moved away from it. */
  submittedDeck?: SealedDeck | null;
  usedBefore?: string[];
  opponentSideboard?: number;
  gameNumber: number;
};

export function SealedBuilder({ pool, bestOf, deck, lock, onChange, prompt, pending, submitted, submittedDeck, usedBefore, opponentSideboard, gameNumber }: BuilderProps) {
  const cards = useCards();
  const [chosenKind, setKind] = useState<PoolKind>("all");
  // A deck locked after a skipped opening can only change its battlefield.
  const kind = lock === "deck" ? "field" : chosenKind;
  const [query, setQuery] = useState("");
  const [domains, setDomains] = useState<string[]>([]);
  // One main-deck type at a time; it only narrows the tabs that show main-deck cards.
  const [type, setType] = useState<string | null>(null);
  const typed = kind === "all" || kind === "main";
  const [view, setViewState] = useState<WorkspaceView>(readView);
  const setView = (v: WorkspaceView) => {
    setViewState(v);
    try {
      localStorage.setItem(VIEW_KEY, v);
    } catch {
      /* remembered for this visit only */
    }
  };

  const canSubmit = Boolean(enabledCandidate(prompt, "SUBMIT_DECK"));
  const canReady = Boolean(enabledCandidate(prompt, "READY"));
  const canUnready = Boolean(enabledCandidate(prompt, "UNREADY"));
  // Build freely while the opponent has not sat down yet; once ready the deck is frozen until 取消准备 (#742).
  const locked = submitted && !canSubmit;
  // A submitted deck that was edited since must be sent again before readying.
  const changed = !submitted || !sameAsSubmitted(client.state.roomId, client.state.handle, deck);
  const owned = useMemo(() => poolCounts(pool), [pool]);
  const used = useMemo(() => usedCounts(deck), [deck]);
  const traits = deckTraits(deck);
  // A draw forces the deck the server already accepted, including a battlefield that now counts as used.
  const problems = lock === "all" ? [] : sealedProblems(deck, pool, bestOf, usedBefore);
  const fields = fieldsNeeded(bestOf);
  const editable = !locked && lock === "none";
  const fieldsEditable = !locked && lock !== "all";

  const history = useDeckHistory(deck, onChange, `${gameNumber}|${lock}`);
  const set = (patch: Partial<SealedDeck>) => {
    if (locked || lock === "all" || (lock === "deck" && Object.keys(patch).some((k) => k !== "battlefields"))) return;
    history.commit(fitExtraLegends({ ...deck, ...patch }));
  };
  const undo = () => fieldsEditable && history.undo();
  const redo = () => fieldsEditable && history.redo();
  const keys = useRef({ undo, redo });
  keys.current = { undo, redo };
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      if (!(e.metaKey || e.ctrlKey) || e.altKey) return;
      // Text fields keep their own undo.
      const t = e.target as HTMLElement | null;
      if (t?.closest("input, textarea, [contenteditable=true]")) return;
      const k = e.key.toLowerCase();
      if (k === "z" && !e.shiftKey) keys.current.undo();
      else if ((k === "z" && e.shiftKey) || k === "y") keys.current.redo();
      else return;
      e.preventDefault();
    };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, []);

  // The large image beside the card under the pointer: beside the tile in the pool, beside the whole panel in the deck.
  const [peek, setPeek] = useState<{ no: string; rect: DOMRect } | null>(null);
  useEffect(() => {
    if (!peek) return;
    const clear = () => setPeek(null);
    window.addEventListener("scroll", clear, true);
    return () => window.removeEventListener("scroll", clear, true);
  }, [peek]);
  const peekAt = (no: string, panel: string | null) => (e: MouseEvent<HTMLElement> | FocusEvent<HTMLElement>) => {
    const r = e.currentTarget.getBoundingClientRect();
    const p = panel ? e.currentTarget.closest(panel)?.getBoundingClientRect() : null;
    setPeek({ no, rect: p ? new DOMRect(p.left, r.top, p.width, r.height) : r });
  };
  const bind = (no: string, panel: string | null) => ({ onMouseEnter: peekAt(no, panel), onMouseLeave: () => setPeek(null), onFocus: peekAt(no, panel), onBlur: () => setPeek(null) });

  // A custom mix has no single set; prefer the first pack's set for the rune printings.
  const runeSet = pool.setCode ?? pool.packs[0]?.setCode ?? "";
  const runes = useMemo(() => basicRunePrintings(cards, runeSet), [cards, runeSet]);
  // Everything the deck leaves out is the sideboard; the server computes the same number for the opponent to see.
  const sideboard = pool.pool.reduce((sum, p) => sum + Math.max(0, p.count - (used.get(p.cardNo) ?? 0)), 0);
  // Each copy names a battlefield once a match: what earlier games of it used is off too, printing by printing.
  const copiesLeft = (no: string) => Math.max(0, fieldUsesLeft(no, owned.get(no) ?? 0, usedBefore) - (used.get(no) ?? 0));
  /** The printing a click adds: the plainest one with a copy still in the pool. */
  const nextCopy = (printings: string[]) => printings.find((no) => copiesLeft(no) > 0);
  const extraLegends = deck.additionalLegendCardNos ?? [];
  /** The copy of a legend that is named as an additional one: starting with that legend frees it. */
  const namedCopy = (printings: string[]) => printings.find((no) => extraLegends.includes(no));
  const printingsOf = (key: string) => pool.pool.map((p) => p.cardNo).filter((no) => cardKey(no) === key).sort(byPrinting);

  const addMain = (no: string | undefined) => {
    if (!no || copiesLeft(no) <= 0) return;
    set({ mainDeck: [...deck.mainDeck, no] });
  };
  const removeLast = (list: string[], no: string) => {
    const at = list.lastIndexOf(no);
    return at < 0 ? list : [...list.slice(0, at), ...list.slice(at + 1)];
  };
  const removeMain = (no: string) => {
    const next = removeLast(deck.mainDeck, no);
    // The chosen champion must be in the main deck, so taking out its last copy also unchooses it.
    set({ mainDeck: next, championCardNo: deck.championCardNo === no && !next.includes(no) ? "" : deck.championCardNo });
  };
  const chooseChampion = (printings: string[]) => {
    const inDeck = printings.find((no) => deck.mainDeck.includes(no));
    if (inDeck) return set({ championCardNo: inDeck });
    const no = nextCopy(printings);
    if (no) set({ championCardNo: no, mainDeck: [no, ...deck.mainDeck] });
  };
  const addField = (no: string) => {
    if (copiesLeft(no) <= 0) return;
    if (fields === 1) return set({ battlefields: [no] });
    if (deck.battlefields.length < fields) set({ battlefields: [...deck.battlefields, no] });
  };

  const add = (e: PoolEntry) => {
    if (e.blocked) return;
    // A chosen legend, champion or best-of-three battlefield is already in its only slot.
    if (e.chosen && (e.action === "legend" || e.action === "champion" || (e.action === "field" && fields === 1))) return;
    if (e.action === "main") addMain(nextCopy(e.printings));
    else if (e.action === "champion") chooseChampion(e.printings);
    else if (e.action === "legend") {
      const no = nextCopy(e.printings) ?? namedCopy(e.printings);
      if (no) set({ legendCardNo: no });
    } else if (e.action === "field") {
      const no = nextCopy(e.printings);
      if (no) addField(no);
    } else if (deck.runeDeck.length < RUNES) set({ runeDeck: [...deck.runeDeck, e.face] });
  };

  const entries = useMemo(() => {
    const actionFor = (c: CardInfo): Action | null => {
      if (c.category === "传奇") return kind === "all" || kind === "legend" ? "legend" : null;
      if (c.category === "战场") return kind === "all" || kind === "field" ? "field" : null;
      if (!MAIN_CATEGORIES.has(c.category)) return null;
      if (kind === "champion") return c.category === "英雄单位" ? "champion" : null;
      return kind === "all" || kind === "main" ? "main" : null;
    };
    const groups = new Map<string, { action: Action; printings: string[] }>();
    const nos = [...owned.keys(), ...(kind === "all" || kind === "field" ? [BLANK_BATTLEFIELD] : [])];
    for (const no of nos) {
      const c = cards[no];
      const action = c && actionFor(c);
      if (!action) continue;
      const key = cardKey(no);
      const g = groups.get(key);
      if (g) g.printings.push(no);
      else groups.set(key, { action, printings: [no] });
    }
    if (kind === "all" || kind === "rune") for (const no of runes) groups.set(no, { action: "rune", printings: [no] });

    const q = query.trim();
    const ofType = typed && type ? CARD_TYPES.find(([t]) => t === type)?.[1] : undefined;
    const out: PoolEntry[] = [];
    for (const [key, { action, printings }] of groups) {
      printings.sort(byPrinting);
      const face = printings[0];
      const c = cards[face];
      if (q && !(c.name.includes(q) || (c.sub ?? "").includes(q) || (c.effect ?? "").includes(q) || (c.tag ?? "").includes(q))) continue;
      if (!fitsDomains(c, domains, action === "legend")) continue;
      if (ofType && !(action === "main" && ofType(c))) continue;
      const unlimited = action === "rune" || face === BLANK_BATTLEFIELD;
      const total = unlimited ? Infinity : printings.reduce((s, no) => s + (owned.get(no) ?? 0), 0);
      const left = unlimited ? Infinity : printings.reduce((s, no) => s + copiesLeft(no), 0);
      const spent = action === "field" && printings.every((no) => fieldUsesLeft(no, owned.get(no) ?? 0, usedBefore) <= 0);
      const chosen =
        action === "legend"
          ? printings.includes(deck.legendCardNo)
          : action === "field"
            ? deck.battlefields.some((no) => printings.includes(no))
            : MAIN_CATEGORIES.has(c.category) && printings.includes(deck.championCardNo);
      const inList = (list: string[]) => list.filter((no) => printings.includes(no)).length;
      const picked = action === "legend" ? 0 : inList(action === "rune" ? deck.runeDeck : action === "field" ? deck.battlefields : deck.mainDeck);
      const blocked =
        action === "rune"
          ? deck.runeDeck.length >= RUNES
          : action === "field"
            ? spent || left <= 0 || (fields > 1 && deck.battlefields.length >= fields)
            : action === "champion"
              ? left <= 0 && !printings.some((no) => deck.mainDeck.includes(no))
              : left <= 0 && !(action === "legend" && namedCopy(printings));
      out.push({ key, face, printings, action, left, total, chosen, picked, spent, blocked, warn: breaksTraits(face, traits, traitLimit(pool)) });
    }
    const rank: Record<Action, number> = { legend: 0, champion: 1, main: 1, field: 2, rune: 3 };
    out.sort((a, b) => rank[a.action] - rank[b.action] || byCost(a.face, b.face));
    return out;
  }, [cards, owned, used, deck, kind, query, domains, type, runes, bestOf, usedBefore, fields, traits.join()]); // eslint-disable-line react-hooks/exhaustive-deps

  const groups = useMemo(() => {
    const byDomain = new Map<string, PoolEntry[]>();
    for (const e of entries) {
      const d = domainOf(cards[e.face]);
      byDomain.set(d, [...(byDomain.get(d) ?? []), e]);
    }
    const list = DOMAIN_ORDER.filter((d) => byDomain.has(d)).map((d) => ({ domain: d, entries: byDomain.get(d)! }));
    // A single domain, or one card per domain (the runes), reads better as one grid.
    return list.length < 2 || list.every((g) => g.entries.length === 1) ? [{ domain: "", entries }] : list;
  }, [entries, cards]);

  // 妮蔻 in the deck lets it name legends besides the one it starts with, here out of the pool: no more than it holds.
  const extraAllowance = useMemo(() => {
    const others = new Set([...owned.keys()].filter((no) => cards[no]?.category === "传奇").map(cardName));
    others.delete(cardName(deck.legendCardNo));
    return Math.min(extraLegendAllowance(deck), others.size);
  }, [owned, deck.mainDeck, deck.legendCardNo, cards]); // eslint-disable-line react-hooks/exhaustive-deps
  const extraEntries = kind === "legend" && extraAllowance > 0 ? entries.filter((e) => cardName(e.face) !== cardName(deck.legendCardNo)) : [];
  const removeExtraLegend = (no: string) => set({ additionalLegendCardNos: extraLegends.filter((x) => x !== no) });

  const ops: DeckOps = {
    editable,
    fieldsEditable,
    extraAllowance,
    removeLegend: () => set({ legendCardNo: "" }),
    removeExtraLegend,
    removeChampion: () => set({ championCardNo: "" }),
    removeField: (i) => set({ battlefields: deck.battlefields.filter((_, j) => j !== i) }),
    removeMain: (nos) => {
      // Keep the champion's own copy while another printing can go instead.
      const pick = [...nos].reverse().find((no) => no !== deck.championCardNo) ?? nos[0];
      removeMain(pick);
    },
    addMain: (key) => addMain(nextCopy(printingsOf(key))),
    canAddMain: (key) => printingsOf(key).some((no) => copiesLeft(no) > 0),
    removeRune: (nos) => set({ runeDeck: removeLast(deck.runeDeck, deck.runeDeck.filter((no) => nos.includes(no)).pop() ?? nos[0]) }),
    // One change each, so a single undo brings every card back.
    removeTrait: (trait) => set(withoutTrait(deck, trait)),
    clear: () => set(emptySealedDeck()),
    showKind: (k) => lock === "none" && (setKind(k), setPeek(null)),
    bind: (no) => bind(no, ".sb__deck"),
    peekRow: (no, el) => {
      if (!no || !el) return setPeek(null);
      const r = el.getBoundingClientRect();
      const p = el.closest(".sb__deck")?.getBoundingClientRect() ?? r;
      setPeek({ no, rect: new DOMRect(p.left, r.top, p.width, r.height) });
    },
    clearPeek: () => setPeek(null),
  };

  const submit = () =>
    void client.submit({
      cmdType: "SUBMIT_DECK",
      legendCardNo: deck.legendCardNo || null,
      championCardNo: deck.championCardNo || null,
      mainDeck: deck.mainDeck,
      runeDeck: deck.runeDeck,
      battlefields: deck.battlefields,
      ...(extraLegends.length ? { additionalLegendCardNos: extraLegends } : {}),
    });

  /** Right-click takes back one copy of what a click put in, so a card with several copies goes one at a time. */
  const takeBack = (e: PoolEntry) => {
    const mine = (list: string[]) => list.filter((no) => e.printings.includes(no));
    if (e.action === "legend") {
      if (e.chosen) ops.removeLegend();
    } else if (e.action === "field") {
      const at = deck.battlefields.map((no) => e.printings.includes(no)).lastIndexOf(true);
      if (at >= 0) ops.removeField(at);
    } else if (e.action === "rune") {
      const nos = mine(deck.runeDeck);
      if (nos.length) ops.removeRune(nos);
    } else {
      // Champion tiles too: the chosen champion goes with its last copy, as removing it from the deck does.
      const nos = mine(deck.mainDeck);
      if (nos.length) ops.removeMain(nos);
    }
  };

  const tile = (e: PoolEntry) => {
    const c = cardInfo(e.face);
    // Copies left, ×1 and ×0 included; runes and the blank battlefield never run out, so they show none.
    const badge = e.spent ? "已用过" : Number.isFinite(e.total) ? `×${e.left}` : null;
    const off = !(e.action === "field" ? fieldsEditable : editable);
    // All copies in the deck: dimmed a little. Greying out is for a card that cannot be added for another reason.
    const kept = e.chosen || e.picked > 0;
    const done = (kept || namedCopy(e.printings)) && e.left <= 0;
    return (
      <button
        key={e.key}
        className={`sb__card${e.chosen ? " is-chosen" : ""}${done ? " is-done" : ""}${e.blocked && !kept ? " is-out" : ""}${e.warn && !kept ? " is-warn" : ""}`}
        aria-disabled={off || e.blocked || undefined}
        aria-label={`${cardName(e.face)}${e.picked ? ` 已选 ${e.picked}` : ""}${badge ? ` ${badge}` : ""}`}
        onClick={() => !off && add(e)}
        onContextMenu={(ev) => (ev.preventDefault(), !off && takeBack(e))}
        {...bind(e.face, null)}
      >
        {c?.image ? <img src={smallArt(c.image)} alt="" loading="lazy" /> : <span className="sb__fallback">{cardName(e.face)}</span>}
        {e.picked > 0 && <b className="sb__picked">{e.picked}</b>}
        {badge && <b className="sb__n">{badge}</b>}
      </button>
    );
  };

  const extraTile = (e: PoolEntry) => {
    const c = cardInfo(e.face);
    const named = extraLegends.find((no) => e.printings.includes(no));
    const out = !named && extraLegends.length >= extraAllowance;
    const drop = () => editable && named && removeExtraLegend(named);
    return (
      <button
        key={e.key}
        className={`sb__card${named ? " is-chosen" : ""}${out ? " is-out" : ""}`}
        aria-pressed={Boolean(named)}
        aria-disabled={!editable || out || undefined}
        aria-label={cardName(e.face)}
        onClick={() => (named ? drop() : editable && !out && set({ additionalLegendCardNos: [...extraLegends, e.face] }))}
        onContextMenu={(ev) => (ev.preventDefault(), drop())}
        {...bind(e.face, null)}
      >
        {c?.image ? <img src={smallArt(c.image)} alt="" loading="lazy" /> : <span className="sb__fallback">{cardName(e.face)}</span>}
      </button>
    );
  };

  return (
    <div className="sb">
      {lock === "all" ? (
        <section className="db__pick sealed__rematch">
          <h2>第 {gameNumber} 局 · 打平重赛</h2>
          <p className="muted">上一局打平，这一局要用同样的卡组和战场，不能换备牌。</p>
          <div className="sealed__rematch-fields">
            {deck.battlefields.map((no, i) => {
              const c = cardInfo(no);
              return <figure key={`${no}-${i}`}>{c?.image ? <img src={c.image} alt={c.name} /> : null}<figcaption>{c?.name ?? no}</figcaption></figure>;
            })}
          </div>
          {canSubmit && (
            <button className="btn btn--primary" disabled={pending} onClick={submit}>
              沿用这副牌开始第 {gameNumber} 局
            </button>
          )}
        </section>
      ) : (
        <section className="sb__pool">
          {lock === "deck" && <p className="sealed__lock-note">第一局被跳过，卡组不能再改，这一局只能重选战场。</p>}
          <div className="sb__bar">
            {lock === "none" && (
              <nav className="sb__kinds" role="tablist">
                {POOL_KINDS.map(([id, label]) => (
                  <button key={id} role="tab" aria-selected={kind === id} className={kind === id ? "is-on" : ""} onClick={() => (setKind(id), setPeek(null))}>
                    {label}
                  </button>
                ))}
              </nav>
            )}
            {typed && (
              <nav className="sb__kinds" aria-label="按类型筛选">
                {CARD_TYPES.map(([t]) => (
                  <button key={t} aria-pressed={type === t} className={type === t ? "is-on" : ""} onClick={() => (setType(type === t ? null : t), setPeek(null))}>
                    {t}
                  </button>
                ))}
              </nav>
            )}
            <DomainFilter value={domains} onChange={(v) => (setDomains(v), setPeek(null))} />
            <input className="input sb__search" type="search" placeholder="搜索卡名、效果或标签" value={query} onChange={(e) => setQuery(e.target.value)} />
            {kind === "rune" && (
              <button className="chip" disabled={!editable || traits.length === 0} onClick={() => set({ runeDeck: evenRunes(deck, runes) })}>
                按已用特性平均分配
              </button>
            )}
          </div>
          {entries.length === 0 && <p className="muted sb__empty">卡池里没有符合条件的牌。</p>}
          {groups.map((g) => (
            <section key={g.domain || "all"} className={`sb__group${g.domain ? "" : " sb__group--flat"}`}>
              {g.domain && (
                <h3 className="sb__domain" title={DOMAIN_NAME[g.domain]}>
                  <i className={`sb__dot sb__dot--${g.domain}`} style={DOMAINS.includes(g.domain) ? { background: COLOR_HEX[g.domain] } : undefined} />
                  <span>{g.entries.reduce((s, e) => s + (Number.isFinite(e.total) ? e.total : 0), 0) || ""}</span>
                </h3>
              )}
              <div className="sb__grid">{g.entries.map(tile)}</div>
            </section>
          ))}
          {extraEntries.length > 0 && (
            <section>
              <h3 className="sb__extra">
                额外传奇 <b>{extraLegends.length}/{extraAllowance}</b>
              </h3>
              <div className="sb__grid">{extraEntries.map(extraTile)}</div>
            </section>
          )}
        </section>
      )}

      <DeckWorkspace deck={deck} fields={fields} view={view} onView={setView} traits={traits} traitLimit={traitLimit(pool)} history={{ canUndo: fieldsEditable && history.canUndo, canRedo: fieldsEditable && history.canRedo, undo, redo }} ops={ops}>
        <p className="small sealed__side-counts">
          <span>备牌 {sideboard} 张</span>
          {opponentSideboard !== undefined && <span className="muted">对手备牌 {opponentSideboard} 张</span>}
        </p>
        {problems.length > 0 && changed && (
          <ul className="db__problems">
            {problems.map((p) => (
              <li key={p}>{p}</li>
            ))}
          </ul>
        )}
        {canSubmit && lock !== "all" && changed && (
          <button className="btn btn--primary" disabled={pending || problems.length > 0} onClick={submit}>
            {submitted ? "重新提交" : gameNumber > 1 ? `用这副牌打第 ${gameNumber} 局` : "提交卡组"}
          </button>
        )}
        {submitted && changed && submittedDeck && editable && (
          <button className="btn btn--ghost" disabled={pending} onClick={() => history.commit(submittedDeck)}>
            改回已交的卡组
          </button>
        )}
        {canReady && !changed && (
          <button className="btn btn--primary" disabled={pending} onClick={() => void client.submit({ cmdType: "READY" })}>
            准备开战
          </button>
        )}
        {canUnready && (
          <button className="btn btn--ghost" disabled={pending} onClick={() => void client.submit({ cmdType: "UNREADY" })}>
            取消准备
          </button>
        )}
        <AnimatePresence>
          {!canSubmit && !canReady && (
            <motion.p className="muted small" initial={{ opacity: 0 }} animate={{ opacity: 1 }}>
              {!submitted ? "可以先组牌，对手入座后就能提交。" : (prompt?.reason ?? "等待服务器…")}
            </motion.p>
          )}
        </AnimatePresence>
      </DeckWorkspace>
      {peek && createPortal(<HoverPreview key={peek.no} cardNo={peek.no} rect={peek.rect} />, document.body)}
    </div>
  );
}
