import { useLayoutEffect, useRef } from "react";

/**
 * Every table shortcut in one place. The key handlers match `keys` (and `withMod`, held with ⌘ or Ctrl); the dock's
 * key hints, the settings list and the cheat sheet show `label`. A new shortcut is added here, and its handler checks
 * it with `pressed`.
 */
export type Shortcut = { label: string; keys: readonly string[]; withMod?: readonly string[]; does: string };

const MOD = /Mac|iPhone|iPad/.test(navigator.userAgent) ? "⌘" : "Ctrl+";

export const SHORTCUTS = {
  pass: { label: "空格", keys: [" "], does: "让过 / 结束回合" },
  tapAll: { label: "T", keys: ["t", "T"], does: "横置全部符文" },
  confirm: { label: "Enter", keys: ["Enter"], does: "确认当前选择，或开始写弹幕" },
  back: { label: "退格", keys: ["Backspace"], does: "撤回上一步选择" },
  cancel: { label: "Esc", keys: ["Escape"], does: "取消选择、关闭菜单" },
  chain: { label: "C", keys: ["c", "C"], does: "查看整条结算链" },
  plays: { label: "H", keys: ["h", "H"], does: "查看对手本局出牌" },
  rail: { label: "R", keys: ["r", "R"], does: "收起 / 展开右栏" },
  // Option on a Mac, Alt elsewhere, held while clicking; G marks what the pointer is on (ui/table/Pings.tsx).
  ping: {
    label: /Mac|iPhone|iPad/.test(navigator.userAgent) ? "⌥+点击 或 G" : "Alt+点击 或 G",
    keys: ["g", "G"],
    does: "标记牌或战场给对手看",
  },
  // Shift+/ on most layouts; an input method in Chinese mode sends the full-width mark.
  help: { label: "?", keys: ["?", "？"], does: "操作速查" },
  // ⌘K on a Mac, Ctrl+K elsewhere (either works on both); "、" is the slash key in Chinese mode.
  search: { label: `${MOD}K 或 /`, keys: ["/", "、"], withMod: ["k", "K"], does: "查牌" },
} as const satisfies Record<string, Shortcut>;

export const pressed = (e: { key: string; metaKey?: boolean; ctrlKey?: boolean }, s: Shortcut) =>
  s.keys.includes(e.key) || Boolean(s.withMod?.includes(e.key) && (e.metaKey || e.ctrlKey));

// When Enter opens the chat line, the rail may first have to unfold and switch tabs. Until the line has focus the
// next keys are the player's message, not table shortcuts (a "t" would tap every rune), so they count as typing.
let chatOpening = 0;

/** Unfold the rail, show the chat tab and focus its line (Rail and Records listen; the line calls chatFocused). */
export function openChat() {
  chatOpening = performance.now();
  dispatchEvent(new Event("rb:open-chat"));
}

export const chatFocused = () => {
  chatOpening = 0;
};

/** What a click leaves the focus on though nothing is typed there: the boxes that say how a play is paid. */
const NO_TEXT = '[type="checkbox"], [type="radio"], [type="range"]';

/** A key typed into a text field belongs to the field, not to the table; so do keys while the chat line opens. */
export const typing = (e: { target: EventTarget | null }) =>
  Boolean((e.target as HTMLElement | null)?.closest?.(`input:not(${NO_TEXT}), textarea, [contenteditable]`)) ||
  (chatOpening > 0 && performance.now() - chatOpening < 1000);

// Whether focus last moved with Tab. Chrome leaves focus on a card or button after a mouse click, and turns
// :focus-visible on for it as soon as any key is pressed, so that cannot tell the two apart.
let tabbing = false;
let clicked: Element | null | undefined;
addEventListener(
  "pointerdown",
  (e) => {
    tabbing = false;
    clicked = (e.target as HTMLElement | null)?.closest?.(".card, [data-picks]");
  },
  true,
);
addEventListener("keydown", (e) => e.key === "Tab" && (tabbing = true), true);

/**
 * Space and Enter belong to a control reached with Tab; after a mouse click they still pass and confirm. Space ticks the box
 * it is on either way.
 */
export const activating = (e: KeyboardEvent) => {
  const on = (controls: string) => e.target instanceof Element && Boolean(e.target.closest(controls));
  if (pressed(e, SHORTCUTS.pass) && on("input")) return true;
  return tabbing && (pressed(e, SHORTCUTS.pass) || pressed(e, SHORTCUTS.confirm)) && on("button, a, select, [role=button]");
};

/**
 * Space or Enter on the card a mouse click left focus on: pressed again, a target just chosen would be taken back. So it is
 * with every button that stands for a thing to pick (`data-picks`); others (＋) take the key as usual.
 */
export const pressingAgain = (e: KeyboardEvent) => !tabbing && e.target === clicked && (pressed(e, SHORTCUTS.pass) || pressed(e, SHORTCUTS.confirm));

const layers: (() => void)[] = [];
export const hasShortcutLayer = () => layers.length > 0;

/** Let controls handle their own keys, then stop them at document before the window's table shortcuts. */
export function useShortcutLayer(open: boolean, onClose: () => void, toggle?: Shortcut) {
  const close = useRef(onClose);
  close.current = onClose;
  useLayoutEffect(() => {
    if (!open) return;
    const opener = document.activeElement;
    const dismiss = () => close.current();
    layers.push(dismiss);
    const onKey = (e: KeyboardEvent) => {
      if (layers.at(-1) !== dismiss) return;
      e.stopPropagation();
      if (e.defaultPrevented || e.isComposing || e.repeat) return;
      const toggled = toggle && !typing(e) && !e.metaKey && !e.ctrlKey && !e.altKey && pressed(e, toggle);
      if (pressed(e, SHORTCUTS.cancel) || toggled) {
        e.preventDefault();
        dismiss();
      }
    };
    document.addEventListener("keydown", onKey);
    return () => {
      document.removeEventListener("keydown", onKey);
      const wasTop = layers.at(-1) === dismiss;
      layers.splice(layers.indexOf(dismiss), 1);
      if (!wasTop || !(opener instanceof HTMLElement)) return;
      // React can restore the previous focus during commit. Wait for it, unless another layer has opened.
      const below = layers.at(-1);
      queueMicrotask(() => {
        if (opener.isConnected && layers.at(-1) === below) opener.focus({ preventScroll: true });
      });
    };
  }, [open, toggle]);
}
