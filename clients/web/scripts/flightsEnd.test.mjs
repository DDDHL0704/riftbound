// Run from clients/web with node --test scripts/flightsEnd.test.mjs. Vite resolves the app's TypeScript imports.
// What the table still shows of earlier steps once a new board is there: the component's own methods, called as React calls them.
import { strict as assert } from "node:assert";
import { test } from "node:test";
import { runnerImport } from "vite";

const lit = new Set();
const unit = { classList: { remove: (cls) => lit.delete(cls) } };
const deaf = { addEventListener() {} };
Object.assign(globalThis, deaf, {
  window: globalThis,
  location: new URL("http://127.0.0.1/"),
  matchMedia: () => ({ matches: false }),
  document: {
    ...deaf,
    documentElement: { dataset: {} },
    // A tab in the background is drawn nothing new, so what is left to see was there before.
    hidden: true,
    querySelector: () => null,
    querySelectorAll: (selector) => (lit.has(selector.slice(1)) ? [unit] : []),
  },
});
const { Flights } = (await runnerImport("./src/ui/Stage.tsx", { configFile: false })).module;

const board = (roomStatus = "IN_PROGRESS") => ({ players: {}, stack: [], timing: { roomStatus } });

/** A card in the air, one breaking on the chain and a ringed legend, and then the next board: what is left of the three? */
const left = (before, after, ...kinds) => {
  lit.add("fx-legend");
  const place = {};
  const props = { snapshot: before, meId: "me", batches: [] };
  const table = new Flights(props);
  table.state = { flying: [{ slot: { style: { setProperty: (name, value) => (place[name] = value) } } }], broken: [{}] };
  table.setState = (state) => Object.assign(table.state, state);
  table.props = { ...props, snapshot: after, batches: kinds.length ? [{ seq: 1, events: kinds.map((kind) => ({ kind, payload: {} })) }] : [] };
  table.componentDidUpdate(props, null, table.getSnapshotBeforeUpdate(props));
  return { flying: table.state.flying.length, broken: table.state.broken.length, ring: lit.has("fx-legend"), landsAtOnce: place["--fly"] === "0s" && place["--wait"] === "0s" };
};
const nothing = { flying: 0, broken: 0, ring: false, landsAtOnce: true };
const all = { flying: 1, broken: 1, ring: true, landsAtOnce: false };

test("a rewind and the end of the match end what is in the air, on the chain and around a legend", () => {
  assert.deepEqual(left(board(), board(), "MATCH_REWOUND"), nothing);
  assert.deepEqual(left(board(), board("FINISHED"), "SCORE_GAINED", "MATCH_WON"), nothing);
});

test("the next step of play lets them go on, as does a board that is only sent again", () => {
  assert.deepEqual(left(board(), board(), "CARD_PLAYED"), all);
  assert.deepEqual(left(board(), board()), all);
  assert.deepEqual(left(board("FINISHED"), board("FINISHED")), all, "after the end nothing ends twice");
});
