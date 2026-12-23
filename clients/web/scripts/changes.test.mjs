// Run from clients/web with node --test scripts/changes.test.mjs. Vite resolves the app's TypeScript imports.
import { strict as assert } from "node:assert";
import { test } from "node:test";
import { runnerImport } from "vite";

const { module: fx } = await runnerImport("./src/game/changes.ts", { configFile: false });

const unit = (might, more = {}) => ({ effectivePower: might, basePower: 2, tags: ["CARD_TYPE:UNIT"], location: { zone: "BASE" }, isFaceDown: false, boonCount: 0, ...more });
/** A board of the viewer's objects and the opponent's, by id. */
const board = (me, opp = {}) => ({
  players: Object.fromEntries(Object.entries({ me, opp }).map(([p, objects]) => [p, { objects: Object.fromEntries(Object.entries(objects).map(([id, o]) => [id, { objectId: id, ...o }])) }])),
});
const step = [{ kind: "ANYTHING", payload: {} }];
const plan = (before, after, events = step) => fx.planChanges(before, after, events);
const mights = (...args) => Object.fromEntries(plan(...args).map((c) => [c.id, c.might]));

test("a unit's might goes up or down by the difference between the two boards, on either side of the table", () => {
  assert.deepEqual(mights(board({ a: unit(2), b: unit(3), c: unit(1) }, { x: unit(5) }), board({ a: unit(4), b: unit(3), c: unit(0) }, { x: unit(2) })), { a: 2, c: -1, x: -3 });
});

test("only units that were on the table and still are count", () => {
  const battlefield = { location: { zone: "BATTLEFIELD" } };
  const before = board({ hand: unit(2, { location: { zone: "HAND" } }), dies: unit(2), moves: unit(2), gear: unit(0, { tags: ["CARD_TYPE:EQUIPMENT"] }), hidden: unit(1, { isFaceDown: true }) });
  const after = board({ hand: unit(5), dies: unit(9, { location: { zone: "GRAVEYARD" } }), moves: unit(3, battlefield), gear: unit(1, { tags: ["CARD_TYPE:EQUIPMENT"] }), hidden: unit(4), born: unit(6) });
  assert.deepEqual(mights(before, after), { moves: 1 });
});

test("a stun and a boon show when they come, not while they stay or when they go", () => {
  const stunned = { untilEndOfTurnEffects: ["STUNNED"] };
  assert.deepEqual(plan(board({ a: unit(2) }), board({ a: unit(2, stunned) })), [{ id: "a", might: 0, stunned: true, boon: false }]);
  // Watchers and replays are sent the mark, not the turn effect.
  assert.deepEqual(plan(board({ a: unit(2) }), board({ a: unit(2, { tags: ["CARD_TYPE:UNIT", "眩晕"] }) })), [{ id: "a", might: 0, stunned: true, boon: false }]);
  assert.deepEqual(plan(board({ a: unit(2) }), board({ a: unit(3, { boonCount: 1 }) })), [{ id: "a", might: 1, stunned: false, boon: true }]);
  assert.deepEqual(plan(board({ a: unit(3, { ...stunned, boonCount: 1 }) }), board({ a: unit(3, { ...stunned, boonCount: 1 }) })), []);
  assert.deepEqual(plan(board({ a: unit(3, { ...stunned, boonCount: 1 }) }), board({ a: unit(3) })), []);
});

test("a board sent again without events and a rewind show nothing", () => {
  assert.deepEqual(plan(board({ a: unit(2) }), board({ a: unit(4) }), []), []);
  assert.deepEqual(plan(board({ a: unit(2) }), board({ a: unit(4) }), [...step, { kind: "MATCH_REWOUND", payload: {} }]), []);
});

const table = ({ me = 0, opp = 0, goal = 8, stack = [], roomStatus = "IN_PROGRESS" }) => ({
  players: Object.fromEntries(Object.entries({ me, opp }).map(([id, score]) => [id, { id, score, zones: { legendZone: [`${id}-legend`] }, objects: {} }])),
  timing: { winningScore: goal, roomStatus },
  stack,
});
const event = (kind, payload = {}) => ({ kind, payload });
const item = (stackItemId, more = {}) => ({ stackItemId, sourceObjectId: `src-${stackItemId}`, cardNo: `no-${stackItemId}`, ...more });
const around = (before, after, events = step) => fx.planTable(table(before), table(after), events);

test("a countered entry breaks as it stood on the chain; a masked one names no card", () => {
  const countered = (id) => event("STACK_ITEM_COUNTERED", { stackItemId: id, sourceObjectId: `src-${id}` });
  assert.deepEqual(around({ stack: [item("a"), item("b")] }, {}, [countered("b")]).countered, ["no-b"]);
  assert.deepEqual(around({ stack: [item("a", { cardNo: "HIDDEN" })] }, {}, [countered("a")]).countered, [undefined]);
  assert.deepEqual(around({ stack: [item("a")] }, {}, [event("STACK_ITEM_RESOLVED", { stackItemId: "a" })]).countered, []);
  assert.deepEqual(around({}, {}, [countered("a")]).countered, [], "it was never seen on the chain");
  // A watcher's chain has only slots, and the event names the card it came from.
  const slots = [item("slot-0", { sourceObjectId: "x", cardNo: "no-x" }), item("slot-1", { sourceObjectId: "y", cardNo: "no-y" })];
  assert.deepEqual(around({ stack: slots }, {}, [event("STACK_ITEM_COUNTERED", { sourceObjectId: "y" })]).countered, ["no-y"]);
});

test("a countered spell that went back to a hidden hand is told by whose entry is gone", () => {
  const chain = [item("a", { controllerId: "opp" }), item("b", { controllerId: "me" }), item("c", { controllerId: "me" })];
  const back = event("STACK_ITEM_COUNTERED", { stackItemId: "HIDDEN", sourceObjectId: "HIDDEN", controllerId: "opp" });
  assert.deepEqual(around({ stack: chain }, { stack: chain.slice(1) }, [back]).countered, ["no-a"]);
  assert.deepEqual(around({ stack: chain }, {}, [event("STACK_ITEM_COUNTERED", { controllerId: "opp" })]).countered, ["no-a"], "for a watcher");
  // One of a unit's two abilities fails while its player's other entry resolves: still that unit's.
  const both = [item("u", { controllerId: "opp" }), item("a", { controllerId: "opp" }), { ...item("u", { controllerId: "opp" }), stackItemId: "s-u2" }];
  assert.deepEqual(around({ stack: both }, { stack: [both[0]] }, [event("STACK_ITEM_COUNTERED", { sourceObjectId: "src-u", controllerId: "opp" })]).countered, ["no-u"]);
  const two = [item("a", { controllerId: "opp" }), item("d", { controllerId: "opp" }), item("b", { controllerId: "me" })];
  assert.deepEqual(around({ stack: two }, {}, [back]).countered, [], "either of two could be the one");
});

test("two spells of one player countered in a step both break, though neither is named", () => {
  const back = event("STACK_ITEM_COUNTERED", { controllerId: "opp" });
  const chain = [item("a", { controllerId: "opp" }), item("d", { controllerId: "opp" }), item("b", { controllerId: "me" })];
  assert.deepEqual(around({ stack: chain }, {}, [back, back]).countered, ["no-a", "no-d"]);
  assert.deepEqual(around({ stack: chain }, { stack: [chain[1]] }, [back, back]).countered, [], "two are told of and one is gone");
  // One of them is named: the other is the one that is left.
  const named = event("STACK_ITEM_COUNTERED", { sourceObjectId: "src-d", controllerId: "opp" });
  assert.deepEqual(around({ stack: chain }, {}, [back, named]).countered, ["no-a", "no-d"]);
  // Each player's are told apart.
  assert.deepEqual(around({ stack: chain.slice(1) }, {}, [back, event("STACK_ITEM_COUNTERED", { controllerId: "me" })]).countered, ["no-d", "no-b"]);
});

test("a legend's ability shows once: as it goes on the chain, or as it resolves without waiting there", () => {
  const legend = (stackItemId) => item(stackItemId, { sourceObjectId: "me-legend" });
  const resolved = event("LEGEND_TRIGGER_RESOLVED", { legendObjectId: "me-legend" });
  assert.deepEqual(around({}, { stack: [legend("a")] }, [event("LEGEND_ABILITY_ACTIVATED", { sourceObjectId: "me-legend" })]).legends, ["me-legend"]);
  assert.deepEqual(around({}, { stack: [legend("a")] }).legends, ["me-legend"], "a triggered one");
  assert.deepEqual(around({ stack: [item("slot-0")] }, { stack: [legend("slot-0")] }).legends, ["me-legend"], "in a slot that was taken, for a watcher");
  assert.deepEqual(around({ stack: [legend("a")] }, {}, [resolved]).legends, []);
  assert.deepEqual(around({}, {}, [resolved]).legends, ["me-legend"]);
  assert.deepEqual(around({}, {}, [event("LEGEND_ABILITY_ACTIVATED", { sourceObjectId: "opp-legend" })]).legends, ["opp-legend"]);
  assert.deepEqual(around({}, { stack: [item("b")] }).legends, [], "a card that is no legend");
});

test("match point is one short of a win at this table, and new only on the step that brings it", () => {
  assert.deepEqual(fx.matchPoint(table({ me: 7, opp: 6 })), ["me"]);
  assert.deepEqual(fx.matchPoint(table({ me: 7, opp: 8, goal: 9 })), ["opp"]);
  assert.deepEqual(fx.matchPoint(table({ me: 7, opp: 7, goal: 9 })), []);
  assert.deepEqual(fx.matchPoint(table({ me: 8, opp: 6, goal: 9 })), ["me"]);
  assert.deepEqual(fx.matchPoint(table({ me: 7, opp: 8, roomStatus: "FINISHED" })), []);
  assert.deepEqual(around({ me: 6 }, { me: 7 }).point, ["me"]);
  assert.deepEqual(around({ me: 5, opp: 7 }, { me: 7, opp: 7 }).point, ["me"]);
  // A win takes a lead: level at the goal both still need one, and one who would only draw level does not win.
  assert.deepEqual(fx.matchPoint(table({ me: 7, opp: 7 })), ["me", "opp"]);
  assert.deepEqual(fx.matchPoint(table({ me: 8, opp: 8 })), ["me", "opp"]);
  assert.deepEqual(fx.matchPoint(table({ me: 7, opp: 8 })), ["opp"]);
  assert.deepEqual(around({ me: 7, opp: 7 }, { me: 8, opp: 8 }).point, [], "both were there already");
  assert.deepEqual(around({ me: 7 }, { me: 7 }).point, []);
  assert.deepEqual(around({ me: 6 }, { me: 7 }, []).point, [], "a reconnect");
  assert.deepEqual(around({ me: 6 }, { me: 7 }, [event("MATCH_REWOUND")]).point, []);
});
