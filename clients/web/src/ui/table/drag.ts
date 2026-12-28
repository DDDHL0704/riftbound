import { useCallback, useEffect, useRef, useState, type PointerEvent as ReactPointerEvent } from "react";
import { holdSlop, swallowClick } from "../Card";

export type Drag = { id: string; kind: "hand" | "unit"; pointerId: number; touch: boolean; x: number; y: number; ox: number; oy: number; active: boolean };

/** How far a press travels before it is a drag. Up to there a finger is holding the card to read it: one or the other, never both. */
const dragsAfter = (e: PointerEvent) => (e.pointerType === "touch" ? holdSlop() : 6);

/** What opens over the table and asks for the player's attention. The decision box stays on the page, hidden, while it has nothing to ask. */
const POPUP = "[role=dialog], [role=alertdialog], .mulligan, .opening, .result";
const popups = () => [...document.querySelectorAll(POPUP)].filter((el) => el.getClientRects().length);
/** Notes at the edge of the page. A drop goes through them. */
const NOTE = ".toast, .conn, .update";

/** Everything under a screen point, if the table is what is in sight there and not something open over it. */
function tableAt(x: number, y: number): Element[] {
  const all = document.elementsFromPoint(x, y).filter((el) => !el.closest(NOTE));
  return all[0]?.closest(".board") && !all[0].closest(POPUP) ? all : [];
}

/** Ids under a screen point that a drop can mean: drop zones first, then cards. */
export function dropIdsAt(x: number, y: number): string[] {
  const ids: string[] = [];
  for (const el of tableAt(x, y)) {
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
  return y < handTop - 20 && tableAt(x, y).length > 0;
}

/** Whether a pointer is still there: only then can it be captured. A finger is gone once lifted; a mouse always is there. */
function present(pointerId: number): boolean {
  try {
    document.documentElement.setPointerCapture(pointerId);
    return true;
  } catch {
    return false;
  }
}

/**
 * Dragging a hand card or a unit. A press only becomes a drag after the pointer travels a few
 * pixels, so plain clicks still work; the click that follows a real drag is swallowed
 * (`suppressClick`). `onDrop` gets the drag and the ids under the release point, and always runs
 * as of the latest render: auto-pay quotes and prompts change after the drag starts. `cancel` lets go without a drop.
 *
 * A card that can be dragged leaves one finger to the page (`.card--grab`): from anywhere else it scrolls the table. Only
 * the finger that took the card moves or drops it. Another one that comes down ends the drag, since two are a pinch, and
 * so does the page going out of sight, or a dialog that opens over the table.
 */
export function useCardDrag(onDrop: (drag: Drag, ids: string[], x: number, y: number) => void, onActive: () => void) {
  const [drag, setDrag] = useState<Drag | null>(null);
  // The drag as of the latest event, which may come before the next render.
  const dragRef = useRef<Drag | null>(null);
  const put = useCallback((d: Drag | null) => {
    dragRef.current = d;
    setDrag(d);
  }, []);
  const suppressClick = useRef(false);
  const latest = useRef({ onDrop, onActive });
  latest.current = { onDrop, onActive };

  const begin = (id: string, kind: Drag["kind"], e: ReactPointerEvent) => {
    // A second finger, or a mouse beside a finger: it only ends the drag there is (see `another`). A drag whose finger is
    // gone, whatever became of it, does not stand in the way.
    const before = dragRef.current;
    if (!e.isPrimary || (before && before.pointerId !== e.pointerId && present(before.pointerId))) return;
    // The card is what is dragged, also from a tag on it.
    const rect = (e.currentTarget as HTMLElement).closest(".obj")!.querySelector(".card")!.getBoundingClientRect();
    put({ id, kind, pointerId: e.pointerId, touch: e.pointerType === "touch", x: e.clientX, y: e.clientY, ox: e.clientX - rect.left, oy: e.clientY - rect.top, active: false });
  };

  const cancel = useCallback(() => {
    const d = dragRef.current;
    // Its pointer may lift over the card it took, which is no click.
    if (d?.active && present(d.pointerId)) swallowClick();
    put(null);
  }, [put]);

  const finish = useCallback((x: number, y: number) => {
    const d = dragRef.current;
    put(null);
    if (!d?.active) return;
    // After a finger the click comes late or not at all, depending on the browser.
    if (d.touch) swallowClick();
    else {
      suppressClick.current = true;
      setTimeout(() => (suppressClick.current = false), 0);
    }
    latest.current.onDrop(d, dropIdsAt(x, y), x, y);
  }, [put]);

  useEffect(() => {
    if (!drag) return;
    const mine = (e: PointerEvent) => e.pointerId === dragRef.current?.pointerId;
    const move = (e: PointerEvent) => {
      const cur = dragRef.current;
      if (!cur || !mine(e)) return;
      if (!cur.active) {
        if (Math.hypot(e.clientX - cur.x, e.clientY - cur.y) <= dragsAfter(e)) return;
        // A finger's events go to the card it came down on. Should that leave the page meanwhile, they still arrive.
        if (cur.touch) document.documentElement.setPointerCapture(e.pointerId);
      }
      put({ ...cur, x: e.clientX, y: e.clientY, active: true });
      latest.current.onActive();
    };
    const up = (e: PointerEvent) => mine(e) && finish(e.clientX, e.clientY);
    // The browser took the finger over, for a scroll or a system gesture: it sends no pointerup, and nothing was dropped.
    const taken = (e: PointerEvent) => mine(e) && cancel();
    const another = (e: PointerEvent) => !mine(e) && cancel();
    const before = new Set(popups());
    const page = new MutationObserver(() => popups().some((el) => !before.has(el)) && cancel());
    page.observe(document.body, { childList: true, subtree: true });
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
      page.disconnect();
    };
  }, [drag?.id, finish, cancel]); // eslint-disable-line react-hooks/exhaustive-deps

  return { drag, dragRef, suppressClick, begin, cancel };
}
