// Run from clients/web with node --test scripts/touch.test.mjs.
// A finger on a card: held it reads the card, moved it drags the card, never both. The table's own hooks, run by React in
// a component that draws nothing, on a page that has no more to it than they ask for.
import { strict as assert } from "node:assert";
import { beforeEach, mock, test } from "node:test";
import { createElement } from "react";
import { flushSync } from "react-dom";
import { createRoot } from "react-dom/client";
import { runnerImport } from "vite";

const heard = new Map(), held = [];
Object.assign(globalThis, {
  window: globalThis,
  document: {
    body: {},
    documentElement: { setPointerCapture: (id) => held.push(id) },
    querySelector: () => null,
    elementsFromPoint: () => [{ dataset: { drop: "BASE" } }],
    addEventListener: (type, hear) => addEventListener(type, hear),
    removeEventListener: (type, hear) => removeEventListener(type, hear),
  },
  location: new URL("http://127.0.0.1/"),
  HTMLIFrameElement: class {},
  MutationObserver: class {
    observe() {}
    disconnect() {}
  },
  addEventListener: (type, hear, options) => {
    heard.set(type, (heard.get(type) ?? new Map()).set(hear, options));
    options?.signal?.addEventListener("abort", () => heard.get(type).delete(hear));
  },
  removeEventListener: (type, hear) => heard.get(type)?.delete(hear),
});
// One run for both: a card tells the zoom that listens in its own copy of the module.
const both = {
  name: "both",
  resolveId: (id) => (id === "virtual:both" ? "\0both" : null),
  load: (id) => (id === "\0both" ? ["ui/Card", "ui/table/drag", "ui/table/hooks"].map((file) => `export * from "/src/${file}";`).join("\n") : null),
};
const { holdToRead, playsAt, useCardDrag, useCardZoom } = (await runnerImport("virtual:both", { configFile: false, plugins: [both] })).module;

const HOLD = 450;
const objects = { "甲-1": { objectId: "甲-1", cardNo: "赐面守侍" } };
let dragging, zoom, closeZoom, drops;
const Table = () => {
  dragging = useCardDrag((drag, ids, x) => drops.push([drag.id, ids, x - 100]), () => {});
  // As ui/Table.tsx does.
  [zoom, closeZoom] = useCardZoom(objects, () => (dragging.dragRef.current?.active ? false : dragging.cancel()));
  return null;
};
const deaf = { addEventListener() {} };
flushSync(() => createRoot({ nodeType: 1, tagName: "DIV", ownerDocument: deaf, ...deaf }).render(createElement(Table)));

const card = { isConnected: true, matches: () => false, getBoundingClientRect: () => ({ left: 90, top: 90 }) };
/** What a finger does, `x` pixels from where it came down, told to the page's listeners as the page tells them; whether it got past them. */
const finger = (type, x = 0, pointerId = 1, pointerType = "touch") => {
  let passed = true;
  flushSync(() => {
    for (const [hear, options] of [...(heard.get(type) ?? [])]) {
      if (options?.once) heard.get(type).delete(hear);
      hear({ type, pointerId, pointerType, clientX: 100 + x, clientY: 100, preventDefault() {}, stopPropagation: () => (passed = false) });
    }
  });
  return passed;
};
/** It comes down on a card in the hand, which takes it as the card button does: a drag may start, and a hold. */
const press = (id = "甲-1", pointerId = 1, isPrimary = pointerId === 1, pointerType = "touch") => {
  finger("pointerdown", 0, pointerId, pointerType);
  flushSync(() => {
    const e = { pointerId, isPrimary, pointerType, button: 0, clientX: 100, clientY: 100, currentTarget: card };
    dragging.begin(id, "hand", e);
    holdToRead("赐面守侍", objects["甲-1"]).onPointerDown(e);
  });
};
const wait = (ms) => flushSync(() => mock.timers.tick(ms));

mock.timers.enable({ apis: ["setTimeout"] });
beforeEach(() => {
  for (const id of [1, 2]) finger("pointercancel", 0, id);
  finger("pointerdown");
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
  assert.deepEqual(drops, [["甲-1", ["BASE"], 40]], "the next drag plays its card");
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

test("the finger that took the card moves and drops it, and keeps hold of it if the card is drawn anew", () => {
  held.length = 0;
  press("甲-1", 5, true);
  finger("pointermove", 40, 5);
  finger("pointermove", 60, 5);
  assert.deepEqual([...new Set(held)], [5]);
  finger("pointermove", 90, 6);
  finger("pointerup", 90, 6);
  finger("pointercancel", 90, 6);
  assert.deepEqual([dragging.drag?.active, dragging.drag?.x], [true, 160], "another pointer is none of its business");
  finger("pointerup", 60, 5);
  assert.deepEqual(drops, [["甲-1", ["BASE"], 60]]);

  // A finger whose lift never came: the next one that comes down alone has the card it is on.
  press("甲-1", 1);
  press("甲-2", 4, true);
  finger("pointermove", 40, 4);
  assert.equal(dragging.drag?.id, "甲-2");
  finger("pointercancel", 40, 4);
});

test("a second finger anywhere, or the page out of sight, ends the drag for good", () => {
  const ends = {
    "a finger on the table": () => finger("pointerdown", 80, 2),
    "a finger on another card": () => press("甲-2", 2),
    "a mouse": () => finger("pointerdown", 80, 7, "mouse"),
    "another app": () => finger("visibilitychange"),
  };
  for (const [name, end] of Object.entries(ends)) {
    press("甲-1", 1);
    finger("pointermove", 40);
    assert.ok(dragging.drag?.active, name);
    end();
    assert.equal(dragging.drag, null, name);
    finger("pointermove", 90);
    finger("pointermove", 90, 2);
    finger("pointerup", 90, 2);
    finger("pointerup", 90);
    assert.equal(dragging.drag, null, name);
    assert.deepEqual(drops, [], name);
  }
  // Two fingers that both come down before either moves are a pinch.
  press("甲-1", 1);
  press("甲-2", 2);
  finger("pointermove", 40, 1);
  finger("pointermove", -40, 2);
  assert.equal(dragging.drag, null);
});

test("a finger strays as far on the screen whatever the page's scale", () => {
  globalThis.visualViewport = { scale: 0.5 };
  for (const [x, drags] of [[18, false], [22, true]]) {
    press();
    finger("pointermove", x);
    wait(HOLD);
    assert.deepEqual([Boolean(dragging.drag?.active), Boolean(zoom)], [drags, !drags], `${x} px of the page`);
    finger("pointercancel", x);
    flushSync(closeZoom);
  }
  delete globalThis.visualViewport;
});

test("the click after a finger's drag is swallowed however late it comes; a mouse's comes at once", () => {
  press();
  finger("pointermove", 40);
  finger("pointerup", 40);
  wait(350);
  assert.equal(finger("click"), false);
  assert.equal(finger("click"), true);

  press("甲-1", 1, true, "mouse");
  finger("pointermove", 8, 1, "mouse");
  finger("pointerup", 8, 1, "mouse");
  assert.equal(dragging.suppressClick.current, true);
  wait(0);
  assert.equal(dragging.suppressClick.current, false);
  assert.equal(finger("click", 0, 1, "mouse"), true);
});

test("another finger does not end a hold", () => {
  press("甲-1", 1);
  finger("pointermove", 200, 2);
  finger("pointerup", 200, 2);
  wait(HOLD);
  assert.ok(zoom);
});

test("the click after a hold is swallowed however long the card was read, and no other click is", () => {
  for (const read of [100, 5000]) {
    press();
    wait(HOLD + read);
    finger("pointerup");
    assert.equal(finger("click"), false, `lifted after ${read} ms`);
    assert.equal(finger("click"), true);
  }
  // The browser takes the finger over once the card is open: no click comes, and the next tap closes the card.
  press();
  wait(HOLD);
  finger("pointermove", 40);
  finger("pointercancel", 40);
  finger("pointerdown", 0, 2);
  finger("pointerup", 0, 2);
  assert.equal(finger("click", 0, 2), true);
  // A lift that brings no click does not take the next tap's.
  press();
  wait(HOLD);
  finger("pointerup");
  finger("pointerdown", 0, 2);
  finger("pointerup", 0, 2);
  assert.equal(finger("click", 0, 2), true);
});

test("a hand card is played only where it is let go on the table, clear of the hand", () => {
  const was = { ...document };
  // The hand's top at 500, the record from 900 on, the scores up to 100.
  const at = (name) => ({ classList: { contains: (x) => x === name } });
  Object.assign(document, {
    querySelector: (selector) => (selector === ".hand" ? { getBoundingClientRect: () => ({ top: 500 }) } : null),
    elementsFromPoint: (x) => (x < 0 || x > 1200 ? [] : [at(x < 100 ? "spine" : x < 900 ? "board" : "rail"), at("table")]),
  });
  assert.equal(playsAt(500, 300), true);
  assert.equal(playsAt(500, 490), false, "still over the hand");
  assert.equal(playsAt(1000, 300), false, "over the record");
  assert.equal(playsAt(50, 300), false, "over the scores");
  assert.equal(playsAt(1300, 300), false, "off the page");
  Object.assign(document, was);
});
