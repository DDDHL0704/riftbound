import { useEffect, useState } from "react";
import { pressed, SHORTCUTS, typing } from "./shortcuts";

const KEY = "riftbound.web.railFolded";

function readFolded() {
  try {
    return localStorage.getItem(KEY) === "1";
  } catch {
    return false;
  }
}

/**
 * Whether the table's right rail is folded to a thin strip, remembered per browser; R toggles it.
 * Folded, <html data-rail="folded"> narrows --rail-w, so the board and everything placed beside the rail
 * (decision box, previews, chat bullets) take the freed width. Nothing the player must answer lives in the rail:
 * the decision box floats over the board, so folding never hides a decision.
 */
export function useRailFold() {
  const [folded, setFolded] = useState(readFolded);
  useEffect(() => {
    try {
      localStorage.setItem(KEY, folded ? "1" : "0");
    } catch {
      // Storage blocked: the choice lasts until the page closes.
    }
    const root = document.documentElement;
    if (folded) root.dataset.rail = "folded";
    else delete root.dataset.rail;
    return () => {
      delete root.dataset.rail;
    };
  }, [folded]);
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      if (e.repeat || e.metaKey || e.ctrlKey || e.altKey || typing(e) || !pressed(e, SHORTCUTS.rail)) return;
      setFolded((f) => !f);
    };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, []);
  return [folded, setFolded] as const;
}
