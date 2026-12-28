// Run from clients/web with node --test scripts/legends.test.mjs. Vite resolves the app's TypeScript imports.
// The ring around a legend that acts, as the effects layer plays it.
import { strict as assert } from "node:assert";
import { readFileSync } from "node:fs";
import { test } from "node:test";
import { runnerImport } from "vite";

Object.assign(globalThis, {
  window: globalThis,
  HTMLElement: class {},
  CSS: { escape: (s) => s },
  addEventListener() {},
  matchMedia: () => ({ matches: false, addEventListener() {} }),
  location: new URL("http://127.0.0.1/"),
});
globalThis.document = { hidden: false, documentElement: { dataset: {} }, addEventListener() {}, querySelector: () => null, querySelectorAll: () => [] };

// All of them in one go: each import has a state of its own.
const files = ["plan", "legend/start", "legend/look"].map((name) => `export * from "/src/ui/fx/${name}.ts";`).join("");
const together = { name: "together", resolveId: (id) => (id === "together" ? id : null), load: (id) => (id === "together" ? files : null) };
const { planMoments, Legends, lightOf } = (await runnerImport("together", { configFile: false, plugins: [together] })).module;

/** What a local server sent while the legend of each player used its ability once, on the chain: the preview's round. */
const round = JSON.parse(readFileSync(new URL("../src/dev/legend.json", import.meta.url), "utf8"));

/** How many rings each step of the round starts. */
const rings = (planned) =>
  round.slice(1).map(({ events, snapshot }, i) => {
    let played = 0;
    const scene = { layer: { now: 0, play: () => played++ }, camera: { still: (at) => at } };
    new Legends().before([planMoments(planned ? events : [], "你", () => undefined)], round[i].snapshot, snapshot, scene)(scene);
    return played;
  });

test("one ring as the ability goes on the chain, none as it resolves", () => {
  const acted = round.slice(1).map(({ events }) => events.filter((e) => e.kind === "LEGEND_ABILITY_ACTIVATED").length);
  assert.equal(acted.reduce((a, n) => a + n), 2);
  assert.deepEqual(rings(true), acted);
});

test("none for what the layer does not show", () => {
  assert.ok(rings(false).every((n) => n === 0));
});

test("a legend's two colours, each as bright as the other", () => {
  const [green, orange] = lightOf(["green", "orange"]);
  assert.ok(green[1] > green[0] && green[1] > green[2]);
  assert.ok(orange[0] > orange[1] && orange[1] > orange[2]);
  assert.ok(Math.abs(Math.max(...green) - Math.max(...orange)) < 1e-9);
  assert.deepEqual(...lightOf(["red"]));
});
