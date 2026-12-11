import { useEffect, useState } from "react";
import { exportDeck, newDeckFrom, type CustomDeck } from "../game/decks";
import type { PreconstructedDeck } from "../game/types";
import { DeckPreview } from "./DeckPreview";
import { DeckGrid, deckProblem, ImportDeck } from "./DeckShelf";

/*
 * "我的卡组" from the lobby bar: every deck the player can bring, the chosen one's full list beside them, and what
 * can be done with it. Deleting stays in the editor, next to the deck's contents.
 */
export function DeckLibrary({
  decks,
  chosen,
  onChoose,
  onEdit,
  onClose,
}: {
  decks: PreconstructedDeck[];
  chosen?: string;
  onChoose: (id: string) => void;
  onEdit: (deck: CustomDeck) => void;
  onClose: () => void;
}) {
  const [focus, setFocus] = useState(chosen ?? decks[0]?.id);
  const [importing, setImporting] = useState(false);
  const [copied, setCopied] = useState(false);
  const deck = decks.find((d) => d.id === focus) ?? decks[0];
  const custom = deck && "custom" in deck;
  const problem = deckProblem(deck);

  useEffect(() => setCopied(false), [focus]);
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
              <button className="btn btn--ghost" onClick={() => void navigator.clipboard?.writeText(exportDeck(deck)).then(() => setCopied(true))}>
                {copied ? "已复制" : "导出"}
              </button>
            </div>
            {problem && <p className="warn small">这套卡组还不完整：{problem}</p>}
            <DeckPreview deck={deck} />
          </div>
        )}
      </section>
    </main>
  );
}
