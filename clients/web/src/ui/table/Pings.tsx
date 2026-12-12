import { useEffect, useLayoutEffect, useRef, useState, type RefObject } from "react";
import { createPortal } from "react-dom";
import { client, type TablePing } from "../../net/client";
import type { Snapshot } from "../../game/types";
import { hasShortcutLayer, pressed, SHORTCUTS, typing } from "./shortcuts";

/*
 * Table pings: Alt/Option+click, or G with the pointer on it, marks a public card, battlefield or chain item, and a
 * ring flashes there for both players: brass for your own marks, glacier blue for the opponent's. The server checks
 * the target and the rate; the client only keeps hidden cards (hand, face-down standby) from asking at all.
 */

/** What stands for a pingable thing on screen: a table object, a chain item, a card in an open pile viewer. */
const SPOT = "[data-oid], [data-stack], [data-ping]";
const PING_MS = 1600;

const idOf = (el: Element) => el.getAttribute("data-stack") ?? el.getAttribute("data-ping") ?? el.getAttribute("data-oid") ?? "";

/**
 * Mirrors the server's public ping targets (MatchSession.Ping.cs): a chain item whose source is shown, a battlefield,
 * or a face-up card in a legend, champion, base, battlefield, graveyard or banishment zone. Never a hand card.
 */
function isPublic(id: string, snapshot: Snapshot) {
  const item = snapshot.stack.find((s) => s.stackItemId === id);
  if (item) return item.cardNo !== "HIDDEN" && item.effectKind !== "HIDDEN";
  if (snapshot.table?.battlefields.some((bf) => bf.battlefieldObjectId === id)) return true;
  const players = Object.values(snapshot.players);
  const o = players.map((p) => p.objects[id]).find(Boolean);
  if (!o || o.isFaceDown || players.some((p) => p.zones.hand.includes(id))) return false;
  return players.some(({ zones: z }) => [z.legendZone, z.championZone, z.base, z.battlefields, z.graveyard, z.banished].some((ids) => ids.includes(id)));
}

const shown = (el: Element) => {
  const r = el.getBoundingClientRect();
  return r.width > 0 && r.height > 0;
};

/**
 * Where a ping shows: the card itself (not its gear or buttons), the whole battlefield, the chain row. A card in a pile
 * nobody has open flashes that pile's link instead. Nothing on screen, no ring.
 */
function spotFor(id: string, snapshot: Snapshot): Element | null {
  const q = CSS.escape(id);
  const spot = [...document.querySelectorAll(`[data-oid="${q}"], [data-stack="${q}"], [data-ping="${q}"]`)].find(shown);
  if (spot) return spot.querySelector(":scope > .card-slot") ?? spot;
  for (const p of Object.values(snapshot.players)) {
    const pile = p.zones.graveyard.includes(id) ? "graveyard" : p.zones.banished.includes(id) ? "banished" : null;
    if (pile) return document.querySelector(`[data-pile="${pile}:${CSS.escape(p.id)}"]`);
  }
  return null;
}

/** Alt/Option+click and the G key send pings, while the table is up. */
function usePingInput(snapshot: Snapshot) {
  const snap = useRef(snapshot);
  snap.current = snapshot;
  useEffect(() => {
    const ping = (at: Element | null | undefined) => {
      const spot = at?.closest(SPOT);
      const id = spot && idOf(spot);
      if (id && isPublic(id, snap.current)) void client.sendPing(id);
    };
    // Captured ahead of the card's own handlers: with Alt held a press neither plays, picks nor drags the card.
    const onPress = (e: MouseEvent) => {
      if (!e.altKey || hasShortcutLayer() || e.button !== 0 || !(e.target instanceof Element) || !e.target.closest(SPOT)) return;
      e.preventDefault();
      e.stopPropagation();
      if (e.type === "click") ping(e.target);
    };
    const onKey = (e: KeyboardEvent) => {
      if (e.repeat || e.metaKey || e.ctrlKey || e.altKey || typing(e) || !pressed(e, SHORTCUTS.ping)) return;
      // The innermost element under the pointer.
      ping([...document.querySelectorAll(":hover")].pop());
    };
    window.addEventListener("pointerdown", onPress, true);
    window.addEventListener("click", onPress, true);
    window.addEventListener("keydown", onKey);
    return () => {
      window.removeEventListener("pointerdown", onPress, true);
      window.removeEventListener("click", onPress, true);
      window.removeEventListener("keydown", onKey);
    };
  }, []);
}

type Ring = TablePing & { mine: boolean };

/** A ring over the marked thing; it follows the thing if the board shifts while it shows. */
function PingRing({ ring, snapshot }: { ring: Ring; snapshot: RefObject<Snapshot> }) {
  const box = useRef<HTMLDivElement>(null);
  useLayoutEffect(() => {
    let frame = 0;
    const place = () => {
      const spot = snapshot.current && spotFor(ring.targetId, snapshot.current);
      const el = box.current;
      if (spot && el) {
        const r = spot.getBoundingClientRect();
        const radius = getComputedStyle(spot).borderRadius;
        Object.assign(el.style, { left: `${r.left}px`, top: `${r.top}px`, width: `${r.width}px`, height: `${r.height}px` });
        if (radius !== "0px") el.style.borderRadius = radius;
      }
      frame = requestAnimationFrame(place);
    };
    place();
    return () => cancelAnimationFrame(frame);
  }, [ring.targetId, snapshot]);
  return <div ref={box} className={`ping ping--${ring.mine ? "me" : "opp"}`} />;
}

export function TablePings({ snapshot, meId }: { snapshot: Snapshot; meId: string }) {
  usePingInput(snapshot);
  const snap = useRef(snapshot);
  snap.current = snapshot;
  const [rings, setRings] = useState<Ring[]>([]);
  useEffect(
    () =>
      client.onPing((p) => {
        // Nothing to point at here (a card this view does not show): skip it.
        if (!spotFor(p.targetId, snap.current)) return;
        setRings((cur) => [...cur, { ...p, mine: p.playerId === meId }]);
        setTimeout(() => setRings((cur) => cur.filter((r) => r.id !== p.id)), PING_MS);
      }),
    [meId],
  );
  if (!rings.length) return null;
  return createPortal(
    <div className="pings" aria-hidden>
      {rings.map((r) => (
        <PingRing key={r.id} ring={r} snapshot={snap} />
      ))}
    </div>,
    document.body,
  );
}
