import { useState, type Dispatch, type FormEvent, type SetStateAction } from "react";

/** A draft held by a parent, so it outlives the chat line's own mount. */
export type ChatDraft = [string, Dispatch<SetStateAction<string>>];
import { flushSync } from "react-dom";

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
    const line = text.trim();
    if (!line || sending) return;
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
