import { useState, type FormEvent } from "react";
import { flushSync } from "react-dom";

/** Remove what was sent, keeping appended text or a replacement draft typed while waiting. */
export function remainingDraft(sent: string, current: string) {
  return current.startsWith(sent) ? current.slice(sent.length) : current;
}

export function useChatDraft(send: (line: string) => Promise<boolean>) {
  const [text, setText] = useState("");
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
