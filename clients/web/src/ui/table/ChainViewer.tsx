import { useEffect } from "react";
import { AnimatePresence, motion } from "motion/react";
import { smallArt } from "../../game/art";
import { abilityText, cardInfo, cardName } from "../../game/cards";
import { chainRows } from "../../game/chainOrder";
import { chainTargets } from "../../game/chainTargets";
import type { GameObject, Snapshot, StackItem } from "../../game/types";
import { EffectText, holdToRead, type HoverHandler } from "../Card";
import { pressed, SHORTCUTS, typing, useShortcutLayer } from "./shortcuts";

type Entry = {
  key: string;
  /** Its place in the order; none for a spell in the middle of resolving. */
  place?: number;
  mine: boolean;
  hidden: boolean;
  cardNo?: string;
  name: string;
  ability?: string;
  text?: string;
  /** `valid` is false for a choice that no longer counts; it stays listed, struck through. */
  targets: { id: string; name: string; cardNo?: string; valid: boolean }[];
};

/**
 * The server masks an entry whose source this player may not see (a face-down card waiting on a battlefield): its
 * card number and effect code read "HIDDEN". `sourceVisibility: "HIDDEN"` alone is different: the effect is public,
 * only its source object can no longer be followed (a dead unit gone to a private zone, a token that is gone).
 */
function masked(item: StackItem) {
  return item.cardNo === "HIDDEN" || item.effectKind === "HIDDEN";
}

/**
 * The chain in resolution order, what resolves first leading. A masked entry keeps only its side: no art, name,
 * text or targets, and nothing from its id or effect code reaches the page.
 */
function entries(snapshot: Snapshot, objects: Record<string, GameObject>, meId: string, oppName: string): Entry[] {
  const seen = new Map<string, number>();
  const named = (id: string) => {
    if (id === meId) return { id, name: "你" };
    if (snapshot.players[id]) return { id, name: oppName };
    // A spell or skill on the chain; one that has left it since is known by its card.
    const item = snapshot.stack?.find((s) => s.stackItemId === id);
    if (item) return masked(item) ? { id, name: "未公开的效果" } : { id, name: cardName(item.cardNo), cardNo: item.cardNo };
    const o = objects[id.replace(/^STACK-\d+-/, "")];
    if (!o) return null;
    // A face-down card is named by nothing but its back.
    return o.cardNo ? { id, name: cardName(o.cardNo), cardNo: o.cardNo } : { id, name: "背面牌" };
  };
  let place = 0;
  return chainRows(snapshot).map(({ item, resolving }) => {
    if (!resolving) place++;
    const base = String(item.stackItemId ?? "item");
    // React keys must be unique; the server's ids are, but a repeat must not merge two entries.
    const n = seen.get(base) ?? 0;
    seen.set(base, n + 1);
    const key = n ? `${base}#${n}` : base;
    const mine = item.controllerId === meId;
    const at = resolving ? undefined : place;
    if (masked(item)) return { key, place: at, mine, hidden: true, name: "未公开的效果", targets: [] };
    // A source that can no longer be followed is not looked up; the entry's own card number names it.
    const src = item.sourceVisibility === "HIDDEN" ? "" : String(item.sourceObjectId ?? "");
    const cardNo = (item.cardNo as string | undefined) ?? objects[src]?.cardNo ?? undefined;
    const info = cardInfo(cardNo);
    const label = typeof item.abilityLabel === "string" && item.abilityLabel ? item.abilityLabel : undefined;
    const damaged = (item.damageDestruction as { damagedUnit?: { objectId?: string } } | undefined)?.damagedUnit?.objectId;
    const chosen = chainTargets(item);
    if (damaged && !chosen.some((t) => t.id === damaged)) chosen.push({ id: damaged, valid: true });
    const targets = chosen.flatMap(({ id, valid }) => {
      const t = named(id);
      return t ? [{ ...t, valid }] : [];
    });
    return { key, place: at, mine, hidden: false, cardNo, name: info?.name ?? label ?? "效果", ability: resolving ? "结算中" : info ? abilityText(label, cardNo) : undefined, text: info?.effect, targets };
  });
}

/** The way into the chain viewer, in the right-hand gutter while anything waits on the chain. */
export function ChainChip({ snapshot, meId, open, onToggle }: { snapshot: Snapshot; meId: string; open: boolean; onToggle: () => void }) {
  const rows = chainRows(snapshot);
  const waiting = snapshot.stack?.length ?? 0;
  const any = rows.length > 0;
  // C opens and closes the viewer, outside text fields.
  useEffect(() => {
    if (!any) return;
    const onKey = (e: KeyboardEvent) => {
      if (e.repeat || e.metaKey || e.ctrlKey || e.altKey || typing(e)) return;
      if (pressed(e, SHORTCUTS.chain)) onToggle();
    };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [any, onToggle]);
  if (!any) return null;
  // The three entries on top, the next to resolve in front.
  const pile = rows.slice(0, 3);
  const next = pile[0].item;
  return (
    <button
      className={`chainchip chainchip--${next.controllerId === meId ? "me" : "opp"}${open ? " is-open" : ""}`}
      onClick={(e) => {
        e.stopPropagation();
        onToggle();
      }}
      aria-expanded={open}
      title={`${SHORTCUTS.chain.does}（${SHORTCUTS.chain.label}）`}
    >
      <span className="chainchip__pile" aria-hidden>
        {pile
          .map(({ item }, i) => {
            const art = masked(item) ? undefined : cardInfo(item.cardNo as string | undefined)?.image;
            return art ? <img key={i} src={smallArt(art)} alt="" style={{ zIndex: 3 - i }} /> : <span key={i} className="card__back" style={{ zIndex: 3 - i }} />;
          })
          .reverse()}
      </span>
      <span className="chainchip__label">
        {/* Keyed by the count, so it pops each time the chain grows or shrinks. */}
        {waiting > 0 && (
          <motion.b key={waiting} initial={{ scale: 1.6 }} animate={{ scale: 1 }} transition={{ type: "spring", stiffness: 500, damping: 18 }}>
            {waiting}
          </motion.b>
        )}
        {waiting ? "结算链" : "结算中"}
      </span>
    </button>
  );
}

/**
 * The whole chain at once, over the board but clear of the right-hand gutter, so the pass and respond controls
 * stay in reach. It follows the live snapshot: an entry added slides in on top, a resolved one leaves, and the
 * viewer closes once the chain is empty.
 */
export function ChainViewer({
  snapshot,
  objects,
  meId,
  oppName,
  open,
  onClose,
  onPlays,
  onHover,
}: {
  snapshot: Snapshot;
  objects: Record<string, GameObject>;
  meId: string;
  oppName: string;
  open: boolean;
  onClose: () => void;
  /** Opens this game's plays. On a short screen the chain covers their usual entry (AUD-058). */
  onPlays?: () => void;
  onHover: HoverHandler;
}) {
  const list = entries(snapshot, objects, meId, oppName);
  const shown = open && list.length > 0;
  useShortcutLayer(shown, onClose, SHORTCUTS.chain);

  useEffect(() => {
    if (open && !list.length) onClose();
  }, [open, list.length, onClose]);

  return (
    <AnimatePresence>
      {shown && (
        <motion.div className="chainview" role="dialog" aria-label="结算链" onClick={onClose} initial={{ opacity: 0 }} animate={{ opacity: 1 }} exit={{ opacity: 0 }}>
          <motion.div
            className="chainview__box"
            onClick={(e) => e.stopPropagation()}
            initial={{ y: 14, scale: 0.98 }}
            animate={{ y: 0, scale: 1 }}
            exit={{ y: 10, scale: 0.98 }}
            transition={{ duration: 0.18 }}
          >
            <header className="chainview__head">
              <h3>
                结算链 <span className="muted">从上往下依次结算</span>
              </h3>
              <span className="chainview__tools">
                {onPlays && (
                  <button
                    className="btn btn--ghost btn--small"
                    onClick={() => {
                      onClose();
                      onPlays();
                    }}
                  >
                    本局出牌
                  </button>
                )}
                <button className="btn btn--ghost btn--small" onClick={onClose}>
                  关闭
                </button>
              </span>
            </header>
            <ol className="chainview__list">
              <AnimatePresence initial={false} mode="popLayout">
                {list.map((e) => (
                  <motion.li
                    key={e.key}
                    layout
                    className={`chainview__item chainview__item--${e.mine ? "me" : "opp"}${e.place === 1 ? " is-next" : ""}`}
                    initial={{ opacity: 0, y: -18, scale: 0.96 }}
                    animate={{ opacity: 1, y: 0, scale: 1 }}
                    exit={{ opacity: 0, x: 60, transition: { duration: 0.22 } }}
                    transition={{ type: "spring", stiffness: 420, damping: 34 }}
                  >
                    <span className="chainview__ord">{e.place ?? "…"}</span>
                    {e.cardNo && cardInfo(e.cardNo)?.image ? (
                      <img
                        className="chainview__art"
                        src={smallArt(cardInfo(e.cardNo)!.image!)}
                        alt=""
                        onMouseEnter={(ev) => onHover(e.cardNo ?? null, undefined, ev.currentTarget)}
                        onMouseLeave={() => onHover(null)}
                        {...holdToRead(e.cardNo)}
                      />
                    ) : (
                      <span className="chainview__art card__back" />
                    )}
                    <div className="chainview__body">
                      <p className="chainview__name">
                        {e.name}
                        <span className="chainview__side">{e.mine ? "你" : oppName}</span>
                      </p>
                      {e.ability && <p className="chainview__ability">{e.ability}</p>}
                      {e.text && (
                        <p className="chainview__text">
                          <EffectText text={e.text} />
                        </p>
                      )}
                      {e.targets.length > 0 && (
                        <p className="chainview__targets">
                          <span aria-label="目标">→</span>
                          {e.targets.map((t) => (
                            <span
                              key={t.id}
                              className={`cardref${t.valid ? "" : " is-void"}`}
                              data-card-no={t.cardNo}
                              data-object-id={t.cardNo && t.valid ? t.id : undefined}
                              title={t.valid ? undefined : "已失效"}
                            >
                              {t.name}
                            </span>
                          ))}
                        </p>
                      )}
                    </div>
                  </motion.li>
                ))}
              </AnimatePresence>
            </ol>
          </motion.div>
        </motion.div>
      )}
    </AnimatePresence>
  );
}
