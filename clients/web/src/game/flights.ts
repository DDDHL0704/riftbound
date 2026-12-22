import type { GameEvent, Snapshot, Zones } from "./types";

/*
 * Cards going from one place to another: drawn, discarded, returned to a hand, recycled into a deck. Worked out from
 * the two boards this viewer was sent and the events between them and from nothing else, so a face is shown only at
 * an end where the viewer sees it on the board; hidden at both ends, the card flies as a back. Where the events leave
 * open which card went where, nothing flies. ui/Stage.tsx plays them.
 */

/** Where a flight leaves from or lands: a card on its own, one back of a face-down hand (from the left), or a pile. */
export type Spot =
  | { at: "card"; id: string }
  | { at: "back"; player: string; index: number }
  | { at: "deck" | "runes" | "graveyard" | "banished"; player: string };

export type Flight = {
  from: Spot;
  to: Spot;
  /** The card, when its face is seen at either end. */
  cardNo?: string;
  shownFrom: boolean;
  shownTo: boolean;
};

const DRAWN = new Set(["CARD_DRAWN", "CARD_ADDED_TO_HAND"]);
const DISCARDED = new Set(["CARD_DISCARDED", "CARDS_DISCARDED"]);
const RETURNED = new Set(["UNIT_RETURNED_TO_HAND", "EQUIPMENT_RETURNED_TO_HAND", "CARD_RETURNED_TO_HAND"]);
const RECYCLED = new Set(["CARDS_RECYCLED", "RUNE_RECYCLED", "UNIT_RETURNED_TO_DECK"]);

type Known = { spot: Spot; cardNo?: string; owner: string; rune: boolean; glides: boolean };

/** Is this player's hand laid out face up? Only the viewer's own is, and not even that one for a watcher. */
const handShown = (z: Zones, own: boolean) => own && (z.hand.length > 0 || z.handHidden === 0);
const handSize = (board: Snapshot, player: string) => {
  const z = board.players[player]?.zones;
  return z ? z.hand.length + z.handHidden : 0;
};

/** Every card the viewer can point at on this board, and where it is drawn. */
function cardsOn(board: Snapshot, viewer: string) {
  const cards = new Map<string, Known>();
  for (const { objects } of Object.values(board.players))
    for (const o of Object.values(objects)) {
      // Battlefields and legends stay where they are.
      if (o.location?.zoneKind === "battlefield-site" || o.location?.zone === "LEGEND") continue;
      cards.set(o.objectId, {
        spot: { at: "card", id: o.objectId },
        cardNo: o.cardNo ?? undefined,
        owner: o.ownerId,
        rune: false,
        // Cards of their own on the table glide into the hand already (Card.tsx, layoutId); gear pinned to a unit and
        // standby cards do not.
        glides: !o.attachedToObjectId && !o.isFaceDown,
      });
    }
  for (const [player, { zones: z }] of Object.entries(board.players)) {
    const put = (ids: string[], change: (index: number) => Partial<Known>) =>
      ids.forEach((id, i) => cards.has(id) && Object.assign(cards.get(id)!, change(i)));
    put(z.baseRunes, () => ({ rune: true }));
    put(z.graveyard, () => ({ spot: { at: "graveyard", player }, glides: false }));
    put(z.banished, () => ({ spot: { at: "banished", player }, glides: false }));
    if (!handShown(z, player === viewer)) put(z.hand, (index) => ({ spot: { at: "back", player, index } }));
  }
  return cards;
}

/** The cards an event names; one the viewer may not know comes as "HIDDEN". */
const named = ({ payload: p }: GameEvent) =>
  [p.targetObjectId, ...(Array.isArray(p.objectIds) ? p.objectIds : [])].filter((id): id is string => typeof id === "string" && id !== "HIDDEN");
const countOf = (e: GameEvent) => (typeof e.payload.count === "number" ? e.payload.count : 1);

/** The flights from one board to the next, in the order they happened. */
export function planFlights(before: Snapshot, after: Snapshot, events: GameEvent[], viewer: string): Flight[] {
  if (events.some((e) => e.kind === "MATCH_REWOUND")) return [];
  const was = cardsOn(before, viewer);
  const now = cardsOn(after, viewer);
  const flights: Flight[] = [];
  const fly = (from: Spot, to: Spot, a?: Known, b?: Known) => {
    const shownFrom = from.at !== "back" && Boolean(a?.cardNo);
    // A rune stays face up into its pile, whose back is not the cards' own.
    const shownTo = to.at === "runes" ? shownFrom : Boolean(b?.cardNo);
    flights.push({ from, to, cardNo: shownTo ? (b?.cardNo ?? a?.cardNo) : shownFrom ? a?.cardNo : undefined, shownFrom, shownTo });
  };

  // Seen before and nowhere now: into a hidden hand or a deck, whose events leave the card unnamed. A card waiting on
  // the chain and a token that is gone for good went to neither, and a burnout takes a whole graveyard into the deck.
  const away = new Set<unknown>([
    ...after.stack.map((item) => item.sourceObjectId),
    ...events.filter((e) => e.kind === "TOKEN_CEASED_TO_EXIST").map((e) => e.payload.targetObjectId),
  ]);
  const burnout = events.some((e) => e.kind === "BURNOUT_APPLIED");
  const lost = [...was].filter(([id, c]) => !now.has(id) && !away.has(id) && c.spot.at !== "back").map(([, c]) => c);
  const runes = lost.filter((c) => c.rune);
  const cards = burnout ? [] : lost.filter((c) => !c.rune);
  const returned = events.filter((e) => RETURNED.has(e.kind) && !named(e).some((id) => now.has(id))).length;
  const recycled = events.filter((e) => RECYCLED.has(e.kind)).reduce((n, e) => n + countOf(e), 0);
  const sink = returned && !recycled && cards.length <= returned ? "hand" : recycled && !returned && cards.length <= recycled ? "deck" : null;

  // Each player's new hand cards, last ones last; a draw takes them from the front. The end of the hand is what was
  // drawn: a mulligan's new cards come before the first turn's draw.
  const brought = new Set(events.filter((e) => RETURNED.has(e.kind)).flatMap(named));
  const drawn = new Map<string, string[]>();
  // What a watcher sees of a discard is its number: the cards new in that player's piles, when they are as many.
  const dropped = new Map<string, string[]>();
  const played = new Set<unknown>(before.stack.map((item) => item.sourceObjectId));
  for (const [player, { zones: z }] of Object.entries(after.players)) {
    const sum = (kinds: Set<string>, open = false) =>
      events.filter((e) => kinds.has(e.kind) && e.payload.playerId === player && !(open && named(e).length)).reduce((n, e) => n + countOf(e), 0);
    const fresh = z.hand.filter((id) => !before.players[player]?.zones.hand.includes(id) && !brought.has(id) && was.get(id)?.spot.at !== "card");
    drawn.set(player, fresh.slice(Math.max(0, fresh.length - sum(DRAWN))));
    const piled = [...z.graveyard, ...z.banished].filter((id) => !was.has(id) && !played.has(id));
    dropped.set(player, piled.length === sum(DISCARDED, true) ? piled : []);
  }

  for (const e of events) {
    const player = String(e.payload.playerId ?? "");
    if (DRAWN.has(e.kind)) {
      const z = after.players[player]?.zones;
      if (!z) continue;
      if (handShown(z, player === viewer)) for (const id of drawn.get(player)!.splice(0, countOf(e))) fly({ at: "deck", player }, { at: "card", id }, undefined, now.get(id));
      else for (let i = 0; i < countOf(e); i++) fly({ at: "deck", player }, { at: "back", player, index: 0 });
    } else if (DISCARDED.has(e.kind)) {
      const ids = named(e).length ? named(e) : (dropped.get(player)?.splice(0, countOf(e)) ?? []);
      for (const id of ids) {
        const [a, b] = [was.get(id), now.get(id)];
        if (b?.spot.at === "graveyard" || b?.spot.at === "banished") fly(a?.spot ?? { at: "back", player, index: 0 }, b.spot, a, b);
      }
    } else if (RETURNED.has(e.kind)) {
      const id = named(e).find((x) => now.has(x));
      if (id) {
        const [a, b] = [was.get(id), now.get(id)!];
        if (a && !a.glides && b.spot.at === "card") fly(a.spot, b.spot, a, b);
      } else if (sink === "hand" && cards.length) {
        const card = cards.shift()!;
        fly(card.spot, { at: "back", player: card.owner, index: 0 }, card);
      }
    } else if (RECYCLED.has(e.kind)) {
      for (const rune of runes.splice(0)) fly(rune.spot, { at: "runes", player: rune.owner }, rune);
      if (sink === "deck") for (const card of cards.splice(0)) fly(card.spot, { at: "deck", player: card.owner }, card);
    }
  }

  // Backs join a face-down hand at its end and leave from there, as its row draws them.
  for (const player of Object.keys(after.players)) {
    const seat = (spots: Spot[], size: number) => {
      const backs = spots.filter((s) => s.at === "back" && s.player === player) as Extract<Spot, { at: "back" }>[];
      backs.forEach((s, i) => (s.index = size - backs.length + i));
    };
    seat(flights.map((f) => f.to), handSize(after, player));
    seat(flights.map((f) => f.from), handSize(before, player));
  }
  // Drawn and gone again within the step: its place in the hand is not there.
  return flights.filter((f) => [f.from, f.to].every((s) => s.at !== "back" || s.index >= 0));
}

/** Seconds a flight takes, and how long after the first one the i-th of `n` leaves: one by one, a crowd closer together. */
export const FLIGHT_S = 0.4;
export const flightDelay = (i: number, n: number) => i * Math.min(0.1, 0.5 / Math.max(1, n - 1));
