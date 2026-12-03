import type { CSSProperties, MouseEvent, PointerEvent } from "react";
import { motion } from "motion/react";
import { cardInfo, COLOR_HEX, keywordReminder, tokenizeEffect } from "../game/cards";
import type { GameObject } from "../game/types";
import { Art } from "./Art";

/** paytap / payrecycle: a rune the play being looked at will exhaust or recycle (a preview, nothing sent yet). */
/** linked: the same card is under the pointer in the decision box or on the board, so the two can be matched. */
/** blocked: a hand card that cannot be played now; clicking it says why. */
export type CardMark = "selected" | "legal" | "linked" | "playable" | "autopay" | "blocked" | "attacking" | "defending" | "dragging" | "recent" | "paytap" | "payrecycle" | null;

const BOON_TAG = "增益";

/** Boons on a unit, each +1 might: the server's count (#491), else 1 when only the 增益 tag is present. */
function boonCountOf(object?: GameObject) {
  if (!object) return 0;
  if (typeof object.boonCount === "number") return object.boonCount;
  return object.tags?.includes(BOON_TAG) ? 1 : 0;
}

/** Stunned for this turn: the server marks it with the STUNNED turn effect (or the 眩晕 tag on older states). */
export function isStunned(object?: GameObject) {
  return Boolean(object && ((object.untilEndOfTurnEffects as string[] | undefined)?.includes("STUNNED") || object.tags?.includes("眩晕")));
}

export type HoverHandler = (cardNo: string | null, object?: GameObject, rect?: DOMRect) => void;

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
};

const SPRING = { type: "spring", stiffness: 520, damping: 42, mass: 0.8 } as const;

export function Card({ cardNo, object, size = "board", faceDown, peek, marks = [], onClick, onPointerDown, onHover, style, title, animate = true, badge }: CardProps) {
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
  const landscape = !hidden && info?.category === "战场";
  const cls = [
    "card",
    `card--${size}`,
    hidden ? "card--back" : "",
    peek ? "card--peek" : "",
    exhausted ? "card--exhausted" : "",
    onClick ? "card--interactive" : "",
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
        onPointerDown={onPointerDown}
        // Not `disabled`: a disabled button gets no mouse events, so its card could not be previewed.
        aria-disabled={!onClick && !onPointerDown ? true : undefined}
        tabIndex={!onClick && !onPointerDown ? -1 : undefined}
        title={title ?? (hidden ? "背面朝上" : undefined)}
        onMouseEnter={(e) => onHover?.(hidden ? null : no, object, e.currentTarget.getBoundingClientRect())}
        onMouseLeave={() => onHover?.(null)}
        aria-label={hidden ? "背面朝上的卡牌" : info?.name ?? no ?? "卡牌"}
      >
        {hidden ? (
          <span className="card__back" />
        ) : info?.image ? (
          <Art className="card__art" src={info.image} lazy fallback={<CardFallback name={info.name ?? no} cost={info.cost} />} />
        ) : (
          <CardFallback name={info?.name ?? no} cost={info?.cost} />
        )}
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
export function PeekImage({ cardNo, className }: { cardNo: string | null; className: string }) {
  const info = cardInfo(cardNo);
  if (!info?.image) return null;
  if (info.category !== "战场") return <img className={className} src={info.image} alt={info.name} />;
  return (
    <div className={`${className} peek--landscape`}>
      <img src={info.image} alt={info.name} />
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
  const landscape = info.category === "战场";
  const width = landscape ? 392 : 280;
  const height = landscape ? 280 : Math.round(width * 1.398);
  const gap = 18;
  const vw = window.innerWidth;
  const vh = window.innerHeight;
  const spine = parseFloat(getComputedStyle(document.documentElement).getPropertyValue("--spine-w")) || 60;
  const left = docked ? spine + 24 : rect.right + gap + width < vw - 8 ? rect.right + gap : Math.max(8, rect.left - gap - width);
  const top = docked
    ? Math.max(8, Math.min(vh * 0.42 - height / 2, vh - height - 8))
    : Math.min(Math.max(8, rect.top + rect.height / 2 - height / 2), vh - height - 8);
  const unit = object?.tags?.includes("CARD_TYPE:UNIT");
  // Keywords on this card that the catalog explains, shown in a column on whichever side has room.
  const keywords = [...new Set(tokenizeEffect(info.effect ?? "").flatMap((t) => (t.kind === "keyword" ? [t.text] : [])))]
    .map((k) => ({ k, text: keywordReminder(k) }))
    .filter((g): g is { k: string; text: string } => Boolean(g.text));
  const glossW = 220;
  const glossSide = left + width + 10 + glossW <= vw - 8 ? "right" : left - 10 - glossW >= 8 ? "left" : null;
  return (
    <motion.aside
      className="hoverpreview"
      style={{ left, top, width }}
      initial={{ opacity: 0, scale: 0.94, y: 6 }}
      animate={{ opacity: 1, scale: 1, y: 0 }}
      transition={{ duration: 0.14, ease: "easeOut" }}
      aria-hidden
    >
      <div className={`hoverpreview__face${landscape ? " hoverpreview__face--landscape" : ""}`}>
        {info.image ? (
          <Art src={info.image} fallback={<div className="hoverpreview__fallback">{info.name}</div>} />
        ) : (
          <div className="hoverpreview__fallback">{info.name}</div>
        )}
        {info.errata && info.effect && (
          <p className="hoverpreview__errata">
            <b>中国区勘误</b>
            <EffectText text={info.effect} />
          </p>
        )}
      </div>
      {object && (unit || object.damage > 0 || object.isExhausted || object.isEmpowered || boonCountOf(object) > 0 || isStunned(object)) && (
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
          {boonCountOf(object) > 0 && (
            <span className="hoverpreview__boon">{boonCountOf(object) > 1 ? `增益 ×${boonCountOf(object)}` : "拥有增益"}</span>
          )}
          {object.isEmpowered && <span>强化 {object.empowermentCount ?? 1} 层</span>}
        </p>
      )}
      {note && <p className="hoverpreview__note">{note}</p>}
      {keywords.length > 0 && glossSide && (
        <dl className={`gloss gloss--${glossSide}`} style={{ width: glossW }}>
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
    </motion.aside>
  );
}
