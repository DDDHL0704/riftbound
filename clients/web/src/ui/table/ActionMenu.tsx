import { useLayoutEffect, useRef, useState } from "react";
import { motion } from "motion/react";
import type { ObjectAction } from "../../game/actions";

/** Which gear lends a skill, where two look the same: the number it carries on the table. */
export function LenderBadge({ action, badges }: { action: ObjectAction; badges?: Map<string, number> }) {
  const n = badges?.get(action.requirement?.copyEquipmentObjectId);
  return n === undefined ? null : <b className="chip__badge">{n}</b>;
}

/** The actions a clicked object offers, as a small menu beside it. */
export function ActionMenu({
  actions,
  badges,
  hideRecycles,
  onPick,
  onClose,
}: {
  actions: ObjectAction[];
  badges?: Map<string, number>;
  hideRecycles: boolean;
  onPick: (a: ObjectAction) => void;
  onClose: () => void;
}) {
  // A card at the edge of the window would push half its centred menu off screen: slide it back in. It is measured for
  // the actions it shows, never for having moved: with the animations off a style set just now still reads as before, so
  // a menu that measured until it fitted never came to an end, and took the page down with it. A window of another size
  // has it measured once more, when the cards have come to rest.
  const ref = useRef<HTMLDivElement>(null);
  const [nudge, setNudge] = useState(0);
  useLayoutEffect(() => {
    const fit = () => {
      const menu = ref.current;
      if (!menu) return;
      const slid = parseFloat(menu.style.marginLeft) || 0;
      const { left, right } = menu.getBoundingClientRect();
      setNudge(left - slid < 8 ? 8 - left + slid : Math.min(0, window.innerWidth - 8 - right + slid));
    };
    fit();
    let timer = 0;
    const later = () => {
      clearTimeout(timer);
      timer = window.setTimeout(fit, 300);
    };
    window.addEventListener("resize", later);
    return () => {
      clearTimeout(timer);
      window.removeEventListener("resize", later);
    };
  }, [actions]);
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
          <span>
            {a.label}
            <LenderBadge action={a} badges={badges} />
          </span>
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
