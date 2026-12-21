/*
 * A chat line's text rules, apart from the hook that sends it (ui/useChatDraft), so they load without a page:
 * scripts/chat.test.mjs runs them in Node.
 */

/** The server's limit for one chat line, counted as it counts: user-perceived characters, so an emoji is one. */
export const CHAT_LIMIT = 40;
const graphemes = new Intl.Segmenter("zh", { granularity: "grapheme" });

/** The line as the server will store it (control characters dropped, ends trimmed) and its length in characters.
 * The input itself is not capped: the browser's maxLength counts UTF-16 units and cut emoji lines short (AUD-076). */
export function chatLine(text: string) {
  const line = text.replace(/\p{Cc}/gu, "").trim();
  return { line, length: [...graphemes.segment(line)].length };
}

/** Remove what was sent, keeping appended text or a replacement draft typed while waiting. */
export function remainingDraft(sent: string, current: string) {
  return current.startsWith(sent) ? current.slice(sent.length) : current;
}
