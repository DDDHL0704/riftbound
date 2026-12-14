import { useEffect, useLayoutEffect, useRef, useState } from "react";

/**
 * Keeps a scrolling list on its newest line while the reader is at the bottom. New lines, a line that grows (a
 * repeat count, revealed cards loading) and the box shrinking under a new panel all bring the bottom back; after
 * scrolling up to read, the list holds still and `away` puts up a button back to the newest line.
 */
export function useFollow<T extends HTMLElement>(change: unknown, tolerance = 1) {
  const box = useRef<T>(null);
  const atBottom = useRef(true);
  const lastTop = useRef(0);
  const [away, setAway] = useState(false);
  const toBottom = () => {
    const el = box.current;
    if (!el) return;
    el.scrollTop = el.scrollHeight;
    lastTop.current = el.scrollTop;
  };
  useLayoutEffect(() => {
    if (atBottom.current) toBottom();
  }, [change]);
  useEffect(() => {
    const el = box.current;
    if (!el) return;
    const keep = new ResizeObserver(() => atBottom.current && toBottom());
    keep.observe(el);
    const list = el.querySelector(":scope > ol");
    if (list) keep.observe(list);
    return () => keep.disconnect();
  }, []);
  const onScroll = () => {
    const el = box.current;
    if (!el) return;
    const bottom = el.scrollTop + el.clientHeight >= el.scrollHeight - tolerance;
    // Only the reader moving up stops following. A scroll event can arrive after the box has shrunk under a new
    // heading or the list has grown, with scrollTop unchanged: a following list then goes back to its newest line
    // instead of reading that gap as the reader leaving the bottom (AUD-068).
    const movedUp = el.scrollTop < lastTop.current - 1;
    lastTop.current = el.scrollTop;
    if (bottom || movedUp || !atBottom.current) atBottom.current = bottom;
    else toBottom();
    setAway(!atBottom.current);
  };
  const jumpToEnd = () => {
    atBottom.current = true;
    setAway(false);
    toBottom();
  };
  return { box, onScroll, away, jumpToEnd };
}
