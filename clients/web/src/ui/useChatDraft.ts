import { useState, type Dispatch, type FormEvent, type SetStateAction } from "react";

/** A draft held by a parent, so it outlives the chat line's own mount. */
export type ChatDraft = [string, Dispatch<SetStateAction<string>>];
import { flushSync } from "react-dom";
import { client } from "../net/client";
import { CHAT_LIMIT, chatLine, remainingDraft } from "../game/chatDraft";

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
