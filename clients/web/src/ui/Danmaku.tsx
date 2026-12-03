import { useEffect, useRef, useState, type CSSProperties, type FormEvent } from "react";
import { client, type ChatLine } from "../net/client";

/*
 * Room chat as bullet comments: each line flies once across the upper half of the board, the
 * player's own in brass, the opponent's in white. They never take clicks. The log keeps every line,
 * so one that flew past unread can still be read there.
 */

const LANES = 5;
type Flying = ChatLine & { lane: number; seconds: number };

export function Danmaku({ chat, meId }: { chat: ChatLine[]; meId: string }) {
  const [flying, setFlying] = useState<Flying[]>([]);
  // Lines already on the table when it mounts (a reconnect, a reload) are history, not news.
  const seen = useRef(new Set(chat.map((c) => c.id)));
  const lane = useRef(0);

  useEffect(() => {
    const fresh = chat.filter((c) => !seen.current.has(c.id));
    if (!fresh.length) return;
    const next = fresh.map((c) => {
      seen.current.add(c.id);
      // Lanes are taken in turn, so a burst of lines does not pile up in one row.
      const l = lane.current++ % LANES;
      return { ...c, lane: l, seconds: 7 + Math.min(c.text.length, 40) * 0.08 };
    });
    setFlying((cur) => [...cur, ...next]);
    for (const f of next) setTimeout(() => setFlying((cur) => cur.filter((x) => x.id !== f.id)), f.seconds * 1000 + 200);
  }, [chat]);

  if (!flying.length) return null;
  return (
    <div className="danmaku" aria-hidden>
      {flying.map((f) => (
        <span
          key={f.id}
          className={`danmaku__line${f.playerId === meId ? " danmaku__line--me" : ""}`}
          style={{ top: `${8 + f.lane * 9}%`, animationDuration: `${f.seconds}s` } as CSSProperties}
        >
          {f.text}
        </span>
      ))}
    </div>
  );
}

/** One line to type a bullet comment; Enter sends, Esc leaves. Enter at the table jumps here (useTableHotkeys). */
export function ChatBox() {
  const [text, setText] = useState("");
  const [sending, setSending] = useState(false);
  const submit = async (e: FormEvent) => {
    e.preventDefault();
    const line = text.trim();
    if (!line || sending) return;
    setSending(true);
    // Keep the text when the server refuses it (too long, too fast), so it can be fixed and sent again.
    if (await client.sendChat(line)) setText("");
    setSending(false);
  };
  return (
    <form className="chatbox" onSubmit={submit}>
      <input
        value={text}
        maxLength={40}
        placeholder="发弹幕"
        aria-label="发弹幕"
        enterKeyHint="send"
        onChange={(e) => setText(e.target.value)}
        onKeyDown={(e) => {
          if (e.key === "Escape") e.currentTarget.blur();
        }}
      />
    </form>
  );
}
