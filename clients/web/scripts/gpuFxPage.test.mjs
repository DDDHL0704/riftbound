// Run from clients/web with node --test scripts/gpuFxPage.test.mjs.
// What the page itself (Stage.tsx, Overlay.tsx) shows of an ability next to the effects layer, from recorded plays.
import { strict as assert } from "node:assert";
import { readFileSync } from "node:fs";
import { afterEach, test } from "node:test";
import { createElement } from "react";
import { flushSync } from "react-dom";
import { createRoot } from "react-dom/client";
import { runnerImport } from "vite";

const deaf = { addEventListener() {}, removeEventListener() {} };
/** What was lit on each card, and with what. */
let lit = {};
class HTMLElement {
  constructor(id) {
    this.id = id;
    this.classList = { add: (cls) => (lit[id] ??= {})[cls] ??= {}, remove() {} };
    this.style = { setProperty: (name, value) => ((lit[id] ??= {})[name] = value) };
  }
  dataset = {};
  offsetWidth = 100;
  matches = (selector) => selector === ".obj";
  closest = () => null;
  querySelector = () => null;
  getBoundingClientRect = () => ({ left: 100 * this.id.length, top: 60 * this.id.charCodeAt(0) - 3600 + 40 * Number(this.id.at(-1)), width: 100, height: 140 });
}
const cards = {};
Object.assign(globalThis, deaf, {
  window: Object.assign(globalThis, { innerWidth: 1200, innerHeight: 860 }),
  HTMLElement,
  HTMLIFrameElement: class {},
  location: new URL("http://127.0.0.1/"),
  matchMedia: () => ({ matches: false, ...deaf }),
  CSS: { escape: (s) => s },
  document: { ...deaf, nodeType: 9, hidden: false, documentElement: { dataset: {} }, querySelector: (selector) => ((id) => (id ? (cards[id] ??= new HTMLElement(id)) : null))(/data-oid="(.+)"/.exec(selector)?.[1]), querySelectorAll: () => [] },
});
const files = ["ui/fx/gpu.ts", "ui/Stage.tsx", "ui/Overlay.tsx", "dev/scene.ts", "game/cards.ts", "net/client.ts"].map((name) => `export * from "/src/${name}";`).join("");
const together = { name: "together", resolveId: (id) => (id === "together" ? id : null), load: (id) => (id === "together" ? files : null) };
const { client, setGpuReady, wipeBlows, Stage, Flights, EventFx, PLAYS, ME, loadCards, catalogReady } = (await runnerImport("together", { configFile: false, plugins: [together] })).module;

const root = createRoot({ nodeType: 1, tagName: "DIV", ownerDocument: globalThis.document, ...deaf });
let seq = 0;
/** What the component has drawn by the time these events have come in. */
function shown(component, events) {
  let drawn;
  flushSync(() => root.render(createElement(() => ((drawn = component({ meId: ME })), null), { key: ++seq })));
  flushSync(() => client.set({ eventBatches: [{ seq: ++seq, events }] }));
  return () => (flushSync(() => {}), drawn);
}
const within = (x) => (Array.isArray(x) ? x.flatMap(within) : x?.props ? [x, ...within(x.props.children)] : []);
const count = (drawn, cls) => within(drawn).filter((x) => x.props.className?.split(" ").includes(cls)).length;
/** The first step of a play that has such an event. */
const stepWith = (name, is) => {
  const { steps } = PLAYS[name];
  const i = steps.findIndex(({ events = [] }) => events.some(is));
  return { ...steps[i], was: steps[i - 1].snapshot };
};
const aims = ({ kind, payload: p }) => kind === "STACK_ITEM_ADDED" && p.targetObjectIds?.length > 0;
const hurts = ({ kind, payload: p }) => kind === "DAMAGE_APPLIED" && p.damage > 0;

afterEach(() => {
  setGpuReady(false);
  lit = {};
});

test("as long as the catalogue is not in a spell and an ability fly at their targets as they do without the layer", () => {
  setGpuReady(true);
  for (const name of ["red", "use"]) assert.ok(count(shown(Stage, stepWith(name, aims).events)(), "stage__bolt") > 0, name);
});

test("a game that goes back takes with it what is still flying", () => {
  const drawn = shown(Stage, stepWith("red", aims).events);
  assert.ok(count(drawn(), "stage__bolt") > 0);
  flushSync(wipeBlows);
  assert.equal(drawn(), null);
});

test("damage of an ability: its number is there at once, and the unit is not lit a second time next to the layer's light", async () => {
  globalThis.fetch = async () => Response.json(JSON.parse(readFileSync(new URL("./gpuFxEvents.json", import.meta.url), "utf8")).cards);
  loadCards();
  while (!catalogReady()) await new Promise((r) => setTimeout(r, 5));
  const { events } = stepWith("enter", hurts);
  const target = events.find(hurts).payload.targetObjectId;
  for (const layer of [false, true]) {
    lit = {};
    setGpuReady(layer);
    const drawn = shown(EventFx, events.map((e) => ({ ...e })))();
    assert.deepEqual([count(drawn, "fx__item"), count(drawn, "fx__burst"), "fx-hit" in (lit[target] ?? {})], layer ? [1, 0, false] : [1, 1, true]);
  }
});

test("a unit that an ability stuns: its mark lands, and only without the layer it is lit for that as well", () => {
  const { events, snapshot, was } = stepWith("enter", ({ kind, payload: p }) => kind === "STATUS_EFFECT_APPLIED" && p.effectId.startsWith("STUN"));
  for (const layer of [false, true]) {
    lit = {};
    setGpuReady(layer);
    const props = { meId: ME, snapshot: was, batches: [] };
    const table = new Flights(props);
    table.setState = () => {};
    table.props = { ...props, snapshot, batches: [{ seq: 1, events }] };
    table.componentDidUpdate(props, null, table.getSnapshotBeforeUpdate(props));
    const stunned = Object.values(lit).filter((l) => "fx-stun" in l);
    assert.ok(stunned.length > 0);
    assert.deepEqual([...new Set(stunned.map((l) => l["--glow"]))], [layer ? "none" : '""']);
  }
});
