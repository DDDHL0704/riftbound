// Run from clients/web with node --test scripts/gpuFxArrivals.test.mjs.
// When small units light up, and for how long, and where big ones land: units without pictures, a layer that only counts the time.
import { strict as assert } from "node:assert";
import { test } from "node:test";
import { createServer } from "vite";

/** The units on the page, by id. */
let units = {};
const row = { closest: () => null, querySelectorAll: () => [] };
const unit = (zone = ".base__units") => ({
  dataset: {},
  parentElement: row,
  offsetWidth: 100,
  offsetHeight: 140,
  matches: (selector) => selector.split(", ").some((s) => s === ".obj" || s === `${zone} > .obj`),
  closest: () => null,
  querySelector: () => null,
  getBoundingClientRect: () => ({ left: 0, top: 0, width: 100, height: 140 }),
});
const deaf = { addEventListener() {}, removeEventListener() {} };
const kept = {};
Object.assign(globalThis, deaf, {
  window: Object.assign(globalThis, { innerWidth: 1200, innerHeight: 860 }),
  location: new URL("http://127.0.0.1/"),
  localStorage: { getItem: (key) => kept[key] ?? null, setItem: (key, value) => (kept[key] = value) },
  document: { ...deaf, createElement: () => ({ style: {}, append() {}, remove() {} }), documentElement: { dataset: {} }, getAnimations: () => [], querySelector: (selector) => units[/data-oid="(.+)"/.exec(selector)?.[1]] ?? null },
  CSS: { escape: (s) => s },
  DOMRect: class { constructor(x, y, width, height) { Object.assign(this, { x, y, width, height }); } },
  Image: class { decode = () => new Promise(() => {}); },
  DOMMatrix: class { a = 1; b = 0; },
  getComputedStyle: () => ({}),
  matchMedia: () => ({ ...deaf, matches: false }),
});
const vite = await createServer({ configFile: false, appType: "custom", server: { middlewareMode: true, hmr: false, ws: false }, optimizeDeps: { noDiscovery: true }, logLevel: "error" });
const { Arrivals } = await vite.ssrLoadModule("/src/ui/fx/entrance/small.ts");
const { Entrances } = await vite.ssrLoadModule("/src/ui/fx/entrance/start.ts");
const { GpuFx } = await vite.ssrLoadModule("/src/ui/fx/GpuFx.tsx");
const { setMotionSpeed } = await vite.ssrLoadModule("/src/game/motion.ts");
await vite.close();

/** Lets units arrive, `before` being on the page already, and gives the milliseconds after which each begins to shine. `zone`: where one lies by then. */
function board(t, arrived, { before = [], speed = "normal" } = {}) {
  setMotionSpeed(speed);
  t.mock.timers.enable({ apis: ["setTimeout"] });
  units = Object.fromEntries(before.map((id) => [id, unit()]));
  let clock = 0;
  const [begun, playing] = [[], []];
  const layer = { now: 0, drawn: 0, speck() {}, draw: () => layer.drawn++, play: (effect) => (playing.push(effect), begun.push(clock)) };
  const kind = new Arrivals();
  const after = kind.before([{ arrived: arrived.map((u) => ({ colors: [], turned: false, ...u })) }]);
  units = Object.fromEntries(arrived.map(({ id, zone }) => [id, unit(zone)]));
  after({ layer, camera: { still: (p) => p } });
  return { kind, layer, playing, begun, wait: (ms) => { for (let i = 0; i < ms; i += 5) ((clock += 5), t.mock.timers.tick(5)); } };
}

test("a unit lights up once its card is down, and the layer rests until then", (t) => {
  const { begun, wait } = board(t, [{ id: "hand" }], { before: ["hand"] });
  wait(1000);
  assert.deepEqual(begun, [200]);
});

test("one that was not to be seen before drops on its place, one that lay face down turns over first", (t) => {
  const { begun, wait } = board(t, [{ id: "theirs" }]);
  wait(1000);
  assert.deepEqual(begun, [130]);
  t.mock.timers.reset();
  const turned = board(t, [{ id: "standby", turned: true }], { before: ["standby"] });
  turned.wait(1000);
  assert.deepEqual(turned.begun, [600]);
});

test("several at once light up one after the other, and a crowd takes no longer than half a second", (t) => {
  const four = board(t, ["a", "b", "c", "d"].map((id) => ({ id })));
  four.wait(1000);
  assert.ok(four.begun[0] === 130 && four.begun.length === 4 && four.begun.slice(1).every((at, i) => at - four.begun[i] >= 70 && at - four.begun[i] <= 80), String(four.begun));
  t.mock.timers.reset();
  const crowd = board(t, Array.from({ length: 12 }, (_, i) => ({ id: `t${i}` })));
  crowd.wait(1000);
  assert.ok(crowd.begun.length === 12 && crowd.begun.at(-1) < 500);
});

test("at 动画速度 快 the light keeps up with the card: only what glides from the hand takes its time", (t) => {
  const { begun, wait } = board(t, [{ id: "theirs" }], { speed: "fast" });
  wait(1000);
  assert.deepEqual(begun, [65]);
  t.mock.timers.reset();
  const mine = board(t, [{ id: "hand" }], { speed: "fast", before: ["hand"] });
  mine.wait(1000);
  assert.deepEqual(mine.begun, [200]);
});

test("it is over in four tenths of a second, and at once when the unit is gone", (t) => {
  const { layer, playing, wait } = board(t, [{ id: "a" }, { id: "b" }]);
  wait(300);
  delete units.b;
  const [a, b] = playing;
  assert.equal(b.frame(0, layer), false);
  assert.equal(layer.drawn, 0);
  assert.equal(a.frame(0, layer), true);
  assert.ok(layer.drawn > 0);
  assert.equal(a.frame(0.4, layer), false);
});

test("one that is back in the hand has no light there: not if it was gone at once, not if it goes before the light, and not under it", (t) => {
  const both = board(t, [{ id: "kept", zone: ".field__row" }, { id: "back", zone: ".hand__card" }]);
  both.wait(1000);
  assert.equal(both.begun.length, 1);
  assert.ok("lit" in units.kept.dataset && !("lit" in units.back.dataset));
  t.mock.timers.reset();
  const { begun, layer, playing, wait } = board(t, [{ id: "a" }, { id: "b" }]);
  wait(150);
  units = { a: unit(".hand__card"), b: unit(".hand__card") };
  assert.equal(playing[0].frame(0.05, layer), false);
  wait(1000);
  assert.deepEqual([begun.length, layer.drawn], [1, 0]);
});

test("its light takes the place of the frame that spreads from every new card", (t) => {
  board(t, [{ id: "a" }]);
  assert.ok("lit" in units.a.dataset);
});

test("what has not lit up yet never does once the effects end, and has the plain frame again", (t) => {
  const { kind, begun, wait } = board(t, [{ id: "a" }, { id: "b" }]);
  wait(150);
  kind.finish();
  wait(1000);
  assert.equal(begun.length, 1);
  assert.ok("lit" in units.a.dataset && !("lit" in units.b.dataset));
});

test("a big unit that is back in the hand before its card is down does not land there", () => {
  const playing = [];
  const layer = { now: 0, speck() {}, draw() {}, cover() {}, play: (effect) => playing.push(effect) };
  const scene = { layer, camera: { still: (p) => p, look() {}, jolt() {} }, cards: { append() {} } };
  const kind = new Entrances();
  const board = (entered, zone) => {
    const start = kind.before([{ entered, any: true }], null, null, scene);
    units = { big: unit(zone) };
    start(scene);
    return units.big;
  };
  const place = board([{ id: "big", cardNo: "OGN·088/298", mine: true }], ".base__units");
  const [card] = playing;
  assert.equal(card.frame(0.2, layer), true);
  assert.ok("entering" in place.dataset, "its card is in the air");
  const hand = board([], ".hand__card");
  assert.ok(!("entering" in hand.dataset), "it is seen in the hand at once");
  assert.equal(card.frame(0.3, layer), false);
  card.end();
  assert.ok(!("entering" in place.dataset));
  // Gone within the same step: nothing begins.
  board([{ id: "big", cardNo: "OGN·088/298", mine: true }], ".hand__card");
  assert.equal(playing.length, 1);
});

test("the table has changed with what the server tells and with a command, not with a card dragged or pointed at", () => {
  setMotionSpeed("off");
  const props = { snapshot: {}, meId: "me", batches: [], prompt: {}, pending: false, quiet: false, game: "room:1" };
  /** Whether the frame counts as one in which the table changed, when it is drawn again with these. */
  const changed = (next) => {
    const fx = new GpuFx(props);
    let told = false;
    fx.pace = { table: () => (told = true) };
    fx.props = { ...props, ...next };
    fx.componentDidUpdate(props, null, null);
    return told;
  };
  assert.equal(changed({}), false);
  for (const next of [{ snapshot: {} }, { batches: [] }, { prompt: {} }, { pending: true }]) assert.equal(changed(next), true, Object.keys(next)[0]);
});

test("the player reaches for the cards, goes on dragging one or has to choose: what plays is told; pointing at a card is none of that", (t) => {
  setMotionSpeed("off");
  const heard = {}, listen = document.addEventListener;
  t.after(() => (document.addEventListener = listen));
  document.addEventListener = (type, hear) => (heard[type] = hear);
  const props = { snapshot: {}, meId: "me", batches: [], prompt: {}, pending: false, quiet: false, game: "room:1" };
  const fx = new GpuFx(props);
  let told = [];
  fx.kinds = [{ used: () => told.push("used"), asked: () => told.push("asked") }];
  fx.componentDidMount();
  const tells = (act) => ((told = []), act(), told);
  assert.deepEqual(tells(() => heard.pointerdown({ buttons: 1 })), ["used"]);
  // It was dragged already as the battle ended.
  assert.deepEqual(tells(() => heard.pointermove({ buttons: 1 })), ["used"]);
  assert.deepEqual(tells(() => heard.pointermove({ buttons: 0 })), []);
  assert.deepEqual(tells(() => fx.componentDidUpdate(props, null, null)), []);
  fx.props = { ...props, choosing: true };
  assert.deepEqual(tells(() => fx.componentDidUpdate(props, null, null)), ["asked"]);
});
