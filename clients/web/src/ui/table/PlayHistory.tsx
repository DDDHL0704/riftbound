import { useEffect, useLayoutEffect, useRef } from "react";
import { AnimatePresence, motion } from "motion/react";
import type { PlayRecord, Plays } from "../../game/plays";
import { Card, type HoverHandler } from "../Card";

type Turn = { turn: number; turnPlayerId: string; records: PlayRecord[] };

/** One side's records, in the order they happened, gathered under the turn each happened in. */
function turnsOf(records: PlayRecord[]): Turn[] {
  const turns: Turn[] = [];
  for (const r of records) {
    const last = turns.at(-1);
    if (last && last.turn === r.turn) last.records.push(r);
    else turns.push({ turn: r.turn, turnPlayerId: r.turnPlayerId, records: [r] });
  }
  return turns;
}

/**
 * Everything a player played or showed this game, oldest first, so the newest sits by the bottom edge where the
 * list opens. A face-down standby card stays a card back: the record only knows that one was set. Turns are lit in
 * the colour of whoever's turn it was, so a reaction on the other player's turn stands out.
 */
export function PlayHistory({
  side,
  plays,
  meId,
  oppName,
  onSide,
  onClose,
  onHover,
}: {
  side: "opp" | "me" | null;
  plays: Plays | null;
  meId: string;
  oppName: string;
  onSide: (side: "opp" | "me") => void;
  onClose: () => void;
  onHover: HoverHandler;
}) {
  const list = useRef<HTMLOListElement>(null);
  const records = (plays?.records ?? []).filter((r) => (r.playerId === meId) === (side === "me"));
  const turns = turnsOf(records);
  const atEnd = useRef(true);

  // H opens the opponent's plays and closes the list (the last plays in the gutter give way to the chain while
  // anything waits on it); Escape closes it. Neither inside text fields.
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      const t = e.target as HTMLElement | null;
      if (e.repeat || e.metaKey || e.ctrlKey || e.altKey || t?.closest?.("input, textarea, [contenteditable]")) return;
      if (e.key === "h" || e.key === "H") {
        if (side) onClose();
        else onSide("opp");
      } else if (e.key === "Escape" && side) onClose();
    };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [side, onClose, onSide]);

  // Opens on the newest plays, and follows new ones while the list is read at its end.
  useLayoutEffect(() => {
    atEnd.current = true;
  }, [side]);
  useLayoutEffect(() => {
    const el = list.current;
    if (el && atEnd.current) el.scrollTop = el.scrollHeight;
  }, [side, records.length]);

  return (
    <AnimatePresence>
      {side && (
        <motion.div className="playlog" role="dialog" aria-label="本局出牌" onClick={onClose} initial={{ opacity: 0 }} animate={{ opacity: 1 }} exit={{ opacity: 0 }}>
          <motion.div
            className="playlog__box"
            onClick={(e) => e.stopPropagation()}
            initial={{ y: 14, scale: 0.98 }}
            animate={{ y: 0, scale: 1 }}
            exit={{ y: 10, scale: 0.98 }}
            transition={{ duration: 0.18 }}
          >
            <header className="playlog__head">
              <div className="playlog__sides" role="tablist">
                {(["opp", "me"] as const).map((s) => (
                  <button
                    key={s}
                    type="button"
                    role="tab"
                    aria-selected={s === side}
                    className={`playlog__side playlog__side--${s}${s === side ? " is-on" : ""}`}
                    onClick={() => onSide(s)}
                  >
                    {s === "opp" ? oppName : "你"}
                  </button>
                ))}
              </div>
              <button className="btn btn--ghost btn--small" onClick={onClose}>
                关闭
              </button>
            </header>
            <ol
              className="playlog__turns"
              ref={list}
              onScroll={(e) => {
                const el = e.currentTarget;
                atEnd.current = el.scrollHeight - el.scrollTop - el.clientHeight < 24;
              }}
            >
              {plays?.from != null && <li className="playlog__gap">刷新页面前的出牌没有保存，记录从第 {plays.from} 回合开始。</li>}
              {turns.map((t) => (
                <li key={`${t.turn}:${t.records[0].id}`} className={`playlog__turn playlog__turn--${t.turnPlayerId === meId ? "me" : "opp"}`}>
                  <span className="playlog__no">第 {t.turn} 回合</span>
                  <div className="playlog__cards">
                    {t.records.map((r) =>
                      r.kind === "reveal" ? (
                        <div key={r.id} className="playlog__reveal" data-record={r.id}>
                          <div className="playlog__shown">
                            {r.cards.map((c, i) => (
                              <Card key={i} cardNo={c} size="board" animate={false} onHover={onHover} />
                            ))}
                          </div>
                          <small>展示</small>
                        </div>
                      ) : (
                        <div key={r.id} className="playlog__play" data-record={r.id}>
                          <Card cardNo={r.cards[0]} size="board" animate={false} onHover={onHover} />
                        </div>
                      ),
                    )}
                  </div>
                </li>
              ))}
              {!records.length && <li className="playlog__empty">还没有出牌。</li>}
            </ol>
          </motion.div>
        </motion.div>
      )}
    </AnimatePresence>
  );
}
