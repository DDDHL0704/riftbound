import { useEffect, useLayoutEffect, useRef, useState, type RefObject } from "react";

/** Rows of the record drawn at first, and added each time the reader nears the top: a long match has over a thousand lines. */
export const DRAWN = 100;

/**
 * The first of the record's rows to draw. While the record follows the match these are the newest; once the reader is
 * further up (`away`) the first one stays, so new rows do not push out what is being read, and nearing the top draws the
 * ones before it, with what is on screen kept in place.
 */
export function useDrawnRows(box: RefObject<HTMLElement | null>, count: number, away: boolean) {
  const newest = Math.max(0, count - DRAWN);
  const [held, setHeld] = useState(newest);
  const from = away ? Math.min(held, newest) : newest;
  if (held !== from) setHeld(from);
  const mark = useRef<{ row: Element; top: number } | null>(null);
  const nearTop = () => {
    const el = box.current;
    const row = el?.querySelector("li");
    if (!away || !from || !el || !row || el.scrollTop > el.clientHeight) return;
    mark.current = { row, top: row.getBoundingClientRect().top };
    setHeld(Math.max(0, from - DRAWN));
  };
  useLayoutEffect(() => {
    const was = mark.current;
    mark.current = null;
    if (was && box.current) box.current.scrollTop += was.row.getBoundingClientRect().top - was.top;
  });
  // One jump to the very top sends a single scroll event, before `away` is known.
  useEffect(nearTop, [away, from]); // eslint-disable-line react-hooks/exhaustive-deps
  return { from, nearTop };
}
