// Run from clients/web with node --test scripts/gpuFxSkills.test.mjs.
// What the abilities of cards do on the board, as a local server sent it (src/dev/recorded): a page that only knows where
// each card lies, a layer that only counts the time.
import { strict as assert } from "node:assert";
import { readFileSync } from "node:fs";
import { test } from "node:test";
import { createServer } from "vite";

const nothing = () => new Proxy({}, { get: () => () => {}, set: () => true });
/** Where each card is on the page, by its middle; the unit that is still coming down. */
let places = {};
let entering = "";
/** A card that lies in this player's hand, and the size of the table. */
let held = "";
let board = { offsetWidth: 1200, offsetHeight: 860 };
const TABLE = ".base__units > .obj, .field__row > .obj";
const element = (id, w = 100) => ({
  dataset: id === entering ? { entering: "" } : {},
  parentElement: { closest: () => null, querySelectorAll: () => [] },
  offsetWidth: w,
  offsetHeight: w * 1.4,
  matches: (selector) => selector === ".obj" || (selector === TABLE && !id.includes("LEGEND")),
  closest: (selector) => (selector === ".hand__card" && id === held ? {} : null),
  // Its picture, and what that stands in.
  querySelector: (selector) => (/card$/.test(selector) ? null : { naturalWidth: w, offsetWidth: w, offsetHeight: w * 1.4, querySelectorAll: () => [] }),
  getBoundingClientRect: () => ({ left: places[id].x - w / 2, top: places[id].y - w * 0.7, width: w, height: w * 1.4 }),
});
/** On the page a battlefield is more than its card. */
const battlefield = (id) => ({ matches: () => false, parentElement: { closest: () => null }, querySelector: (selector) => (selector.endsWith(".field__card") ? element(id, 140) : null) });
const deaf = { addEventListener() {}, removeEventListener() {} };
Object.assign(globalThis, deaf, {
  window: Object.assign(globalThis, { innerWidth: 1200, innerHeight: 860, scrollY: 0 }),
  location: new URL("http://127.0.0.1/"),
  document: {
    ...deaf,
    documentElement: { dataset: {} },
    createElement: () => ({ style: {}, append() {}, remove() {}, getContext: nothing }),
    querySelector: (selector) => selector === ".board" ? board : ((id) => (id in places ? (id.endsWith("FIELD") ? battlefield(id) : element(id)) : null))(/data-oid="(.+)"/.exec(selector)?.[1]),
  },
  CSS: { escape: (s) => s },
  DOMMatrix: class { a = 1; b = 0; },
  ImageData: class {
    constructor(w, h) {
      this.data = new Uint8ClampedArray(w * h * 4);
    }
  },
  Path2D: class { moveTo() {} lineTo() {} closePath() {} },
  getComputedStyle: () => ({}),
});
const vite = await createServer({ configFile: false, appType: "custom", server: { middlewareMode: true, hmr: false, ws: false }, optimizeDeps: { noDiscovery: true }, logLevel: "error" });
const { planMoments } = await vite.ssrLoadModule("/src/ui/fx/plan.ts");
const { Skills } = await vite.ssrLoadModule("/src/ui/fx/skill/start.ts");
const { Thrown } = await vite.ssrLoadModule("/src/ui/fx/spell/thrown.ts");
const { ME, PLAYS } = await vite.ssrLoadModule("/src/dev/scene.ts");
const { catalogReady, loadCards } = await vite.ssrLoadModule("/src/game/cards.ts");
await vite.close();

const { cards, plays } = JSON.parse(readFileSync(new URL("./gpuFxEvents.json", import.meta.url), "utf8"));
globalThis.fetch = async () => Response.json(cards);
loadCards();
while (!catalogReady()) await new Promise((r) => setTimeout(r, 5));

/** Every card on the table has a place of its own. */
function lay(snapshot) {
  // On the page a card in the hand is there, too.
  const at = held ? { [held]: { x: 600, y: 840 } } : {};
  for (const { objects } of Object.values(snapshot.players))
    for (const [id, { location }] of Object.entries(objects)) {
      if (!["BASE", "BATTLEFIELD"].includes(location?.zone) && !id.includes("LEGEND")) continue;
      const theirs = id.startsWith("B");
      const field = location?.battlefieldObjectId;
      at[id] = { x: 60 + 110 * (Number(id.split("-")[2]) || 0) + (id.includes("BASE") ? 5 : id.includes("LEGEND") ? 700 : 0), y: field ? (theirs ? 250 : 500) : theirs ? 100 : 700 };
    }
  return Object.assign(at, { "A-FIELD": { x: 300, y: 375 }, "B-FIELD": { x: 800, y: 375 } });
}
const nameOf = (all, { x, y }) => Object.keys(all).find((id) => Math.hypot(all[id].x - x, all[id].y - y) < 1) ?? "elsewhere";

function page() {
  const seen = [];
  const playing = [];
  const whose = new WeakMap();
  /** All places there have been: a card may be gone by the time something comes from there. */
  const known = {};
  const layer = {
    now: 0,
    scrolled: 0,
    spare: true,
    speck() {},
    draw() {},
    picture: nothing,
    drop() {},
    play(effect, { by } = {}) {
      playing.push(effect);
      if (by) whose.set(effect, by);
      const struck = effect.struck?.at ?? effect.at;
      const when = Math.round((layer.now - began) * 100) / 100;
      if (effect instanceof Thrown) seen.push({ flies: nameOf(known, effect.home), from: [effect.home.x, effect.home.y], when });
      else if (typeof struck === "object") seen.push({ lands: nameOf(known, struck), when, size: effect.struck?.size });
    },
    playing: (by) => playing.filter((e) => whose.get(e) === by).length,
  };
  let began = 0;
  const jolts = [];
  const scene = { layer, camera: { still: (p) => p, jolt: (x, y, much) => jolts.push(much) }, cards: { append() {}, querySelector: () => ({}) } };
  const rows = [];
  const skills = new Skills({ before() {}, note: (noted, el) => noted.set(el, []), hold: (h) => rows.push(h), check() {}, release: (h) => rows.splice(rows.indexOf(h), 1) });
  const run = (seconds) => {
    for (const end = layer.now + seconds; layer.now < end; layer.now += 1 / 60) for (const e of [...playing]) if (!e.frame(layer.now, layer)) (playing.splice(playing.indexOf(e), 1), e.end?.());
  };
  return {
    skills,
    jolts,
    known,
    run,
    held: () => rows.length,
    /** One step: the page has `was` and gets `now`. Gives what flies and what lands from then on, until nothing plays. */
    step(plans, was, now, seconds = 3) {
      Object.assign(known, (places = lay(was)));
      seen.length = 0;
      began = layer.now;
      const after = skills.before(plans, was, now, scene);
      Object.assign(known, (places = lay(now)));
      after(scene);
      const standing = rows.length;
      run(seconds);
      return { seen: [...seen], standing, left: playing.length };
    },
  };
}
const planOf = (events) => planMoments(events, ME);
/** All of a recorded play: what flew from where, what was hit, and how many of those that are gone stood until then. */
function played(name) {
  const [first, ...steps] = PLAYS[name].steps;
  const on = page();
  let was = first.snapshot;
  return steps.flatMap(({ at, events, snapshot }) => {
    const { seen, standing, left } = on.step([planOf(events)], was, snapshot);
    was = snapshot;
    assert.deepEqual([left, on.held()], [0, 0], `all of it is over: ${name} ${at}`);
    if (!seen.length) return [];
    return [{ flew: seen.filter((s) => s.flies).map((s) => s.flies), hit: seen.filter((s) => s.lands).map((s) => s.lands), waits: standing > 0, seen }];
  });
}
const short = (steps) => steps.map(({ flew, hit, waits }) => [flew.join(), hit.join(), waits]);

test("as the server sends it: what a unit does as it enters comes out of its card and gets to each unit; those that fall stand until then", () => {
  assert.deepEqual(short(played("enter")), [
    ["A-HAND-1", "B-HOME-1", false],
    ["A-HAND-2,A-HAND-2", "B-HOME-2,B-HOME-3", false],
    ["A-HAND-4", "B-HOME-1", false],
    // Two units strike each other: each blow comes from the one that deals it, and lightning is there first.
    ["A-HAND-3,B-HOME-3", "A-HAND-3,B-HOME-3", true],
    ["A-HAND-5", "B-HOME-4", true],
    ["A-HAND-6,A-HAND-6,A-HAND-6,A-HAND-6", "A-HOME-1,A-HOME-2,B-HOME-1,B-HOME-2", false],
  ]);
});

test("as the server sends it: what units, gear and a legend are used for comes out of them", () => {
  assert.deepEqual(short(played("use")), [
    ["A-HOME-1", "B-HOME-1", false],
    ["A-HOME-2", "B-HOME-4", false],
    ["A-BASE-1", "B-HOME-2", false],
    ["A-BASE-2", "B-HOME-1", false],
    ["A-BASE-3", "B-HOME-4", false],
    ["A-LEGEND-1", "A-HOME-3", false],
    ["A-BASE-4", "A-HOME-1", false],
  ]);
});

test("as the server sends it: a card that has died, or was destroyed for a cost, does what it still does from where it lay; a battlefield's comes out of its card", () => {
  assert.deepEqual(short(played("last")), [
    ["A-BASE-1", "B-HOME-1", true],
    ["B-HOME-1,B-HOME-1,B-HOME-1", "B-HOME-2,B-HOME-3,B-HOME-4", true],
    // What was destroyed for a cost is not hit by anything: that step shows nothing.
    ["A-HOME-1", "B-HOME-4", true],
    ["B-FIELD", "B-HOME-3", false],
  ]);
});

/** One recorded step of a play, by the first of what it does. */
const stepOf = (name, target) => {
  const { steps } = PLAYS[name];
  const i = steps.findIndex(({ events }) => planOf(events).acts.some((a) => a.target === target));
  return { plan: planOf(steps[i].events), was: steps[i - 1].snapshot, now: steps[i].snapshot };
};

test("several at once start one after the other, and all are there within a second", () => {
  const { plan, was, now } = stepOf("enter", "A-HOME-1");
  const { seen } = page().step([plan], was, now);
  const flew = seen.filter((s) => s.flies).map((s) => s.when);
  assert.equal(new Set(flew).size, 4, `${flew}`);
  assert.ok(seen.every((s) => s.when < 1), JSON.stringify(seen));
});

test("it is smaller than a spell, and shakes the table less, once for all that it hits", () => {
  const { plan, was, now } = stepOf("enter", "A-HOME-1");
  const on = page();
  const { seen } = on.step([plan], was, now);
  assert.ok(seen.filter((s) => s.lands).every((s) => s.size < 0.7));
  assert.equal(on.jolts.length, 1);
  assert.ok(on.jolts[0] < 6, `${on.jolts}`);
});

test("of several things that happen to a unit in one step only the worst shows, and none where a spell hits it or it falls in battle", () => {
  const hurt = stepOf("enter", "B-HOME-1");
  const stunned = PLAYS.enter.steps.map(({ events }) => planOf(events)).find((p) => p.acts.some((a) => a.deed === "weaken"));
  const hits = (plans) => page().step(plans, hurt.was, hurt.was).seen.filter((s) => s.lands).map((s) => s.lands);
  assert.deepEqual(hits([hurt.plan, stunned]), ["B-HOME-1"]);
  assert.deepEqual(page().step([hurt.plan, stunned], hurt.was, hurt.was).seen.filter((s) => s.flies).map((s) => s.flies), ["A-HAND-1"]);
  assert.deepEqual(hits([{ ...hurt.plan, hits: [{ target: "B-HOME-1" }] }]), []);
  assert.deepEqual(hits([{ ...hurt.plan, fallen: ["B-HOME-1"] }]), []);
});

test("a unit that is still coming down does nothing before it is there", (t) => {
  t.after(() => (entering = ""));
  const { plan, was, now } = stepOf("enter", "B-HOME-1");
  const on = page();
  entering = "A-HAND-1";
  assert.deepEqual(on.step([plan], was, now, 0.4), { seen: [], standing: 0, left: 1 });
  entering = "";
  on.run(2);
  assert.deepEqual(on.step([], now, now).left, 0);
});

test("one that it destroys stands until it is hit, however long the unit takes to come down", (t) => {
  t.after(() => (entering = ""));
  const { plan, was, now } = stepOf("enter", "B-HOME-4");
  const on = page();
  entering = "A-HAND-5";
  on.step([plan], was, now);
  assert.equal(on.held(), 1);
  entering = "";
  on.run(0.1);
  assert.equal(on.held(), 1);
  on.run(3);
  assert.equal(on.held(), 0);
});

test("as the server sends it: an ability of a card that this player does not see comes from the chain, without a color", () => {
  const [events] = plays["看不到来源的技能"];
  const plan = planMoments(events, "me");
  assert.deepEqual(plan.acts.map(({ source, target, deed, cardNo }) => [source, target, deed, cardNo]), [["HIDDEN", "B-HOME-1", "help", ""]]);
  const { snapshot } = PLAYS.enter.steps[0];
  const { seen, left } = page().step([plan], snapshot, snapshot);
  assert.deepEqual([seen[0].flies, left], ["elsewhere", 0]);
});

/** The board without that card, or with it elsewhere. */
const without = (snapshot, id, location) => ({
  ...snapshot,
  players: Object.fromEntries(Object.entries(snapshot.players).map(([p, player]) => {
    const { [id]: card, ...objects } = player.objects;
    return [p, { ...player, objects: card && location ? { ...objects, [id]: { ...card, location } } : objects }];
  })),
});
const flight = (seen) => seen.find((s) => s.flies).from;

test("a unit that is back in the hand before what it does as it enters resolves: that comes from where it stood", (t) => {
  t.after(() => (held = ""));
  const { plan, now } = stepOf("enter", "B-HOME-1");
  const stood = lay(now)["A-HAND-1"];
  const back = without(now, "A-HAND-1", { zone: "HAND" });
  const on = page();
  on.step([], now, back);
  held = "A-HAND-1";
  assert.deepEqual(flight(on.step([plan], back, back).seen), [stood.x, stood.y]);
});

test("where a card stood counts for as long as the table is laid out like that; a page that was scrolled since has it higher up", (t) => {
  t.after(() => ((board = { offsetWidth: 1200, offsetHeight: 860 }), (globalThis.scrollY = 0)));
  const { plan, now } = stepOf("enter", "B-HOME-1");
  const stood = lay(now)["A-HAND-1"];
  const gone = without(now, "A-HAND-1");
  const after = (change) => {
    const on = page();
    on.step([], now, gone);
    change();
    return flight(on.step([plan], gone, gone).seen);
  };
  assert.deepEqual(after(() => {}), [stood.x, stood.y]);
  assert.deepEqual(after(() => (globalThis.scrollY = 50)), [stood.x, stood.y - 50]);
  // Then it comes out of the middle, where the chain is.
  assert.deepEqual(after(() => (board = { offsetWidth: 700, offsetHeight: 390 })), [600, 430]);
});

test("a unit that has changed sides does what it does from where it stands now, and a copy in the color of the card it became", () => {
  const { plan, now } = stepOf("enter", "B-HOME-1");
  const sides = Object.keys(now.players);
  const owner = sides.find((p) => now.players[p].objects["A-HAND-1"]);
  const other = sides.find((p) => p !== owner);
  const taken = without(now, "A-HAND-1");
  taken.players[other].objects["A-HAND-1"] = { ...now.players[owner].objects["A-HAND-1"], controllerId: other };
  const on = page();
  on.step([], now, taken);
  assert.equal(on.step([plan], taken, taken).seen[0].flies, "A-HAND-1");
  // As the server sent it: 映像 that has become 赐面守侍 (blue) is told of under that card's number.
  const [copied] = planOf([
    { kind: "STACK_ITEM_RESOLVED", payload: { sourceObjectId: "A-HAND-5-TOKEN-001", cardNo: "UNL-081/219", stackItemId: "T" } },
    { kind: "DAMAGE_APPLIED", payload: { sourceObjectId: "A-HAND-5-TOKEN-001", targetObjectId: "B-HOME-1", damage: 1 } },
  ]).acts;
  assert.equal(copied.cardNo, "UNL-081/219");
});

test("as long as the catalogue is not in nothing is taken for an ability: it may be a spell", () => {
  for (const { steps } of [PLAYS.red, PLAYS.enter, PLAYS.last])
    for (const { events = [] } of steps) {
      const { acts, aimed, lit } = planMoments(events, ME, () => undefined);
      assert.deepEqual([acts, aimed.size, lit.size], [[], 0, 0]);
    }
});
