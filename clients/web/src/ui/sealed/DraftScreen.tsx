import { useEffect, useLayoutEffect, useMemo, useRef, useState, type CSSProperties } from "react";
import { createPortal } from "react-dom";
import { AnimatePresence, motion, MotionConfig, useIsPresent, useReducedMotion } from "motion/react";
import { client, type ClientState } from "../../net/client";
import { MIDSIZE_LARGE, preloadArt, smallArt } from "../../game/art";
import { cardInfo, cardName, COLOR_HEX, isNeutralColor, useCards } from "../../game/cards";
import { MAIN_CATEGORIES } from "../../game/decks";
import { costBins, DRAFT_ROUNDS, draftSetsText, fanSpots, fitPack, gridSpots, packCards, packHeight, passedOn, passSide, type PackCard } from "../../game/draft";
import { foilOf } from "../../game/foil";
import { SEALED_MAIN_MIN } from "../../game/sealed";
import { cue } from "../../game/sound";
import type { DraftHand, DraftPick, Prompt, Snapshot } from "../../game/types";
import { Art } from "../Art";
import { CardZoom, EffectText, holdToRead, HoverPreview, listenCardZoom } from "../Card";
import { Foil } from "../Foil";
import { Name } from "../Name";
import { packFace, useSetNames } from "../PackOpening";
import { byCost, cardKey, DOMAIN_NAME, DOMAIN_ORDER, domainOf } from "./model";

/*
 * Two-player draft (unofficial): the pack in hand fills the screen, one card is chosen and confirmed, and once both
 * players have, the packs change hands. The other player stands on the side this pack leaves by. This player's own
 * picks stay in view beside it, or under it on a phone.
 */

type Peek = (cardNo: string | null, at?: DOMRect) => void;

const domain = (cardNo: string) => domainOf(cardInfo(cardNo));

export function DraftScreen({ state, snapshot, prompt }: { state: ClientState; snapshot: Snapshot; prompt: Prompt | null }) {
  const catalog = useCards();
  const draft = snapshot.draft!;
  const opponent = Object.values(snapshot.players).find((p) => p.id !== state.handle)?.id;
  const setName = useSetNames();
  const side = passSide(draft.packNumber);
  const size = draft.picksPerPlayer / DRAFT_ROUNDS;
  const sets = snapshot.draftSets ?? [];

  const [chosen, setChosen] = useState<string | null>(null);
  // The card confirmed last, as it lay in the pack it was picked from.
  const [taken, setTaken] = useState<PackCard | null>(null);
  const [zoom, setZoom] = useState<string | null>(null);
  const [peek, setPeekState] = useState<{ no: string; rect: DOMRect } | null>(null);
  const setPeek: Peek = (no, rect) => hoverable && setPeekState(no && rect ? { no, rect } : null);
  useEffect(() => listenCardZoom((z) => setZoom(z.cardNo)), []);
  useEffect(() => {
    if (!peek) return;
    const clear = () => setPeekState(null);
    window.addEventListener("scroll", clear, true);
    return () => window.removeEventListener("scroll", clear, true);
  }, [peek]);
  // The card under the pointer leaves with its pack.
  useEffect(() => setPeekState(null), [draft.pickNumber, draft.confirmed]);

  // Within a pack the cards lie by domain and cost, so the same pack looks alike when it comes back.
  const cards = useMemo(
    () => packCards([...draft.cards].sort((a, b) => DOMAIN_ORDER.indexOf(domain(a.cardNo)) - DOMAIN_ORDER.indexOf(domain(b.cardNo)) || byCost(a.cardNo, b.cardNo) || Number(a.foil) - Number(b.foil)), draft.confirmed ? taken : null),
    [draft.cards, catalog], // eslint-disable-line react-hooks/exhaustive-deps
  );
  useEffect(() => preloadArt(cards.map((c) => c.cardNo), MIDSIZE_LARGE), [cards]);

  // A new pack is heard: the wrapper of a fresh one, a chime for one this player waited for.
  const before = useRef({ pick: draft.pickNumber, waited: draft.confirmed });
  useEffect(() => {
    if (draft.pickNumber !== before.current.pick) cue(draft.pickInPack === 1 ? "tear" : before.current.waited ? "respond" : "flip");
    before.current = { pick: draft.pickNumber, waited: draft.confirmed };
  }, [draft.pickNumber, draft.pickInPack, draft.confirmed]);

  const legal = useMemo(() => {
    const pick = prompt?.actionable ? prompt.candidates?.find((c) => c.action === "DRAFT_PICK" && c.enabled) : undefined;
    return new Set((pick?.sources ?? []).map((s) => s.id));
  }, [prompt]);
  // The last card of a pack is still confirmed, but there is nothing to choose.
  const selected = draft.confirmed ? undefined : cards.length === 1 ? cards[0] : cards.find((c) => c.copyId === chosen);
  const confirm = () => {
    if (!selected || state.pending) return;
    setTaken(selected);
    void client.submit({ cmdType: "DRAFT_PICK", pickNumber: draft.pickNumber, copyId: selected.copyId }, prompt?.promptId).then((r) => !r?.accepted && setTaken(null));
  };

  return (
    <MotionConfig reducedMotion="user">
      <main className="sealed draft">
        <header className="sealed__head draft__head">
          <p className="muted">
            <span>两人轮抽 · </span>
            {draftSetsText(sets, (code) => setName[code] ?? code)}
            <span> · 三局两胜</span>
          </p>
          <button className="btn btn--ghost btn--small" onClick={() => client.leaveRoom()}>
            返回大厅
          </button>
        </header>

        <div className="draft__body">
          <section className="draft__stage" aria-label="手上的卡包">
            <div className={`draft__lane draft__lane--${side}`}>
              <Rounds sets={sets} current={draft.packNumber} />
              <p className="draft__count">
                <span>
                  第 <b>{draft.packNumber}</b> 包
                </span>
                <span>
                  第 <b>{draft.pickInPack}</b>
                  <i>/{size}</i> 张
                </span>
              </p>
              <Opponent handle={opponent} side={side} ready={draft.opponentConfirmed} passing={draft.confirmed} />
            </div>

            <PackField
              draft={draft}
              cards={cards}
              side={side}
              taken={taken}
              selected={selected?.copyId ?? null}
              onSelect={(id) => !state.pending && setChosen((now) => (now === id ? null : id))}
              onPeek={setPeek}
            />

            <div className="draft__act">
              {draft.confirmed ? (
                <p className="draft__wait" role="status">
                  <span className="draft__dots" aria-hidden>
                    <i />
                    <i />
                    <i />
                  </span>
                  <span>等待 {opponent ? <Name handle={opponent} /> : "对手"} 选牌</span>
                </p>
              ) : (
                <>
                  {selected && <Chosen cardNo={selected.cardNo} onZoom={setZoom} />}
                  <button className="btn btn--primary draft__confirm" disabled={!selected || !legal.has(selected.copyId) || state.pending} onClick={confirm}>
                    确认选择
                  </button>
                </>
              )}
            </div>
          </section>

          <Picks draft={draft} onPeek={setPeek} onZoom={setZoom} />
        </div>

        {peek && createPortal(<HoverPreview key={peek.no} cardNo={peek.no} rect={peek.rect} />, document.body)}
        <AnimatePresence>{zoom && <CardZoom key={zoom} cardNo={zoom} onClose={() => setZoom(null)} />}</AnimatePresence>
      </main>
    </MotionConfig>
  );
}

const hoverable = typeof matchMedia === "function" && matchMedia("(hover: hover)").matches;

/** The four rounds of packs as small wrappers: opened ones fade, the one in play stands out. */
function Rounds({ sets, current }: { sets: string[]; current: number }) {
  const cards = useCards();
  const names = useSetNames();
  const faces = useMemo(() => sets.map((code, i) => packFace(cards, code, i)), [cards, sets.join()]); // eslint-disable-line react-hooks/exhaustive-deps
  return (
    <span className="draft__rounds" aria-hidden>
      {faces.map((face, i) => (
        <span
          key={i}
          className={`packs__mini${i + 1 === current ? " is-on" : ""}${i + 1 <= current ? " is-done" : ""}`}
          style={{ "--tint": face.tint } as CSSProperties}
          title={names[sets[i]] ?? sets[i]}
        >
          {face.image && <img src={smallArt(face.image)} alt="" draggable={false} />}
        </span>
      ))}
    </span>
  );
}

/** Who the pack goes to next, on the side it leaves by, and whether they have picked. */
function Opponent({ handle, side, ready, passing }: { handle?: string; side: "left" | "right"; ready: boolean; passing: boolean }) {
  return (
    <div className={`draft__opp${ready ? " is-ready" : ""}${passing ? " is-passing" : ""}`}>
      <p>
        <span className="draft__to">
          传给 <b>{handle ? <Name handle={handle} /> : "对手"}</b>
        </span>
        <span className="draft__state">{ready ? "已选好" : "选牌中"}</span>
      </p>
      <svg className="draft__arrow" viewBox="0 0 34 24" aria-hidden style={side === "left" ? { transform: "scaleX(-1)" } : undefined}>
        <path d="M3 4l8 8-8 8" />
        <path d="M13 4l8 8-8 8" />
        <path d="M23 4l8 8-8 8" />
      </svg>
    </div>
  );
}

/** The selected card's name and text beside the button that takes it; a click opens it large. */
function Chosen({ cardNo, onZoom }: { cardNo: string; onZoom: (no: string) => void }) {
  const info = cardInfo(cardNo);
  return (
    <button className="draft__chosen" onClick={() => onZoom(cardNo)}>
      <strong>
        {cardName(cardNo)}
        {info?.sub && <small>{info.sub}</small>}
      </strong>
      {info?.effect && <EffectText text={info.effect} />}
    </button>
  );
}

const SLIDE = { duration: 0.5, ease: [0.3, 0.7, 0.2, 1] as const };

/** The area the pack in hand lies in. A pack that changes hands slides out on `side` while the next comes in opposite. */
function PackField(props: { draft: DraftHand; cards: PackCard[]; side: "left" | "right"; taken: PackCard | null; selected: string | null; onSelect: (id: string) => void; onPeek: Peek }) {
  const { draft, cards, side } = props;
  const field = useRef<HTMLDivElement>(null);
  const [area, setArea] = useState<{ w: number; h: number } | null>(null);
  useLayoutEffect(() => {
    const el = field.current!;
    const read = () => setArea({ w: el.clientWidth, h: el.clientHeight });
    read();
    const watch = new ResizeObserver(read);
    watch.observe(el);
    return () => watch.disconnect();
  }, []);
  // A phone keeps four cards a row readable, and scrolls when that is taller than the screen; so does a window too narrow
  // for five of the larger cards beside a scroll bar. The bar's room counts in, whether or not there is one: a bar that
  // comes and goes must not switch between the two sizes.
  const full = (area?.w ?? 0) + Math.max(0, window.innerWidth - document.body.offsetWidth);
  const small = full < 625 || window.innerHeight < 600;
  const limits = small ? { gap: 7, min: 74, max: 240 } : { gap: 12, min: 112, max: 240 };
  return (
    <div className="draft__field" ref={field} style={{ minHeight: area ? packHeight(cards.length, area.w, limits) : undefined }}>
      {area && (
        <AnimatePresence initial={false}>
          <Pack key={draft.pickNumber} {...props} side={side} fresh={draft.pickInPack === 1} gathered={draft.confirmed} area={area} limits={limits} />
        </AnimatePresence>
      )}
    </div>
  );
}

function Pack({
  cards: all,
  side,
  fresh,
  gathered,
  taken,
  selected,
  area,
  limits,
  onSelect,
  onPeek,
}: {
  cards: PackCard[];
  side: "left" | "right";
  /** The first pick of a pack: it was opened, not handed over. */
  fresh: boolean;
  gathered: boolean;
  taken: PackCard | null;
  selected: string | null;
  area: { w: number; h: number };
  limits: { gap: number; min: number; max: number };
  onSelect: (id: string) => void;
  onPeek: Peek;
}) {
  const present = useIsPresent();
  const reduced = useReducedMotion();
  // A pack arrives gathered and spreads out once it is here; the first one on screen is already open.
  const [open, setOpen] = useState(false);
  useEffect(() => {
    const t = setTimeout(() => setOpen(true), reduced ? 0 : 280);
    return () => clearTimeout(t);
  }, [reduced]);
  const { w, h } = area;
  const away = side === "right" ? w : -w;
  const spread = present && open && !gathered;
  const cards = present ? all : passedOn(all, gathered, taken);
  const fit = fitPack(cards.length, w, h, limits);
  const spots = spread ? gridSpots(cards.length, w, h, fit, limits.gap) : fanSpots(cards.length, w, h);
  return (
    <motion.div
      className={`draft__pack${spread ? "" : " is-gathered"}${selected ? " has-choice" : ""}`}
      initial={fresh ? { y: -40, scale: 0.86, opacity: 0 } : { x: -away, opacity: 0 }}
      animate={{ x: 0, y: 0, scale: 1, opacity: 1 }}
      exit={{ x: away, opacity: 0 }}
      transition={SLIDE}
    >
      <AnimatePresence initial={false}>
        {cards.map((c, i) => {
          const { x, y, width, rotate } = spots[i];
          return (
            <motion.button
              key={c.key}
              className={`draft__card${selected === c.copyId ? " is-picked" : ""}`}
              initial={false}
              animate={{ x, y, width, rotate, opacity: 1, scale: 1 }}
              exit={{ y: y + 40, scale: 0.5, opacity: 0 }}
              transition={{ duration: 0.38, ease: SLIDE.ease }}
              style={{ zIndex: i }}
              disabled={!spread}
              aria-pressed={selected === c.copyId}
              aria-label={cardName(c.cardNo)}
              onClick={() => onSelect(c.copyId)}
              onMouseEnter={(e) => onPeek(c.cardNo, e.currentTarget.getBoundingClientRect())}
              onMouseLeave={() => onPeek(null)}
              onFocus={(e) => e.currentTarget.matches(":focus-visible") && onPeek(c.cardNo, e.currentTarget.getBoundingClientRect())}
              onBlur={() => onPeek(null)}
              {...holdToRead(c.cardNo)}
            >
              <CardFace cardNo={c.cardNo} large={MIDSIZE_LARGE} foil={c.foil} />
            </motion.button>
          );
        })}
      </AnimatePresence>
    </motion.div>
  );
}

function CardFace({ cardNo, large, foil }: { cardNo: string; large?: boolean; foil?: boolean }) {
  const info = cardInfo(cardNo);
  // The name shows until the picture has loaded over it.
  return (
    <span className="draft__face">
      <span className="draft__fallback">{cardName(cardNo)}</span>
      {info?.image && <Art src={info.image} large={large} fallback={null} />}
      {foil && <Foil level={foilOf(info?.rarity, true)} />}
    </span>
  );
}

/** A domain's colour as a CSS background; a card of several shows its own. */
function tint(cardNo: string) {
  const colors = (cardInfo(cardNo)?.colors ?? []).filter((c) => !isNeutralColor(c)).map((c) => COLOR_HEX[c]);
  return colors.length > 1 ? `linear-gradient(180deg, ${colors.join(", ")})` : (colors[0] ?? "#9d97a6");
}
const MULTI = `linear-gradient(90deg, ${["red", "orange", "yellow", "green", "blue", "purple"].map((c) => COLOR_HEX[c]).join(", ")})`;
const domainTint = (d: string) => (d === "multi" ? MULTI : (COLOR_HEX[d] ?? "#9d97a6"));

type PickRow = { key: string; cardNo: string; n: number; latest: boolean };

/** The picks once per card: the main deck by domain and cost, then the cards that are not part of it. */
function pickRows(picked: DraftPick[]): PickRow[] {
  const rows = new Map<string, PickRow>();
  picked.forEach((p, i) => {
    const key = cardKey(p.cardNo);
    const row = rows.get(key) ?? { key, cardNo: p.cardNo, n: 0, latest: false };
    row.n++;
    if (i === picked.length - 1) row.latest = true;
    rows.set(key, row);
  });
  const aside = (no: string) => (MAIN_CATEGORIES.has(cardInfo(no)?.category ?? "") ? 0 : 1);
  return [...rows.values()].sort(
    (a, b) => aside(a.cardNo) - aside(b.cardNo) || DOMAIN_ORDER.indexOf(domain(a.cardNo)) - DOMAIN_ORDER.indexOf(domain(b.cardNo)) || byCost(a.cardNo, b.cardNo),
  );
}

/** This player's picks: how large a main deck they make, their costs and colours, and every card. A phone folds it. */
function Picks({ draft, onPeek, onZoom }: { draft: DraftHand; onPeek: Peek; onZoom: (no: string) => void }) {
  const cards = useCards();
  const [open, setOpen] = useState(false);
  const rows = useMemo(() => pickRows(draft.picked), [draft.picked, cards]); // eslint-disable-line react-hooks/exhaustive-deps
  const bins = useMemo(() => costBins(draft.picked, domain), [draft.picked, cards]); // eslint-disable-line react-hooks/exhaustive-deps
  const totals = bins.map((bin) => [...bin.values()].reduce((a, n) => a + n, 0));
  const peak = Math.max(4, ...totals);
  const most = draft.maxMainDeckCount;
  // The newest pick stays in view, also when the card table comes in after the picks (a reload) and sorts them anew. On
  // a phone the open list hides the strip, which cannot scroll until it is back.
  const strip = useRef<HTMLDivElement>(null);
  useEffect(() => {
    const latest = strip.current?.querySelector<HTMLElement>(".is-latest");
    if (latest) strip.current!.scrollTo({ left: latest.offsetLeft - strip.current!.clientWidth / 2, behavior: "smooth" });
  }, [draft.picked.length, cards, open]);
  return (
    <aside className={`draft__picks${open ? " is-open" : ""}`} aria-label="已选的牌">
      <div className="draft__tally">
        <p>
          已选 <b>{draft.picked.length}</b>
          <i>/{draft.picksPerPlayer}</i>
        </p>
        <p>
          目前最多能组 <b className={most >= SEALED_MAIN_MIN ? "is-enough" : ""}>{most}</b> 张主牌
        </p>
        <button className="draft__fold" aria-expanded={open} aria-label={open ? "收起已选的牌" : "展开已选的牌"} onClick={() => setOpen(!open)}>
          <svg viewBox="0 0 20 12" aria-hidden>
            <path d="M3 9l7-6 7 6" />
          </svg>
        </button>
      </div>

      <div className="draft__strip" ref={strip} aria-hidden onClick={() => setOpen(true)}>
        {rows.map((r) => (
          <span key={r.key} className={r.latest ? "is-latest" : ""}>
            <CardFace cardNo={r.cardNo} />
            {r.n > 1 && <b>{r.n}</b>}
          </span>
        ))}
      </div>

      <div className="draft__detail">
        <div className="draft__curve" aria-label="费用分布">
          {bins.map((bin, cost) => (
            <div key={cost} title={`${cost === 7 ? "7+" : cost} 费 ${totals[cost]} 张`}>
              <b>{totals[cost] || ""}</b>
              <span style={{ height: `${(totals[cost] / peak) * 100}%` }}>
                {DOMAIN_ORDER.filter((d) => bin.has(d)).map((d) => (
                  <i key={d} title={DOMAIN_NAME[d]} style={{ flexGrow: bin.get(d), background: domainTint(d) }} />
                ))}
              </span>
              <small>{cost === 7 ? "7+" : cost}</small>
            </div>
          ))}
        </div>
        <ol className="draft__list">
          {rows.map((r) => {
            const info = cardInfo(r.cardNo);
            const main = MAIN_CATEGORIES.has(info?.category ?? "");
            return (
              <li key={r.key} className={r.latest ? "is-latest" : ""}>
                <button
                  style={{ "--tint": tint(r.cardNo) } as CSSProperties}
                  onClick={() => onZoom(r.cardNo)}
                  onMouseEnter={(e) => onPeek(r.cardNo, e.currentTarget.getBoundingClientRect())}
                  onMouseLeave={() => onPeek(null)}
                >
                  <span className="draft__cost">{main ? (info?.cost ?? "") : info?.category}</span>
                  <span className="draft__name">{cardName(r.cardNo)}</span>
                  {r.n > 1 && <b>×{r.n}</b>}
                </button>
              </li>
            );
          })}
        </ol>
      </div>
    </aside>
  );
}
