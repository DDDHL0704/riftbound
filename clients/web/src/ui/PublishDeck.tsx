import { useState } from "react";
import { storeNow } from "../net/accountDecks";
import { client } from "../net/client";
import type { CustomDeck } from "../game/decks";

const TITLE_MAX = 30;
const ABOUT_MAX = 500;
const count = (s: string) => [...s.trim()].length;

/**
 * Publishes one of the player's own decks to the plaza (#1107) under a title and an optional description. The
 * plaza takes the copy the account holds, so an edit still waiting to go up is sent first. A retry reuses the same
 * publication id, so a slow answer never publishes the deck twice.
 */
export function PublishDeck({ deck, onDone }: { deck: CustomDeck; onDone: () => void }) {
  // randomUUID needs a secure page, and the play server is plain http.
  const [id] = useState(() => Array.from(crypto.getRandomValues(new Uint8Array(12)), (b) => b.toString(16).padStart(2, "0")).join(""));
  const [title, setTitle] = useState(() => [...deck.name].slice(0, TITLE_MAX).join(""));
  const [about, setAbout] = useState(deck.description ?? "");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const ok = count(title) > 0 && count(title) <= TITLE_MAX && count(about) <= ABOUT_MAX;

  const publish = async () => {
    setBusy(true);
    setError("");
    if (!(await storeNow(deck.id))) {
      setBusy(false);
      setError("这套卡组还没存到账号，稍后再试。");
      return;
    }
    const result = await client.publishDeck(id, deck.id, title.trim(), about.trim());
    setBusy(false);
    if (result?.accepted) {
      client.toast("已公开到卡组广场。", "info");
      onDone();
    } else setError(result?.message || "没有公开成功，请稍后再试。");
  };

  return (
    <form
      className="publish"
      onSubmit={(e) => {
        e.preventDefault();
        if (ok && !busy) void publish();
      }}
    >
      <input className="input" aria-label="标题" placeholder="标题" maxLength={TITLE_MAX * 2} value={title} onChange={(e) => setTitle(e.target.value)} />
      <textarea className="input publish__about" aria-label="说明" placeholder="怎么玩、针对什么（可不写）" rows={3} value={about} onChange={(e) => setAbout(e.target.value)} />
      {error && <p className="warn small">{error}</p>}
      <div className="library__actions">
        <button className="btn btn--primary btn--small" disabled={!ok || busy}>
          {busy ? "正在公开…" : "公开"}
        </button>
        <button type="button" className="btn btn--ghost btn--small" onClick={onDone}>
          取消
        </button>
        {count(about) > ABOUT_MAX - 50 && <span className={count(about) > ABOUT_MAX ? "warn small" : "muted small"}>{count(about)}/{ABOUT_MAX}</span>}
      </div>
    </form>
  );
}
