import { useEffect, useMemo, useRef, useState, type FocusEvent, type MouseEvent } from "react";
import { createPortal } from "react-dom";
import { AnimatePresence, motion } from "motion/react";
import { client, type ClientState } from "../../net/client";
import { cardInfo, cardName, COLOR_HEX, useCards } from "../../game/cards";
import { cue } from "../../game/sound";
import type { DraftCard, Prompt, SealedSet, Snapshot } from "../../game/types";
import { CardZoom, HoverPreview } from "../Card";
import { Name, useDisplayName } from "../Name";
import { RoomCode } from "../RoomCode";
import { Seg } from "../Pickers";
import { byCost, DOMAIN_NAME, DOMAIN_ORDER, DOMAINS, domainOf } from "./model";

/** Seats pick A, B, B, A, … over the whole table (#1248): picks 1, 4, 5, 8, 9 … go to the first seat. */
const seatAt = (first: string, second: string, pick: number) => (pick % 4 === 1 || pick % 4 === 0 ? first : second);

type Owner = { seat: string; pick: number };

/**
 * Two-player draft (unofficial, #1248): both players see one table of packs and take turns picking from it until
 * each has 36 cards; the server then hands each their picks as a sealed pool. Taken cards stay on the table, marked
 * with who took them, so either side can read what the other is building.
 */
export function DraftScreen({ state, snapshot, prompt }: { state: ClientState; snapshot: Snapshot; prompt: Prompt | null }) {
  useCards();
  const draft = snapshot.draft!;
  const me = snapshot.players[state.handle];
  const opponent = Object.values(snapshot.players).find((p) => p.id !== state.handle);
  const oppName = useDisplayName(opponent?.id) || "对手";
  const mySeat = me?.seat ?? "";
  const theirSeat = opponent?.seat ?? "";
  const total = draft.picksPerPlayer * 2;
  const mine = draft.activeSeat === mySeat;
  const pickable = prompt?.actionable ? prompt.candidates?.find((c) => c.action === "DRAFT_PICK" && c.enabled) : undefined;
  const legal = useMemo(() => new Set((pickable?.sources ?? []).map((s) => s.id)), [pickable]);
  const owners = useMemo(() => new Map<string, Owner>(draft.picks.map((p) => [p.copyId, { seat: p.seat, pick: p.pickNumber }])), [draft.picks]);
  // The other player's picks since this player last picked: what changed while they waited.
  const fresh = useMemo(() => {
    const out = new Set<string>();
    for (let i = draft.picks.length - 1; i >= 0 && draft.picks[i].seat !== mySeat; i--) out.add(draft.picks[i].copyId);
    return out;
  }, [draft.picks, mySeat]);
  // Picks left in the active seat's run: two in a row after the opening pick, one at the very end.
  const secondSeat = draft.firstPickSeat === mySeat ? theirSeat : mySeat;
  let run = 0;
  for (let n = draft.pickNumber; n <= total && seatAt(draft.firstPickSeat, secondSeat, n) === draft.activeSeat; n++) run++;

  const [shown, setShown] = useState<"all" | "left">("all");
  const [picked, setPicked] = useState<string | null>(null);
  const [zoom, setZoom] = useState<string | null>(null);
  const [peek, setPeek] = useState<{ no: string; rect: DOMRect } | null>(null);

  // A sound when the turn comes back, not on the first paint.
  const wasMine = useRef(mine);
  useEffect(() => {
    if (mine && !wasMine.current) cue("turn");
    wasMine.current = mine;
  }, [mine]);
  // A selection the other player has just taken, or one left over from the last pick, is dropped.
  useEffect(() => {
    if (picked && owners.get(picked)?.seat === mySeat) setPicked(null);
  }, [owners, picked, mySeat]);
  useEffect(() => {
    if (!peek) return;
    const clear = () => setPeek(null);
    window.addEventListener("scroll", clear, true);
    return () => window.removeEventListener("scroll", clear, true);
  }, [peek]);

  const [sets, setSets] = useState<SealedSet[]>([]);
  useEffect(() => {
    let alive = true;
    void client.listSealedSets().then((list) => alive && list && setSets(list));
    return () => {
      alive = false;
    };
  }, [state.server]);
  const packs = useMemo(() => packCounts(draft.cards), [draft.cards]);

  const take = (copyId: string) => {
    if (!mine || !legal.has(copyId) || state.pending) return;
    void client.submit({ cmdType: "DRAFT_PICK", pickNumber: draft.pickNumber, copyId }, prompt?.promptId).then((r) => r?.accepted && setPicked(null));
  };

  const groups = useMemo(() => {
    const byDomain = new Map<string, DraftCard[]>();
    for (const c of draft.cards) {
      if (shown === "left" && owners.has(c.copyId)) continue;
      const d = domainOf(cardInfo(c.cardNo));
      byDomain.set(d, [...(byDomain.get(d) ?? []), c]);
    }
    return DOMAIN_ORDER.filter((d) => byDomain.has(d)).map((d) => ({
      domain: d,
      cards: byDomain.get(d)!.sort((a, b) => byCost(a.cardNo, b.cardNo) || a.copyId.localeCompare(b.copyId)),
    }));
  }, [draft.cards, owners, shown]);
  const left = draft.cards.length - draft.picks.length;
  const blocked = mine && draft.blockedPickReason && legal.size < left;
  const name = (seat: string) => (seat === mySeat ? "你" : oppName);
  const selected = picked ? draft.cards.find((c) => c.copyId === picked) : undefined;
  const selectedOwner = selected ? owners.get(selected.copyId) : undefined;

  const card = (c: DraftCard) => {
    const info = cardInfo(c.cardNo);
    const owner = owners.get(c.copyId);
    const open = !owner;
    const out = mine && open && !legal.has(c.copyId);
    const cls = [
      "draft__card",
      owner ? (owner.seat === mySeat ? "is-mine" : "is-theirs") : "",
      out ? "is-out" : "",
      mine && legal.has(c.copyId) ? "is-legal" : "",
      fresh.has(c.copyId) ? "is-fresh" : "",
      picked === c.copyId ? "is-picked" : "",
      c.foil ? "is-foil" : "",
    ]
      .filter(Boolean)
      .join(" ");
    // On a touch screen a tap would leave the preview over the table; the chosen card's bar opens it large instead.
    const peekAt = (e: MouseEvent<HTMLElement> | FocusEvent<HTMLElement>) => hoverable && setPeek({ no: c.cardNo, rect: e.currentTarget.getBoundingClientRect() });
    return (
      <button
        key={c.copyId}
        className={cls}
        aria-pressed={picked === c.copyId}
        aria-label={`${cardName(c.cardNo)}${owner ? `，第 ${owner.pick} 选被 ${name(owner.seat)} 拿走` : out ? "，现在不能选" : ""}`}
        title={out ? (draft.blockedPickReason ?? undefined) : undefined}
        onClick={() => setPicked(picked === c.copyId ? null : c.copyId)}
        onDoubleClick={() => take(c.copyId)}
        onMouseEnter={peekAt}
        onMouseLeave={() => setPeek(null)}
        onFocus={peekAt}
        onBlur={() => setPeek(null)}
      >
        {info?.image ? <img src={info.image} alt="" loading="lazy" draggable={false} /> : <span className="draft__fallback">{cardName(c.cardNo)}</span>}
        {owner && (
          <span className="draft__owner">
            <span>{name(owner.seat)}</span>
            <b>{owner.pick}</b>
          </span>
        )}
      </button>
    );
  };

  const seatChip = (seat: string, handle: string | undefined, self: boolean) => {
    const cards = draft.picks.filter((p) => p.seat === seat);
    const active = draft.activeSeat === seat;
    return (
      <div className={`draft__seat${self ? " draft__seat--self" : ""}${active ? " is-active" : ""}`}>
        {handle ? <Name handle={handle} className="draft__seat-name" /> : <span className="draft__seat-name">对手</span>}
        <span className="draft__seat-count">
          <b>{cards.length}</b>/{draft.picksPerPlayer}
        </span>
        <DomainDots copies={cards.map((p) => draft.cards.find((c) => c.copyId === p.copyId)?.cardNo ?? "")} />
      </div>
    );
  };

  return (
    <main className="sealed draft">
      <header className="sealed__head draft__head">
        <div>
          <p className="muted small">
            两人轮抽 · {packs.map((p) => `${sets.find((s) => s.setCode === p.setCode)?.name ?? p.setCode}×${p.count}`).join(" + ")} · 三局两胜
          </p>
          <RoomCode code={state.roomId} className="setup__code" />
        </div>
        <div className="draft__turn">
          {seatChip(mySeat, state.handle, true)}
          <div className="draft__clock" aria-live="polite">
            <b>{draft.pickNumber}</b>
            <span>/ {total}</span>
            <strong className={mine ? "is-mine" : ""}>{mine ? (run > 1 ? `轮到你 · 连选 ${run} 张` : "轮到你") : `等待 ${oppName} 选牌`}</strong>
          </div>
          {seatChip(theirSeat, opponent?.id, false)}
        </div>
        <button className="btn btn--ghost" onClick={() => client.leaveRoom()}>
          返回大厅
        </button>
      </header>

      <div className="draft__body">
        <section className="draft__table" aria-label="牌桌">
          <div className="draft__bar">
            <Seg
              label="显示"
              value={shown}
              options={[
                ["all", `全部 ${draft.cards.length}`],
                ["left", `剩余 ${left}`],
              ]}
              onChange={setShown}
            />
            {blocked && <p className="draft__blocked small">置灰的牌：{draft.blockedPickReason}</p>}
          </div>
          {groups.map((g) => (
            <section key={g.domain} className="sb__group draft__group">
              <h3 className="sb__domain" title={DOMAIN_NAME[g.domain]}>
                <i className={`sb__dot sb__dot--${g.domain}`} style={DOMAINS.includes(g.domain) ? { background: COLOR_HEX[g.domain] } : undefined} />
                <span>{g.cards.length}</span>
              </h3>
              <div className="draft__grid">{g.cards.map(card)}</div>
            </section>
          ))}
        </section>

        <aside className="draft__side">
          <PickList handle={state.handle} self cards={draft.picks.filter((p) => p.seat === mySeat).map((p) => byId(draft.cards, p.copyId))} fresh={fresh} onPeek={setZoom} />
          <PickList handle={opponent?.id} cards={draft.picks.filter((p) => p.seat === theirSeat).map((p) => byId(draft.cards, p.copyId))} fresh={fresh} onPeek={setZoom} />
        </aside>
      </div>

      <AnimatePresence>
        {selected && (
          <motion.div className="draft__pick" initial={{ y: 24, opacity: 0 }} animate={{ y: 0, opacity: 1 }} exit={{ y: 24, opacity: 0 }} transition={{ duration: 0.16 }}>
            <button className="draft__pick-face" aria-label={`放大${cardName(selected.cardNo)}`} onClick={() => setZoom(selected.cardNo)}>
              {cardInfo(selected.cardNo)?.image && <img src={cardInfo(selected.cardNo)!.image!} alt="" />}
            </button>
            <div className="draft__pick-text">
              <strong>{cardName(selected.cardNo)}</strong>
              <span className="muted small">
                {selectedOwner
                  ? `第 ${selectedOwner.pick} 选被 ${name(selectedOwner.seat)} 拿走`
                  : !mine
                    ? `等待 ${oppName} 选牌`
                    : legal.has(selected.copyId)
                      ? `第 ${draft.pickNumber} 选`
                      : (draft.blockedPickReason ?? "现在不能选这张")}
              </span>
            </div>
            {mine && !selectedOwner && legal.has(selected.copyId) && (
              <button className="btn btn--primary" disabled={state.pending} onClick={() => take(selected.copyId)}>
                拿走
              </button>
            )}
            <button className="btn btn--ghost btn--small" aria-label="取消选择" onClick={() => setPicked(null)}>
              ✕
            </button>
          </motion.div>
        )}
      </AnimatePresence>

      {peek && createPortal(<HoverPreview key={peek.no} cardNo={peek.no} rect={peek.rect} />, document.body)}
      <AnimatePresence>{zoom && <CardZoom key={zoom} cardNo={zoom} onClose={() => setZoom(null)} />}</AnimatePresence>
    </main>
  );
}

const hoverable = typeof matchMedia === "function" && matchMedia("(hover: hover)").matches;

const byId = (cards: DraftCard[], copyId: string) => cards.find((c) => c.copyId === copyId)!;

/** Packs on the table by set, from the cards' copy ids ("p03-s07" is pack 3). */
function packCounts(cards: DraftCard[]) {
  const seen = new Map<string, Set<string>>();
  for (const c of cards) {
    const pack = c.copyId.split("-")[0];
    seen.set(c.setCode, (seen.get(c.setCode) ?? new Set()).add(pack));
  }
  return [...seen].map(([setCode, ids]) => ({ setCode, count: ids.size }));
}

/** How many of a player's picks fall in each domain, as coloured dots. */
function DomainDots({ copies }: { copies: string[] }) {
  const counts = new Map<string, number>();
  for (const no of copies) {
    const d = domainOf(cardInfo(no));
    counts.set(d, (counts.get(d) ?? 0) + 1);
  }
  return (
    <span className="draft__dots">
      {DOMAIN_ORDER.filter((d) => counts.has(d)).map((d) => (
        <span key={d} title={DOMAIN_NAME[d]}>
          <i className={`sb__dot sb__dot--${d}`} style={DOMAINS.includes(d) ? { background: COLOR_HEX[d] } : undefined} />
          {counts.get(d)}
        </span>
      ))}
    </span>
  );
}

/** One player's picks as a list by cost, the other player's newest picks marked. */
function PickList({ handle, self, cards, fresh, onPeek }: { handle?: string; self?: boolean; cards: DraftCard[]; fresh: Set<string>; onPeek: (no: string) => void }) {
  const rows = [...cards].sort((a, b) => byCost(a.cardNo, b.cardNo));
  return (
    <section className={`draft__list${self ? " draft__list--self" : ""}`}>
      <h3>
        {handle ? <Name handle={handle} /> : <span>对手</span>}
        <b>{cards.length}</b>
      </h3>
      <ol>
        {rows.map((c) => {
          const info = cardInfo(c.cardNo);
          const d = domainOf(info);
          return (
            <li key={c.copyId} className={fresh.has(c.copyId) ? "is-fresh" : ""}>
              <button onClick={() => onPeek(c.cardNo)}>
                <i className={`sb__dot sb__dot--${d}`} style={DOMAINS.includes(d) ? { background: COLOR_HEX[d] } : undefined} />
                <span className="draft__cost">{info?.cost ?? ""}</span>
                <span className="draft__name">{cardName(c.cardNo)}</span>
              </button>
            </li>
          );
        })}
      </ol>
    </section>
  );
}
