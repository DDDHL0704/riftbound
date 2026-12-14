import type { MouseEvent } from "react";
import { cardInfo, cardName } from "../game/cards";
import type { GameObject } from "../game/types";
import { Art } from "./Art";
import { holdToRead, type CardMark, type HoverHandler } from "./Card";

type Props = {
  object: GameObject;
  marks?: CardMark[];
  badge?: number;
  onClick?: (e: MouseEvent) => void;
  onHover?: HoverHandler;
};

/**
 * Equipment attached to a unit, pinned across the unit's lower card as a tag: the gear's art and name, so it reads
 * as belonging to that unit without covering its corner numbers. The full card shows on hover; when the gear can act
 * or be chosen the tag lights up like a card would and a click acts on it.
 */
export function GearTag({ object, marks = [], badge, onClick, onHover }: Props) {
  const info = cardInfo(object.cardNo);
  const name = info?.name ?? cardName(object.cardNo);
  const cls = [
    "gear-tag",
    object.isExhausted ? "gear-tag--exhausted" : "",
    onClick ? "gear-tag--interactive" : "",
    ...marks.filter(Boolean).map((m) => `gear-tag--${m}`),
  ]
    .filter(Boolean)
    .join(" ");
  return (
    <button
      type="button"
      className={cls}
      onClick={onClick}
      // Not `disabled`, so the gear can still be previewed on hover.
      aria-disabled={onClick ? undefined : true}
      tabIndex={onClick ? undefined : -1}
      aria-label={`装备 ${name}${object.isExhausted ? "（已横置）" : ""}`}
      onMouseEnter={(e) => onHover?.(object.cardNo ?? null, object, e.currentTarget.getBoundingClientRect())}
      onMouseLeave={() => onHover?.(null)}
      {...holdToRead(object.cardNo, object)}
    >
      <span className="gear-tag__art">{info?.image && <Art src={info.image} lazy fallback={null} />}</span>
      <span className="gear-tag__name">{name}</span>
      {badge != null && <b className="gear-tag__badge">{badge}</b>}
    </button>
  );
}
