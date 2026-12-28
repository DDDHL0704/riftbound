// Run from clients/web with node --test scripts/conquests.test.mjs. Vite resolves the app's TypeScript imports.
// Battlefields that change hands and points on their way to the score: what is told of them, once each, and when.
import { strict as assert } from "node:assert";
import { readFileSync } from "node:fs";
import { beforeEach, test } from "node:test";
import { runnerImport } from "vite";

/** What stands on the page: the battlefields with their cards, and the score of each player. */
const element = (x, y, w, h, card = null) => Object.assign(new HTMLElement(), { getBoundingClientRect: () => ({ left: x, top: y, width: w, height: h }), offsetWidth: w, offsetHeight: h, querySelector: () => card });
Object.assign(globalThis, {
  window: globalThis,
  HTMLElement: class {},
  CSS: { escape: (s) => s },
  addEventListener() {},
  matchMedia: () => ({ matches: false, addEventListener() {} }),
  location: new URL("http://127.0.0.1/"),
});
const page = {
  "score:me": element(20, 850, 20, 36),
  "score:opp": element(20, 12, 20, 36),
  "A-FIELD": element(75, 193, 436, 446, element(229, 370, 127, 91)),
  "B-FIELD": element(525, 193, 436, 446, element(679, 370, 127, 91)),
  "A-HOME-1": element(200, 480, 105, 146),
};
globalThis.document = { hidden: false, documentElement: { dataset: {} }, addEventListener() {}, querySelector: (s) => page[/data-oid="([^"]*)"/.exec(s)?.[1]] ?? null, querySelectorAll: () => [] };

// All of them in one go: each import has a state of its own.
const files = ["plan", "gpu", "conquer/score", "conquer/start"].map((name) => `export * from "/src/ui/fx/${name}.ts";`).join("");
const together = { name: "together", resolveId: (id) => (id === "together" ? id : null), load: (id) => (id === "together" ? files : null) };
const { planMoments, Conquests, pointsComing, LANDS, onTold } = (await runnerImport("together", { configFile: false, plugins: [together] })).module;

/** Plays on a local server, the batches that matter as a player's page got them; only the names of the players are changed. */
const plays = JSON.parse(readFileSync(new URL("./conquestEvents.json", import.meta.url), "utf8"));
const plansOf = (name) => plays[name].map((batch) => planMoments(batch, "me", () => undefined));

/** What is told, in the order it is, with the time by the layer's clock. */
let told = [];
let layer;
onTold(({ kind }, lit) => told.push([kind, Math.round(layer.now * 100) / 100, lit]));
beforeEach(() => {
  told = [];
  document.hidden = false;
  layer = { now: 0, scrolled: 0, effects: [], play: (e) => layer.effects.push(e), draw() {}, speck() {} };
});
const scene = () => ({ layer, camera: { still: (at) => at, jolt() {} } });
const run = (seconds) => {
  for (const end = layer.now + seconds; layer.now < end; ) {
    layer.now += 1 / 60;
    layer.effects = layer.effects.filter((e) => e.frame(layer.now, layer));
  }
};
const start = (name) => {
  const conquests = new Conquests();
  conquests.before(plansOf(name), null, null, scene())(scene());
  return conquests;
};

test("as the server sends it: who takes or holds what, and what the points come from", () => {
  const read = (name) => {
    const plans = plansOf(name);
    return { taken: plans.flatMap((p) => p.taken).map((t) => [t.field, t.mine, t.held]), points: plans.flatMap((p) => p.points).map((p) => [p.from, p.player, p.amount]) };
  };
  assert.deepEqual(read("征服"), { taken: [["B-FIELD", true, false]], points: [["B-FIELD", "me", 1]] });
  assert.deepEqual(read("对手打赢后征服"), { taken: [["A-FIELD", false, false]], points: [["A-FIELD", "opp", 1]] });
  assert.deepEqual(read("两处据守"), { taken: [["A-FIELD", true, true], ["B-FIELD", true, true]], points: [["A-FIELD", "me", 1], ["B-FIELD", "me", 1]] });
  assert.deepEqual(read("得分改为抽牌"), { taken: [["B-FIELD", true, false]], points: [] });
  assert.deepEqual(read("单位技能得分"), { taken: [], points: [["A-HOME-1", "me", 1]] });
});

test("the stamp comes as the pillar is at the card, the point as its light is at the score", () => {
  start("征服");
  assert.deepEqual(told, []);
  assert.equal(pointsComing("me"), 1, "the score waits for it");
  run(2);
  assert.deepEqual(told.map(([kind, , lit]) => [kind, lit]), [["BATTLEFIELD_CONQUERED", true], ["SCORE_GAINED", true]]);
  assert.ok(told[0][1] < told[1][1] && told[1][1] <= LANDS + 0.03, String(told));
  assert.equal(pointsComing("me"), 0);
  assert.equal(layer.effects.length, 0);
});

test("the light stays on the battlefield as that moves, and where it was if that is gone", () => {
  const field = page["B-FIELD"];
  const crossed = (then) => {
    const at = new Set();
    layer.draw = (look, _x, y) => look === "pillar" && at.add(y);
    start("征服");
    run(0.05);
    page["B-FIELD"] = then;
    run(2);
    page["B-FIELD"] = field;
    return [...at];
  };
  assert.deepEqual(crossed(element(525, 153, 436, 446, element(679, 330, 127, 91))), [416, 376]);
  assert.deepEqual(crossed(null), [416]);
});

test("two points at once get there one after the other, both within half a second", () => {
  start("两处据守");
  assert.equal(pointsComing("me"), 2);
  run(LANDS + 0.02);
  assert.equal(pointsComing("me"), 1);
  run(0.5 - LANDS - 0.02);
  assert.equal(pointsComing("me"), 0);
  assert.deepEqual(told.map(([kind]) => kind), ["BATTLEFIELD_HELD", "BATTLEFIELD_HELD", "SCORE_GAINED", "SCORE_GAINED"]);
});

test("should no frame come, the score is right after half a second all the same", async () => {
  start("征服");
  await new Promise((done) => setTimeout(done, 500));
  assert.equal(pointsComing("me"), 0);
  assert.deepEqual(told.map(([kind]) => kind), ["SCORE_GAINED"]);
});

test("switched off on the way: what is left is told at once, and the score is right", () => {
  const conquests = start("征服");
  run(0.2);
  conquests.finish(false);
  assert.equal(pointsComing("me"), 0);
  assert.deepEqual(told.map(([kind, , lit]) => [kind, lit]), [["BATTLEFIELD_CONQUERED", true], ["SCORE_GAINED", false]]);
  run(1);
  assert.equal(told.length, 2, "and not once more");
});

test("the last point, or no layer: both are told at once, without light of the layer's", () => {
  const conquests = new Conquests();
  conquests.before(plansOf("征服"), null, null, null);
  conquests.finish(false);
  assert.deepEqual(told, [["BATTLEFIELD_CONQUERED", 0, false], ["SCORE_GAINED", 0, false]]);
});

test("the game went back: nothing more is told, and the score is right; in a hidden page it is still heard", () => {
  start("征服").finish(true);
  assert.equal(pointsComing("me"), 0);
  assert.deepEqual(told, []);
  const conquests = start("征服");
  document.hidden = true;
  conquests.finish(true);
  assert.deepEqual(told.map(([kind]) => kind), ["BATTLEFIELD_CONQUERED", "SCORE_GAINED"]);
});
