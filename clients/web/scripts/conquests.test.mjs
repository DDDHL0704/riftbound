// Run from clients/web with node --test scripts/conquests.test.mjs. Vite resolves the app's TypeScript imports.
// Battlefields that change hands and points on their way to the score: what is told of them, once each, and when.
import { strict as assert } from "node:assert";
import { readFileSync } from "node:fs";
import { beforeEach, test } from "node:test";
import { runnerImport } from "vite";

/** What stands on the page: the battlefields with their cards, and the score of each player. */
const element = (x, y, w, h, card = null) => Object.assign(new HTMLElement(), { getBoundingClientRect: () => ({ left: x, top: y, width: w, height: h }), offsetWidth: w, offsetHeight: h, querySelector: () => card, matches: (s) => s === ".field" && !!card, dataset: {} });
Object.assign(globalThis, {
  window: globalThis,
  HTMLElement: class {},
  CSS: { escape: (s) => s },
  addEventListener() {},
  matchMedia: () => ({ matches: false, addEventListener() {} }),
  location: new URL("http://127.0.0.1/"),
  innerWidth: 1440,
  innerHeight: 900,
});
const page = {
  ".board": element(75, 193, 886, 446),
  "score:me": element(20, 850, 20, 36),
  "score:opp": element(20, 12, 20, 36),
  "A-FIELD": element(75, 193, 436, 446, element(229, 370, 127, 91)),
  "B-FIELD": element(525, 193, 436, 446, element(679, 370, 127, 91)),
  "A-HOME-1": element(200, 480, 105, 146),
  "A-BASE-1": element(300, 660, 105, 146),
  BF: element(75, 193, 436, 446, element(229, 370, 127, 91)),
  "P1-BATTLEFIELD-GLORY-ARENA": element(75, 193, 436, 446, element(229, 370, 127, 91)),
};
for (const [id, el] of Object.entries(page)) el.dataset.oid = id;
globalThis.document = { hidden: false, documentElement: { dataset: {} }, addEventListener() {}, querySelector: (s) => page[/data-oid="([^"]*)"/.exec(s)?.[1] ?? s] ?? null, querySelectorAll: () => [] };

// All of them in one go: each import has a state of its own.
const files = ["ui/fx/plan.ts", "ui/fx/gpu.ts", "ui/fx/conquer/score.ts", "ui/fx/conquer/start.ts", "ui/scoring.ts", "ui/Stage.tsx", "dev/scene.ts"].map((name) => `export * from "/src/${name}";`).join("");
const together = { name: "together", resolveId: (id) => (id === "together" ? id : null), load: (id) => (id === "together" ? files : null) };
const { planMoments, Conquests, pointsComing, LANDS, onSound, onTold, onWipe, wipeBlows, pointsIn, pointAt, TOP, markOf, lastMarks, PLAYS } = (await runnerImport("together", { configFile: false, plugins: [together] })).module;

/** Plays on a local server, the batches that matter as a player's page got them; only the names of the players are changed. */
const plays = JSON.parse(readFileSync(new URL("./conquestEvents.json", import.meta.url), "utf8"));
const plansOf = (name) => structuredClone(plays[name]).map((batch) => planMoments(batch, "me", () => undefined));

/** What is told, in the order it is, with the time by the layer's clock. */
let told = [];
let layer;
/** What is heard before it is told, or instead of that. */
let heard = [];
onSound(({ kind }) => heard.push([kind, layer.now]));
/** And where it says so, for the points among that. */
let said = [];
onTold((event, lit, from) => {
  told.push([event.kind, Math.round(layer.now * 100) / 100, lit]);
  const point = pointsIn([event], new Map()).get(event);
  if (point) said.push(pointAt(event, point.player, point.player === "me", lit, from).says);
});
beforeEach(() => {
  told = [];
  said = [];
  heard = [];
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
  assert.deepEqual(read("临界零点"), { taken: [], points: [["A-BASE-1", "opp", 1]] });
  assert.deepEqual(read("荣耀竞技场"), { taken: [], points: [["P1-BATTLEFIELD-GLORY-ARENA", "opp", 1]] }, "the battlefield is named in a list");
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

test("a battlefield taken in battle: its light and stamp wait until the two sides have met, its sound and the point come no later for that", () => {
  const draw = layer.draw;
  let since = 0;
  layer.draw = (look) => look === "pillar" && (since ||= layer.now);
  start("对手打赢后征服");
  const begun = layer.now;
  run(2);
  layer.draw = draw;
  assert.ok(since - begun > 0.17, `after ${since - begun}`);
  const [stamp, point] = ["BATTLEFIELD_CONQUERED", "SCORE_GAINED"].map((kind) => told.find(([k]) => k === kind));
  assert.ok(point[1] <= LANDS + 0.03 && stamp[1] < 0.5, String(told));
  // When it is heard without a battle as well.
  const usual = () => ((told = []), (heard = []), start("征服"), run(2), told[0][1]);
  const [[kind, at], ...more] = heard;
  assert.deepEqual([kind, more], ["BATTLEFIELD_CONQUERED", []]);
  assert.ok(Math.abs(at - begun - 0.128) < 0.02 && at < stamp[1] - 0.2, `${at} ${stamp[1]}`);
  assert.ok(usual() > 0 && !heard.length, "without a battle all of it comes at one time");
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

test("the game went back: nothing more is told, and the score is right; a hidden page is only heard: a stamp would still be up as it is back", () => {
  start("征服").finish(true);
  assert.equal(pointsComing("me"), 0);
  assert.deepEqual(told, []);
  const conquests = start("征服");
  document.hidden = true;
  conquests.finish(true);
  assert.deepEqual([told, heard.map(([kind]) => kind)], [[], ["BATTLEFIELD_CONQUERED", "SCORE_GAINED"]]);
});

test("a card that is gone when its point gets there: the point is told where the card was, not at the edge of the screen", () => {
  const card = page["A-BASE-1"];
  start("临界零点");
  page["A-BASE-1"] = null;
  run(2);
  page["A-BASE-1"] = card;
  assert.deepEqual(told.map(([kind, , lit]) => [kind, lit]), [["SCORE_GAINED", true]]);
  assert.deepEqual(said, [{ x: 352.5, y: 733 - 88 }]);
  // Without a layer it is told as it happens, while the card is still there; without either, beside the score.
  const [event] = plays["临界零点"][0].filter((e) => e.kind === "SCORE_GAINED");
  assert.deepEqual(pointAt(event, "opp", false, false, null).says, { x: 352.5, y: 733 });
  page["A-BASE-1"] = null;
  assert.deepEqual(pointAt(event, "opp", false, true, null).says, { x: 92, y: TOP });
  assert.deepEqual(pointAt(event, "opp", false, true, { x: 5, y: 20 }).says, { x: 48, y: TOP }, "wherever it comes from");
  page["A-BASE-1"] = card;
});

test("the first turn's point comes from its battlefield, above the banner", () => {
  start("荣耀竞技场");
  run(2);
  assert.deepEqual(told.map(([kind, , lit]) => [kind, lit]), [["SCORE_GAINED", true]]);
  assert.deepEqual(said, [{ x: 293, y: 416 - 88 }]);
});

test("a burnout brings the other player a point, unless that was prevented", () => {
  /** What the play brings, from the scores of the board it finds. */
  const points = (name, scores) => plays[name].flatMap((batch) => [...pointsIn(batch, scores).values()]);
  const theirs = (score) => new Map([["me", 3], ["opp", score]]);
  const one = [{ player: "opp", amount: 1 }];
  assert.deepEqual(points("抽牌燃尽", theirs(3)), one);
  assert.deepEqual(points("征服改抽牌燃尽，对手获胜", theirs(7)), one);
  assert.deepEqual(points("燃烧时燃尽", theirs(4)), one);
  // The server says of the first of these that the point was prevented, and of the second only that the score is what it was.
  assert.deepEqual(points("抽牌燃尽，得分被挡", theirs(3)), []);
  assert.deepEqual(points("燃烧时燃尽，得分被挡", theirs(3)), []);
  // Three burnouts: the first and the last bring nothing.
  assert.equal(plays["连续两次燃尽，只挡第一次"][0].filter((e) => e.kind === "BURNOUT_APPLIED").length, 3);
  assert.deepEqual(points("连续两次燃尽，只挡第一次", theirs(3)), one);
  // The scores go along with what brings points before it, until the next board is there.
  const scores = theirs(3);
  assert.deepEqual(points("临界零点", scores), one);
  assert.deepEqual(points("燃烧时燃尽", scores), one);
  assert.deepEqual([...scores], [["me", 3], ["opp", 5]]);
  // The layer leaves it to be told as it comes in, with it and without it alike.
  for (const name of ["抽牌燃尽", "征服改抽牌燃尽，对手获胜"]) assert.ok(plansOf(name).every(({ told }) => ![...told].some((e) => e.kind === "BURNOUT_APPLIED")));
  const burnout = plays["抽牌燃尽"][0].find((e) => e.kind === "BURNOUT_APPLIED");
  assert.deepEqual(pointAt(burnout, "opp", false, false, null).says, { x: 92, y: TOP });
});

test("a battle won and its battlefield conquered in one go: one stamp, and the point clear of it", () => {
  const events = plays["对手打赢后征服"][0];
  const stamps = lastMarks(events.map((e) => markOf(e, "me")).filter(Boolean));
  assert.deepEqual(stamps.map((m) => [m.text, m.mine]), [["征服", false]]);
  const score = events.find((e) => e.kind === "SCORE_GAINED");
  for (const lit of [false, true]) assert.deepEqual(pointAt(score, "opp", false, lit, null).says, { x: stamps[0].at.x + 112, y: stamps[0].at.y });
  // Two battlefields, each with its own.
  assert.equal(lastMarks(plays["两处据守"][0].map((e) => markOf(e, "me")).filter(Boolean)).length, 2);
});

test("deaths and a conquest in one go: whatever a spell, a battle and the conquest bring is told by one of them", () => {
  const spells = JSON.parse(readFileSync(new URL("./gpuFxEvents.json", import.meta.url), "utf8"));
  const kindsOf = (set) => [...set].map((e) => e.kind);
  // A battle won and its battlefield taken come as one batch: the page tells the blows and the death at once, the layer the others.
  const [won] = plansOf("对手打赢后征服");
  assert.deepEqual(kindsOf(won.broken), ["DAMAGE_APPLIED", "DAMAGE_APPLIED", "UNIT_DESTROYED"]);
  assert.deepEqual(kindsOf(won.told), ["BATTLEFIELD_CONQUERED", "SCORE_GAINED"]);
  // And of everything recorded, nothing is left to two of them.
  const batches = [...Object.values(plays), ...Object.values(spells.plays)].flat().concat(Object.values(PLAYS).flatMap(({ steps }) => steps.map((s) => s.events)));
  let hits = 0;
  for (const batch of batches) {
    const { hitBy, broken, told } = planMoments(batch, "me", (no) => spells.cards[no]);
    hits += hitBy.size;
    for (const e of batch) assert.ok(hitBy.has(e) + broken.has(e) + told.has(e) <= 1, `${e.kind} ${e.description}`);
  }
  assert.ok(hits, "spells are among them");
});

test("what is up already is cleared with the numbers, by all who have something up", () => {
  let wiped = 0;
  const off = onWipe(() => wiped++);
  wipeBlows();
  assert.equal(wiped, 1);
  off();
  wipeBlows();
  assert.equal(wiped, 1);
});
