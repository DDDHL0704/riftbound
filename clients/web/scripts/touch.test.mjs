// Run from clients/web with node --test scripts/touch.test.mjs.
// A finger on a card: held it reads the card, moved it drags the card, never both. The table's own hooks, run by React in
// a component that draws nothing, on a page that has no more to it than they ask for.
import { strict as assert } from "node:assert";
import { beforeEach, mock, test } from "node:test";
import { createElement } from "react";
import { flushSync } from "react-dom";
import { createRoot } from "react-dom/client";
import { runnerImport } from "vite";

const heard = new Map();
Object.assign(globalThis, {
  window: globalThis,
  document: { body: {}, querySelector: () => null, elementsFromPoint: () => [{ dataset: { drop: "BASE" } }] },
  location: new URL("http://127.0.0.1/"),
  HTMLIFrameElement: class {},
  MutationObserver: class {
    observe() {}
    disconnect() {}
  },
  addEventListener: (type, hear, options) => heard.set(type, (heard.get(type) ?? new Map()).set(hear, options)),
  removeEventListener: (type, hear) => heard.get(type)?.delete(hear),
});
// One run for both: a card tells the zoom that listens in its own copy of the module.
const both = {
  name: "both",
  resolveId: (id) => (id === "virtual:both" ? "\0both" : null),
  load: (id) => (id === "\0both" ? ["ui/Card", "ui/table/drag", "ui/table/hooks"].map((file) => `export * from "/src/${file}";`).join("\n") : null),
};
const { holdToRead, useCardDrag, useCardZoom } = (await runnerImport("virtual:both", { configFile: false, plugins: [both] })).module;

const HOLD = 450;
const objects = { "甲-1": { objectId: "甲-1", cardNo: "赐面守侍" } };
let dragging, zoom, closeZoom, drops;
const Table = () => {
  dragging = useCardDrag((drag, ids) => drops.push([drag.id, ids]), () => {});
  [zoom, closeZoom] = useCardZoom(objects, dragging.cancel);
  return null;
};
const deaf = { addEventListener() {} };
flushSync(() => createRoot({ nodeType: 1, tagName: "DIV", ownerDocument: deaf, ...deaf }).render(createElement(Table)));

const card = { isConnected: true, matches: () => false, getBoundingClientRect: () => ({ left: 90, top: 90 }) };
/** What the finger does, `x` pixels from where it came down, told to the window's listeners as the page tells them. */
const finger = (type, x = 0) =>
  flushSync(() => {
    for (const [hear, options] of [...(heard.get(type) ?? [])]) {
      if (options?.once) heard.get(type).delete(hear);
      hear({ type, pointerType: "touch", clientX: 100 + x, clientY: 100 });
    }
  });
/** It comes down on a card in the hand, which takes it as the card button does: a drag may start, and a hold. */
const press = () =>
  flushSync(() => {
    const e = { pointerType: "touch", button: 0, clientX: 100, clientY: 100, currentTarget: card };
    dragging.begin("甲-1", "hand", e);
    holdToRead("赐面守侍", objects["甲-1"]).onPointerDown(e);
  });
const wait = (ms) => flushSync(() => mock.timers.tick(ms));

mock.timers.enable({ apis: ["setTimeout"] });
beforeEach(() => {
  finger("pointercancel");
  flushSync(closeZoom);
  drops = [];
});

test("a drag that the browser takes over for a scroll is given up: nothing is dropped, and the card goes back", () => {
  press();
  finger("pointermove", 40);
  assert.ok(dragging.drag?.active);
  finger("pointercancel", 40);
  assert.equal(dragging.drag, null);
  finger("pointermove", 80);
  finger("pointerup", 80);
  assert.equal(dragging.drag, null);
  assert.deepEqual(drops, [], "a later touch is not the end of that drag");

  press();
  finger("pointermove", 40);
  finger("pointerup", 40);
  assert.deepEqual(drops, [["甲-1", ["BASE"]]], "the next drag plays its card");
});

test("however far a finger strays before it is still, the card is read or dragged, not both", () => {
  for (let x = 0; x <= 16; x++) {
    drops = [];
    press();
    finger("pointermove", x);
    wait(HOLD);
    const [reads, drags] = [Boolean(zoom), Boolean(dragging.drag?.active)];
    assert.notEqual(reads, drags, `${x} px: ${reads ? "both" : "neither"}`);
    finger("pointerup", x);
    assert.equal(drops.length, drags ? 1 : 0, `${x} px`);
    flushSync(closeZoom);
  }
});

test("a finger that goes on after it opened the card drags nothing", () => {
  press();
  wait(HOLD);
  assert.equal(zoom?.cardNo, "赐面守侍");
  finger("pointermove", 200);
  assert.equal(dragging.drag, null);
  finger("pointerup", 200);
  assert.deepEqual(drops, []);
});
