import { useSyncExternalStore } from "react";

// The table mat and card back the player picked for their own screen. Both are only how this browser draws the
// table: the choice sets data-mat / data-back on the root element, and table-look.css turns that into the
// --mat and --back variables the board, piles and card backs paint with. Nothing is sent to the server.

export const MATS = [
  { id: "default", name: "默认" },
  { id: "abyss", name: "深海" },
  { id: "lava", name: "熔岩" },
  { id: "starry", name: "星夜" },
  { id: "walnut", name: "木纹" },
  { id: "felt", name: "青毡" },
] as const;

export const BACKS = [
  { id: "default", name: "默认" },
  { id: "crimson", name: "赤金" },
  { id: "jade", name: "翡翠" },
  { id: "frost", name: "霜银" },
] as const;

function lookPreference(key: string, attr: "mat" | "back", ids: readonly string[]) {
  let value = (() => {
    try {
      const saved = localStorage.getItem(key);
      return saved && ids.includes(saved) ? saved : "default";
    } catch {
      return "default";
    }
  })();
  const apply = () => {
    document.documentElement.dataset[attr] = value;
  };
  // Applied as soon as this module loads, so the first frame of the table already wears the saved look.
  apply();
  const listeners = new Set<() => void>();
  const subscribe = (listener: () => void) => {
    listeners.add(listener);
    return () => void listeners.delete(listener);
  };
  return {
    use: () => useSyncExternalStore(subscribe, () => value),
    set: (next: string) => {
      value = next;
      apply();
      try {
        localStorage.setItem(key, next);
      } catch {
        /* the look just isn't remembered */
      }
      listeners.forEach((l) => l());
    },
  };
}

const mat = lookPreference("riftbound.web.mat", "mat", MATS.map((m) => m.id));
const back = lookPreference("riftbound.web.cardBack", "back", BACKS.map((b) => b.id));

function Choices({ label, kind, options, value, onPick }: { label: string; kind: "mat" | "back"; options: readonly { id: string; name: string }[]; value: string; onPick: (id: string) => void }) {
  return (
    <div className="settings__row" role="radiogroup" aria-label={label}>
      {label}
      <span className="look">
        {options.map((o) => (
          <button
            key={o.id}
            type="button"
            role="radio"
            aria-checked={o.id === value}
            aria-label={o.name}
            title={o.name}
            className={`look__swatch look__swatch--${kind}`}
            {...{ [`data-${kind}`]: o.id }}
            onClick={() => onPick(o.id)}
          />
        ))}
      </span>
    </div>
  );
}

/** The two rows of swatches in the settings panel. */
export function TableLook() {
  return (
    <>
      <Choices label="桌垫" kind="mat" options={MATS} value={mat.use()} onPick={mat.set} />
      <Choices label="卡背" kind="back" options={BACKS} value={back.use()} onPick={back.set} />
    </>
  );
}
