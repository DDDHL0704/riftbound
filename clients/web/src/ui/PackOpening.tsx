import { useEffect, useMemo, useRef, useState, type CSSProperties, type PointerEvent as ReactPointerEvent } from "react";
import { AnimatePresence, LayoutGroup, motion, MotionConfig, useReducedMotion } from "motion/react";
import { client } from "../net/client";
import { cardInfo, COLOR_HEX, useCards } from "../game/cards";
import { preloadArt, smallArt } from "../game/art";
import { foilOf } from "../game/foil";
import { cue } from "../game/sound";
import { Art } from "./Art";
import { PeekImage } from "./Card";
import { Foil, useFoil, useShine } from "./Foil";
import type { CardInfo, CardRarity, SealedPackCard, SealedPool } from "../game/types";

/*
 * Sealed pack opening, one pack at a time: tear the top off the wrapper (click, or drag across it), the
 * stack slides out face down, and each card turns over on a click, Space or →. Rare and better cards get
 * a light that matches their rarity, foils a moving sheen. Turned cards are laid aside to look back at.
 */

type Stage = "sealed" | "tearing" | "dealt" | "done";

const TIER: Record<CardRarity, number> = { common: 0, uncommon: 1, rare: 2, epic: 3, showcase: 4 };
const EASE = [0.2, 0.8, 0.2, 1] as const;

/** The card's booster rarity: the catalog's when it has one, else what its pack slot promises. */
function packRarity(card: SealedPackCard): CardRarity {
  const known = cardInfo(card.cardNo)?.rarity;
  if (known) return known;
  return card.slot === "rare_or_better" ? "rare" : card.slot === "uncommon" ? "uncommon" : "common";
}

/** Runes and tokens first, then by rarity (a foil after its plain rarity), so the best card comes last. */
function revealOrder(cards: SealedPackCard[]) {
  const weight = (c: SealedPackCard) => {
    const tier = TIER[packRarity(c)];
    if (c.slot === "rune_or_token" && tier < TIER.showcase) return -1;
    return tier * 2 + (c.slot === "foil" ? 1 : 0);
  };
  return cards
    .map((card, i) => ({ card, i }))
    .sort((a, b) => weight(a.card) - weight(b.card) || a.i - b.i)
    .map((x) => x.card);
}

const setOf = (cardNo: string) => cardNo.split(/[·-]/)[0];

type Face = { image?: string; tint: string };
type Peek = (cardNo: string | null, pointerX?: number) => void;

/** A pack's wrapper art: one of its set's legends (plain printings), spread so neighbouring packs differ. */
export function packFace(cards: Record<string, CardInfo>, setCode: string, nth: number): Face {
  const legends = Object.entries(cards)
    .filter(([no, c]) => c.category === "传奇" && c.image && c.rarity !== "showcase" && setOf(no) === setCode)
    .sort((a, b) => (a[1].sort ?? 0) - (b[1].sort ?? 0) || a[0].localeCompare(b[0]));
  const pick = legends.length ? legends[(nth * 7) % legends.length][1] : undefined;
  return { image: pick?.image, tint: COLOR_HEX[pick?.colors[0] ?? ""] ?? "#9a68d0" };
}

// The server names its sealed sets; asked once per page.
let setNames: Record<string, string> | null = null;
export function useSetNames() {
  const [names, setNamesState] = useState(setNames ?? {});
  useEffect(() => {
    if (setNames) return;
    void client.listSealedSets().then((sets) => {
      // Not kept when the read failed, so the next pack screen asks again.
      if (!sets) return;
      setNames = Object.fromEntries(sets.map((s) => [s.setCode, s.name]));
      setNamesState(setNames);
    });
  }, []);
  return names;
}

type Props = {
  pool: SealedPool;
  opened: number;
  /** A pack's cards have come out of the wrapper: count it as opened so a reload never deals it again. */
  onSeen: (packsOpened: number) => void;
  onDone: () => void;
};

export function PackOpening({ pool, opened, onSeen, onDone }: Props) {
  const cards = useCards();
  const names = useSetNames();
  const reduced = useReducedMotion();
  const total = pool.packs.length;
  const [current, setCurrent] = useState(() => Math.min(opened, total - 1));
  const pack = pool.packs[current];
  // Rarity comes from the catalog, which can arrive after the pool.
  const order = useMemo(() => revealOrder(pack.cards), [pack, cards]); // eslint-disable-line react-hooks/exhaustive-deps
  const [stage, setStage] = useState<Stage>(() => (opened >= total ? "done" : "sealed"));
  const [flipped, setFlipped] = useState(() => (opened >= total ? pack.cards.length : 0));
  // Cards already turned when the rest came out at once: those keep still in the summary.
  const [shownBefore, setShownBefore] = useState(() => (opened >= total ? pack.cards.length : 0));
  // The large preview opens on the side away from the card under the pointer.
  const [peek, setPeekState] = useState<{ cardNo: string; left: boolean } | null>(null);
  const setPeek: Peek = (cardNo, x = 0) => setPeekState(cardNo ? { cardNo, left: x > window.innerWidth / 2 } : null);
  const faces = useMemo(() => pool.packs.map((p, i) => packFace(cards, p.setCode ?? pool.setCode ?? "", i)), [cards, pool]);
  const setCode = pack.setCode ?? pool.setCode ?? "";
  const last = current + 1 >= total;

  useEffect(() => preloadArt(pack.cards.map((c) => c.cardNo)), [pack]);
  // The originals are for the card just turned, so only the next two are fetched ahead, and none before the pack is torn.
  useEffect(() => {
    if (stage === "tearing" || stage === "dealt") preloadArt(order.slice(flipped, flipped + 2).map((c) => c.cardNo), true);
  }, [stage, order, flipped]);

  useEffect(() => {
    if (stage !== "tearing") return;
    const t = setTimeout(() => setStage("dealt"), reduced ? 200 : 950);
    return () => clearTimeout(t);
  }, [stage, reduced]);

  const tear = () => {
    if (stage !== "sealed") return;
    onSeen(current + 1);
    cue("tear");
    setStage("tearing");
  };

  const flipNext = () => {
    if (flipped >= order.length) {
      setShownBefore(order.length);
      setStage("done");
      return;
    }
    const card = order[flipped];
    cue("flip");
    const rarity = packRarity(card);
    const sound = rarity === "epic" || rarity === "showcase" ? "reveal-epic" : rarity === "rare" ? "reveal-rare" : rarity === "uncommon" || card.foil ? "reveal-uncommon" : null;
    if (sound) setTimeout(() => cue(sound), reduced ? 0 : 260);
    setFlipped(flipped + 1);
  };

  const revealAll = () => {
    if (stage === "sealed") {
      onSeen(current + 1);
      cue("tear");
    } else cue("flip");
    setShownBefore(stage === "sealed" ? 0 : flipped);
    setFlipped(order.length);
    setStage("done");
  };

  const nextPack = () => {
    setCurrent(current + 1);
    setStage("sealed");
    setFlipped(0);
    setShownBefore(0);
    setPeek(null);
  };

  const advance = () => {
    if (stage === "sealed") tear();
    else if (stage === "dealt") flipNext();
    else if (stage === "done" && !last) nextPack();
  };
  const advanceRef = useRef(advance);
  advanceRef.current = advance;

  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      if (e.repeat || e.metaKey || e.ctrlKey || e.altKey) return;
      if (e.key !== " " && e.key !== "ArrowRight" && e.key !== "Enter") return;
      const target = e.target as HTMLElement | null;
      if (target?.closest("input, textarea, select, [contenteditable]")) return;
      // Space and Enter on a focused button press that button.
      if (e.key !== "ArrowRight" && target?.closest("button")) return;
      e.preventDefault();
      advanceRef.current();
    };
    window.addEventListener("keydown", onKey, true);
    return () => window.removeEventListener("keydown", onKey, true);
  }, []);

  const id = (k: number) => `pk${current}-${k}`;
  const shown = order.slice(0, flipped);
  const top = stage === "dealt" && flipped > 0 ? flipped - 1 : -1;

  return (
    <MotionConfig reducedMotion="user">
      <section className="packs">
        <div className="packs__row" aria-label={`卡包，共 ${total} 包`}>
          {pool.packs.map((p, i) => (
            <span
              key={i}
              className={`packs__mini${i === current ? " is-on" : ""}${i < current || (i === current && stage !== "sealed") ? " is-done" : ""}`}
              style={{ "--tint": faces[i].tint } as CSSProperties}
              title={names[p.setCode ?? pool.setCode ?? ""] ?? p.setCode ?? pool.setCode ?? undefined}
            >
              {faces[i].image && <img src={smallArt(faces[i].image)} alt="" draggable={false} />}
            </span>
          ))}
        </div>

        <LayoutGroup>
          {stage === "done" ? (
            <div className="packs__cards" key={`done-${current}`}>
              {order.map((card, k) => (
                <PulledCard key={id(k)} id={id(k)} card={card} enter={k >= shownBefore ? k - shownBefore : null} reduced={Boolean(reduced)} onPeek={setPeek} />
              ))}
            </div>
          ) : (
            <div className="pull">
              <div className="pull__pile">
                {shown.slice(0, top < 0 ? shown.length : top).map((card, k) => (
                  <motion.figure
                    key={id(k)}
                    layoutId={id(k)}
                    className={`pull__thumb rarity--${packRarity(card)}`}
                    transition={{ duration: 0.45, ease: EASE }}
                    onMouseEnter={(e) => setPeek(card.cardNo, e.clientX)}
                    onMouseLeave={() => setPeek(null)}
                  >
                    <CardFace cardNo={card.cardNo} />
                    {card.foil && <Foil level={foilOf(packRarity(card), true)} />}
                  </motion.figure>
                ))}
              </div>
              <div className="pull__stage">
                <AnimatePresence>
                  {(stage === "sealed" || stage === "tearing") && (
                    <SealedPack
                      key={`pack-${current}`}
                      face={faces[current]}
                      name={names[setCode] ?? setCode}
                      setCode={setCode}
                      tearing={stage === "tearing"}
                      onTear={tear}
                    />
                  )}
                </AnimatePresence>
                {stage !== "sealed" && (
                  <Stack key={`stack-${current}`} count={order.length - flipped} rising={stage === "tearing"} onClick={stage === "dealt" ? flipNext : undefined} />
                )}
                <AnimatePresence>
                  {top >= 0 && <Glow key={`glow-${current}-${top}`} rarity={packRarity(order[top])} />}
                </AnimatePresence>
                {top >= 0 && <Revealed key={id(top)} id={id(top)} card={order[top]} reduced={Boolean(reduced)} onClick={flipNext} />}
              </div>
              <div className="pull__side" />
            </div>
          )}
        </LayoutGroup>

        {/* Distinct keys: a button that changes meaning is a new element, so focus left on it cannot press the new action. */}
        <div className="lobby__row packs__actions">
          {stage === "done" ? (
            last ? (
              <button key="build" className="btn btn--primary" onClick={onDone}>
                开始组牌
              </button>
            ) : (
              <button key="next" className="btn btn--primary" onClick={nextPack}>
                打开第 {current + 2} 包
              </button>
            )
          ) : (
            <button key="all" className="btn" disabled={stage === "tearing"} onClick={revealAll}>
              全部翻开
            </button>
          )}
          {!(stage === "done" && last) && (
            <button key="skip" className="btn btn--ghost" onClick={onDone}>
              跳过，直接组牌
            </button>
          )}
        </div>
        {peek && <PeekImage cardNo={peek.cardNo} className={`db__peek packs__peek${peek.left ? " packs__peek--left" : ""}`} follow="pointed" />}
      </section>
    </MotionConfig>
  );
}

function CardFace({ cardNo, large }: { cardNo: string; large?: boolean }) {
  const info = cardInfo(cardNo);
  const name = <span className="pull__name">{info?.name ?? cardNo}</span>;
  return info?.image ? <Art className="pull__img" src={info.image} alt={info.name} large={large} fallback={name} /> : name;
}

/** The wrapper. Its crimped top tears off along the perforation: click it, or drag across the pack. */
export function SealedPack({ face, name, setCode, tearing, onTear }: { face: Face; name: string; setCode: string; tearing: boolean; onTear: () => void }) {
  const [pull, setPull] = useState(0);
  // Only the finger that began a tear goes on with it.
  const drag = useRef<{ id: number; x: number; width: number; moved: boolean } | null>(null);

  /** How far across the pack the finger has come, 1 being enough to tear it. */
  const pulled = (d: { x: number; width: number }, e: ReactPointerEvent) => Math.min(1, Math.abs(e.clientX - d.x) / (d.width * 0.75));
  const down = (e: ReactPointerEvent<HTMLDivElement>) => {
    if (tearing || drag.current || e.button !== 0) return;
    e.currentTarget.setPointerCapture(e.pointerId);
    drag.current = { id: e.pointerId, x: e.clientX, width: e.currentTarget.getBoundingClientRect().width, moved: false };
  };
  const move = (e: ReactPointerEvent<HTMLDivElement>) => {
    const d = drag.current;
    if (d?.id !== e.pointerId) return;
    const next = pulled(d, e);
    if (Math.abs(e.clientX - d.x) > 6) d.moved = true;
    setPull(next);
    if (next >= 1) {
      drag.current = null;
      onTear();
    }
  };
  const up = (e: ReactPointerEvent<HTMLDivElement>) => {
    const d = drag.current;
    if (d?.id !== e.pointerId) return;
    drag.current = null;
    if (!d.moved || pulled(d, e) > 0.5) onTear();
    else setPull(0);
  };

  return (
    <motion.div
      className={`pack${tearing ? " is-tearing" : ""}${pull > 0 ? " is-pulling" : ""}`}
      style={{ "--tint": face.tint, "--pull": pull } as CSSProperties}
      role="button"
      tabIndex={0}
      aria-label="撕开卡包"
      initial={{ opacity: 0, y: 24, scale: 0.96 }}
      animate={tearing ? { opacity: [1, 1, 0], y: [0, 0, 170], scale: 1 } : { opacity: 1, y: 0, scale: 1 }}
      transition={tearing ? { duration: 0.95, times: [0, 0.45, 1], ease: "easeIn" } : { duration: 0.4, ease: EASE }}
      onPointerDown={down}
      onPointerMove={move}
      onPointerUp={up}
      onPointerCancel={(e) => {
        if (drag.current?.id !== e.pointerId) return;
        drag.current = null;
        setPull(0);
      }}
    >
      <motion.div
        className="pack__top"
        animate={tearing ? { x: 70, y: -110, rotate: -18, opacity: 0 } : { x: 0, y: 0, rotate: 0, opacity: 1 }}
        transition={{ duration: 0.45, ease: EASE }}
      >
        <i className="pack__tear" />
      </motion.div>
      <span className="pack__light" />
      <div className="pack__body">
        <div className="pack__art">{face.image && <img src={face.image} alt="" draggable={false} />}</div>
        <p className="pack__title">
          <b>{name}</b>
          {name !== setCode && <small>{setCode}</small>}
        </p>
      </div>
      <div className="pack__bottom" />
    </motion.div>
  );
}

/** The face-down cards still to turn; while the wrapper tears they slide up out of it. */
function Stack({ count, rising, onClick }: { count: number; rising: boolean; onClick?: () => void }) {
  if (count <= 0) return null;
  const layers = Math.min(count, 6);
  return (
    <motion.div
      className={`pull__stack${onClick ? " is-live" : ""}`}
      role={onClick ? "button" : undefined}
      tabIndex={onClick ? 0 : undefined}
      aria-label={onClick ? "翻开下一张" : undefined}
      onClick={onClick}
      initial={rising ? { y: "40%", opacity: 0 } : false}
      animate={{ y: rising ? ["40%", "-26%", "0%"] : "0%", opacity: 1 }}
      transition={rising ? { duration: 0.95, times: [0, 0.5, 1], ease: EASE, opacity: { duration: 0.15 } } : { duration: 0.3 }}
    >
      {Array.from({ length: layers }, (_, i) => (
        <span key={i} className="pull__back card__back" style={{ transform: `translate(${(layers - 1 - i) * -1.5}px, ${(layers - 1 - i) * 1.5}px)` }} />
      ))}
    </motion.div>
  );
}

/** The card just turned, lying on the stack; the next click lays it aside and turns the next. */
function Revealed({ id, card, reduced, onClick }: { id: string; card: SealedPackCard; reduced: boolean; onClick: () => void }) {
  const rarity = packRarity(card);
  const level = useShine(foilOf(rarity, card.foil));
  const face = useFoil(Boolean(level), "itself");
  return (
    <motion.div
      layoutId={id}
      className={`pull__card rarity--${rarity}`}
      transition={{ duration: 0.45, ease: EASE }}
      role="button"
      tabIndex={0}
      aria-label={`${cardInfo(card.cardNo)?.name ?? card.cardNo}，翻开下一张`}
      onClick={onClick}
    >
      <motion.div
        className="pull__flip"
        initial={reduced ? { opacity: 0 } : { rotateY: 180, y: 0, scale: 1 }}
        animate={reduced ? { opacity: 1 } : { rotateY: 0, y: [0, -28, 0], scale: [1, 1.1, 1] }}
        transition={{ duration: reduced ? 0.25 : 0.6, ease: EASE }}
      >
        <span className="pull__back card__back" />
        <span ref={face} className={`pull__face${level ? " foiled" : ""}`}>
          <CardFace cardNo={card.cardNo} large />
          <Foil level={level} />
        </span>
      </motion.div>
    </motion.div>
  );
}

/** The light behind a turned card: none for commons, a faint halo, gold rays, violet rays, or both. */
function Glow({ rarity }: { rarity: CardRarity }) {
  if (rarity === "common") return null;
  const rays = rarity !== "uncommon";
  return (
    <motion.div
      className={`pull__glow pull__glow--${rarity}`}
      initial={{ opacity: 0, scale: 0.6 }}
      animate={{ opacity: 1, scale: 1 }}
      exit={{ opacity: 0, transition: { duration: 0.25 } }}
      transition={{ duration: 0.6, delay: 0.18, ease: EASE }}
    >
      {rays && <span className="pull__rays" />}
      {rays && <span className="pull__burst" />}
    </motion.div>
  );
}

/** One card of an opened pack's summary; cards turned all at once flip in one after another. */
function PulledCard({ id, card, enter, reduced, onPeek }: { id: string; card: SealedPackCard; enter: number | null; reduced: boolean; onPeek: Peek }) {
  const flip = enter !== null && !reduced;
  return (
    <motion.figure
      layoutId={id}
      className={`packs__card rarity--${packRarity(card)}`}
      initial={enter === null ? false : reduced ? { opacity: 0 } : { opacity: 0, rotateY: 80, y: 16 }}
      animate={{ opacity: 1, rotateY: 0, y: 0 }}
      transition={{ duration: flip ? 0.4 : 0.45, delay: enter === null ? 0 : enter * (reduced ? 0.02 : 0.06), ease: EASE }}
      onMouseEnter={(e) => onPeek(card.cardNo, e.clientX)}
      onMouseLeave={() => onPeek(null)}
    >
      <CardFace cardNo={card.cardNo} />
      {card.foil && <Foil level={foilOf(packRarity(card), true)} />}
    </motion.figure>
  );
}
