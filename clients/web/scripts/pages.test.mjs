// Run from clients/web with node --test scripts/pages.test.mjs.
// The sign-in page and the deck editor as the published page first draws them: the pages' own components, drawn to text.
import { strict as assert } from "node:assert";
import { createRequire } from "node:module";
import { test } from "node:test";
import { runnerImport } from "vite";

// A built page, not the one under development.
process.env.NODE_ENV = "production";
const store = () => {
  const items = new Map();
  return { getItem: (k) => items.get(k) ?? null, setItem: (k, v) => void items.set(k, String(v)), removeItem: (k) => void items.delete(k) };
};
const OWN = "http://game.example:5088";
const OLD = "http://127.0.0.1:5088";
Object.assign(globalThis, {
  window: globalThis,
  document: { querySelector: () => null, documentElement: { dataset: {} }, addEventListener() {}, removeEventListener() {} },
  location: new URL(`${OWN}/`),
  localStorage: store(),
  sessionStorage: store(),
  addEventListener() {},
  removeEventListener() {},
});
// Drawing to text asks each shared value for its state on a server; the page's have only the one.
const require = createRequire(import.meta.url);
const React = require("react");
const { useSyncExternalStore } = React;
React.useSyncExternalStore = (subscribe, get) => useSyncExternalStore(subscribe, get, get);
const { renderToStaticMarkup } = require("react-dom/server");

const both = {
  name: "both",
  resolveId: (id) => (id === "virtual:both" ? "\0both" : null),
  load: (id) =>
    id === "\0both"
      ? 'export { LoginScreen } from "/src/ui/Login.tsx"; export { DeckBuilder } from "/src/ui/DeckBuilder.tsx"; export { busyLine } from "/src/ui/Notices.tsx"; export { newDeckFrom, checkDeck, deckProblems } from "/src/game/decks.ts"; export { GameClient, heldSeat } from "/src/net/client.ts";'
      : null,
};
const pages = (await runnerImport("virtual:both", { configFile: false, mode: "production", plugins: [both] })).module;

const put = (storage, key, value) => storage.setItem(key, JSON.stringify(value));
/** A browser that signed in, and sat down at a table, while the page still talked to another address. */
function signedInAt(server) {
  put(localStorage, "riftbound.web.account", { server, handle: "ann" });
  put(localStorage, "riftbound.web.keys", { ann: "her-key" });
  put(localStorage, "riftbound.web.last", { server, handle: "ann" });
  put(sessionStorage, "riftbound.web.session", { server, handle: "ann", key: "her-key", roomId: "RB-1", reconnectToken: "token" });
}
const login = () => renderToStaticMarkup(React.createElement(pages.LoginScreen, { state: new pages.GameClient().state }));

test("the published page talks to its own address, whatever one this browser saved", (t) => {
  t.after(() => (localStorage.removeItem("riftbound.web.last"), sessionStorage.removeItem("riftbound.web.session")));
  assert.equal(new pages.GameClient().state.server, OWN);
  signedInAt(OLD);
  assert.equal(new pages.GameClient().state.server, OWN);
  assert.deepEqual(pages.heldSeat(""), { server: OWN, handle: "ann", key: "her-key", method: "SignIn" });
  // Without the tab's seat, as when the browser is opened anew.
  sessionStorage.removeItem("riftbound.web.session");
  assert.equal(new pages.GameClient().state.server, OWN);
  assert.doesNotMatch(login(), /服务器地址/);
});

test("a page opened on this machine keeps the address box and the address typed there", (t) => {
  globalThis.location = new URL("http://localhost:5176/");
  t.after(() => (globalThis.location = new URL(`${OWN}/`)));
  signedInAt("http://127.0.0.1:5094");
  assert.equal(new pages.GameClient().state.server, "http://127.0.0.1:5094");
  assert.match(login(), /服务器地址/);
});

test("the sign-in page says who is on only while someone is", () => {
  assert.equal(pages.busyLine({ onlinePlayers: 0, activeMatches: 0 }), "");
  assert.equal(pages.busyLine({ onlinePlayers: 3, activeMatches: 0 }), "3 人在线");
  assert.equal(pages.busyLine({ onlinePlayers: 3, activeMatches: 1 }), "3 人在线，1 局正在进行");
});

test("a new deck opens with its counts alone, and still cannot be played as it is", () => {
  const deck = pages.newDeckFrom();
  const html = renderToStaticMarkup(React.createElement(pages.DeckBuilder, { initial: deck, onClose() {}, onUse() {} }));
  assert.match(html, /0\/40/);
  assert.match(html, /用这套出战/);
  assert.doesNotMatch(html, /db__problems|处未完成|is-short/);
  // What it lacks is told apart from cards that are wrong, which the editor says at once.
  assert.deepEqual(pages.checkDeck(deck).wrong, []);
  assert.equal(pages.deckProblems(deck).length, 5);
  assert.equal(pages.checkDeck({ ...deck, battlefields: ["F", "F", "G"] }).wrong.length, 1);
});
