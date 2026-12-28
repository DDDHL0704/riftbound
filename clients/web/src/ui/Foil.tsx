import { useEffect, useRef, type PointerEvent as ReactPointerEvent } from "react";
import { lightAt, type FoilLevel } from "../game/foil";
import { useBattleFx } from "../game/motion";

/*
 * The shine of a rare card: light that runs over the picture as the card is turned, as on a printed foil. Only the card
 * under the pointer moves, and only by --fx and --fy, which styles/foil.css turns into transforms.
 */

/** With 战斗特效 on 简单 no card shines, not even one that is open as it is chosen. */
export const useShine = (level: FoilLevel | null) => (useBattleFx() === "plain" ? null : level);

/** The light over a card's picture, put right after it. It takes no clicks. */
export function Foil({ level: printed }: { level: FoilLevel | null }) {
  const level = useShine(printed);
  if (!level) return null;
  return (
    <span className={`foil foil--${level}`} aria-hidden>
      <i className="foil__shine">
        <i />
        <i />
      </i>
      {level === "showcase" && (
        <i className="foil__specks">
          <i />
        </i>
      )}
      <i className="foil__glare">
        <i />
      </i>
    </span>
  );
}

/** Nothing may move after the pointer: 动画速度 is off, which the page itself says (game/motion.ts), or the system asks for less motion. */
const still = () => document.documentElement.dataset.motion === "off" || matchMedia("(prefers-reduced-motion: reduce)").matches;

function dark(el: HTMLElement) {
  el.style.removeProperty("--fx");
  el.style.removeProperty("--fy");
}

/** Turns `el` as if held at that point of `box`: `el` itself, or the small card it is the large picture of. */
function light(el: HTMLElement, box: DOMRect, at: { clientX: number; clientY: number }) {
  // Asked each time: the setting may change with a card open.
  if (still()) return dark(el);
  const { x, y } = lightAt(box, at.clientX, at.clientY);
  el.style.setProperty("--fx", x.toFixed(3));
  el.style.setProperty("--fy", y.toFixed(3));
}

/** A hand card turns toward the mouse, foil or not. A finger drags it instead. */
export const handTilt = {
  onPointerMove: (e: ReactPointerEvent<HTMLElement>) => {
    const el = e.currentTarget;
    // Measured on the card, which lifts out of its place in the fan.
    if (e.pointerType === "mouse") light(el, (el.querySelector(".card") ?? el).getBoundingClientRect(), e);
  },
  onPointerLeave: (e: ReactPointerEvent<HTMLElement>) => dark(e.currentTarget),
};

/**
 * What turns a large card: the pointer on the card `itself`; the pointer on the small card it stands beside (`pointed`,
 * it is only there while that lasts); or, once `held` open by a finger, that finger or the next, wherever on the page.
 */
export type Follow = "itself" | "pointed" | "held";

/** The pointer has stopped, so the card is being read: it lies down flat, as small print blurs on a slant. */
const SETTLE_MS = 400;

/** For the element that holds the large picture and its Foil. `on`: the card has one; a plain card lies still. */
export function useFoil(on: boolean, follow: Follow) {
  const ref = useRef<HTMLDivElement>(null);
  useEffect(() => {
    const el = ref.current;
    if (!on || !el) return;
    let settle: number | undefined;
    const turn = (under: Element, at: { clientX: number; clientY: number }) => {
      if (follow === "itself" && !el.contains(under)) return dark(el);
      window.clearTimeout(settle);
      delete el.dataset.flat;
      settle = window.setTimeout(() => (el.dataset.flat = ""), SETTLE_MS);
      light(el, (follow === "pointed" ? (under.closest("button, li, figure, summary") ?? under) : el).getBoundingClientRect(), at);
    };
    const move = (e: PointerEvent) => turn(e.target as Element, e);
    const lift = (e: PointerEvent) => e.pointerType !== "mouse" && dark(el);
    window.addEventListener("pointermove", move);
    window.addEventListener("pointerup", lift);
    // The browser took the finger over, for a scroll: no more pointer events come of it, but its touches go on, and the
    // card it holds open goes on turning.
    const slide = (e: TouchEvent) => {
      if (e.touches[0]) turn(el, e.touches[0]);
    };
    const letGo = () => dark(el);
    if (follow === "held") {
      window.addEventListener("touchmove", slide, { passive: true });
      window.addEventListener("touchend", letGo);
      window.addEventListener("touchcancel", letGo);
    } else window.addEventListener("pointercancel", lift);
    return () => {
      window.removeEventListener("pointermove", move);
      window.removeEventListener("pointerup", lift);
      window.removeEventListener("pointercancel", lift);
      window.removeEventListener("touchmove", slide);
      window.removeEventListener("touchend", letGo);
      window.removeEventListener("touchcancel", letGo);
      window.clearTimeout(settle);
      delete el.dataset.flat;
      dark(el);
    };
  }, [on, follow]);
  return ref;
}
