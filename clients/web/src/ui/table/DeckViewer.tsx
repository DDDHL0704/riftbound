import { useMemo } from "react";
import { motion } from "motion/react";
import type { MatchDeck } from "../../game/matchDeck";
import type { GameObject } from "../../game/types";
import { DeckPreview } from "../Lobby";

/**
 * The viewer's registered deck during a game. Each main-deck card shows how many copies are still in the
 * deck: the registered count minus the copies the viewer can see anywhere else (hand, board, piles, hero zone).
 * It only uses the viewer's own cards, so it reveals nothing about the deck order or the opponent.
 */
export function DeckViewer({ deck, meId, objects, onClose }: { deck: MatchDeck; meId: string; objects: Record<string, GameObject>; onClose: () => void }) {
  const left = useMemo(() => {
    const out = new Map<string, number>();
    for (const no of deck.mainDeck) out.set(no, (out.get(no) ?? 0) + 1);
    for (const o of Object.values(objects)) {
      // Tokens are not deck cards; a stolen card still belongs to its owner, so count by owner.
      if (o.ownerId !== meId || !o.cardNo || o.objectId.includes("-TOKEN-")) continue;
      const n = out.get(o.cardNo);
      if (n) out.set(o.cardNo, n - 1);
    }
    return out;
  }, [deck, meId, objects]);

  return (
    <div className="zoneview" role="dialog" aria-label="我的卡组" onClick={onClose}>
      <motion.div className="zoneview__box deckview" onClick={(e) => e.stopPropagation()} initial={{ opacity: 0, y: 12 }} animate={{ opacity: 1, y: 0 }}>
        <header className="zoneview__head">
          <h3>我的卡组</h3>
          <button className="btn btn--ghost btn--small" onClick={onClose}>
            关闭
          </button>
        </header>
        <DeckPreview deck={{ id: "match", name: "", description: "", ...deck }} left={left} />
      </motion.div>
    </div>
  );
}
