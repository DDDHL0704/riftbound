// Run from clients/web with node --test scripts/screens.test.mjs.
// What single screens show and take: the tournaments that could not be read, a report's length, a pack being torn, the
// table fitted to a phone that is turned, the gear on a full board, the record of a replay, the side deck of a single game. The components are run by React without a browser.
import { strict as assert } from "node:assert";
import { test } from "node:test";
import { createElement } from "react";
import { flushSync } from "react-dom";
import { createRoot } from "react-dom/client";
import { renderToStaticMarkup } from "react-dom/server";
import { runnerImport } from "vite";

const deaf = { addEventListener() {}, removeEventListener() {} };
const store = () => {
  const items = new Map();
  return { getItem: (k) => items.get(k) ?? null, setItem: (k, v) => void items.set(k, String(v)), removeItem: (k) => void items.delete(k) };
};
Object.assign(globalThis, deaf, {
  window: globalThis,
  document: { ...deaf, activeElement: null, querySelector: () => null, querySelectorAll: () => [], documentElement: { dataset: {}, style: { setProperty() {} } }, body: { nodeType: 1 } },
  localStorage: store(),
  sessionStorage: store(),
  location: new URL("http://127.0.0.1/"),
  matchMedia: () => ({ ...deaf, matches: false }),
  requestAnimationFrame: () => 0,
  cancelAnimationFrame() {},
  HTMLElement: class {},
  HTMLIFrameElement: class {},
  fetch: () => Promise.reject(new Error("no server")),
});
const all = {
  name: "all",
  resolveId: (id) => (id === "virtual:all" ? "\0all" : null),
  load: (id) =>
    id === "\0all"
      ? [
          'export { client } from "/src/net/client.ts"; export { ReportPanel } from "/src/ui/Account.tsx"; export { SealedPack } from "/src/ui/PackOpening.tsx";',
          'export { TournamentPage, TournamentTray, useTournaments } from "/src/ui/Tournament.tsx"; export { fitViewport } from "/src/ui/table/hooks.ts"; export { Replay, ReplayBoard } from "/src/ui/Replay.tsx";',
          'export { SetupScreen } from "/src/ui/Lobby.tsx"; export { CitySetup } from "/src/ui/CitySetup.tsx"; export { rememberDeck } from "/src/ui/DeckShelf.tsx"; export { saveMatchDeck } from "/src/game/matchDeck.ts";',
        ].join("\n")
      : null,
};
const ui = (await runnerImport("virtual:all", { configFile: false, plugins: [all] })).module;
const { client } = ui;

const within = (x) => (Array.isArray(x) ? x.flatMap(within) : x?.props ? [x, ...within(x.props.children)] : []);
const words = (x) => (Array.isArray(x) ? x.map(words).join("") : typeof x === "string" || typeof x === "number" ? String(x) : x?.props ? words(x.props.children) : "");
const settle = async () => {
  for (let turn = 0; turn < 5; turn++) await new Promise((r) => setTimeout(r, 2));
};
/** A component kept running by React, and what it draws. */
function run(component, props = {}) {
  let drawn;
  const root = createRoot({ nodeType: 1, tagName: "DIV", ownerDocument: deaf, ...deaf });
  const Page = () => ((drawn = component(props)), null);
  flushSync(() => root.render(createElement(Page)));
  return {
    parts: () => within(drawn),
    failed: () => within(drawn).find((x) => x.type.name === "LoadFailed")?.props,
    button: (label) => within(drawn).find((x) => x.type === "button" && words(x) === label)?.props,
    close: () => flushSync(() => root.unmount()),
  };
}
const CUP = { id: "C", title: "周末赛", status: "Running", format: "Swiss", gameFormat: "Constructed", organizer: "ann", capacity: 8, entrants: 4, currentRound: 1, totalRounds: 3, version: 1, createdAt: "2026-12-30T00:00:00Z" };

test("a list of tournaments that could not be read is not an empty one, and is read again on asking", async (t) => {
  const answers = [null, [CUP], null, []];
  t.mock.method(client, "lobbyTournaments", async () => answers.shift());
  const tray = run(() => ui.TournamentTray({ hidden: true, disabled: false, read: ui.useTournaments(), online: null, onOpen() {} }));
  const cards = () => tray.parts().filter((x) => x.type.name === "TournamentCard").length;
  await settle();
  assert.deepEqual([cards(), tray.failed()?.text], [0, "小比赛没有读到。"]);
  tray.failed().onRetry();
  await settle();
  assert.deepEqual([cards(), tray.failed()], [1, undefined]);
  // Failing later it keeps what it has, and says that this is not the latest.
  for (const heard of client.signedInListeners) heard();
  await settle();
  assert.deepEqual([cards(), tray.failed()?.text], [1, "小比赛没有更新到最新。"]);
  tray.failed().onRetry();
  await settle();
  assert.deepEqual([cards(), tray.failed()], [0, undefined], "none at all is said by the list alone");
  tray.close();
});

test("a tournament's page says when it stands as it was read before", async (t) => {
  const detail = { tournament: CUP, pairings: [], standings: [], entrants: [] };
  const answers = [null, detail, null, detail];
  t.mock.method(client, "getTournament", async () => answers.shift());
  const page = run(ui.TournamentPage, { id: "C", state: { ...client.state, handle: "ann" }, onClose() {} });
  const title = () => words(page.parts().find((x) => x.type === "h1"));
  await settle();
  assert.deepEqual([title(), page.failed()?.text], ["小比赛", "这场比赛没有读到。"]);
  page.failed().onRetry();
  await settle();
  assert.deepEqual([title(), page.failed()], ["周末赛", undefined]);
  for (const heard of client.signedInListeners) heard();
  await settle();
  assert.deepEqual([title(), page.failed()?.text], ["周末赛", "赛况没有更新到最新。"]);
  page.failed().onRetry();
  await settle();
  assert.equal(page.failed(), undefined);
  page.close();
});

test("when the time to be back at a tournament's table runs out, the page asks whether there is still a way in", async (t) => {
  t.mock.timers.enable({ apis: ["setInterval", "Date"], now: 0 });
  const table = { tournamentId: "C", round: 1, table: 1, attempt: 1, roomId: "RB-1", opponent: "bob", entered: true };
  const detail = (disconnectDeadline) => ({ tournament: CUP, pairings: [], standings: [], entrants: [], myMatch: disconnectDeadline && { ...table, disconnectDeadline } });
  const soon = new Date(3000).toISOString();
  /** The time in the row, and what it does as it ends. */
  const clockOf = (row) => {
    const call = run(row.type, row.props);
    const { type, props } = call.parts().find((x) => x.type.name === "Countdown");
    call.close();
    const clock = run(type, props);
    t.after(() => clock.close());
    return clock;
  };
  const passes = async (ms) => (flushSync(() => t.mock.timers.tick(ms)), await settle());
  // The first answer after the end still has the table, the browser's clock being ahead: it is not asked again and again.
  const answers = [detail(soon), detail(soon), detail(null)];
  const reads = t.mock.method(client, "getTournament", async () => answers.shift());
  const page = run(ui.TournamentPage, { id: "C", state: { ...client.state, handle: "ann" }, onClose() {} });
  t.after(() => page.close());
  const row = () => page.parts().find((x) => x.type.name === "TournamentCall");
  await settle();
  const { type, props } = row();
  clockOf(row());
  await passes(2000);
  assert.equal(reads.mock.callCount(), 1);
  await passes(1000);
  await passes(5000);
  assert.deepEqual([reads.mock.callCount(), Boolean(row())], [2, true]);
  for (const heard of client.signedInListeners) heard();
  await settle();
  assert.deepEqual([reads.mock.callCount(), row()], [3, undefined]);

  // In the lobby and beside a game that is watched, it is the player's own table that is read again.
  const own = t.mock.method(client, "checkTournament", async () => {});
  clockOf({ type, props: { target: { ...props.target, disconnectDeadline: new Date(Date.now() + 1000).toISOString() } } });
  assert.equal(own.mock.callCount(), 0);
  await passes(1000);
  await passes(5000);
  assert.equal(own.mock.callCount(), 1);
});

test("a report takes as many characters as it counts, an emoji being one and the space around it none", () => {
  const panel = run(ui.ReportPanel, { onClose() {} });
  const type = (value) => {
    const box = panel.parts().find((x) => x.type === "textarea").props;
    // The browser's own limit counts an emoji as two.
    assert.ok(box.maxLength === undefined || value.length <= box.maxLength, "the browser cuts it short");
    flushSync(() => box.onChange({ target: { value } }));
    const count = panel.parts().find((x) => x.type === "span" && /\/500$/.test(words(x)));
    return [words(count), /warn/.test(count.props.className), panel.button("发送").disabled];
  };
  assert.deepEqual(type("😀".repeat(250) + "字"), ["251/500", false, false]);
  assert.deepEqual(type(`${" ".repeat(400)}${"字".repeat(499)}\n\n`), ["499/500", false, false]);
  assert.deepEqual(type("字".repeat(500)), ["500/500", false, false]);
  assert.deepEqual(type("字".repeat(501)), ["501/500", true, true]);
  panel.close();
});

test("only the finger that began to tear a pack tears it", () => {
  let torn = 0;
  const pack = run(ui.SealedPack, { face: { tint: "#fff" }, name: "起源", setCode: "OGN", tearing: false, onTear: () => void torn++ });
  const finger = (what, pointerId, x = 0) =>
    flushSync(() => pack.parts()[0].props[`onPointer${what}`]({ pointerId, button: 0, clientX: 100 + x, currentTarget: { setPointerCapture() {}, getBoundingClientRect: () => ({ width: 200 }) } }));
  const pull = () => pack.parts()[0].props.style["--pull"];
  // One finger has it part of the way; another taps the pack meanwhile.
  finger("Down", 1);
  finger("Move", 1, 40);
  finger("Down", 2);
  finger("Move", 2, 180);
  finger("Up", 2, 180);
  finger("Cancel", 3);
  assert.equal(torn, 0);
  assert.ok(pull() > 0.2 && pull() < 0.3);
  finger("Up", 1, 40);
  assert.deepEqual([torn, pull()], [0, 0]);
  // Let go beyond half the way, though no move told of it, or lifted where it came down: torn.
  finger("Down", 1);
  finger("Move", 1, 20);
  finger("Up", 1, 90);
  assert.equal(torn, 1);
  finger("Down", 2);
  finger("Up", 2);
  assert.equal(torn, 2);
  pack.close();
});

test("the table is fitted again when the phone is turned, and left alone by a pinch or the keyboard", () => {
  const meta = { content: "width=device-width, initial-scale=1.0" };
  const view = Object.assign(new EventTarget(), { width: 844, scale: 1 });
  const least = () => Number(meta.content.match(/minimum-scale=([\d.]+)/)?.[1]);
  /** The browser shows the page this far zoomed in a window of this width. */
  const shows = (width, scale) => (Object.assign(view, { width: width / scale, scale }), view.dispatchEvent(new Event("resize")), least());
  const undo = ui.fitViewport(meta, view);
  assert.equal(least(), 0.767);
  assert.equal(shows(844, 0.767), 0.767);
  assert.equal(shows(844, 2), 0.767);
  // Turned upright the browser keeps to the old least scale at first.
  assert.equal(shows(390, 0.767), 0.355);
  assert.equal(shows(390, 0.355), 0.355);
  assert.equal(shows(844, 0.355), 0.767);
  undo();
  assert.equal(meta.content, "width=device-width, initial-scale=1.0");
  view.width = 300;
  view.dispatchEvent(new Event("resize"));
  assert.equal(meta.content, "width=device-width, initial-scale=1.0");
});

test("the gear of a full board is looked up once for all its cards, and sits on its unit in the board's order", () => {
  let looks = 0;
  const units = Array.from({ length: 30 }, (_, i) => `U${i}`), gear = ["G2", "G1", "G3"], host = { G1: "U4", G2: "U4", G3: "U7" };
  const objects = Object.fromEntries(
    [...units, ...gear].map((objectId) => {
      const o = { objectId, cardNo: objectId, controllerId: "ann", ownerId: "ann", tags: [], damage: 0, location: { zone: "BASE" } };
      return [objectId, Object.defineProperty(o, "attachedToObjectId", { enumerable: true, get: () => (looks++, host[objectId] ?? null) })];
    }),
  );
  const zones = Object.fromEntries(["hand", "base", "baseCards", "baseRunes", "battlefields", "graveyard", "banished", "legendZone", "championZone"].map((zone) => [zone, []]));
  const player = (id, more) => ({ id, name: id, score: 0, runePool: {}, zones, objects: {}, ...more });
  const snapshot = {
    tick: 7, turnNumber: 3, activePlayerId: "ann", stack: [], timing: { roomStatus: "IN_PROGRESS" }, table: { battlefields: [] },
    players: { ann: player("ann", { objects, zones: { ...zones, base: units, baseCards: units } }), bob: player("bob") },
  };
  const page = renderToStaticMarkup(createElement(ui.ReplayBoard, { frame: { gameNumber: 1, events: [], snapshot }, meId: "ann", oppId: "bob", loading: false, hoverCard() {} }));
  assert.equal(page.match(/data-oid="U\d+"/g).length, 30);
  assert.deepEqual([...page.matchAll(/data-oid="(U4|U5|U7|U8|G\d)"/g)].map((m) => m[1]), ["U4", "G2", "G1", "U5", "U7", "G3", "U8"]);
  assert.ok(looks < 4 * Object.keys(objects).length, `looked ${looks} times`);
});

test("while a replay reads a frame again, its record stays with the board still on screen", async (t) => {
  const pages = [];
  const frame = (i) => ({ gameNumber: 1, events: [{ kind: "NOTE", description: `第 ${i} 步`, payload: {} }], snapshot: { tick: i, turnNumber: i, players: { ann: { id: "ann", objects: {}, zones: { hand: [] } }, bob: { id: "bob", objects: {}, zones: { hand: [] } } }, stack: [], timing: {} } });
  t.mock.method(client, "readSigned", async (path) => {
    if (!path.includes("/frames")) return Response.json({ replayId: "r", selfSeat: "P1", players: [{ seat: "P1", playerId: "ann" }, { seat: "P2", playerId: "bob" }], games: [{ gameNumber: 1, frameCount: 120 }] });
    const query = new URLSearchParams(path.split("?")[1]);
    const from = Number(query.get("from"));
    const page = { frames: Array.from({ length: Number(query.get("limit")) }, (_, k) => ({ index: from + k, frame: frame(from + k) })), nextFrom: null };
    return new Promise((come) => pages.push(() => come(Response.json(page))));
  });
  const come = async () => {
    for (let i = 0; i < 4; i++) {
      await new Promise((r) => setTimeout(r, 70));
      for (const page of pages.splice(0)) page();
    }
    await settle();
  };
  const replay = run(ui.Replay, { match: { roomId: "RB-1", opponent: "bob", finishedAtUtc: "2026-12-30T00:00:00Z", won: true }, onClose() {}, onRefused() {} });
  t.after(() => replay.close());
  const shown = () => {
    const parts = replay.parts();
    return [parts.find((x) => x.type.name === "ReplayBoard").props.frame.snapshot.tick, parts.find((x) => x.type.name === "Log").props.entries.at(-1).text];
  };
  const seek = (i) => flushSync(() => replay.parts().find((x) => x.type === "input").props.onChange({ target: { value: String(i) } }));
  await settle();
  await come();
  for (const i of [20, 100]) {
    seek(i);
    await come();
    assert.deepEqual(shown(), [i, `第 ${i} 步`]);
  }
  seek(20);
  assert.deepEqual(shown(), [100, "第 100 步"]);
  await come();
  assert.deepEqual(shown(), [20, "第 20 步"]);
});

test("the side deck of a single game starts from the deck that was sent, not from one picked since", async (t) => {
  const deck = (id) => ({ id, name: id, description: "", legendCardNo: `${id}-L`, championCardNo: `${id}-C`, mainDeck: [`${id}-C`, ...Array(39).fill(`${id}-M`)], runeDeck: Array(12).fill(`${id}-R`), battlefields: [`${id}-F`], sideboard: [`${id}-S`] });
  t.mock.method(globalThis, "fetch", async (url) => (String(url).endsWith("/decks/preconstructed") ? Response.json([deck("A"), deck("B")]) : Promise.reject(new Error("no server"))));
  const sent = [];
  t.mock.method(client, "submit", async (command) => (sent.push(command.cmdType), { accepted: true }));
  const side = async (roomId) => {
    ui.rememberDeck("B");
    const state = { ...client.state, server: "http://side", handle: "ann", phase: "room", roomId };
    const openingSetup = { stage: "SIDEBOARD", firstPlayerId: "ann", secondPlayerId: "bob", ownBattlefieldCardNo: "A-F", sideboard: ["A-S"] };
    const snapshot = { tick: 3, openingRule: "S5_CITY_MODE1", openingSetup, players: { ann: { id: "ann", deckSubmitted: true }, bob: { id: "bob", deckSubmitted: true } }, timing: { roomStatus: "SEATING" } };
    const room = run(ui.SetupScreen, { state, snapshot, prompt: { promptId: "p", candidates: [{ action: "SUBMIT_DECK", enabled: true }, { action: "READY", enabled: true }] } });
    await settle();
    const { props } = room.parts().find((x) => x.type === ui.CitySetup);
    room.close();
    const page = run(ui.CitySetup, props);
    t.after(() => page.close());
    return page;
  };
  ui.saveMatchDeck("RB-1", "ann", { cmdType: "SUBMIT_DECK", ...deck("A") });
  let page = await side("RB-1");
  const preview = page.parts().find((x) => x.type.name === "DeckPreview").props.deck;
  assert.deepEqual([preview.legendCardNo, preview.mainDeck, preview.sideboard], ["A-L", deck("A").mainDeck, ["A-S"]]);
  // Sent from another device, it is not known here: no other deck stands in for it, and the player can still ready.
  page = await side("RB-2");
  assert.equal(page.parts().some((x) => x.type.name === "DeckPreview" || x.props.className === "city__swap"), false);
  page.button("准备开战").onClick();
  await settle();
  assert.deepEqual(sent, ["READY"]);
});
