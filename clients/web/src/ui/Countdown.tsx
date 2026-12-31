import { useEffect, useState, type ReactNode } from "react";
import { clockText } from "./table/Clock";

/** Whole seconds until `deadline` (this browser's clock), redrawn every second while there is one. */
export function useSecondsLeft(deadline: number | undefined) {
  const [, tick] = useState(0);
  useEffect(() => {
    if (!deadline) return;
    const timer = setInterval(() => tick((n) => n + 1), 1000);
    return () => clearInterval(timer);
  }, [deadline]);
  return deadline ? Math.max(0, Math.ceil((deadline - Date.now()) / 1000)) : 0;
}

/**
 * The time left until a moment the server named, in ember for the last `late` seconds, and `over` once it has passed.
 * `children` are words that go with the figures where the place alone does not say what they count. `onEnd` is called
 * once for each such moment, when it comes or was past already.
 */
export function Countdown({ until, late = 120, over = null, onEnd, children }: { until?: string | null; late?: number; over?: ReactNode; onEnd?: () => void; children?: ReactNode }) {
  const left = useSecondsLeft(until ? Date.parse(until) : undefined);
  const ended = Boolean(until) && !left;
  useEffect(() => {
    if (ended) onEnd?.();
  }, [ended, until]);
  if (!until || (!left && !over)) return null;
  const text = clockText(left * 1000);
  return (
    <span className={`countdown${left < late ? " is-late" : ""}`} role="timer" aria-label={left && !children ? `还剩 ${text}` : undefined}>
      {left ? (
        <>
          {text}
          {children}
        </>
      ) : (
        over
      )}
    </span>
  );
}
