import { choiceObjectIds, type ActionStep } from "../../game/actions";

/*
 * Where the options of a play wait on the board. Next to the hand is best, as the card comes from there; the bar moves
 * only when something to pick lies under it.
 */

type Rect = Pick<DOMRect, "left" | "top" | "right" | "bottom">;
/** `by` is what the bar is next to. */
export type Place = { by: "hand" | "foot" | "middle" | "top"; left: number; top: number; width: number };
/** Something to pick on the board: a card, or a whole base or battlefield. */
export type Thing = { at: Rect; zone: boolean };

const WIDTH = 600;
/** Narrower than this the bar would be a column of single words: it goes above the player's side then. */
const NARROWEST = 440;

/**
 * The places for a bar `height` high, relative to the board, the nearest to the hand first: over the player's base
 * and clear of the runes, over the foot of the battlefields, between the two rows of units there, and at the top over
 * the opponent's side.
 */
export function barPlaces(board: Rect, parts: { hand: Rect; side: Rect; runes: Rect; fields: Rect }, height: number): Place[] {
  const { hand, side, runes, fields } = parts;
  const from = side.left + 18, to = runes.left - 12;
  const beside = to - from >= NARROWEST;
  const width = Math.min(WIDTH, (board.right - board.left) * 0.92, beside ? to - from : Infinity);
  const centred = (r: Rect) => Math.max(board.left + 8, (r.left + r.right - width) / 2);
  const place = (by: Place["by"], left: number, top: number): Place => ({ by, left: Math.round(left - board.left), top: Math.round(top - board.top), width: Math.round(width) });
  return [
    ...(beside ? [place("hand", Math.max(from, Math.min(centred(hand), to - width)), hand.top - 6 - height)] : []),
    place("foot", centred(fields), side.top - 10 - height),
    place("middle", centred(fields), (fields.top + fields.bottom - height) / 2),
    place("top", centred(board), board.top + 42),
  ];
}

/** A card's edge may be under the bar; a base or a battlefield can still be clicked while half of it is clear. */
const SHARE = { card: 1 / 8, zone: 1 / 2 };
const area = (r: Rect) => Math.max(0, r.right - r.left) * Math.max(0, r.bottom - r.top);
function covers(place: Rect, { at, zone }: Thing) {
  const shared = area({ left: Math.max(place.left, at.left), top: Math.max(place.top, at.top), right: Math.min(place.right, at.right), bottom: Math.min(place.bottom, at.bottom) });
  return shared > area(at) * (zone ? SHARE.zone : SHARE.card);
}

/**
 * Which place to take: the one in use (`held`, -1 for none), unless another has less of what can be picked `now` under
 * it. A new place is chosen with the later steps in mind, so the bar does not have to move again for them.
 */
export function choosePlace(places: Rect[], held: number, now: Thing[], later: Thing[]): number {
  const count = (place: Rect, things: Thing[]) => things.filter((t) => covers(place, t)).length;
  const hidden = places.map((p) => count(p, now));
  const least = Math.min(...hidden);
  if (hidden[held] === least) return held;
  const best = places.map((p, i) => ({ i, later: count(p, later) })).filter(({ i }) => hidden[i] === least);
  return best.reduce((a, b) => (b.later < a.later ? b : a)).i;
}

const thing = (el: Element): Thing => ({ at: el.getBoundingClientRect(), zone: el.matches(".base, .field") });

/** What is lit on the board to be picked, and what the steps still to come will offer there. */
export function thingsToPick(board: Element, later: ActionStep[]): { now: Thing[]; later: Thing[] } {
  const base = board.querySelector(".side--me .base");
  // Several steps can offer the same thing: it is looked up once.
  const ids = new Set(later.flatMap((s) => s.choices.flatMap(choiceObjectIds)));
  const found = [...ids].map((id) => (id === "BASE" ? base : board.querySelector(`[data-oid="${CSS.escape(id)}"]`)));
  return {
    now: [...board.querySelectorAll(".card--legal, .gear-tag--legal, .base.is-legal, .field.is-legal")].map(thing),
    later: [...new Set(found)].filter((el) => el != null).map(thing),
  };
}

/**
 * The bar opens where a card or its menu was just clicked, so the second click of a double click lands on it. That one
 * is not meant for it: nothing in the bar was clicked for itself yet, and the browser counts it as a second (`detail`).
 * Returns whether a click is such a one; every other counts at once.
 */
export function strayClicks() {
  let used = false;
  return (detail: number) => {
    used ||= detail <= 1;
    return !used;
  };
}
