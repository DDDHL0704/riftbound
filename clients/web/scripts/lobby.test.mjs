// Run from clients/web with node --test scripts/lobby.test.mjs.
// The lobby as its first draw shows it: the page's own component, drawn to text.
import { strict as assert } from "node:assert";
import { createRequire } from "node:module";
import { test } from "node:test";
import { runnerImport } from "vite";

const stored = new Map();
const store = { getItem: (k) => stored.get(k) ?? null, setItem: (k, v) => void stored.set(k, String(v)), removeItem: (k) => void stored.delete(k) };
Object.assign(globalThis, {
  window: globalThis,
  document: { querySelector: () => null, documentElement: { dataset: {} }, addEventListener() {}, removeEventListener() {} },
  location: new URL("http://127.0.0.1/"),
  localStorage: store,
  sessionStorage: store,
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
  load: (id) => (id === "\0both" ? 'export { LobbyScreen } from "/src/ui/Lobby.tsx"; export { client } from "/src/net/client.ts"; export { setLobbyChatOpen } from "/src/game/prefs.ts";' : null),
};
const { LobbyScreen, client, setLobbyChatOpen } = (await runnerImport("virtual:both", { configFile: false, plugins: [both] })).module;

const draw = (state = {}) => renderToStaticMarkup(React.createElement(LobbyScreen, { state: { ...client.state, phase: "lobby", handle: "甲", online: [], friends: [], ...state } }));
/** The buttons of the open way to play's tray, by their words. */
const main = (html) => html.match(/<button class="([^"]*tray__go[^"]*)"[^>]*>开始匹配</)[1];

test("the open mode's own button stays the brass one while a match waits for the player", () => {
  const cup = { tournamentId: "T", round: 1, table: 1, attempt: 1, roomId: "RB-1", opponent: "乙", arrivalDeadline: new Date(Date.now() + 60_000).toISOString() };
  assert.match(main(draw()), /btn--primary/);
  assert.match(main(draw({ tournamentMatch: cup })), /btn--primary/);
});

test("signing out is not on the lobby's top line; the settings have it", () => {
  assert.doesNotMatch(draw(), /退出登录/);
});

test("the lobby chat stands open until the player folds it, and stays folded", () => {
  const open = (html) => /class="lobbychat__toggle" aria-expanded="true"/.test(html);
  assert.equal(open(draw()), true);
  setLobbyChatOpen(false);
  assert.equal(open(draw()), false);
  assert.equal(stored.get("riftbound.web.lobbyChat"), "off");
});
