import { useEffect, useLayoutEffect, useRef, useState } from "react";

/**
 * Keeps a scrolling list on its newest line while the reader is at the bottom. New lines, a line that grows (a
 * repeat count, revealed cards loading) and the box shrinking under a new panel all bring the bottom back; after
 * scrolling up to read, the list holds still and `away` puts up a button back to the newest line.
 */
export function useFollow<T extends HTMLElement>(change: unknown, tolerance = 1) {
  const box = useRef<T>(null);
  const atBottom = useRef(true);
  const [away, setAway] = useState(false);
  const toBottom = () => {
    const el = box.current;
    if (el) el.scrollTop = el.scrollHeight;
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
    atBottom.current = el.scrollTop + el.clientHeight >= el.scrollHeight - tolerance;
    setAway(!atBottom.current);
  };
  const jumpToEnd = () => {
    atBottom.current = true;
    setAway(false);
    toBottom();
  };
  return { box, onScroll, away, jumpToEnd };
}
