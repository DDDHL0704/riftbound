// Run from clients/web with node --test scripts/screens.test.mjs.
// What single screens show and take: the tournaments that could not be read, a report's length, a pack being torn, the
// table fitted to a phone that is turned, the gear on a full board. The components are run by React without a browser.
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
          'export { TournamentPage, TournamentTray, useTournaments } from "/src/ui/Tournament.tsx"; export { fitViewport } from "/src/ui/table/hooks.ts"; export { ReplayBoard } from "/src/ui/Replay.tsx";',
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
