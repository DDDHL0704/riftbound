/*
 * The server writes players' handles into its log lines; the table reads them as 你, 电脑 or the nickname. A handle is
 * replaced only where it stands as a whole word, and Chinese characters count as letters for that: the handle 火
 * leaves 火焰冲击 alone, and 小白 leaves 大小白菜 alone, while "小白 已准备" still reads with the new name.
 */

const LETTER = "\\w\\u3400-\\u9fff\\uf900-\\ufaff";
const escape = (text: string) => text.replace(/[.*+?^${}()|[\]\\]/g, "\\$&");

/** A handle standing alone in a log line; with `space`, the one space after it goes too ("小白 已准备" → "你已准备"). */
export function handleIn(handle: string, space = false) {
  return new RegExp(`(^|[^${LETTER}])${escape(handle)}(?![${LETTER}])${space ? " ?" : ""}`, "g");
}

/** The line with every standalone `pattern` (from handleIn) read as `name`. */
export function renameIn(text: string, pattern: RegExp, name: string) {
  return text.replace(pattern, (_, before: string) => before + name);
}
