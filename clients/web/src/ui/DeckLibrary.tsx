import { useEffect, useState } from "react";
import { newDeckFrom, type CustomDeck } from "../game/decks";
import type { PreconstructedDeck } from "../game/types";
import { DeckPreview } from "./DeckPreview";
import { TryHand } from "./TryHand";
import { PublishDeck } from "./PublishDeck";
import { client } from "../net/client";
import { CopyDeckButton, DeckGrid, deckProblem, ImportDeck } from "./DeckShelf";

// A copy keeps the original as it is (AUD-022); names stay within the account's 30 characters.
const copyName = (name: string) => `${[...name].slice(0, 26).join("")}（副本）`;

/*
 * "我的卡组" from the lobby bar: every deck the player can bring, the chosen one's full list beside them, and what
 * can be done with it. Deleting stays in the editor, next to the deck's contents.
 */
export function DeckLibrary({
  decks,
  chosen,
  publish,
  onChoose,
  onEdit,
  onClose,
}: {
  decks: PreconstructedDeck[];
  chosen?: string;
  /** The own deck to open on, with the form to publish it. */
  publish?: string;
  onChoose: (id: string) => void;
  onEdit: (deck: CustomDeck) => void;
  onClose: () => void;
}) {
  const [focus, setFocus] = useState(publish ?? chosen ?? decks[0]?.id);
  const [importing, setImporting] = useState(false);
  // The practice hand belongs to the deck it was opened for; picking another deck closes it.
  const [trying, setTrying] = useState<string | null>(null);
  const [publishing, setPublishing] = useState<string | null>(publish ?? null);
  const deck = decks.find((d) => d.id === focus) ?? decks[0];
  const custom = deck && "custom" in deck;
  const problem = deckProblem(deck);

  useEffect(() => {
    const onKey = (e: KeyboardEvent) => e.key === "Escape" && onClose();
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [onClose]);

  return (
    <main className="library">
      <header className="library__bar">
        <h1 className="gallery__title">我的卡组</h1>
        <button className="btn btn--ghost" onClick={() => onEdit(newDeckFrom())}>
          新建卡组
        </button>
        <button className="btn btn--ghost" aria-expanded={importing} onClick={() => setImporting(!importing)}>
          导入卡组
        </button>
        <button className="btn btn--ghost library__back" onClick={onClose}>
          返回大厅
        </button>
      </header>
      {importing && (
        <ImportDeck
          onCancel={() => setImporting(false)}
          onImported={(d) => {
            setImporting(false);
            onEdit(d);
          }}
        />
      )}
      <section className="library__body">
        <DeckGrid decks={decks} selected={deck?.id} onPick={setFocus} />
        {deck && (
          <div className="library__side">
            <div className="library__actions">
              {deck.id === chosen ? (
                <span className="library__chosen">出战中</span>
              ) : (
                <button className="btn btn--primary" disabled={Boolean(problem)} onClick={() => onChoose(deck.id)}>
                  用这套出战
                </button>
              )}
              <button className="btn btn--ghost" onClick={() => onEdit(custom ? (deck as CustomDeck) : newDeckFrom(deck))}>
                {custom ? "编辑" : "复制并编辑"}
              </button>
              {custom && (
                <button className="btn btn--ghost" onClick={() => onEdit({ ...newDeckFrom(deck), name: copyName(deck.name), description: deck.description })}>
                  另存一份
                </button>
              )}
              <button className="btn btn--ghost" aria-expanded={trying === deck.id} disabled={Boolean(problem)} onClick={() => setTrying(trying === deck.id ? null : deck.id)}>
                试起手
              </button>
              <CopyDeckButton deck={deck} />
              {custom && client.hasAccount() && (
                <button className="btn btn--ghost" aria-expanded={publishing === deck.id} disabled={Boolean(problem)} onClick={() => setPublishing(publishing === deck.id ? null : deck.id)}>
                  公开到广场
                </button>
              )}
            </div>
            {problem && <p className="warn small">这套卡组还不完整：{problem}</p>}
            {trying === deck.id && !problem && <TryHand key={deck.id} deck={deck} />}
            {custom && publishing === deck.id && !problem && <PublishDeck key={deck.id} deck={deck as CustomDeck} onDone={() => setPublishing(null)} />}
            <DeckPreview deck={deck} />
          </div>
        )}
      </section>
    </main>
  );
}
