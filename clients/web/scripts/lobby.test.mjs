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
  load: (id) => (id === "\0both" ? 'export { LobbyScreen, SetupScreen } from "/src/ui/Lobby.tsx"; export { client } from "/src/net/client.ts"; export { setLobbyChatOpen } from "/src/game/prefs.ts"; export { unreadLines, whenSeen } from "/src/ui/Social.tsx";' : null),
};
const { LobbyScreen, SetupScreen, client, setLobbyChatOpen, unreadLines, whenSeen } = (await runnerImport("virtual:both", { configFile: false, plugins: [both] })).module;

const draw = (state = {}) => renderToStaticMarkup(React.createElement(LobbyScreen, { state: { ...client.state, phase: "lobby", handle: "甲", online: [], friends: [], ...state } }));
/** The buttons of the open way to play's tray, by their words. */
const main = (html) => html.match(/<button class="([^"]*tray__go[^"]*)"[^>]*>开始匹配</)[1];

test("the open mode's own button stays the brass one while a match waits for the player", () => {
  const cup = { tournamentId: "T", round: 1, table: 1, attempt: 1, roomId: "RB-1", opponent: "乙", arrivalDeadline: new Date(Date.now() + 60_000).toISOString() };
  assert.match(main(draw()), /btn--primary/);
  assert.match(main(draw({ tournamentMatch: cup })), /btn--primary/);
});

const minutes = (n) => new Date(Date.now() + n * 60_000).toISOString();

test("a player is told of the time to arrive at a tournament's table only until they have been there", () => {
  const call = (more) => draw({ tournamentMatch: { tournamentId: "T", round: 2, table: 1, attempt: 1, roomId: "RB-1", opponent: "乙", ...more } }).match(/<div class="tcall [^]*?<\/button>/)[0].replace(/<[^>]*>/g, "");
  assert.match(call({ arrivalDeadline: minutes(5) }), /^第 2 轮对手 乙(5:00|4:59) 内进房进入对局$/);
  assert.equal(call({ arrivalDeadline: minutes(-1), entered: false }), "第 2 轮对手 乙到场时间已过进入对局");
  // Dropped, or looking at another page: the server lets them back, however long ago that time was.
  for (const n of [5, -1]) assert.equal(call({ arrivalDeadline: minutes(n), entered: true, preparationDeadline: minutes(8) }), "第 2 轮对手 乙回到对局");
});

test("away from a tournament's table a player is told by when to be back, or to be ready where that comes first", () => {
  const call = (more) => {
    const html = draw({ tournamentMatch: { tournamentId: "T", round: 2, table: 1, attempt: 1, roomId: "RB-1", opponent: "乙", arrivalDeadline: minutes(-1), entered: true, ...more } });
    const [, late, text] = html.match(/<div class="tcall [^]*?<\/div>/)[0].match(/<span class="countdown( is-late)?" role="timer">([^]*?)<\/span>/) ?? [];
    return text && [text.replace(/^\d+:\d\d/, (left) => (/:(00|30)$/.test(left) ? left : `${left}?`)), Boolean(late)];
  };
  // On the half minute, less the moment the drawing takes.
  const away = (n) => new Date(Date.now() + n * 60_000 - 1).toISOString();
  assert.deepEqual(call({ disconnectDeadline: away(1.5) }), ["1:30 内回房，否则判负", false]);
  assert.deepEqual(call({ disconnectDeadline: away(0.5), hasStarted: true, preparationDeadline: away(0.25) }), ["0:30 内回房，否则判负", true]);
  assert.deepEqual(call({ disconnectDeadline: away(1.5), hasStarted: false, preparationDeadline: away(8) }), ["1:30 内回房，否则判负", false]);
  assert.deepEqual(call({ disconnectDeadline: away(1.5), hasStarted: false, preparationDeadline: away(1) }), ["1:00 内准备", true]);
  assert.deepEqual(call({ hasStarted: false, preparationDeadline: away(8) }), ["8:00 内准备", false]);
  // In a game, or where the server does not say, the time to get ready is an old one; and one that is past is no news.
  for (const more of [{ hasStarted: true, preparationDeadline: away(8) }, { preparationDeadline: away(8) }, { disconnectDeadline: away(-1) }]) assert.equal(call(more), undefined);
});

test("a room shows the time left to get ready, once, while it is running: a tournament's, and one the queue paired", () => {
  const clocks = (preparationDeadline, more = {}, matchmakingReadyDeadlineUtc) => {
    const snapshot = { tick: 1, players: { 甲: { id: "甲" }, 乙: { id: "乙" } }, timing: { roomStatus: "SEATING" }, matchmakingReadyDeadlineUtc };
    const state = { ...client.state, phase: "room", roomId: "RB-1", handle: "甲", tournamentMatch: { roomId: "RB-1", entered: true, arrivalDeadline: minutes(3), preparationDeadline }, ...more };
    const html = renderToStaticMarkup(React.createElement(SetupScreen, { state, snapshot, prompt: null }));
    return [...html.matchAll(/<span class="countdown( is-late)?" role="timer"[^>]*>([^<]*)</g)].map(([, late, text]) => [text, Boolean(late)]);
  };
  const [[early, calm], ...more] = clocks(minutes(9));
  assert.match(early, /^(9:00|8:59)$/);
  assert.deepEqual([calm, more], [false, []]);
  assert.equal(clocks(minutes(1.5))[0][1], true);
  // Before both have arrived there is none; past it the server decides; and another room is not the tournament's.
  assert.deepEqual([clocks(null), clocks(minutes(-1)), clocks(minutes(9), { roomId: "RB-2" }), clocks(null, { tournamentMatch: null })], [[], [], [], []]);
  // A pairing has three minutes, of which the last is late; once both are ready the server sends no such time.
  const paired = (by) => clocks(null, { tournamentMatch: null }, by);
  const [[whole, soon], ...others] = paired(minutes(1.8));
  assert.match(whole, /^1:4[78]$/);
  assert.deepEqual([soon, others, paired(minutes(0.8))[0][1], paired(minutes(-1)), paired(undefined)], [false, [], true, [], []]);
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

test("the lobby chat counts as read once its newest line is on screen", (t) => {
  // The browser reports how much of the line shows; here the test does.
  let show;
  let watched = null;
  globalThis.IntersectionObserver = class {
    constructor(report) {
      show = (intersectionRatio) => report([{ intersectionRatio, isIntersecting: intersectionRatio > 0 }]);
    }
    observe = (line) => (watched = line);
    disconnect = () => (watched = null);
  };
  t.after(() => delete globalThis.IntersectionObserver);
  let read = 0;
  whenSeen("newest line", () => read++);
  assert.equal(watched, "newest line");
  show(0);
  // Its edge is in: the line cannot be read yet.
  show(0.4);
  assert.equal(read, 0);
  show(0.98);
  assert.equal(read, 1);
  assert.equal(watched, null);
  // A newer line, or a folded chat, stops the wait for this one.
  whenSeen("older line", () => read++)();
  assert.equal(watched, null);
});

test("lines that came after the last one seen are unread, the player's own aside", () => {
  const line = (messageId, playerId) => ({ messageId, playerId, text: "", sentAtUtc: "" });
  const lines = [line("1", "乙"), line("2", "甲"), line("3", "乙"), line("4", "丙"), line("5", "甲")];
  assert.equal(unreadLines(lines, "1", "甲"), 2);
  assert.equal(unreadLines(lines, "4", "甲"), 0);
  assert.equal(unreadLines(lines, "gone", "甲"), 3);
  // Until the newest line is seen, the top line and the menu say so.
  stored.set(`riftbound.web.chatSeen.${client.state.server}.甲`, "3");
  assert.match(draw({ lobbyChat: lines }), /aria-label="1 条未读"/);
  stored.set(`riftbound.web.chatSeen.${client.state.server}.甲`, "5");
  assert.doesNotMatch(draw({ lobbyChat: lines }), /条未读/);
});
