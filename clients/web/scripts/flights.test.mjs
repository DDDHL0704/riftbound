// Run from clients/web with node --test scripts/flights.test.mjs. Vite resolves the app's TypeScript imports.
import { strict as assert } from "node:assert";
import { test } from "node:test";
import { runnerImport } from "vite";

const { module: fx } = await runnerImport("./src/game/flights.ts", { configFile: false });

const ZONES = { mainDeckCount: 30, runeDeckCount: 12, hand: [], handHidden: 0, base: [], baseCards: [], baseRunes: [], battlefields: [], graveyard: [], banished: [], legendZone: [], championZone: [] };

/** One player's side: ids by zone (a hidden hand is a number). `more` changes single objects, e.g. gear on a unit. */
function side(id, { hand = [], more = {}, ...zones } = {}) {
  const hidden = typeof hand === "number";
  const z = { ...ZONES, ...zones, hand: hidden ? [] : hand, handHidden: hidden ? hand : 0 };
  const seen = [...z.hand, ...z.baseCards, ...z.baseRunes, ...z.battlefields, ...z.graveyard, ...z.banished];
  const objects = Object.fromEntries(seen.map((o) => [o, { objectId: o, cardNo: `no-${o}`, ownerId: id, location: { playerId: id, zone: "BASE", zoneKind: "base" }, ...more[o] }]));
  return { id, zones: z, objects };
}
const board = (me, opp, stack = []) => ({ players: { me: side("me", me), opp: side("opp", opp) }, stack });
const event = (kind, payload = {}) => ({ kind, description: "", payload });
const plan = (before, after, events, viewer = "me") => fx.planFlights(before, after, events, viewer);
/** A flight as one line: where from, where to, and the faces shown at the two ends. */
const spot = (s) => (s.at === "card" || s.at === "slot" ? s.id : s.at === "slots" ? `one beside ${s.id}` : s.at === "back" ? `${s.player}[${s.index}]` : s.player ? `${s.at}:${s.player}` : s.at);
const line = (f) => `${spot(f.from)} ${f.shownFrom ? "face" : "back"} > ${spot(f.to)} ${f.shownTo ? "face" : "back"}${f.cardNo ? ` ${f.cardNo}` : ""}`;
const lines = (...args) => plan(...args).map(line);

test("the viewer's own draws leave the deck face down and land face up, in the order they joined the hand", () => {
  assert.deepEqual(lines(board({ hand: ["a"] }, {}), board({ hand: ["a", "b", "c"] }, {}), [event("CARD_DRAWN", { playerId: "me", count: 2 })]), [
    "deck:me back > b face no-b",
    "deck:me back > c face no-c",
  ]);
});

test("the opponent's draws are backs from their deck to the end of their hand, with no card named", () => {
  const flights = plan(board({}, { hand: 4 }), board({}, { hand: 6 }), [event("CARD_DRAWN", { playerId: "opp", count: 2 })]);
  assert.deepEqual(flights.map(line), ["deck:opp back > opp[4] back", "deck:opp back > opp[5] back"]);
  assert.ok(flights.every((f) => f.cardNo === undefined));
});

test("only as many cards fly as were drawn: a swapped opening hand has its own animation", () => {
  const before = board({ hand: ["a", "b", "c", "d"] }, {});
  const after = board({ hand: ["a", "b", "x", "y", "z"] }, {});
  assert.deepEqual(lines(before, after, [event("MULLIGAN_COMPLETED", { playerId: "me" }), event("CARD_DRAWN", { playerId: "me", count: 1 })]), ["deck:me back > z face no-z"]);
  assert.deepEqual(lines(before, after, [event("MULLIGAN_COMPLETED", { playerId: "me" })]), []);
  assert.deepEqual(lines(board({}, {}), board({ hand: ["a", "b"] }, { hand: 2 }), [event("OPENING_HAND_DRAWN", { playerId: "me", drawCount: 2 })]), []);
});

test("a card taken from looked-at deck cards flies like a draw; the rest goes back unseen", () => {
  const events = [event("CARD_ADDED_TO_HAND", { playerId: "me", count: 1, cardIds: ["b"] }), event("CARDS_RECYCLED", { playerId: "me", count: 2, cardIds: ["HIDDEN", "HIDDEN"] })];
  assert.deepEqual(lines(board({ hand: ["a"] }, {}), board({ hand: ["a", "b"] }, {}), events), ["deck:me back > b face no-b"]);
});

test("both players discard their hands and draw anew: one flight per card, each back in its own place", () => {
  const before = board({ hand: ["a", "b"] }, { hand: 3 });
  const after = board({ hand: ["x"], graveyard: ["a", "b"] }, { hand: 2, graveyard: ["p", "q", "r"] });
  const events = [
    event("CARDS_DISCARDED", { playerId: "me", count: 2, objectIds: ["a", "b"] }),
    event("CARDS_DISCARDED", { playerId: "opp", count: 3, objectIds: ["p", "q", "r"] }),
    event("CARD_DRAWN", { playerId: "me", count: 1 }),
    event("CARD_DRAWN", { playerId: "opp", count: 2 }),
  ];
  assert.deepEqual(lines(before, after, events), [
    "a face > graveyard:me face no-a",
    "b face > graveyard:me face no-b",
    "opp[0] back > graveyard:opp face no-p",
    "opp[1] back > graveyard:opp face no-q",
    "opp[2] back > graveyard:opp face no-r",
    "deck:me back > x face no-x",
    "deck:opp back > opp[0] back",
    "deck:opp back > opp[1] back",
  ]);
});

test("a discarded card that is banished instead goes to that pile", () => {
  assert.deepEqual(lines(board({ hand: ["a"] }, {}), board({ banished: ["a"] }, {}), [event("CARD_DISCARDED", { playerId: "me", targetObjectId: "a", destinationZone: "BANISHED" })]), ["a face > banished:me face no-a"]);
});

test("discards turned into a banishment fly to that pile; cards banished for any other reason do not", () => {
  const instead = (kind, more) => event(kind, { destinationZone: "BANISHED", replacedAction: "DISCARD", ...more });
  const before = board({ hand: ["a", "b", "c"] }, { hand: 3 });
  assert.deepEqual(lines(before, board({ hand: ["b", "c"], banished: ["a"] }, { hand: 3 }), [instead("CARD_BANISHED", { playerId: "me", targetObjectId: "a" })]), ["a face > banished:me face no-a"]);
  const both = board({ hand: ["c"], banished: ["a", "b"] }, { hand: 1, banished: ["p", "q"] });
  const mine = ["a face > banished:me face no-a", "b face > banished:me face no-b"];
  const theirs = ["opp[1] back > banished:opp face no-p", "opp[2] back > banished:opp face no-q"];
  assert.deepEqual(lines(before, both, [instead("CARDS_BANISHED", { playerId: "me", count: 2, objectIds: ["a", "b"] }), instead("CARDS_BANISHED", { playerId: "opp", count: 2, objectIds: ["p", "q"] })]), [...mine, ...theirs]);
  assert.deepEqual(lines(before, both, [instead("CARDS_BANISHED", { playerId: "opp", count: 2 })]), theirs, "told only how many");
  // 无尽秘藏 itself takes hand and graveyard away as it is played.
  assert.deepEqual(lines(before, both, [event("CARDS_BANISHED", { playerId: "me", count: 2, cardIds: ["a", "b"], fromZones: ["HAND", "GRAVEYARD"], destinationZone: "BANISHED" })]), []);
  assert.deepEqual(lines(before, both, [event("CARD_BANISHED", { playerId: "me", targetObjectId: "a", fromZone: "HAND", destinationZone: "BANISHED" })]), []);
});

test("discarded, and shuffled into the deck by a burnout in the same step: nothing to show", () => {
  const events = [event("CARDS_DISCARDED", { playerId: "me", count: 1, objectIds: ["HIDDEN"] }), event("BURNOUT_APPLIED", { playerId: "me" }), event("CARDS_RECYCLED", { playerId: "me", count: 3 })];
  assert.deepEqual(lines(board({ hand: ["a"], graveyard: ["g", "h"] }, {}), board({}, {}), events), []);
});

test("a unit back in the opponent's hand leaves face up and arrives as their last back", () => {
  const events = [event("UNIT_RETURNED_TO_HAND", { sourceObjectId: "s", targetObjectId: "HIDDEN", ownerPlayerId: "opp" })];
  const flights = plan(board({}, { hand: 2, baseCards: ["u", "v"] }), board({}, { hand: 3, baseCards: ["v"] }), events);
  assert.deepEqual(flights.map(line), ["u face > opp[2] back no-u"]);
});

test("the viewer's own unit already glides into the hand; gear on a unit, a standby card and a pile's card fly", () => {
  const back = (id) => event("CARD_RETURNED_TO_HAND", { targetObjectId: id });
  assert.deepEqual(lines(board({ baseCards: ["u"] }, {}), board({ hand: ["u"] }, {}), [event("UNIT_RETURNED_TO_HAND", { targetObjectId: "u" })]), []);
  const before = board({ baseCards: ["u", "gear", "trap"], graveyard: ["g"], more: { gear: { attachedToObjectId: "u" }, trap: { isFaceDown: true } } }, {});
  const after = board({ baseCards: ["u"], hand: ["gear", "trap", "g"] }, {});
  assert.deepEqual(lines(before, after, [event("EQUIPMENT_RETURNED_TO_HAND", { targetObjectId: "gear" }), back("trap"), back("g")]), [
    "gear face > gear face no-gear",
    "trap face > trap face no-trap",
    "graveyard:me face > g face no-g",
  ]);
});

test("a returned card and a drawn one in the same step are told apart", () => {
  const events = [event("CARD_RETURNED_TO_HAND", { targetObjectId: "g" }), event("CARD_DRAWN", { playerId: "me", count: 1 })];
  assert.deepEqual(lines(board({ graveyard: ["g"] }, {}), board({ hand: ["g", "d"] }, {}), events), ["graveyard:me face > g face no-g", "deck:me back > d face no-d"]);
});

test("cards recycled from sight fly to their owner's deck and turn over; those from the deck itself do not", () => {
  const before = board({ hand: ["h"], graveyard: ["a", "b"] }, { baseCards: ["u"] });
  const after = board({ graveyard: ["b"] }, {});
  assert.deepEqual(lines(before, after, [event("CARDS_RECYCLED", { playerId: "me", count: 5, cardIds: Array(5).fill("HIDDEN") })]), [
    "h face > deck:me back no-h",
    "graveyard:me face > deck:me back no-a",
    "u face > deck:opp back no-u",
  ]);
});

test("a recycled rune goes to the rune pile face up", () => {
  const events = [event("RUNE_RECYCLED", { playerId: "opp", sourceObjectId: "r1" }), event("CARD_PLAYED", { playerId: "opp" })];
  assert.deepEqual(lines(board({}, { baseRunes: ["r1", "r2"] }), board({}, { baseRunes: ["r2"] }), events), ["r1 face > runes:opp face no-r1"]);
});

test("a rune recycled to pay for something is no other card's way into the deck", () => {
  const before = board({}, { hand: 1, baseRunes: ["r1", "r2"], baseCards: ["u"] });
  const paid = event("RUNE_RECYCLED", { playerId: "opp", sourceObjectId: "r1" });
  const rune = "r1 face > runes:opp face no-r1";
  assert.deepEqual(lines(before, board({}, { hand: 1, baseRunes: ["r2"] }), [paid, event("CARD_HIDDEN", { playerId: "opp", sourceObjectId: "HIDDEN" })]), [rune], "a chosen champion put face down");
  assert.deepEqual(lines(before, board({}, { hand: 2, baseRunes: ["r2"] }), [paid, event("UNIT_RETURNED_TO_HAND", { targetObjectId: "HIDDEN" })]), [rune, "u face > opp[1] back no-u"], "a unit returned as part of the cost");
});

test("nothing flies where the events leave it open which card went where", () => {
  const before = board({}, { hand: 1, baseCards: ["u"], graveyard: ["g"] });
  const after = board({}, { hand: 2 });
  const back = event("UNIT_RETURNED_TO_HAND", { targetObjectId: "HIDDEN" });
  assert.deepEqual(lines(before, after, [back, event("CARDS_RECYCLED", { playerId: "opp", count: 1 })]), []);
  assert.deepEqual(lines(before, after, [back]), [], "two cards gone, one return");
});

test("a token that is gone for good and a card now on the chain went to no hand or deck", () => {
  const events = [event("CARDS_RECYCLED", { playerId: "opp", count: 2 }), event("TOKEN_CEASED_TO_EXIST", { targetObjectId: "t" })];
  const before = board({}, { baseCards: ["t"], graveyard: ["s", "g"] });
  assert.deepEqual(lines(before, board({}, {}, [{ sourceObjectId: "s" }]), events), ["graveyard:opp face > deck:opp back no-g"]);
  // A watcher's events do not say which card the token was.
  const gone = event("TOKEN_CEASED_TO_EXIST");
  assert.deepEqual(lines(board({}, { hand: 1, baseCards: ["t"] }), board({}, { hand: 1 }), [event("UNIT_RETURNED_TO_HAND"), gone]), []);
  assert.deepEqual(lines(before, board({}, {}), [event("CARDS_RECYCLED", { playerId: "opp", count: 3 }), gone]), []);
});

test("a watcher sees neither hand: draws are backs, and a discard shows its face only in the pile", () => {
  const before = board({ hand: 3 }, { hand: 2, graveyard: ["old"] });
  const after = board({ hand: 4 }, { hand: 1, graveyard: ["old", "p"] });
  const flights = plan(before, after, [event("CARD_DRAWN", { playerId: "me", count: 1 }), event("CARDS_DISCARDED", { playerId: "opp", count: 1 })]);
  assert.deepEqual(flights.map(line), ["deck:me back > me[3] back", "opp[1] back > graveyard:opp face no-p"]);
  // Two new cards in the pile and one discard: which one was it?
  assert.deepEqual(lines(before, board({ hand: 3 }, { hand: 1, graveyard: ["old", "p", "q"] }), [event("CARDS_DISCARDED", { playerId: "opp", count: 1 })]), []);
});

test("a replay names no discarded cards: the viewer's own fly from the hand they lay in", () => {
  const events = [event("CARDS_DISCARDED", { playerId: "me", count: 2 }), event("CARD_DRAWN", { playerId: "me", count: 1 })];
  const before = board({ hand: ["a", "b"], baseCards: ["u"], graveyard: ["old"] }, {});
  assert.deepEqual(lines(before, board({ hand: ["x"], baseCards: ["u"], graveyard: ["old", "a", "b"] }, {}), events), [
    "a face > graveyard:me face no-a",
    "b face > graveyard:me face no-b",
    "deck:me back > x face no-x",
  ]);
  assert.deepEqual(lines(before, board({ hand: ["x"], graveyard: ["old", "a", "b", "u"] }, {}), events).length, 3, "a unit that died in the same step is none of them");
});

const worn = (unit) => ({ attachedToObjectId: unit });

test("gear put on a unit flies there from its own place or from another unit", () => {
  const events = [event("EQUIPMENT_ATTACHED", {})];
  const on = (unit, side = {}) => board({ baseCards: ["g", "u", "v"], ...side, more: { g: worn(unit) } }, {});
  assert.deepEqual(lines(board({ baseCards: ["g", "u", "v"] }, {}), on("u"), events), ["g face > g face no-g"]);
  assert.deepEqual(lines(on("u"), on("v"), events), ["g face > g face no-g"]);
  assert.deepEqual(lines({ ...on(null), stack: [{ sourceObjectId: "g" }] }, on("u"), events), ["g face > g face no-g"], "its ability waited on the chain, not the card");
  assert.deepEqual(lines(on("u"), on("u"), events), [], "it stays where it is");
});

test("gear left behind by its unit flies back to its own place; gear that comes with a sent-again board does not", () => {
  const before = board({ baseCards: ["g", "u"], more: { g: worn("u") } }, {});
  assert.deepEqual(lines(before, board({ baseCards: ["g"], graveyard: ["u"] }, {}), [event("UNIT_DESTROYED", { targetObjectId: "u" })]), ["g face > g face no-g"]);
  assert.deepEqual(lines(before, board({ baseCards: ["g", "u"] }, {}), []), []);
});

test("a standby card that is played turns up where it lay, for its owner and for the other player; a unit goes on to its place", () => {
  const field = (...standbySlots) => ({ table: { battlefields: [{ battlefieldObjectId: "f", standbySlots }] } });
  const played = { ...event("CARD_REVEALED", { playerId: "me", sourceObjectId: "s", battlefieldObjectId: "f" }), objectRefs: [{ objectId: "s", cardNo: "no-s" }, { objectId: "f", cardNo: "no-f" }] };
  const after = { ...board({}, {}, [{ sourceObjectId: "s" }]), ...field() };
  const own = { ...board({ battlefields: ["s"], more: { s: { isFaceDown: true } } }, {}), ...field({ slotId: "f:1", sidePlayerId: "me", objectId: "s" }) };
  assert.deepEqual(lines(own, after, [played]), ["s back > s face no-s"]);
  const hidden = { ...board({}, {}), ...field({ slotId: "f:1", sidePlayerId: "opp", objectId: "x" }, { slotId: "f:2", sidePlayerId: "me" }) };
  assert.deepEqual(lines(hidden, after, [played]), ["f:2 back > f:2 face no-s"]);
  assert.deepEqual(lines(hidden, after, [played], "watcher"), ["f:2 back > f:2 face no-s"]);
  const two = { ...board({}, {}), ...field({ slotId: "f:1", sidePlayerId: "me" }, { slotId: "f:2", sidePlayerId: "me" }) };
  // Either of two could be the one: it does not matter to what is shown which it was.
  assert.deepEqual(lines(two, after, [played]), ["one beside f:1 back > one beside f:1 face no-s"]);
  const unit = { ...board({ battlefields: ["s"] }, {}), ...field() };
  assert.deepEqual(lines(own, unit, [played]), ["s back > s face no-s"]);
  assert.deepEqual(lines(hidden, unit, [played]), ["f:2 back > s face no-s"]);
  // One that stays where it turned over lands on nothing (Stage.tsx).
  const stays = (after) => plan(own, after, [played]).map((f) => f.revealed && f.from === f.to);
  assert.deepEqual([stays(after), stays(unit)], [[true], [false]]);
});

test("a rewind plays nothing", () => {
  assert.deepEqual(lines(board({ hand: ["a"] }, {}), board({ hand: ["a", "b"] }, {}), [event("CARD_DRAWN", { playerId: "me", count: 1 }), event("MATCH_REWOUND", {})]), []);
});

test("the cards of one step leave one after another, a tenth of a second apart until they get many", () => {
  const starts = (n) => Array.from({ length: n }, (_, i) => fx.flightDelay(i, n));
  assert.deepEqual(starts(1), [0]);
  assert.deepEqual(starts(3).map((s) => s.toFixed(2)), ["0.00", "0.10", "0.20"]);
  // One that turns over is in the air longest; a whole step is still done within about a second.
  for (const n of [6, 17, 60]) assert.ok(Math.max(...starts(n)) + Math.max(fx.flightTime({}), fx.flightTime({ revealed: true })) < 1.11, `${n} cards`);
});
