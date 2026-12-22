import { useLayoutEffect, useRef, useState } from "react";
import { motion } from "motion/react";
import type { ObjectAction } from "../../game/actions";

/** The actions a clicked object offers, as a small menu beside it. */
export function ActionMenu({
  actions,
  hideRecycles,
  onPick,
  onClose,
}: {
  actions: ObjectAction[];
  hideRecycles: boolean;
  onPick: (a: ObjectAction) => void;
  onClose: () => void;
}) {
  // A card at the edge of the window would push half its centred menu off screen: slide it back in. It is measured for
  // the actions it shows, never for having moved: with the animations off a style set just now still reads as before, so
  // a menu that measured until it fitted never came to an end, and took the page down with it.
  const ref = useRef<HTMLDivElement>(null);
  const [nudge, setNudge] = useState(0);
  useLayoutEffect(() => {
    const r = ref.current?.getBoundingClientRect();
    if (!r) return;
    const left = r.left - nudge;
    const right = r.right - nudge;
    setNudge(left < 8 ? 8 - left : Math.min(0, window.innerWidth - 8 - right));
  }, [actions]); // eslint-disable-line react-hooks/exhaustive-deps
  return (
    <motion.div
      ref={ref}
      className="menu"
      role="menu"
      // On both sides, as the last card of a flat hand hangs its menu from the right.
      style={nudge ? { marginLeft: nudge, marginRight: -nudge } : undefined}
      onClick={(e) => e.stopPropagation()}
      initial={{ opacity: 0, y: 6 }}
      animate={{ opacity: 1, y: 0 }}
      transition={{ duration: 0.12 }}
    >
      {actions.map((a) => (
        <button key={a.key} role="menuitem" className="menu__item" onClick={() => onPick(a)}>
          <span>{a.label}</span>
          {a.cmdType === "HIDE_CARD" && hideRecycles && a.recycles.length > 0 ? (
            <span className="menu__detail">回收 1 枚符文支付符能</span>
          ) : (
            a.detail && <span className="menu__detail">{a.detail}</span>
          )}
        </button>
      ))}
      <button className="menu__item menu__item--quiet" onClick={onClose}>
        取消
      </button>
    </motion.div>
  );
}
