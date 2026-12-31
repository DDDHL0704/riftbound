// Run from clients/web with node --test scripts/barSpot.test.mjs. Vite resolves the app's TypeScript imports.
import { strict as assert } from "node:assert";
import { test } from "node:test";
import { runnerImport } from "vite";

const { barPlaces, choosePlace, strayClicks, thingsToPick } = (await runnerImport("./src/ui/table/barSpot.ts")).module;

const rect = (left, top, right, bottom) => ({ left, top, right, bottom });
/** The table of a 1440 × 900 window. */
const BOARD = rect(60, 0, 1135, 900);
const PARTS = { side: rect(60, 652, 1135, 800), hand: rect(60, 800, 1135, 900), runes: rect(698, 660, 946, 790), fields: rect(75, 190, 960, 642) };
const at = (p, height) => rect(BOARD.left + p.left, BOARD.top + p.top, BOARD.left + p.left + p.width, BOARD.top + p.top + height);
const card = (left, top) => ({ at: rect(left, top, left + 104, top + 145), zone: false });
const zone = (r) => ({ at: r, zone: true });
const AT_BASE = card(300, 665), MY_UNIT = card(240, 470), THEIR_UNIT = card(690, 215), THEIR_BASE = card(400, 55);

const pick = (now, { later = [], held, height = 115 } = {}) => {
  const places = barPlaces(BOARD, PARTS, height);
  return places[choosePlace(places.map((p) => at(p, height)), places.findIndex((p) => p.by === held), now, later)].by;
};

test("the bar opens right over the hand, clear of the runes", () => {
  const [first] = barPlaces(BOARD, PARTS, 115);
  assert.equal(first.by, "hand");
  assert.ok(at(first, 115).right < PARTS.runes.left && at(first, 115).bottom <= PARTS.hand.top);
  assert.equal(pick([THEIR_UNIT, THEIR_BASE]), "hand");
});

test("it steps aside for what can be picked, no further than it has to", () => {
  assert.equal(pick([AT_BASE]), "foot");
  assert.equal(pick([AT_BASE, MY_UNIT]), "middle");
  assert.equal(pick([AT_BASE, MY_UNIT], { height: 260 }), "top");
});

test("once open it stays, unless something to pick is under it", () => {
  assert.equal(pick([THEIR_UNIT], { held: "foot" }), "foot");
  assert.equal(pick([], { held: "top" }), "top");
  assert.equal(pick([AT_BASE], { held: "hand" }), "foot");
});

test("a place that will do for the later steps too comes first", () => {
  assert.equal(pick([THEIR_UNIT], { later: [AT_BASE] }), "foot");
});

test("a base or a battlefield still shows under the bar while most of it is clear", () => {
  const base = rect(276, 660, 682, 789);
  assert.equal(pick([zone(base)]), "foot");
  assert.equal(pick([zone(base), zone(rect(75, 190, 510, 642)), zone(rect(525, 190, 960, 642))]), "foot");
});

test("no room left of the runes: it opens over the player's side", () => {
  const places = barPlaces(BOARD, { ...PARTS, runes: rect(460, 660, 700, 790) }, 115);
  assert.deepEqual(places.map((p) => p.by), ["foot", "middle", "top"]);
});

test("what several later steps offer is looked for once, and still counts", (t) => {
  globalThis.CSS ??= { escape: (s) => s };
  const element = (id) => ({ id, getBoundingClientRect: () => rect(0, 0, 1, 1), matches: () => false });
  const units = { U1: element("U1"), U2: element("U2") };
  const looked = [];
  const board = { querySelector: (s) => (looked.push(s), units[s.match(/"(.+)"/)?.[1]] ?? null), querySelectorAll: () => [] };
  const step = (...ids) => ({ choices: ids.map((id) => ({ id })) });
  const { later } = thingsToPick(board, [step("U1", "U2", "U3"), step("U1", "U2", "U3"), step("U2", "U1")]);
  assert.equal(later.length, 2);
  assert.equal(looked.filter((s) => s.includes("data-oid")).length, 3);
});

test("only the rest of the double click that opened the bar is not for it", () => {
  /** Which of these clicks on a bar just opened are dropped, by the browser's count of each. */
  const dropped = (...counts) => counts.map(strayClicks());
  assert.deepEqual(dropped(2, 1), [true, false]);
  assert.deepEqual(dropped(2, 3, 1), [true, true, false]);
  // A click meant for it counts however soon, and so do quick ones after it, and the keyboard's (0).
  assert.deepEqual(dropped(1, 2, 3), [false, false, false]);
  assert.deepEqual(dropped(0, 2), [false, false]);
});
