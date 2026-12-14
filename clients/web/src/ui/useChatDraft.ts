import { useState, type Dispatch, type FormEvent, type SetStateAction } from "react";

/** A draft held by a parent, so it outlives the chat line's own mount. */
export type ChatDraft = [string, Dispatch<SetStateAction<string>>];
import { flushSync } from "react-dom";
import { client } from "../net/client";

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

export function useChatDraft(send: (line: string) => Promise<boolean>, held?: ChatDraft) {
  const own = useState("");
  const [text, setText] = held ?? own;
  const [sending, setSending] = useState(false);
  const submit = async (e: FormEvent) => {
    e.preventDefault();
    const { line, length } = chatLine(text);
    if (!line || sending) return;
    if (length > CHAT_LIMIT) {
      client.toast(`一条最多 ${CHAT_LIMIT} 个字，现在 ${length} 个`);
      return;
    }
    setSending(true);
    const sent = await send(line);
    // Commit before the next keystroke can read the old input value and put the sent text back.
    flushSync(() => {
      if (sent) setText((current) => remainingDraft(text, current));
      setSending(false);
    });
  };
  return { text, setText, sending, submit };
}
