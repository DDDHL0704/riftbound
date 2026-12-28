// Run from clients/web with node --test scripts/gpuFxSpells.test.mjs.
// What spells do on the board, step by step: units mostly without pictures, a layer that only counts the time.
import { strict as assert } from "node:assert";
import { readFileSync } from "node:fs";
import { test } from "node:test";
import { createServer } from "vite";

const box = (left, width) => ({ x: left, left, right: left + width, top: 0, width, height: 140 });
const nothing = () => new Proxy({}, { get: () => () => {}, set: () => true });
const row = { closest: () => null, querySelectorAll: () => [] };
/** Where each unit is on the page: `x` moves on with it. */
let places = {};
let pictures = false;
const FAR = { BASE: 0, "A-FIELD": 300, "B-FIELD": 700 };
const unit = (id) => ({
  parentElement: row,
  offsetWidth: 100,
  offsetHeight: 140,
  matches: (selector) => selector === ".obj",
  closest: () => null,
  // Its picture, and what that stands in.
  querySelector: (selector) => (!pictures || selector.endsWith(".card") ? null : { naturalWidth: 100, offsetWidth: 100, offsetHeight: 140, querySelectorAll: () => [] }),
  getBoundingClientRect: () => box(places[id], 100),
});
/** A battlefield and the row in it: a unit that is alone there lies in the middle. */
const field = (id) => ({
  querySelector: () => ({ getBoundingClientRect: () => box(FAR[id] - 100, 300), querySelectorAll: () => Object.keys(places).filter((u) => places[u] === FAR[id]).map(unit) }),
});
const deaf = { addEventListener() {}, removeEventListener() {} };
Object.assign(globalThis, deaf, {
  window: Object.assign(globalThis, { innerWidth: 1200, innerHeight: 860 }),
  location: new URL("http://127.0.0.1/"),
  document: {
    ...deaf,
    documentElement: { dataset: {} },
    createElement: () => ({ style: {}, append() {}, remove() {}, getContext: nothing }),
    querySelector: (selector) => ((id) => (id in places ? unit(id) : id?.endsWith("FIELD") ? field(id) : null))(/data-oid="(.+)"/.exec(selector)?.[1]),
  },
  CSS: { escape: (s) => s },
  DOMMatrix: class { a = 1; b = 0; },
  Path2D: class { moveTo() {} lineTo() {} closePath() {} },
  getComputedStyle: () => ({}),
});
const vite = await createServer({ configFile: false, appType: "custom", server: { middlewareMode: true, hmr: false, ws: false }, optimizeDeps: { noDiscovery: true }, logLevel: "error" });
const { planMoments } = await vite.ssrLoadModule("/src/ui/fx/plan.ts");
const { Spells } = await vite.ssrLoadModule("/src/ui/fx/spell/start.ts");
const { setTeller } = await vite.ssrLoadModule("/src/ui/fx/gpu.ts");
await vite.close();

const { cards, plays } = JSON.parse(readFileSync(new URL("./gpuFxEvents.json", import.meta.url), "utf8"));
/** Whether something keeps any effect: those have a frame() of their own. */
const keeps = (o, seen = new Set()) => {
  if (typeof o !== "object" || !o || seen.has(o)) return false;
  seen.add(o);
  return typeof o.frame === "function" || [...(o instanceof Map || o instanceof Set || Array.isArray(o) ? o.entries() : Object.values(o))].some((v) => keeps(v, seen));
};
/** Plays what was recorded on the units it names and on `others`, and gives what the page is told and where, where each blow landed and what broke, and what is left of it. */
function board(name, others = {}) {
  const at = { ...others };
  for (const { payload: p } of plays[name].flat()) if (/-(HOME|BASE)-\d/.test(p.targetObjectId)) at[p.targetObjectId] = p.targetObjectId.includes("BASE") ? "BASE" : `${p.targetObjectId[0]}-FIELD`;
  const shown = () => (places = Object.fromEntries(Object.entries(at).map(([id, where]) => [id, FAR[where]])));
  const snapshot = () => ({ stack: [], players: { me: { objects: Object.fromEntries(Object.entries(at).map(([id, zone]) => [id, { location: zone === "BASE" ? { zone } : { zone: "BATTLEFIELD", battlefieldObjectId: zone } }])) } } });
  const [told, toldAt, struck, broken, playing] = [[], [], [], [], []];
  const whose = new WeakMap();
  const layer = {
    now: 0,
    // No hot air: that needs a page.
    spare: true,
    speck() {},
    draw() {},
    play(effect, { by } = {}) {
      playing.push(effect);
      if (by) whose.set(effect, by);
      const at = effect.at ?? effect.struck?.at;
      if (at) struck.push([effect.constructor.name, at.x - 50]);
      if (effect.card) broken.push(effect.card.box.x - 50);
    },
    playing: (by) => playing.filter((e) => whose.get(e) === by).length,
  };
  const scene = { layer, camera: { still: (p) => p, jolt() {} }, cards: { append() {}, querySelector: () => ({}) } };
  const spells = new Spells({ before() {}, note() {}, hold() {}, check() {}, release() {} });
  setTeller({ tell: ({ at, damage, killed }) => (told.push([damage, killed]), toldAt.push(at.x - 50)), wipe() {} });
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
      if (kind === "UNIT_RECALLED_TO_BASE") at[p.targetObjectId] = "BASE";
      if (kind === "UNIT_DESTROYED") delete at[p.targetObjectId];
    }
    const after = spells.before([planMoments(events, "me", (no) => cards[no])], was, { ...snapshot(), stack: was.stack }, scene);
    shown();
    after(scene);
    run(0.5);
  }
  run(3);
  return { told, toldAt, struck, broken, left: playing.length, keeps: keeps(spells) };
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

test("as the server sends it: a unit that 月之降临 moves and destroys breaks where that was moved to, and that is told there; the pieces are let go once they are gone", (t) => {
  pictures = true;
  t.after(() => (pictures = false));
  const { told, toldAt, struck, broken, left, keeps } = board("月之降临：打死");
  assert.deepEqual([told, toldAt], [[[0, true]], [FAR["A-FIELD"]]]);
  assert.deepEqual([struck, broken], [[["Discharge", FAR["A-FIELD"]]], [FAR["A-FIELD"]]]);
  assert.deepEqual([left, keeps], [0, false]);
  // Not on one that lies there already.
  assert.deepEqual(board("月之降临：打死", { "B-HOME-3": "A-FIELD" }).broken, [FAR["A-FIELD"] + 100]);
});

test("as the server sends it: a unit that 月之降临 moves and 战术撤退 then takes to its base is hit where that was moved to", () => {
  const { told, struck, left } = board("月之降临：召回");
  assert.deepEqual([told, struck], [[], [["Grounded", FAR["A-FIELD"]]]]);
  assert.equal(left, 0);
});
