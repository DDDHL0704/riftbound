// Run from clients/web with node --test scripts/gpuFxSpells.test.mjs.
// What spells do on the board, step by step: units without pictures, a layer that only counts the time.
import { strict as assert } from "node:assert";
import { readFileSync } from "node:fs";
import { test } from "node:test";
import { createServer } from "vite";

const row = { closest: () => null, querySelectorAll: () => [] };
/** Where each unit is on the page: `x` moves on with it. */
let places = {};
const unit = (id) => ({
  parentElement: row,
  offsetWidth: 100,
  offsetHeight: 140,
  matches: (selector) => selector === ".obj",
  closest: () => null,
  querySelector: () => null,
  getBoundingClientRect: () => ({ x: places[id], left: places[id], top: 0, width: 100, height: 140 }),
});
const deaf = { addEventListener() {}, removeEventListener() {} };
Object.assign(globalThis, deaf, {
  window: Object.assign(globalThis, { innerWidth: 1200, innerHeight: 860 }),
  location: new URL("http://127.0.0.1/"),
  document: {
    ...deaf,
    documentElement: { dataset: {} },
    createElement: () => ({ style: {}, remove() {} }),
    querySelector: (selector) => ((id) => (id in places ? unit(id) : null))(/data-oid="(.+)"/.exec(selector)?.[1]),
  },
  CSS: { escape: (s) => s },
  DOMMatrix: class { a = 1; b = 0; },
  getComputedStyle: () => ({}),
});
const vite = await createServer({ configFile: false, appType: "custom", server: { middlewareMode: true, hmr: false, ws: false }, optimizeDeps: { noDiscovery: true }, logLevel: "error" });
const { planMoments } = await vite.ssrLoadModule("/src/ui/fx/plan.ts");
const { Spells } = await vite.ssrLoadModule("/src/ui/fx/spell/start.ts");
const { setTeller } = await vite.ssrLoadModule("/src/ui/fx/gpu.ts");
await vite.close();

const { cards, plays } = JSON.parse(readFileSync(new URL("./gpuFxEvents.json", import.meta.url), "utf8"));
const FAR = { BASE: 0, "A-FIELD": 300, "B-FIELD": 700 };
/** Plays what was recorded on the units it names, and gives what the page is told and where each blow landed. */
function board(name) {
  const at = {};
  for (const { payload: p } of plays[name].flat()) if (/-(HOME|BASE)-\d/.test(p.targetObjectId)) at[p.targetObjectId] = p.targetObjectId.includes("BASE") ? "BASE" : `${p.targetObjectId[0]}-FIELD`;
  const shown = () => (places = Object.fromEntries(Object.entries(at).map(([id, where]) => [id, FAR[where]])));
  const snapshot = () => ({ stack: [], players: { me: { objects: Object.fromEntries(Object.entries(at).map(([id, zone]) => [id, { location: { zone } }])) } } });
  const [told, struck, playing] = [[], [], []];
  const layer = {
    now: 0,
    // No hot air: that needs a page.
    spare: true,
    speck() {},
    draw() {},
    play: (effect) => (playing.push(effect), effect.at && struck.push([effect.constructor.name, effect.at.x - 50])),
    playing: (effects) => effects.filter((e) => playing.includes(e)),
  };
  const scene = { layer, camera: { still: (p) => p, jolt() {} }, cards: { append() {}, querySelector: () => ({}) } };
  const spells = new Spells({ before() {}, note() {}, hold() {}, check() {}, release() {} });
  setTeller({ tell: ({ damage, killed }) => told.push([damage, killed]), wipe() {} });
  const run = (seconds) => {
    for (const end = layer.now + seconds; layer.now < end; layer.now += 1 / 60) for (const e of [...playing]) if (!e.frame(layer.now, layer)) (playing.splice(playing.indexOf(e), 1), e.end?.());
  };
  shown();
  for (const events of plays[name]) {
    const was = snapshot();
    // The spell itself is on the chain until it resolves.
    if (!events.some((e) => e.kind === "STACK_ITEM_RESOLVED")) was.stack.push({ sourceObjectId: "A-HAND-1" });
    for (const { kind, payload: p } of events) {
      if (kind === "UNIT_MOVED_TO_BATTLEFIELD") at[p.targetObjectId] = p.battlefieldObjectId;
      if (kind === "UNIT_DESTROYED") delete at[p.targetObjectId];
    }
    const after = spells.before([planMoments(events, "me", (no) => cards[no])], was, { ...snapshot(), stack: was.stack }, scene);
    shown();
    after(scene);
    run(0.5);
  }
  run(3);
  return { told, struck, left: playing.length };
}

for (const [name, told] of [
  ["天声震落：一个活着", [[6, false]]],
  ["天声震落：一个打死", [[6, true]]],
  ["天声震落：两个，后一个打死", [[6, false], [6, true]]],
  ["天声震落：两个都打死", [[6, true], [6, true]]],
  ["隼舞：活着", [[2, false]]],
  ["隼舞：打死", [[2, true]]],
])
  test(`as the server sends it: the blow lands although the spell then moves a unit (${name})`, () => {
    const seen = board(name);
    assert.deepEqual(seen.told, told);
    assert.equal(seen.struck.filter(([kind]) => kind === "Blast").length, told.length);
    assert.equal(seen.left, 0);
  });

test("as the server sends it: 月之降临 meets the unit where that was moved to", () => {
  const { struck, left } = board("月之降临");
  assert.deepEqual(struck, [["Grounded", FAR["A-FIELD"]]]);
  assert.equal(left, 0);
});
