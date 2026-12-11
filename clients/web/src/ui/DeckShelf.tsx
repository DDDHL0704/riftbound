import { useEffect, useMemo, useState } from "react";
import { client } from "../net/client";
import { cardInfo } from "../game/cards";
import { deckProblems, parseDeck, saveDeck, useCustomDecks, type CustomDeck } from "../game/decks";
import type { PreconstructedDeck } from "../game/types";

// Fetched once per server address and shared by the lobby, the practice tray and the room setup.
const fetched = new Map<string, Promise<PreconstructedDeck[]>>();

/** The server's preconstructed decks; `quiet` skips the toast when they cannot be read. */
export function usePreconstructed(server: string, quiet = false) {
  const [decks, setDecks] = useState<PreconstructedDeck[]>([]);
  useEffect(() => {
    let alive = true;
    const url = `${server.replace(/\/$/, "")}/decks/preconstructed`;
    let list = fetched.get(url);
    if (!list) {
      list = fetch(url).then((r) => (r.ok ? (r.json() as Promise<PreconstructedDeck[]>) : Promise.reject(new Error(String(r.status)))));
      // A failed read is tried again next time instead of staying cached.
      list.catch(() => fetched.delete(url));
      fetched.set(url, list);
    }
    list.then((d) => alive && setDecks(d)).catch(() => alive && !quiet && client.toast("无法读取预组卡组列表"));
    return () => {
      alive = false;
    };
  }, [server, quiet]);
  return decks;
}

/** Every deck the player can bring: their own first, then the preconstructed ones. */
export function useAllDecks(server: string, quiet = false) {
  const custom = useCustomDecks();
  const preconstructed = usePreconstructed(server, quiet);
  return { all: useMemo<PreconstructedDeck[]>(() => [...custom, ...preconstructed], [custom, preconstructed]), loaded: preconstructed.length > 0 };
}

// The deck picked in the lobby (or last used in a room); rooms start with it.
const CHOSEN_KEY = "riftbound.web.deck";
export function chosenDeckId() {
  try {
    return localStorage.getItem(CHOSEN_KEY) ?? "";
  } catch {
    return "";
  }
}
export function rememberDeck(id: string) {
  try {
    localStorage.setItem(CHOSEN_KEY, id);
  } catch {
    /* only for this visit */
  }
}

/** Why a deck cannot be brought yet, or null. Only the player's own decks can be incomplete. */
export function deckProblem(deck: PreconstructedDeck | undefined) {
  return deck && "custom" in deck ? (deckProblems(deck as CustomDeck)[0] ?? null) : null;
}

export function DeckGrid({ decks, selected, disabled, onPick }: { decks: PreconstructedDeck[]; selected?: string; disabled?: boolean; onPick: (id: string) => void }) {
  return (
    <div className="decks" role="radiogroup" aria-label="卡组">
      {decks.map((d) => {
        const legend = cardInfo(d.legendCardNo);
        const champion = cardInfo(d.championCardNo);
        return (
          <button key={d.id} role="radio" aria-checked={d.id === selected} className={`deck${d.id === selected ? " deck--on" : ""}`} disabled={disabled} onClick={() => onPick(d.id)}>
            {champion?.image && <img src={champion.image} alt="" loading="lazy" />}
            <span className="deck__name">
              {"custom" in d && <em className="deck__tag">自定义</em>}
              {d.name}
            </span>
            <span className="deck__legend">{legend?.name ?? d.legendCardNo}</span>
          </button>
        );
      })}
    </div>
  );
}

/** Paste a deck list; a parsed one is saved and handed back to open in the editor. */
export function ImportDeck({ onImported, onCancel }: { onImported: (deck: CustomDeck) => void; onCancel: () => void }) {
  const [text, setText] = useState("");
  const [errors, setErrors] = useState<string[]>([]);
  return (
    <div className="import">
      <textarea className="input import__text" rows={8} value={text} onChange={(e) => setText(e.target.value)} placeholder={"# 卡组名\n传奇 UNL-181/219 戏命师\n主牌 3 …"} />
      {errors.length > 0 && (
        <ul className="db__problems">
          {errors.slice(0, 5).map((e) => (
            <li key={e}>{e}</li>
          ))}
        </ul>
      )}
      <div className="lobby__row">
        <button
          className="btn btn--primary"
          disabled={!text.trim()}
          onClick={() => {
            const { deck, errors: found } = parseDeck(text);
            if (found.length || !deck.legendCardNo) {
              setErrors(found.length ? found : ["没有找到传奇。"]);
              return;
            }
            saveDeck(deck);
            onImported(deck);
          }}
        >
          导入并打开
        </button>
        <button className="btn btn--ghost" onClick={onCancel}>
          取消
        </button>
      </div>
    </div>
  );
}

/** The chosen deck as one control beside a mode's options; it opens the deck shelf. */
export function DeckChip({ deck, open, disabled, onToggle }: { deck?: PreconstructedDeck; open: boolean; disabled?: boolean; onToggle: () => void }) {
  const champion = deck ? cardInfo(deck.championCardNo) : undefined;
  const legend = deck ? cardInfo(deck.legendCardNo) : undefined;
  return (
    <button className="deckchip" aria-expanded={open} aria-label="更换卡组" disabled={disabled} onClick={onToggle}>
      {champion?.image ? <img className="deckchip__art" src={champion.image} alt="" draggable={false} /> : <span className="deckchip__art" aria-hidden />}
      <span className="deckchip__text">
        <b>{deck?.name ?? "选择卡组"}</b>
        {legend && <small>{legend.name}</small>}
      </span>
      <svg className="deckchip__caret" viewBox="0 0 16 16" width="14" height="14" aria-hidden fill="none" stroke="currentColor" strokeWidth="1.6" strokeLinecap="round" strokeLinejoin="round">
        <path d="M4 6l4 4 4-4" />
      </svg>
    </button>
  );
}
