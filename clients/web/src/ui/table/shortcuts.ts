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
  phrases: { label: "1–8", keys: ["1", "2", "3", "4", "5", "6", "7", "8"], does: "弹幕框为空时发常用语" },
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

/** A key typed into a text field belongs to the field, not to the table. */
export const typing = (e: { target: EventTarget | null }) => Boolean((e.target as HTMLElement | null)?.closest?.("input, textarea, [contenteditable]"));
