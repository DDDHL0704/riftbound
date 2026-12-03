import { useEffect, useRef, useState, type CSSProperties, type FormEvent } from "react";
import { client, type ChatLine } from "../net/client";
import { pressed, SHORTCUTS } from "./table/shortcuts";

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

/**
 * Lines a player can send without typing, for when both hands are on the game. Their order is their
 * number key (`SHORTCUTS.phrases`): with the chat line empty, 1–8 send them.
 */
const PHRASES = ["你好", "稍等", "好牌", "打得好", "谢谢", "抱歉", "gg", "再来一局"];

/**
 * One line to type a bullet comment; Enter sends, Esc leaves. Enter at the table jumps here (useTableHotkeys).
 * The button beside it opens the ready-made phrases; a refused one (too fast) toasts like a typed line.
 */
export function ChatBox() {
  const [text, setText] = useState("");
  const [sending, setSending] = useState(false);
  const [open, setOpen] = useState(false);
  const box = useRef<HTMLFormElement>(null);

  // The phrase list closes on any press outside the chat box.
  useEffect(() => {
    if (!open) return;
    const away = (e: PointerEvent) => {
      if (!box.current?.contains(e.target as Node)) setOpen(false);
    };
    window.addEventListener("pointerdown", away);
    return () => window.removeEventListener("pointerdown", away);
  }, [open]);

  const submit = async (e: FormEvent) => {
    e.preventDefault();
    const line = text.trim();
    if (!line || sending) return;
    setSending(true);
    // Keep the text when the server refuses it (too long, too fast), so it can be fixed and sent again.
    if (await client.sendChat(line)) setText("");
    setSending(false);
  };
  const quick = (line: string) => {
    setOpen(false);
    void client.sendChat(line);
  };
  return (
    <form
      ref={box}
      className="chatbox"
      onSubmit={submit}
      onKeyDown={(e) => {
        if (e.key === "Escape") setOpen(false);
      }}
    >
      <input
        value={text}
        maxLength={40}
        placeholder="发弹幕"
        aria-label="发弹幕"
        enterKeyHint="send"
        onChange={(e) => setText(e.target.value)}
        onKeyDown={(e) => {
          if (e.key === "Escape") e.currentTarget.blur();
          // On an empty line a digit sends its phrase and hands the keys back to the table. Not while an
          // input method is composing: there the digits pick candidates.
          if (text || !pressed(e, SHORTCUTS.phrases) || e.repeat || e.nativeEvent.isComposing || e.metaKey || e.ctrlKey || e.altKey) return;
          e.preventDefault();
          quick(PHRASES[Number(e.key) - 1]);
          e.currentTarget.blur();
        }}
      />
      <button type="button" className="chatbox__more" aria-label="常用语" aria-expanded={open} onClick={() => setOpen(!open)}>
        <svg viewBox="0 0 16 16" width="16" height="16" aria-hidden>
          <path d="M3 2.5h10a1.5 1.5 0 0 1 1.5 1.5v6a1.5 1.5 0 0 1-1.5 1.5H8l-3.5 2.5v-2.5H3A1.5 1.5 0 0 1 1.5 10V4A1.5 1.5 0 0 1 3 2.5z" fill="none" stroke="currentColor" strokeWidth="1.3" strokeLinejoin="round" />
          <circle cx="5" cy="7" r="0.9" fill="currentColor" />
          <circle cx="8" cy="7" r="0.9" fill="currentColor" />
          <circle cx="11" cy="7" r="0.9" fill="currentColor" />
        </svg>
      </button>
      {open && (
        <div className="chatbox__phrases" role="menu" aria-label="常用语">
          {PHRASES.map((p) => (
            <button key={p} type="button" role="menuitem" onClick={() => quick(p)}>
              {p}
            </button>
          ))}
        </div>
      )}
    </form>
  );
}
