// Run from clients/web with node --test scripts/gpuFxBattle.test.mjs.
// Two sides that run into each other, step by step as a local server sent it (src/dev/recorded): a page that only knows
// where the units are, and a layer that only counts the time.
import { strict as assert } from "node:assert";
import { readFileSync } from "node:fs";
import { test } from "node:test";
import { createServer } from "vite";

const [W, H] = [100, 140];
/** Where a unit can be, from above: their base, their row and mine at a battlefield, my base. */
const TOP = { "B-BASE": 0, "B-FIELD": 200, "A-FIELD": 440, "A-BASE": 700 };
const units = new Map();
const style = () => ({ removeProperty(name) { delete this[name]; } });
const page = (over = {}) => ({ style: style(), dataset: {}, append() {}, remove() {}, getContext: () => new Proxy({}, { get: () => () => {}, set: () => true }), ...over });
const unit = (id, zone, row, i) => {
  const side = id[0];
  const el = page({
    offsetWidth: W,
    offsetHeight: H,
    matches: (selector) => selector === ".obj",
    closest: (selector) => (selector === ".field__row--opp" && side === "B" && zone !== "BASE" ? {} : null),
    // Its picture, and what that stands in.
    querySelector: (selector) => (selector.endsWith(".card") ? null : { naturalWidth: W, offsetWidth: W, offsetHeight: H, querySelectorAll: () => [] }),
    getBoundingClientRect() {
      const y = TOP[`${side}-${zone === "BASE" ? "BASE" : "FIELD"}`] + Number(/translateY\((.+)px\)/.exec(this.style.transform)?.[1] ?? 0);
      return { x: i * 120, left: i * 120, right: i * 120 + W, top: y, y, width: W, height: H };
    },
  });
  return Object.assign(el, { parentElement: { closest: () => null }, zone });
};
const deaf = { addEventListener() {}, removeEventListener() {} };
Object.assign(globalThis, deaf, {
  window: Object.assign(globalThis, { innerWidth: 1200, innerHeight: 860 }),
  location: new URL("http://127.0.0.1/"),
  document: { ...deaf, documentElement: { dataset: {} }, createElement: () => page(), querySelector: (selector) => units.get(/data-oid="(.+)"/.exec(selector)?.[1]) ?? null },
  CSS: { escape: (s) => s },
  DOMMatrix: class { a = 1; b = 0; },
  Path2D: class { moveTo() {} lineTo() {} closePath() {} },
  getComputedStyle: () => ({}),
});
const vite = await createServer({ configFile: false, appType: "custom", server: { middlewareMode: true, hmr: false, ws: false }, optimizeDeps: { noDiscovery: true }, logLevel: "error" });
const { planMoments } = await vite.ssrLoadModule("/src/ui/fx/plan.ts");
const { Fallen } = await vite.ssrLoadModule("/src/ui/fx/battle/start.ts");
const { MEET } = await vite.ssrLoadModule("/src/ui/fx/battle/charge.ts");
await vite.close();

/** What lies on a board by the rules: units in play, by id, with the zone. */
const inPlay = ({ players }) => new Map(Object.values(players).flatMap((p) => Object.entries(p.objects ?? {})).flatMap(([id, o]) => (/^[AB]-(HOME|BASE|AWAY)-\d$/.test(id) && /BASE|BATTLEFIELD/.test(o.location?.zone ?? "") ? [[id, o.location.battlefieldObjectId || "BASE"]] : [])));
const merge = (was, change) => {
  if (typeof was !== "object" || typeof change !== "object" || !was || !change || Array.isArray(change)) return change;
  const { "-": gone = [], ...rest } = change;
  const now = Object.fromEntries(Object.entries(was).filter(([key]) => !gone.includes(key)));
  for (const [key, value] of Object.entries(rest)) now[key] = merge(now[key], value);
  return now;
};
/** The page draws a board: a unit that stays in its row keeps its element, one that goes elsewhere gets another. */
function draw(board) {
  const lies = inPlay(board.snapshot);
  for (const [id, el] of units) if (lies.get(id) !== el.zone) units.delete(id);
  for (const [id, zone] of lies) if (!units.has(id)) units.set(id, unit(id, zone, null, Number(id.at(-1)) + (zone === "B-FIELD" ? 4 : 0)));
}

/**
 * Plays a recording up to its `nth` battle and that one with all it brings (`during`: in each frame); what is seen of it, and when, in
 * seconds after the board changed. Nothing without such a battle. `behind`: the page shows all that led to it at once.
 */
function battle(name, nth = 0, during = () => {}, behind = false) {
  const [first, ...steps] = JSON.parse(readFileSync(new URL(`../src/dev/recorded/${name}.json`, import.meta.url), "utf8"));
  units.clear();
  let board = { snapshot: first.snapshot, prompt: first.prompt };
  draw(board);
  const playing = [], seen = [], last = {}, whose = new WeakMap();
  const layer = {
    now: 0,
    spare: false,
    speck() {},
    draw(look) {
      last[look] = layer.now;
      if (!seen.some(([l]) => l === look)) seen.push([look, layer.now]);
    },
    play(effect, { by } = {}) {
      playing.push(effect);
      if (by) whose.set(effect, by);
    },
    playing: (by) => playing.filter((e) => whose.get(e) === by).length,
  };
  const jolts = [];
  const cards = new Set();
  const scene = { layer, camera: { still: (p) => p, jolt: (...at) => jolts.push([layer.now, ...at]) }, cards: { append: (...els) => els.forEach((el) => { cards.add(el); el.remove = () => cards.delete(el); }) } };
  const battles = new Fallen({ before() {}, note() {}, hold() {}, check() {}, release() {} });
  const run = (seconds, frame = () => {}) => {
    for (const end = layer.now + seconds - 1e-9; layer.now < end; layer.now += 1 / 60) {
      for (const e of [...playing]) if (!e.frame(layer.now, layer)) (playing.splice(playing.indexOf(e), 1), e.end?.());
      frame(layer.now);
    }
  };
  let [missed, waiting] = [[], board];
  for (const { events, change } of steps) {
    const next = (waiting = merge(waiting, change));
    const plan = planMoments(events, "你", () => undefined);
    const plans = [...missed, plan];
    if (behind && !plan.clashes.length) {
      missed = plans;
      continue;
    }
    missed = [];
    const before = new Map(units);
    const start = battles.before(plans, board.snapshot, next.snapshot, scene);
    draw((board = next));
    if (!plan.clashes.length || nth-- > 0) continue;
    start(scene);
    const kinds = playing.map((e) => e.constructor.name).sort();
    const breaking = playing.filter((e) => e.constructor.name === "Shatter").map((e) => e.begun);
    const way = [];
    const hidden = () => [...units].filter(([, el]) => "entering" in el.dataset).map(([id]) => id);
    const atStart = hidden();
    let shownAt = 0;
    run(4, (now) => {
      during(now, battles);
      way.push([now, Object.fromEntries([...units].map(([id, el]) => [id, el.getBoundingClientRect().y]))]);
      if (hidden().length) shownAt = now;
    });
    return { clashes: plan.clashes, kinds, breaking, seen: Object.fromEntries(seen), last, way, jolts, before, hidden: atStart, shownAt, after: { playing: playing.length, cards: cards.size, hidden: hidden(), moved: [...units.values()].filter((el) => el.style.transform).length } };
  }
}
const nothingLeft = { playing: 0, cards: 0, hidden: [], moved: 0 };
/** How far a unit had come by then. */
const at = (way, seconds, id) => way.findLast(([now]) => now <= seconds + 1e-6)[1][id];

test("as the server sends it: who fights at a battlefield and what that does to each, once the damage is dealt", () => {
  const [, ...steps] = JSON.parse(readFileSync(new URL("../src/dev/recorded/clash.json", import.meta.url), "utf8"));
  const plans = steps.map(({ events }) => ({ events, ...planMoments(events, "你", () => undefined) }));
  const fighters = ({ clashes }) => clashes.map(({ field, fighters }) => [field, ...fighters.map((f) => `${f.id} ${f.damage}`)]);
  assert.deepEqual(plans.flatMap(fighters), [
    ["B-FIELD", "A-BASE-1 6", "B-HOME-1 10"],
    ["A-FIELD", "B-BASE-1 1", "B-BASE-2 6", "B-BASE-3 9", "A-HOME-1 4", "A-HOME-2 6", "A-HOME-3 1"],
  ]);
  // Several on a side: first the battle is declared, and they meet only with the damage.
  const declared = plans.find((p) => p.events.some((e) => e.kind === "BATTLE_DAMAGE_ASSIGNMENT_OPENED"));
  assert.deepEqual(declared.clashes, []);
  // Every blow is the layer's to show, that on a unit which stands, too; the page adds no burst to it.
  for (const p of plans) for (const e of p.events) if (e.kind === "DAMAGE_APPLIED") assert.ok(p.broken.has(e));
});

test("a unit that takes no damage because others took it all was not run into in vain, and one that all is kept from is hurt by none of it", () => {
  const battle = { battlefieldId: "f", attackerObjectIds: ["a"], defenderObjectIds: ["b", "c", "d"], survivingAttackerObjectIds: ["a"], survivingDefenderObjectIds: ["c", "d"] };
  const blow = (sourceObjectId, targetObjectId, damage, rest = {}) => ["DAMAGE_APPLIED", { sourceObjectId, targetObjectId, damage, combatRole: "ATTACKER", battlefieldId: "f", ...rest }];
  const plan = (...events) => planMoments(events.map(([kind, payload]) => ({ kind, description: "", payload })), "me", () => undefined);
  const { clashes } = plan(blow("a", "b", 3), blow("a", "c", 0, { preventedDamage: 2 }), ["BATTLE_CLEANUP_COMPLETED", { continuation: battle }]);
  assert.deepEqual(clashes, [{ field: "f", fighters: [
    { id: "a", damage: 0, kept: 0, spared: true },
    { id: "b", damage: 3, kept: 0, spared: false },
    { id: "c", damage: 0, kept: 2, spared: false },
    { id: "d", damage: 0, kept: 0, spared: false },
  ] }]);
  // Damage of a skill at the same time is none of the battle's.
  assert.equal(plan(["DAMAGE_APPLIED", { sourceObjectId: "s", targetObjectId: "b", damage: 2 }], ["BATTLE_CLEANUP_COMPLETED", { continuation: battle }]).broken.size, 0);
});

test("as the server sends it: one on one, they meet at one moment; the one that falls breaks then, and the other is back in its place", () => {
  const { kinds, seen, way, jolts, after } = battle("clash");
  assert.deepEqual(kinds, ["Blow", "Charge", "Meeting", "Shatter"]);
  // The clash, the crack in the one that stands and the shake of the table: all when they meet, and none before.
  for (const look of ["clash", "ring", "scar"]) assert.ok(seen[look] >= MEET - 1e-6 && seen[look] < MEET + 0.03, `${look} at ${seen[look]}`);
  assert.equal(seen.guard, undefined);
  assert.equal(jolts.length, 1);
  assert.ok(jolts[0][0] >= MEET - 1e-6);
  const rest = at(way, 3, "A-BASE-1");
  assert.equal(rest, TOP["A-FIELD"]);
  assert.ok(at(way, MEET, "A-BASE-1") < rest - 20, "it runs at the other");
  assert.deepEqual(after, nothingLeft);
});

test("as the server sends it: three on three run into each other at once, and that hits harder", () => {
  const { clashes, kinds, jolts, after } = battle("clash", 1);
  assert.deepEqual(clashes.map((c) => c.field), ["A-FIELD"]);
  assert.deepEqual(kinds, ["Blow", "Charge", "Meeting", "Shatter", "Shatter", "Shatter", "Shatter", "Shatter"]);
  assert.equal(jolts.length, 1);
  assert.ok(jolts[0][3] > battle("stopped", 1).jolts[0][3]);
  assert.deepEqual(after, nothingLeft);
});

test("as the server sends it: a blow that is kept off shows a wall and no wound, and the unit goes back to its base only after that", () => {
  const { seen, kinds, hidden, shownAt, way, before, after } = battle("stopped", 1);
  assert.deepEqual(kinds, ["Blow", "Blow", "Charge", "Charge", "Meeting"]);
  assert.ok(seen.guard >= MEET - 1e-6);
  assert.ok(seen.scar >= MEET - 1e-6, "the other one is hurt");
  // It lies in the base at once, where it can be used; its card gets there a moment later.
  assert.equal(before.get("A-BASE-2").zone, "B-FIELD");
  assert.equal(at(way, 0, "A-BASE-2"), TOP["A-BASE"]);
  assert.deepEqual(hidden, ["A-BASE-2"]);
  assert.ok(shownAt > MEET && shownAt < 0.8, `there after ${shownAt}`);
  assert.deepEqual(after, nothingLeft);
});

test("as the server sends it: one that is run into by a unit without might is not hurt, and that shows", () => {
  const { clashes, seen, kinds } = battle("stopped");
  assert.deepEqual(clashes[0].fighters.map((f) => [f.id, f.damage, f.spared]), [["A-BASE-1", 6, false], ["B-HOME-1", 0, true]]);
  assert.deepEqual(kinds, ["Blow", "Charge", "Meeting", "Shatter"]);
  assert.deepEqual([seen.scar, seen.guard], [undefined, undefined]);
  assert.ok(seen.shine >= MEET - 1e-6);
});

test("those that fall run at the others as well, and break as they meet, not before", () => {
  for (const [nth, many] of [[0, 1], [1, 5]]) assert.deepEqual(battle("clash", nth).breaking, Array(many).fill(MEET));
});

test("a unit that is back in its base, and is still seen to come there, is seen there at once as the player reaches for the cards or has to choose", () => {
  // Until then a click goes through it: it may lie over another card, and nothing shows there.
  assert.match(readFileSync(new URL("../src/styles/gpufx.css", import.meta.url), "utf8"), /\.obj\[data-entering="back"\][^{]*\{\s*pointer-events: none/);
  for (const act of ["used", "asked"]) {
    const { hidden, shownAt, after } = battle("stopped", 1, (now, battles) => {
      if (!now) assert.equal(units.get("A-BASE-2").dataset.entering, "back");
      if (now > 0.3) battles[act]();
    });
    assert.deepEqual([hidden, shownAt < 0.32, after], [["A-BASE-2"], true, nothingLeft], act);
  }
});

test("the wound goes with its unit, and ends as that leaves: another card may lie there next", () => {
  const { last } = battle("clash");
  assert.ok(last.scar > 1.5);
  const left = battle("clash", 0, (now) => {
    if (now > 0.6) units.get("A-BASE-1").getBoundingClientRect = () => ({ left: 0, top: 0, x: 0, y: 0, width: 0, height: 0 });
  });
  assert.ok(left.last.scar < 0.65, `until ${left.last.scar}`);
});

test("as the server sends it: the only defender leaves (驭风而行) before it comes to blows, and is named at the end of the battle all the same: nobody runs into anybody", () => {
  assert.equal(battle("leaves"), undefined);
});

test("a page that is behind shows a unit get to the battlefield and fight in one go: it did not stand there, and the other one only breaks", () => {
  assert.deepEqual(battle("clash", 0, undefined, true).kinds, ["Shatter"]);
});
