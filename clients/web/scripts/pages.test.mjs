// Run from clients/web with node --test scripts/pages.test.mjs.
// The sign-in page and the deck editor as the published page first draws them: the pages' own components, drawn to text.
import { strict as assert } from "node:assert";
import { readFileSync } from "node:fs";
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
      ? 'export { LoginScreen } from "/src/ui/Login.tsx"; export { DeckBuilder } from "/src/ui/DeckBuilder.tsx"; export { busyLine } from "/src/ui/Notices.tsx"; export { newDeckFrom, checkDeck, deckProblems } from "/src/game/decks.ts"; export { GameClient, heldSeat, keepLogin } from "/src/net/client.ts";'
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

const signedOut = () => {
  for (const key of ["account", "keys", "last", "practice.keys", "practice.last"]) localStorage.removeItem(`riftbound.web.${key}`);
  sessionStorage.removeItem("riftbound.web.session");
};

test("the published page talks to its own address, whatever one this browser saved", (t) => {
  t.after(signedOut);
  assert.equal(new pages.GameClient().state.server, OWN);
  signedInAt(OLD);
  assert.equal(new pages.GameClient().state.server, OWN);
  // Without the tab's seat, as when the browser is opened anew.
  sessionStorage.removeItem("riftbound.web.session");
  assert.equal(new pages.GameClient().state.server, OWN);
  assert.doesNotMatch(login(), /服务器地址/);
});

test("the published page goes back in by itself with a login of its own server, however its address was written", (t) => {
  t.after(signedOut);
  for (const written of [OWN, "HTTP://Game.Example:5088/"]) {
    signedInAt(written);
    const page = new pages.GameClient();
    assert.equal(page.hasResumableRoom(), true, written);
    assert.equal(page.hasAccount(), true, written);
    assert.deepEqual(pages.heldSeat(""), { server: OWN, handle: "ann", key: "her-key", method: "SignIn" }, written);
  }
});

test("a login saved at another server leaves the published page only the name", (t) => {
  t.after(signedOut);
  const stays = (when) => {
    const page = new pages.GameClient();
    assert.equal(page.hasResumableRoom(), false, when);
    assert.equal(page.hasAccount(), false, when);
    assert.equal(page.holdsKey("ann"), false, when);
    assert.equal(pages.heldSeat(""), null, when);
    assert.match(login(), /name="handle"[^>]* value="ann"/, when);
  };
  signedInAt(OLD);
  stays("a tab that was at a table");
  sessionStorage.removeItem("riftbound.web.session");
  stays("a browser opened anew");
});

test("another server's keys go with the first login at the page's own", (t) => {
  t.after(signedOut);
  put(localStorage, "riftbound.web.practice.last", { server: OLD, handle: "ai_old" });
  put(localStorage, "riftbound.web.practice.keys", { ai_old: "old-key" });
  const computer = new pages.GameClient("practice");
  assert.equal(computer.holdsKey("ai_old"), false);
  pages.keepLogin("practice", { server: OWN, handle: "ai_new", key: "new-key" }, null, true);
  assert.equal(computer.holdsKey("ai_new"), true);
  assert.equal(computer.holdsKey("ai_old"), false);
});

test("a page opened on this machine keeps the address box and the address typed there", (t) => {
  globalThis.location = new URL("http://localhost:5176/");
  t.after(() => (signedOut(), (globalThis.location = new URL(`${OWN}/`))));
  signedInAt("http://127.0.0.1:5094");
  assert.equal(new pages.GameClient().state.server, "http://127.0.0.1:5094");
  assert.equal(new pages.GameClient().hasResumableRoom(), true);
  assert.match(login(), /服务器地址/);
});

test("nothing from another server holds the first drawing of the page up", () => {
  const html = readFileSync(new URL("../index.html", import.meta.url), "utf8");
  const outside = html.match(/<(?:link|script)\b[^>]*(?:href|src)="https?:[^>]*>/g).filter((tag) => !tag.includes('rel="preconnect"'));
  assert.equal(outside.length, 1);
  // The browser reads a style sheet for paper without waiting for it.
  assert.match(outside[0], /media="print" onload="this\.media = 'all'"/);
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
