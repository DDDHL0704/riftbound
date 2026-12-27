import { useCallback, useEffect, useRef, useState, type PointerEvent as ReactPointerEvent } from "react";
import { holdSlop, swallowClick } from "../Card";

export type Drag = { id: string; kind: "hand" | "unit"; pointerId: number; touch: boolean; x: number; y: number; ox: number; oy: number; active: boolean };

/** How far a press travels before it is a drag. Up to there a finger is holding the card to read it: one or the other, never both. */
const dragsAfter = (e: PointerEvent) => (e.pointerType === "touch" ? holdSlop() : 6);

/** Ids under a screen point that a drop can mean: drop zones first, then cards. */
export function dropIdsAt(x: number, y: number): string[] {
  const ids: string[] = [];
  for (const el of document.elementsFromPoint(x, y)) {
    const h = el as HTMLElement;
    if (h.dataset?.drop) {
      ids.push(h.dataset.drop);
      if (h.dataset.drop === "BASE" && h.dataset.dropOwner) ids.push(`BASE:${h.dataset.dropOwner}`);
      if (h.dataset.drop.startsWith("BATTLEFIELD:")) ids.push(h.dataset.drop.slice(12));
    }
    if (h.dataset?.oid) ids.push(h.dataset.oid);
  }
  return [...new Set(ids)];
}

/** Whether a hand card let go here is played: clear of the hand it came from, and on the table, not on the record beside it. */
export function playsAt(x: number, y: number): boolean {
  const handTop = document.querySelector(".hand")?.getBoundingClientRect().top ?? window.innerHeight;
  return y < handTop - 20 && document.elementsFromPoint(x, y).some((el) => el.classList.contains("board"));
}

/**
 * Dragging a hand card or a unit. A press only becomes a drag after the pointer travels a few
 * pixels, so plain clicks still work; the click that follows a real drag is swallowed
 * (`suppressClick`). `onDrop` gets the drag and the ids under the release point, and always runs
 * as of the latest render: auto-pay quotes and prompts change after the drag starts. `cancel` lets go without a drop.
 *
 * A card that can be dragged leaves one finger to the page (`.card--grab`): from anywhere else it scrolls the table. Only
 * the finger that took the card moves or drops it. Another one that comes down ends the drag, since two are a pinch, and
 * so does the page going out of sight.
 */
export function useCardDrag(onDrop: (drag: Drag, ids: string[], x: number, y: number) => void, onActive: () => void) {
  const [drag, setDrag] = useState<Drag | null>(null);
  const dragRef = useRef<Drag | null>(null);
  dragRef.current = drag;
  const suppressClick = useRef(false);
  const latest = useRef({ onDrop, onActive });
  latest.current = { onDrop, onActive };

  const begin = (id: string, kind: Drag["kind"], e: ReactPointerEvent) => {
    // A second finger. A primary one comes down alone: whatever became of the drag before, its finger is gone.
    if (!e.isPrimary) return;
    const rect = (e.currentTarget as HTMLElement).getBoundingClientRect();
    setDrag({ id, kind, pointerId: e.pointerId, touch: e.pointerType === "touch", x: e.clientX, y: e.clientY, ox: e.clientX - rect.left, oy: e.clientY - rect.top, active: false });
  };

  const cancel = useCallback(() => setDrag(null), []);

  const finish = useCallback((x: number, y: number) => {
    const d = dragRef.current;
    setDrag(null);
    if (!d?.active) return;
    // After a finger the click comes late or not at all, depending on the browser.
    if (d.touch) swallowClick();
    else {
      suppressClick.current = true;
      setTimeout(() => (suppressClick.current = false), 0);
    }
    latest.current.onDrop(d, dropIdsAt(x, y), x, y);
  }, []);

  useEffect(() => {
    if (!drag) return;
    const mine = (e: PointerEvent) => e.pointerId === dragRef.current?.pointerId;
    const move = (e: PointerEvent) => {
      if (!mine(e)) return;
      setDrag((cur) => {
        if (!cur) return cur;
        const active = cur.active || Math.hypot(e.clientX - cur.x, e.clientY - cur.y) > dragsAfter(e);
        return { ...cur, x: active ? e.clientX : cur.x, y: active ? e.clientY : cur.y, active };
      });
      if (!dragRef.current?.active) return;
      latest.current.onActive();
      // A finger's events go to the card it came down on. Should that leave the page meanwhile, they still arrive.
      if (e.pointerType === "touch") document.documentElement.setPointerCapture(e.pointerId);
    };
    const up = (e: PointerEvent) => mine(e) && finish(e.clientX, e.clientY);
    // The browser took the finger over, for a scroll or a system gesture: it sends no pointerup, and nothing was dropped.
    const taken = (e: PointerEvent) => mine(e) && cancel();
    const another = (e: PointerEvent) => setDrag((cur) => (cur?.pointerId === e.pointerId ? cur : null));
    window.addEventListener("pointermove", move);
    window.addEventListener("pointerup", up);
    window.addEventListener("pointercancel", taken);
    window.addEventListener("pointerdown", another);
    document.addEventListener("visibilitychange", cancel);
    return () => {
      window.removeEventListener("pointermove", move);
      window.removeEventListener("pointerup", up);
      window.removeEventListener("pointercancel", taken);
      window.removeEventListener("pointerdown", another);
      document.removeEventListener("visibilitychange", cancel);
    };
  }, [drag?.id, finish, cancel]); // eslint-disable-line react-hooks/exhaustive-deps

  return { drag, dragRef, suppressClick, begin, cancel };
}
