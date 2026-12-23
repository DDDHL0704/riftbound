import type { MouseEvent } from "react";
import { AnimatePresence, motion } from "motion/react";
import { MIDSIZE_LARGE } from "../../game/art";
import { cardInfo, cardName } from "../../game/cards";
import type { GameObject } from "../../game/types";
import { Art } from "../Art";

/** The opponent's opening hand as card backs: `gen` counts how often each slot was swapped. */
export type OpponentMulligan = { count: number; choosing: boolean; gen: Record<number, number> };

/**
 * Opening-hand mulligan, laid out like a card table: the opponent's backs along the top, the
 * player's hand large in the middle. Pick up to the allowed number of cards to swap, then keep or swap.
 * `order` says who takes the first turn, which decides what is worth keeping.
 *
 * The panel stays up until both players are done, so each sees the other's exchange. A card set
 * aside turns face down and sinks into the deck; the card drawn for it (`fresh`) rises into the
 * same slot and turns face up. The opponent's swapped backs leave and come back the same way; only
 * their slots are public, never the cards.
 */
export function MulliganPanel({
  hand,
  objects,
  mulligan,
  pending,
  order,
  choosing,
  swapping,
  waiting,
  fresh,
  opponent,
  onCard,
  onSubmit,
}: {
  hand: string[];
  objects: Record<string, GameObject>;
  mulligan: string[];
  pending: boolean;
  order?: string;
  choosing: boolean;
  swapping: boolean;
  waiting: boolean;
  fresh: string[];
  opponent: OpponentMulligan;
  onCard: (id: string) => (e: MouseEvent) => void;
  onSubmit: () => void;
}) {
  return (
    <motion.div className="mulligan" initial={{ opacity: 0 }} animate={{ opacity: 1 }} exit={{ opacity: 0 }} onClick={(e) => e.stopPropagation()}>
      <div className={`mulligan__opp${opponent.choosing ? " is-choosing" : ""}`} aria-label={`对手起手 ${opponent.count} 张`}>
        {Array.from({ length: opponent.count }, (_, i) => (
          <span key={i} className="mulligan__slot" style={{ ["--i" as string]: i }}>
            <AnimatePresence initial={false}>
              <motion.span
                key={opponent.gen[i] ?? 0}
                className={`mulligan__back card__back${opponent.gen[i] ? " is-new" : ""}`}
                initial={{ opacity: 0, y: -70, rotate: -8 }}
                animate={{ opacity: 1, y: 0, rotate: 0, transition: { delay: 0.6, duration: 0.5, ease: "easeOut" } }}
                exit={{ opacity: 0, y: -70, rotate: 8, transition: { duration: 0.45, ease: "easeIn" } }}
              />
            </AnimatePresence>
          </span>
        ))}
      </div>
      <h2 className="mulligan__title">起手调度</h2>
      {order && <p className="mulligan__order">{order}</p>}
      <div className="mulligan__cards">
        <AnimatePresence mode="popLayout">
          {hand.map((id, i) => {
            const o = objects[id];
            const swap = mulligan.includes(id);
            const drawn = fresh.indexOf(id);
            const image = cardInfo(o?.cardNo)?.image;
            // The outer layer moves and fades; the inner card only turns over. Fading the card that turns
            // would flatten its two faces into one plane and show a mirrored face instead of the back.
            return (
              <motion.div
                key={id}
                layout
                className="mulligan__place"
                initial={drawn >= 0 ? { opacity: 0, y: 260, scale: 0.7 } : { opacity: 0, y: 30, rotate: (i - 1.5) * 4 }}
                animate={
                  drawn >= 0
                    ? { opacity: 1, y: 0, scale: 1, transition: { duration: 0.55, delay: 0.55 + drawn * 0.16, ease: "easeOut" } }
                    : { opacity: 1, y: swap ? 14 : 0, rotate: 0, scale: 1 }
                }
                // Only a card set aside ever leaves while the panel is up: it sinks into the deck.
                exit={{ opacity: [1, 1, 0], y: [14, 14, 260], scale: [1, 1, 0.7], transition: { duration: 0.75, times: [0, 0.2, 1], ease: "easeIn" } }}
                transition={{ delay: swapping ? 0 : i * 0.06, type: "spring", stiffness: 260, damping: 22 }}
              >
                <motion.button
                  className={`mulligan__card${swap && !swapping ? " is-swap" : ""}${drawn >= 0 ? " is-new" : ""}`}
                  initial={drawn >= 0 ? { rotateY: 180 } : false}
                  animate={
                    drawn >= 0
                      ? { rotateY: 0, transition: { duration: 0.5, delay: 1.1 + drawn * 0.16, ease: "easeInOut" } }
                      : { rotateY: swap && swapping ? 180 : 0, transition: { duration: 0.45, ease: "easeInOut" } }
                  }
                  onClick={choosing ? onCard(id) : undefined}
                  aria-pressed={swap}
                  aria-label={`${cardName(o?.cardNo)}${swap ? "（换掉）" : ""}`}
                  data-card-no={o?.cardNo ?? undefined}
                  data-object-id={id}
                >
                  <span className="mulligan__face">{image ? <Art src={image} large={MIDSIZE_LARGE} fallback={<span>{cardName(o?.cardNo)}</span>} /> : <span>{cardName(o?.cardNo)}</span>}</span>
                  <span className="mulligan__face mulligan__face--back card__back" />
                  {swap && !swapping && <span className="mulligan__mark">换掉</span>}
                </motion.button>
              </motion.div>
            );
          })}
        </AnimatePresence>
      </div>
      {choosing ? (
        <button className="btn btn--primary" disabled={pending} onClick={onSubmit}>
          {mulligan.length ? `换掉 ${mulligan.length} 张` : "保留起手"}
        </button>
      ) : (
        <p className="mulligan__wait">{waiting ? "等待对手调度" : ""}</p>
      )}
    </motion.div>
  );
}
