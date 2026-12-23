// Run from clients/web with node --test scripts/hover.test.mjs.
// The large preview of the card under the pointer: the table's own hook, run by React in a component that draws nothing,
// on a page that has no more to it than the two of them ask for.
import { strict as assert } from "node:assert";
import { test } from "node:test";
import { createElement, useState } from "react";
import { flushSync } from "react-dom";
import { createRoot } from "react-dom/client";
import { runnerImport } from "vite";

const heard = new Map();
const watching = new Set();
Object.assign(globalThis, {
  window: globalThis,
  document: { body: {}, querySelector: () => null },
  location: new URL("http://127.0.0.1/"),
  HTMLIFrameElement: class {},
  addEventListener: (type, hear) => heard.set(type, (heard.get(type) ?? new Set()).add(hear)),
  removeEventListener: (type, hear) => heard.get(type)?.delete(hear),
  MutationObserver: class {
    constructor(tell) {
      this.observe = () => watching.add(tell);
      this.disconnect = () => watching.delete(tell);
    }
  },
});
const { hoverNow, useHoverAutoClear } = (await runnerImport("./src/ui/table/hooks.ts", { configFile: false })).module;

let hover, setHover;
const Preview = () => {
  [hover, setHover] = useState(null);
  useHoverAutoClear(hover, setHover);
  return null;
};
const deaf = { addEventListener() {} };
flushSync(() => createRoot({ nodeType: 1, tagName: "DIV", ownerDocument: deaf, ...deaf }).render(createElement(Preview)));

const element = (...inside) => {
  const el = { isConnected: true, contains: (x) => x === el || inside.includes(x), matches: () => false };
  return el;
};
/** Something was put on the page or taken off it; the pointer has not moved. */
const pageChanged = () => flushSync(() => [...watching].forEach((tell) => tell()));
/** The pointer is over another element: it went there, or the page moved under it, which only a pointerover tells. */
const pointerOver = (target) => [...heard.get("pointerover")].forEach((hear) => hear({ target }));

test("a card that is taken off the page takes its preview along, though the pointer never moves", () => {
  const card = element();
  flushSync(() => setHover({ from: card }));
  pageChanged();
  assert.equal(hover?.from, card, "something else on the table changed");
  card.isConnected = false;
  pageChanged();
  assert.ok(!hover);
});

test("the preview stays while the pointer is on its card, and closes when it is over something else", () => {
  const art = element();
  const card = element(art);
  flushSync(() => setHover({ from: card }));
  flushSync(() => pointerOver(art));
  assert.equal(hover?.from, card);
  flushSync(() => pointerOver(element()));
  assert.ok(!hover);
});

test("a card closes no preview but its own: the next one under the pointer keeps the one it opened", () => {
  const [last, next] = [element(), element()];
  flushSync(() => setHover({ from: last }));
  flushSync(() => {
    setHover({ from: next });
    pointerOver(next);
  });
  assert.equal(hover?.from, next);
});

test("a card that becomes a copy of another under the pointer shows as what it is now; a name still shows the card it names", () => {
  const token = { objectId: "甲-1", cardNo: "映像", damage: 0 };
  const copy = { ...token, cardNo: "赐面守侍", damage: 2 };
  const seen = (from, objects) => hoverNow({ cardNo: token.cardNo, object: token, from }, objects);
  assert.deepEqual([seen(element(), { "甲-1": copy })].map((h) => [h.cardNo, h.object]), [["赐面守侍", copy]]);
  assert.equal(seen({ ...element(), matches: (s) => s === "[data-card-no]" }, { "甲-1": copy }).cardNo, "映像");
  assert.equal(seen(element(), {}).cardNo, "映像", "its element is about to go, and the preview with it");
});
