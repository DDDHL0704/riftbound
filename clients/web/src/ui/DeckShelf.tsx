import { useEffect, useMemo, useState, useSyncExternalStore } from "react";
import { client } from "../net/client";
import { smallArt } from "../game/art";
import { cardInfo } from "../game/cards";
import { deckProblems, exportDeck, parseDeck, saveDeck, useCustomDecks, type CustomDeck } from "../game/decks";
import { copyText } from "./RoomCode";
import { loadPreconstructed } from "../game/preconstructed";
import type { PreconstructedDeck } from "../game/types";

/**
 * The server's preconstructed decks, and whether they were read: a server without any has read them too (P1-11).
 * A failed read stays unsettled, so a remembered preconstructed pick is not swapped for another deck meanwhile.
 * `quiet` skips the toast when they cannot be read.
 */
function usePreconstructedRead(server: string, quiet = false) {
  const [read, setRead] = useState<{ decks: PreconstructedDeck[]; settled: boolean; failed?: boolean }>({ decks: [], settled: false });
  useEffect(() => {
    let alive = true;
    loadPreconstructed(server)
      .then((decks) => alive && setRead({ decks, settled: true }))
      .catch(() => {
        if (!alive) return;
        setRead((r) => ({ ...r, failed: true }));
        if (!quiet) client.toast("无法读取预组卡组列表");
      });
    return () => {
      alive = false;
    };
  }, [server, quiet]);
  return read;
}

/** The server's preconstructed decks; `quiet` skips the toast when they cannot be read. */
export function usePreconstructed(server: string, quiet = false) {
  return usePreconstructedRead(server, quiet).decks;
}

/** Every deck the player can bring: their own first, then the preconstructed ones. */
export function useAllDecks(server: string, quiet = false) {
  const custom = useCustomDecks();
  const { decks: preconstructed, settled, failed } = usePreconstructedRead(server, quiet);
  return { all: useMemo<PreconstructedDeck[]>(() => [...custom, ...preconstructed], [custom, preconstructed]), loaded: settled, failed };
}

// The deck picked in the lobby (or last used in a room); rooms start with it.
const CHOSEN_KEY = "riftbound.web.deck";
/** The deck picked where the browser would not keep it (storage refused or full): it counts until the page closes. */
let unkeptId: string | null = null;
export function chosenDeckId() {
  try {
    return unkeptId ?? localStorage.getItem(CHOSEN_KEY) ?? "";
  } catch {
    return "";
  }
}
const choosing = new Set<() => void>();
export function rememberDeck(id: string) {
  try {
    localStorage.setItem(CHOSEN_KEY, id);
    unkeptId = null;
  } catch {
    unkeptId = id;
  }
  choosing.forEach((fn) => fn());
}
const onChoice = (fn: () => void) => {
  choosing.add(fn);
  return () => void choosing.delete(fn);
};
export const useChosenDeckId = () => useSyncExternalStore(onChoice, chosenDeckId);

/** Why a deck cannot be brought yet, or null. Only the player's own decks can be incomplete. */
export function deckProblem(deck: PreconstructedDeck | undefined) {
  return deck && "custom" in deck ? (deckProblems(deck as CustomDeck)[0] ?? null) : null;
}

/** Every deck as a tile; `compact` lays them out as short rows (the lobby lists them all under the mode). */
export function DeckGrid({
  decks,
  selected,
  disabled,
  compact,
  onPick,
}: {
  decks: PreconstructedDeck[];
  selected?: string;
  disabled?: boolean;
  compact?: boolean;
  onPick: (id: string) => void;
}) {
  return (
    <div className={`decks${compact ? " decks--compact" : ""}`} role="radiogroup" aria-label="卡组">
      {decks.map((d) => {
        const legend = cardInfo(d.legendCardNo);
        const champion = cardInfo(d.championCardNo);
        return (
          <button key={d.id} role="radio" aria-checked={d.id === selected} className={`deck${d.id === selected ? " deck--on" : ""}`} disabled={disabled} onClick={() => onPick(d.id)}>
            {champion?.image && <img src={smallArt(champion.image)} alt="" loading="lazy" />}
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

export function CopyDeckButton({ deck }: { deck: PreconstructedDeck }) {
  const [result, setResult] = useState<{ deck: PreconstructedDeck; manual?: string } | null>(null);
  useEffect(() => {
    if (!result || result.manual) return;
    const timer = window.setTimeout(() => setResult(null), 1400);
    return () => window.clearTimeout(timer);
  }, [result]);
  const copy = async () => {
    const text = exportDeck(deck);
    setResult((await copyText(text)) ? { deck } : { deck, manual: text });
  };
  const current = result?.deck === deck ? result : null;
  return (
    <>
      <button className="btn btn--ghost" onClick={copy}>{current && !current.manual ? "已复制" : "复制牌表"}</button>
      {current?.manual && (
        <label className="deck-copy">
          自动复制失败，请手动复制牌表。
          <textarea className="input import__text" readOnly autoFocus rows={8} onFocus={(e) => e.currentTarget.select()} value={current.manual} />
        </label>
      )}
    </>
  );
}

/** Paste a deck list; a parsed one is saved and handed back to open in the editor. */
export function ImportDeck({ onImported, onCancel }: { onImported: (deck: CustomDeck) => void; onCancel: () => void }) {
  const [text, setText] = useState("");
  const [errors, setErrors] = useState<string[]>([]);
  return (
    <div className="import">
      <textarea
        className="input import__text" rows={8} aria-label="卡组牌表" value={text}
        onChange={(e) => {
          setText(e.target.value);
          if (errors.length) setErrors([]);
        }}
        placeholder={"# 卡组名\n传奇 UNL-181/219 戏命师\n主牌 3 …"}
      />
      {errors.length > 0 && (
        <ul className="db__problems" role="alert">
          {errors.slice(0, 5).map((e) => (
            <li key={e}>{e}</li>
          ))}
          {errors.length > 5 && <li>还有 {errors.length - 5} 条错误。</li>}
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
