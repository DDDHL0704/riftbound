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
