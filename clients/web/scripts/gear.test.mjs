// Run from clients/web with node --test scripts/gear.test.mjs. Vite resolves the app's TypeScript imports.
// Gear that comes into play, is put on a unit or is destroyed, as the effects layer plays it.
import { strict as assert } from "node:assert";
import { test } from "node:test";
import { runnerImport } from "vite";

Object.assign(globalThis, {
  window: globalThis,
  innerHeight: 900,
  HTMLElement: class {},
  CSS: { escape: (s) => s },
  addEventListener() {},
  matchMedia: () => ({ matches: false, addEventListener() {} }),
  location: new URL("http://127.0.0.1/"),
});
/** What lies on the page, by id. */
let page = {};
globalThis.document = { hidden: false, documentElement: { dataset: {} }, addEventListener() {}, querySelector: (s) => page[/data-oid="(.+)"/.exec(s)?.[1]] ?? null, querySelectorAll: () => [] };

// All of them in one go: each import has a state of its own.
const files = ["ui/fx/plan", "ui/fx/gear/start", "ui/fx/gear/look", "dev/scene"].map((name) => `export * from "/src/${name}.ts";`).join("");
const together = { name: "together", resolveId: (id) => (id === "together" ? id : null), load: (id) => (id === "together" ? files : null) };
const { planMoments, Gear, Glint, Clasp, PLAYS } = (await runnerImport("together", { configFile: false, plugins: [together] })).module;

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
  assert.deepEqual(all("scrapped"), [
    { gear: "A-HAND-2", by: "B-HAND-2" },
    { gear: "B-HAND-1", by: "A-HAND-4" },
  ]);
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

test("gear that a spell destroys waits for that spell, at the base and on a unit", () => {
  const red = () => ({ category: "法术", colors: ["red"], effect: "" });
  for (const { events } of round) {
    const { scrapped, hits } = planMoments(events ?? [], "你", red);
    for (const { gear, by } of scrapped) assert.ok(hits.some((h) => h.target === gear && h.source === by && h.deed === "touch"));
  }
});

const neighbours = { before() {}, note() {}, hold() {}, release() {}, check() {} };
const board = { players: {} };
const after = (ms) => new Promise((done) => setTimeout(done, ms));
/** Puts one card on the board and tells how many effects it starts, after `ms`. */
async function plays(gear, events, ms) {
  let played = 0;
  const scene = { layer: { now: 0, play: () => played++ }, camera: { still: (at) => at } };
  page = {};
  const start = gear.before([plan(events)], board, board, scene);
  const slot = { matches: () => true, dataset: {} };
  page = { G: slot };
  start(scene);
  return { slot, count: async () => (await after(ms), played) };
}
const came = [{ kind: "EQUIPMENT_PLAYED_TO_BASE", payload: { equipmentObjectId: "G" } }];

test("gear that comes into play lights up once, in the stead of the frame of a new card", async () => {
  const { slot, count } = await plays(new Gear(neighbours), came, 30);
  assert.equal(slot.dataset.lit, "");
  assert.equal(await count(), 1);
});

test("none for what the layer does not show, and none after the table was put right at once", async () => {
  assert.equal(await (await plays(new Gear(neighbours), [], 30)).count(), 0);
  const gear = new Gear(neighbours);
  const { count } = await plays(gear, came, 30);
  gear.finish();
  assert.equal(await count(), 0);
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
