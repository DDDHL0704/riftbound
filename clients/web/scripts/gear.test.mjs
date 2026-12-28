// Run from clients/web with node --test scripts/gear.test.mjs. Vite resolves the app's TypeScript imports.
// Gear that comes into play, is put on a unit or is destroyed, as the effects layer plays it.
import { strict as assert } from "node:assert";
import { test } from "node:test";
import { runnerImport } from "vite";

Object.assign(globalThis, {
  window: globalThis,
  innerWidth: 1440,
  innerHeight: 900,
  DOMMatrix: class { a = 1; b = 0; },
  getComputedStyle: () => ({}),
  HTMLElement: class {},
  CSS: { escape: (s) => s },
  addEventListener() {},
  matchMedia: () => ({ matches: false, addEventListener() {} }),
  location: new URL("http://127.0.0.1/"),
});
/** What lies on the page, by id. */
let page = {};
/** A place on the page that has one class, inside another. */
const node = (name, parentElement = null) => ({
  parentElement,
  dataset: {},
  isConnected: true,
  offsetWidth: 74,
  offsetHeight: 104,
  matches: (selector) =>
    selector.split(", ").some((one) => {
      const [own, inside] = one.split(" > ").reverse();
      return own === `.${name}` && (!inside || parentElement?.matches(inside));
    }),
  closest(selector) {
    return this.matches(selector) ? this : (parentElement?.closest(selector) ?? null);
  },
  contains(other) {
    return Boolean(other) && (other === this || this.contains(other.parentElement));
  },
  querySelector: () => null,
  getBoundingClientRect: () => ({ left: 100, top: 600, width: 74, height: 104 }),
});
const atBase = () => node("obj", node("base__units"));
const inHand = () => node("obj", node("hand__card"));
globalThis.document = { hidden: false, createElement: () => ({ style: {}, remove() {} }), documentElement: { dataset: {} }, addEventListener() {}, querySelector: (s) => page[/data-oid="(.+)"/.exec(s)?.[1]] ?? null, querySelectorAll: () => [] };

// All of them in one go: each import has a state of its own.
const files = ["ui/fx/plan", "ui/fx/gear/start", "ui/fx/gear/look", "ui/fx/spell/start", "ui/fx/entrance/small", "dev/scene"].map((name) => `export * from "/src/${name}.ts";`).join("");
const together = { name: "together", resolveId: (id) => (id === "together" ? id : null), load: (id) => (id === "together" ? files : null) };
const { planMoments, Arrivals, Gear, Glint, Clasp, Spells, PLAYS } = (await runnerImport("together", { configFile: false, plugins: [together] })).module;

/** What a local server sent in a match where gear was played, put on units and destroyed: the preview's round. */
const round = PLAYS.gear.steps;
const plan = (events) => planMoments(events, "你", () => undefined);
const all = (what) => round.flatMap(({ events }) => plan(events ?? [])[what]);

test("each moment is told once", () => {
  assert.deepEqual(all("forged"), ["A-HAND-1", "A-HAND-2", "B-HAND-1"].map((id) => ({ id, turned: false })));
  assert.deepEqual(all("worn"), [
    { gear: "A-HAND-1", unit: "A-BASE-1" },
    // Taken over by another unit.
    { gear: "A-HAND-1", unit: "A-HAND-3" },
    { gear: "A-HAND-2", unit: "A-BASE-1" },
  ]);
  assert.deepEqual(all("scrapped"), ["A-HAND-2", "B-HAND-1"]);
});

test("tokens count, face down gear is known to turn over, and only the last unit counts", () => {
  const { forged, worn } = plan([
    { kind: "EQUIPMENT_TOKEN_CREATED", payload: { sourceObjectId: "S", tokenObjectId: "T" } },
    { kind: "CARD_PLAYED", payload: { sourceObjectId: "G", playedFromStandby: true } },
    { kind: "EQUIPMENT_PLAYED_TO_BASE", payload: { equipmentObjectId: "G" } },
    { kind: "EQUIPMENT_ATTACHED", payload: { equipmentObjectId: "G", unitObjectId: "U" } },
    { kind: "EQUIPMENT_ATTACHED", payload: { equipmentObjectId: "G", unitObjectId: "V" } },
  ]);
  assert.deepEqual(forged, [{ id: "T", turned: false }, { id: "G", turned: true }]);
  assert.deepEqual(worn, [{ gear: "G", unit: "V" }]);
});

const neighbours = { before() {}, note() {}, hold() {}, release() {}, check() {} };
const nothing = { arrives: () => 0 };
const board = { players: {} };
const after = (ms) => new Promise((done) => setTimeout(done, ms));
/** Puts cards on the board and gives the effects that starts, after `ms`. */
async function plays(gear, events, cards, ms = 30) {
  const played = [];
  const scene = { layer: { now: 0, play: (effect) => played.push(effect) }, camera: { still: (at) => at } };
  page = {};
  const start = gear.before([plan(events)], board, board, scene);
  page = cards;
  start(scene);
  gear.started?.();
  await after(ms);
  return played;
}
const still = { draw() {}, speck() {} };
const came = [{ kind: "EQUIPMENT_PLAYED_TO_BASE", payload: { equipmentObjectId: "G" } }];
const attached = [{ kind: "EQUIPMENT_ATTACHED", payload: { equipmentObjectId: "G", unitObjectId: "U" } }];

test("gear that comes into play lights up once, in the stead of the frame of a new card", async () => {
  const G = atBase();
  assert.equal((await plays(new Gear(neighbours, nothing), came, { G })).length, 1);
  assert.equal(G.dataset.lit, "");
});

test("none for what the layer does not show, and none after the table was put right at once", async () => {
  assert.equal((await plays(new Gear(neighbours, nothing), [], { G: atBase() })).length, 0);
  const gear = new Gear(neighbours, nothing);
  gear.started = () => gear.finish();
  const G = atBase();
  assert.equal((await plays(gear, came, { G })).length, 0);
  assert.equal(G.dataset.lit, undefined);
});

test("a unit and gear that come together each have their own light", async () => {
  const both = [...came, { kind: "UNIT_TOKEN_CREATED", payload: { tokenObjectId: "U" } }];
  for (const stopped of ["none", "gear", "unit"]) {
    const kinds = { gear: new Gear(neighbours, nothing), unit: new Arrivals() };
    const all = {
      before: (...args) => {
        const starts = Object.values(kinds).map((kind) => kind.before(...args));
        return (scene) => starts.forEach((start) => start(scene));
      },
      started: () => kinds[stopped]?.finish(),
    };
    const [G, U] = [atBase(), atBase()];
    const played = (await plays(all, both, { G, U }, 200)).map((e) => e.constructor.name).sort();
    assert.deepEqual(played, ["Arrival", "Glint"].filter((_, i) => stopped !== ["unit", "gear"][i]));
    assert.deepEqual([G.dataset.lit, U.dataset.lit], [stopped === "gear" ? undefined : "", stopped === "unit" ? undefined : ""]);
  }
});

test("its light does not follow it to a hand", async () => {
  const G = atBase();
  const [glint] = await plays(new Gear(neighbours, nothing), came, { G });
  assert.equal(glint.frame(0, still), true);
  G.isConnected = false;
  page = { G: inHand() };
  assert.equal(glint.frame(0.05, still), false);
  assert.equal((await plays(new Gear(neighbours, nothing), came, { G: inHand() })).length, 0);
});

test("a unit lights up only as long as it wears the gear", async () => {
  const wears = async () => {
    const U = atBase();
    const G = node("obj__gear-item", U);
    const [clasp] = await plays(new Gear(neighbours, nothing), attached, { U, G });
    assert.equal(clasp.frame(0, still), true);
    G.isConnected = false;
    return { U, clasp };
  };
  for (const now of [node("obj__gear-item", atBase()), atBase(), inHand()]) {
    const { U, clasp } = await wears();
    page = { U, G: now };
    assert.equal(clasp.frame(0.05, still), false);
  }
});

test("gear waits for the spell that breaks it, and not for one whose ball went out before", () => {
  const red = () => ({ category: "法术", colors: ["red"], effect: "" });
  const cast = round.findIndex(({ events }) => (events ?? []).some((e) => e.kind === "CARD_PLAYED" && e.payload.sourceObjectId === "A-HAND-4"));
  const breaks = round.findIndex(({ events }) => plan(events ?? []).scrapped.includes("B-HAND-1"));
  const waits = (seconds) => {
    const layer = { now: 0, spare: true, speck() {}, draw() {}, play() {}, playing: () => 0 };
    const scene = { layer, camera: { still: (at) => at, jolt() {} }, cards: { append() {}, querySelector: () => ({}) } };
    const spells = new Spells(neighbours);
    page = { "B-HAND-1": atBase() };
    for (const i of [cast, breaks]) {
      spells.before([planMoments(round[i].events, "你", red)], round[i - 1].snapshot, round[i].snapshot, scene)(scene);
      if (i === cast) layer.now += seconds;
    }
    return spells.arrives("B-HAND-1");
  };
  assert.ok(waits(0.6) > 0.3);
  assert.equal(waits(3), 0);
});

/** How long an effect draws, in frames of a sixtieth of a second. */
function lasts(effect) {
  const layer = { draw() {}, speck() {} };
  for (let frame = 0; frame < 300; frame++) if (!effect.frame(frame / 60, layer)) return frame / 60;
}
const at = (x) => ({ x, y: 600, w: 74, turn: 0 });
const colors = [[1, 0.5, 0.1], [1, 0.8, 0.3]];

test("all of it is over in less than half a second", () => {
  assert.ok(lasts(new Glint(0, () => at(100), colors)) < 0.45);
  assert.ok(lasts(new Clasp(0, at(300), () => at(110), () => at(100), colors, () => 0)) < 0.45);
  assert.ok(lasts(new Clasp(0, null, () => at(110), () => at(100), colors, () => 0)) < 0.3);
});

test("it ends as soon as the card is gone", () => {
  assert.equal(lasts(new Glint(0, () => null, colors)), 0);
  assert.equal(lasts(new Clasp(0, at(300), () => at(110), () => null, colors, () => 0)), 0);
});
