import { useEffect, type CSSProperties, type MouseEvent, type PointerEvent } from "react";
import { motion } from "motion/react";
import { cardInfo, COLOR_HEX, keywordReminder, liesDown, tokenizeEffect } from "../game/cards";
import { boonCountOf, isStunned, wardsOf } from "../game/fieldMight";
import { foilOf } from "../game/foil";
import type { CardInfo, GameObject } from "../game/types";
import { Art, LargeArt } from "./Art";
import { Foil, useFoil, useShine, type Follow } from "./Foil";
import { atRest } from "./fx/camera";

/** paytap / payrecycle: a rune the play being looked at will exhaust or recycle (a preview, nothing sent yet). */
/** linked: the same card is under the pointer in the decision box or on the board, so the two can be matched. */
/** blocked: a hand card that cannot be played now; clicking it says why. */
export type CardMark = "selected" | "legal" | "linked" | "playable" | "autopay" | "nudge" | "blocked" | "attacking" | "defending" | "dragging" | "recent" | "paytap" | "payrecycle" | null;

/** `from` is the element the pointer is on: the enlarged card stands beside it, and goes when the pointer or `from` does. */
export type HoverHandler = (cardNo: string | null, object?: GameObject, from?: Element) => void;

/**
 * What the enlarged card stands beside: the hovered card, or the whole decision box while that waits at the table's
 * edge, so its other cards and buttons stay in sight. There the room is on the left, the log is right behind the box.
 */
export function previewAnchor(el: Element): DOMRect {
  const at = atRest(el);
  const box = el.closest(".decide.is-side");
  return box ? new DOMRect(box.getBoundingClientRect().x, at.y, window.innerWidth, at.height) : at;
}

/**
 * Touch has no hover, and a scaled-down table leaves the beside-the-card preview tiny. Holding a previewable card
 * opens it large (CardZoom, mounted by the table); the tap that ends the hold does nothing else, and a finger that
 * moves first (a drag, a scroll) cancels it.
 */
export type CardZoomTarget = { cardNo: string; object?: GameObject; from: Element };
let zoomTo: ((z: CardZoomTarget) => void) | null = null;
/** The finger that holds a card open. It turns the card then (Foil.tsx) and must not scroll the page: a scroll would take it away. */
let holding = false;
/** Cards open large. With none left the page scrolls again, though the finger may still be down: its card can leave play under it. */
let zooms = 0;
export function listenCardZoom(fn: (z: CardZoomTarget) => void) {
  zoomTo = fn;
  const keep = (e: TouchEvent) => {
    if (holding && zooms > 0 && e.cancelable) e.preventDefault();
  };
  // No finger is left on the screen, whatever the browser said or did not say of the one that held the card.
  const free = (e: TouchEvent) => {
    if (!e.touches.length) holding = false;
  };
  // There all along, not only once a card is open: Safari asks nobody who was not listening as the finger came down.
  window.addEventListener("touchmove", keep, { passive: false });
  window.addEventListener("touchend", free);
  window.addEventListener("touchcancel", free);
  return () => {
    window.removeEventListener("touchmove", keep);
    window.removeEventListener("touchend", free);
    window.removeEventListener("touchcancel", free);
    holding = false;
    if (zoomTo === fn) zoomTo = null;
  };
}
const HOLD_MS = 450;
/** So many pixels of the screen, in the page's own: a phone shows the table scaled down, and a finger is as big as ever. */
export const onScreen = (px: number) => px / (window.visualViewport?.scale ?? 1);
/** How far a finger strays and still holds the card it is on. */
export const holdSlop = () => onScreen(10);
let lastTouchDown = 0;

/** Touch handlers for anything that previews a card on hover (cards, gear tags, battlefields); `from` is that thing, if not the element they are put on. */
export function holdToRead(cardNo: string | null | undefined, object?: GameObject, from?: Element) {
  return {
    onPointerDown: (e: PointerEvent | globalThis.PointerEvent) => {
      // A second finger beside one that is down makes a pinch, which reads nothing.
      if (e.pointerType === "touch" && e.isPrimary && cardNo) holdToZoom(e, { cardNo, object, from: from ?? (e.currentTarget as Element) });
    },
    // A long press opens the zoom, not the system menu.
    onContextMenu: (e: MouseEvent) => {
      if (Date.now() - lastTouchDown < 1500) e.preventDefault();
    },
  };
}

function holdToZoom(e: PointerEvent | globalThis.PointerEvent, target: CardZoomTarget) {
  lastTouchDown = Date.now();
  if (!zoomTo) return;
  const { pointerId, clientX: x0, clientY: y0 } = e;
  let open = false;
  const stop = () => {
    if (open) holding = false;
    window.clearTimeout(timer);
    window.removeEventListener("pointermove", move);
    window.removeEventListener("pointerup", end);
    window.removeEventListener("pointercancel", end);
    window.removeEventListener("pointerdown", another);
    document.removeEventListener("visibilitychange", away);
  };
  // A second finger, or the page out of sight: what was not read yet is not going to be.
  const another = (d: globalThis.PointerEvent) => {
    if (!open && d.pointerId !== pointerId) stop();
  };
  const away = () => {
    if (!open) stop();
  };
  const move = (m: globalThis.PointerEvent) => {
    if (!open && m.pointerId === pointerId && Math.hypot(m.clientX - x0, m.clientY - y0) > holdSlop()) stop();
  };
  const end = (u: globalThis.PointerEvent) => {
    if (u.pointerId !== pointerId) return;
    stop();
    // Where the browser took the finger over there is no lift, and no click follows.
    if (open && u.type === "pointerup") swallowClick();
  };
  const timer = window.setTimeout(() => {
    open = holding = true;
    zoomTo?.(target);
  }, HOLD_MS);
  window.addEventListener("pointermove", move);
  window.addEventListener("pointerup", end);
  window.addEventListener("pointercancel", end);
  window.addEventListener("pointerdown", another);
  document.addEventListener("visibilitychange", away);
}

/** The click that follows the lift belongs to the hold or the drag, not to the card. If none comes, the next press or key ends the wait: its own click counts. */
export function swallowClick() {
  const done = new AbortController();
  const swallow = (c: Event) => {
    c.preventDefault();
    c.stopPropagation();
    done.abort();
  };
  const listen = { capture: true, signal: done.signal };
  window.addEventListener("click", swallow, listen);
  for (const next of ["pointerdown", "keydown"]) window.addEventListener(next, () => done.abort(), listen);
}

type CardProps = {
  cardNo?: string | null;
  object?: GameObject;
  size?: "hand" | "board" | "hero" | "mini" | "rune";
  faceDown?: boolean;
  /** Face-down to everyone else, but this viewer knows the card (own standby). */
  peek?: boolean;
  marks?: CardMark[];
  onClick?: (e: MouseEvent) => void;
  onPointerDown?: (e: PointerEvent) => void;
  onHover?: HoverHandler;
  style?: CSSProperties;
  title?: string;
  /** Lets the same object animate between zones (hand → base → battlefield). */
  animate?: boolean;
  /** Tells apart offered cards that look the same; the decision box and the board show the same number. */
  badge?: number;
  /** Shown wider than on the table (the pile viewer). */
  large?: boolean;
};

const SPRING = { type: "spring", stiffness: 520, damping: 42, mass: 0.8 } as const;

export function Card({ cardNo, object, size = "board", faceDown, peek, marks = [], onClick, onPointerDown, onHover, style, title, animate = true, badge, large }: CardProps) {
  const no = cardNo ?? object?.cardNo ?? null;
  const info = cardInfo(no);
  const hidden = !peek && (faceDown || object?.isFaceDown || !no);
  const exhausted = Boolean(object?.isExhausted);
  const power = object?.effectivePower ?? info?.power;
  const showStats = size !== "mini" && size !== "rune" && object && object.tags?.includes("CARD_TYPE:UNIT");
  const buffed = object && object.effectivePower !== object.basePower;
  const boons = boonCountOf(object);
  const stunned = !hidden && isStunned(object);
  // Battlefield scans are portrait with the text turned; a battlefield offered as a card lies down to read upright.
  const landscape = !hidden && liesDown(info);
  const read = holdToRead(no, object);
  const cls = [
    "card",
    `card--${size}`,
    hidden ? "card--back" : "",
    peek ? "card--peek" : "",
    exhausted ? "card--exhausted" : "",
    onClick ? "card--interactive" : "",
    onPointerDown ? "card--grab" : "",
    ...marks.filter(Boolean).map((m) => `card--${m}`),
  ].join(" ");

  return (
    <motion.div
      layout={animate ? "position" : false}
      layoutId={animate && object ? object.objectId : undefined}
      transition={SPRING}
      className={`card-slot card-slot--${size}${exhausted ? " card-slot--exhausted" : ""}${landscape ? " card-slot--landscape" : ""}${stunned ? " card-slot--stunned" : ""}`}
      style={style}
    >
      <button
        type="button"
        className={cls}
        onClick={onClick}
        onPointerDown={(e) => {
          onPointerDown?.(e);
          if (onHover && !hidden) read.onPointerDown(e);
        }}
        onContextMenu={read.onContextMenu}
        // Not `disabled`: a disabled button gets no mouse events, so its card could not be previewed.
        aria-disabled={!onClick && !onPointerDown ? true : undefined}
        tabIndex={!onClick && !onPointerDown ? -1 : undefined}
        title={title ?? (hidden ? "背面朝上" : undefined)}
        onMouseEnter={(e) => onHover?.(hidden ? null : no, object, e.currentTarget)}
        onMouseLeave={() => onHover?.(null)}
        aria-label={hidden ? "背面朝上的卡牌" : info?.name ?? no ?? "卡牌"}
      >
        {hidden ? (
          <span className="card__back" />
        ) : info?.image ? (
          <Art className="card__art" src={info.image} lazy large={large} fallback={<CardFallback name={info.name ?? no} cost={info.cost} />} />
        ) : (
          <CardFallback name={info?.name ?? no} cost={info?.cost} />
        )}
        {/* Seen on the hand card under the mouse; a card on the table never shines, or the whole table would. */}
        {size === "hand" && !hidden && info?.image && <Foil level={foilOf(info.rarity)} />}
        {peek && <span className="card__ribbon">待命</span>}
      </button>
      {/* Outside the card face: an exhausted card turns sideways, its numbers stay upright at the slot's corners. */}
      {showStats && !hidden && <span className={`card__power${buffed ? " card__power--changed" : ""}`}>{power}</span>}
      {object && object.damage > 0 && <span className="card__damage">{object.damage}</span>}
      {badge != null && <span className="card__badge">{badge}</span>}
      {boons > 0 && !hidden && (
        <span className={`card__boon${boons > 1 ? " card__boon--many" : ""}`} title={`拥有 ${boons} 个增益（每个 +1 战力）`}>
          益{boons > 1 ? `×${boons}` : ""}
        </span>
      )}
      {object?.isEmpowered && !hidden && (
        <span className="card__empower" title={`强化 ${object.empowermentCount ?? 1} 层`}>
          强{(object.empowermentCount ?? 1) > 1 ? `×${object.empowermentCount}` : ""}
        </span>
      )}
      {stunned && (
        <span className="card__stun" title={keywordReminder("眩晕") ?? "眩晕"} aria-label="眩晕">
          <svg viewBox="0 0 24 24" aria-hidden>
            <path d="M12 12m-2.2 0a2.2 2.2 0 1 0 4.4 0a4.4 4.4 0 1 0 -8.8 0a6.6 6.6 0 1 0 13.2 0" />
          </svg>
        </span>
      )}
    </motion.div>
  );
}

/**
 * The large image a card list shows beside itself while the pointer is on a card (deck builder, sealed pool, deck
 * preview). A battlefield lies down so its text reads upright.
 */
/** `info` stands in for the catalog's entry, for a card that is not in it (the gallery's preview cards). */
export function PeekImage({ cardNo, className, info = cardInfo(cardNo), follow = "itself" }: { cardNo: string | null; className: string; info?: CardInfo; follow?: Follow }) {
  const level = useShine(foilOf(info?.rarity));
  const ref = useFoil(Boolean(level && info?.image), follow);
  if (!info?.image) return null;
  return (
    <div ref={ref} className={`${className} peek${liesDown(info) ? " peek--landscape" : ""}${level ? " foiled" : ""}`}>
      <LargeArt src={info.image} alt={info.name} draggable={false} />
      <Foil level={level} />
    </div>
  );
}

function CardFallback({ name, cost }: { name?: string | null; cost?: number }) {
  return (
    <span className="card__fallback">
      <span className="card__fallback-name">{name}</span>
      {cost != null && <span className="card__fallback-cost">{cost}</span>}
    </span>
  );
}

export function EffectText({ text }: { text: string }) {
  return (
    <span className="effect">
      {tokenizeEffect(text).map((t, i) => {
        switch (t.kind) {
          case "text":
            return <span key={i}>{t.text}</span>;
          case "mana":
            return (
              <span key={i} className="sym sym--mana">
                {t.value}
              </span>
            );
          case "might":
            return (
              <span key={i} className="sym sym--might" title="战力">
                战力
              </span>
            );
          case "power":
            return <span key={i} className="sym sym--power" title="符能" style={{ background: t.color ? COLOR_HEX[t.color] : undefined }} />;
          case "exhaust":
            return (
              <span key={i} className="sym sym--exhaust" title="横置">
                ⟳
              </span>
            );
          case "keyword":
            return (
              <span key={i} className="sym sym--keyword">
                {t.text}
              </span>
            );
        }
      })}
    </span>
  );
}

/**
 * Large card image beside the hovered card, kept inside the viewport. A card in the hand reads at a fixed place
 * at the board's left edge instead (`docked`): beside the hand it would cover the runes the play is about to use.
 * `note` is one sentence under the card, e.g. why a hand card cannot be played now.
 */
export function HoverPreview({ cardNo, object, rect, docked, note }: { cardNo: string; object?: GameObject; rect?: DOMRect; docked?: boolean; note?: string }) {
  const info = cardInfo(cardNo);
  if (!info || !rect) return null;
  // Battlefield scans are portrait with the text turned clockwise; preview them lying down so they read upright.
  const landscape = liesDown(info);
  const width = landscape ? 392 : 280;
  const height = landscape ? 280 : Math.round(width * 1.398);
  const gap = 18;
  const vw = window.innerWidth;
  const vh = window.innerHeight;
  const spine = parseFloat(getComputedStyle(document.documentElement).getPropertyValue("--spine-w")) || 60;
  const onLeft = !docked && rect.right + gap + width >= vw - 8;
  const left = docked ? spine + 24 : onLeft ? Math.max(8, rect.left - gap - width) : rect.right + gap;
  const top = docked
    ? Math.max(8, Math.min(vh * 0.42 - height / 2, vh - height - 8))
    : Math.min(Math.max(8, rect.top + rect.height / 2 - height / 2), vh - height - 8);
  // Keywords on this card that the catalog explains, shown in a column on whichever side has room, first the one away
  // from what is hovered.
  const keywords = keywordsOf(info.effect);
  const glossW = 220;
  const room = { left: left - 10 - glossW >= 8, right: left + width + 10 + glossW <= vw - 8 };
  const glossSide = (onLeft ? (["left", "right"] as const) : (["right", "left"] as const)).find((side) => room[side]);
  return (
    <motion.aside
      className="hoverpreview"
      style={{ left, top, width }}
      initial={{ opacity: 0, scale: 0.94, y: 6 }}
      animate={{ opacity: 1, scale: 1, y: 0 }}
      transition={{ duration: 0.14, ease: "easeOut" }}
      aria-hidden
    >
      <PreviewFace cardNo={cardNo} follow="pointed" />
      <PreviewState object={object} />
      {note && <p className="hoverpreview__note">{note}</p>}
      {keywords.length > 0 && glossSide && <Gloss keywords={keywords} className={`gloss--${glossSide}`} style={{ width: glossW }} />}
    </motion.aside>
  );
}

/** A card opened large by a long press on touch; any tap closes it. */
export function CardZoom({ cardNo, object, onClose }: { cardNo: string; object?: GameObject; onClose: () => void }) {
  const info = cardInfo(cardNo);
  useEffect(() => {
    zooms++;
    return () => void zooms--;
  }, []);
  if (!info) return null;
  const keywords = keywordsOf(info.effect);
  return (
    <motion.div
      className={`cardzoom${liesDown(info) ? " cardzoom--landscape" : ""}`}
      role="dialog"
      aria-label={info.name}
      onClick={onClose}
      initial={{ opacity: 0 }}
      animate={{ opacity: 1 }}
      exit={{ opacity: 0 }}
      transition={{ duration: 0.14 }}
    >
      <motion.div className="cardzoom__card" initial={{ scale: 0.92 }} animate={{ scale: 1 }} transition={{ duration: 0.16, ease: "easeOut" }}>
        <PreviewFace cardNo={cardNo} follow="held" />
        <PreviewState object={object} />
      </motion.div>
      {keywords.length > 0 && <Gloss keywords={keywords} className="gloss--zoom" />}
    </motion.div>
  );
}

function keywordsOf(effect?: string | null) {
  return [...new Set(tokenizeEffect(effect ?? "").flatMap((t) => (t.kind === "keyword" ? [t.text] : [])))]
    .map((k) => ({ k, text: keywordReminder(k) }))
    .filter((g): g is { k: string; text: string } => Boolean(g.text));
}

function Gloss({ keywords, className, style }: { keywords: { k: string; text: string }[]; className: string; style?: CSSProperties }) {
  return (
    <dl className={`gloss ${className}`} style={style}>
      {keywords.map((g) => (
        <div key={g.k}>
          <dt>{g.k}</dt>
          <dd>
            <EffectText text={g.text} />
          </dd>
        </div>
      ))}
    </dl>
  );
}

// Battlefield scans are portrait with the text turned clockwise; they lie down so they read upright.
function PreviewFace({ cardNo, follow }: { cardNo: string; follow: Follow }) {
  const info = cardInfo(cardNo);
  const level = useShine(info?.image ? foilOf(info.rarity) : null);
  const ref = useFoil(Boolean(level), follow);
  if (!info) return null;
  return (
    <div ref={ref} className={`hoverpreview__face${liesDown(info) ? " hoverpreview__face--landscape" : ""}${level ? " foiled" : ""}`}>
      {info.image ? (
        <Art src={info.image} large fallback={<div className="hoverpreview__fallback">{info.name}</div>} />
      ) : (
        <div className="hoverpreview__fallback">{info.name}</div>
      )}
      <Foil level={level} />
      {info.errata && info.effect && (
        <p className="hoverpreview__errata">
          <b>中国区勘误</b>
          <EffectText text={info.effect} />
        </p>
      )}
    </div>
  );
}

/** What has changed on this object: might, damage, exhausted, stunned, damage it wards off, boons, empowerment. */
function PreviewState({ object }: { object?: GameObject }) {
  const unit = object?.tags?.includes("CARD_TYPE:UNIT");
  if (!object || !(unit || object.damage > 0 || object.isExhausted || object.isEmpowered || boonCountOf(object) > 0 || isStunned(object))) return null;
  return (
    <p className="hoverpreview__state">
      {unit && (
        <span>
          战力 <b>{object.effectivePower}</b>
          {object.effectivePower !== object.basePower && <i>（基础 {object.basePower}）</i>}
        </span>
      )}
      {object.damage > 0 && <span className="hoverpreview__dmg">已受 {object.damage} 点伤害</span>}
      {object.isExhausted && <span>已横置</span>}
      {isStunned(object) && <span className="hoverpreview__dmg">眩晕</span>}
      {wardsOf(object) > 0 && <span>抵挡{wardsOf(object) > 1 ? `接下来 ${wardsOf(object)} 次` : "下一次"}伤害</span>}
      {boonCountOf(object) > 0 && (
        <span className="hoverpreview__boon">{boonCountOf(object) > 1 ? `增益 ×${boonCountOf(object)}` : "拥有增益"}</span>
      )}
      {object.isEmpowered && <span>强化 {object.empowermentCount ?? 1} 层</span>}
    </p>
  );
}
