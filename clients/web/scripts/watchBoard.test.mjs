// Run from clients/web with node --test scripts/watchBoard.test.mjs.
// A watcher who was cut off can be back in another game: its board is a new one, though the same cards lie on it, so nothing
// opened on the last one stays. The watch page's own component, run by React in one that draws nothing.
import { strict as assert } from "node:assert";
import { test } from "node:test";
import { createElement } from "react";
import { flushSync } from "react-dom";
import { createRoot } from "react-dom/client";
import { renderToStaticMarkup } from "react-dom/server";
import { runnerImport } from "vite";

Object.assign(globalThis, {
  window: globalThis,
  document: { body: {}, documentElement: { dataset: {}, style: { setProperty() {} } }, querySelector: () => null, addEventListener() {}, removeEventListener() {} },
  location: new URL("http://127.0.0.1/"),
  localStorage: { getItem: () => null, setItem() {}, removeItem() {} },
  HTMLIFrameElement: class {},
  addEventListener() {},
  removeEventListener() {},
});
const { Watch } = (await runnerImport("./src/ui/Watch.tsx", { configFile: false })).module;

const zones = { hand: [], handHidden: 0, championZone: [], baseCards: [], baseRunes: [], mainDeckCount: 30, runeDeckCount: 9, graveyard: [], banished: [] };
const player = (id, seat) => ({ id, seat, score: 0, runePool: { mana: 0, power: 0 }, zones: { ...zones, legendZone: [`${id}-LEGEND`] }, objects: { [`${id}-LEGEND`]: { objectId: `${id}-LEGEND`, cardNo: "戏命师", tags: [] } } });
const seen = (roomId, gameNumber, turnNumber) => ({
  tournamentMatch: null,
  watching: {
    roomId,
    watch: { watchId: "w", seq: turnNumber, events: [], reset: false, frame: { gameNumber, phase: "playing", wins: null, events: [], snapshot: { turnNumber, players: { 甲: player("甲", "1"), 乙: player("乙", "2") }, timing: {}, table: { battlefields: [] } } } },
  },
});

let page, record;
const Page = ({ state }) => {
  page = Watch({ state });
  return null;
};
const deaf = { addEventListener() {} };
const root = createRoot({ nodeType: 1, tagName: "DIV", ownerDocument: deaf, ...deaf });
/** What React tells the board on the stage by. */
const onStage = (state) => {
  flushSync(() => root.render(createElement(Page, { state })));
  record = page.props.children.find((c) => c?.type === "aside").props.children.find((c) => c?.props?.className === "replay__log log").props.children;
  const stage = page.props.children.find((c) => c?.props?.className === "replay__stage").props.children;
  assert.equal(stage.type.name, "ReplayBoard");
  return stage;
};
const board = (state) => onStage(state).key;

test("each game a watcher sees has its own board; a drop within one keeps it", () => {
  const first = board(seen("RB-1", 1, 3));
  assert.equal(board(seen("RB-1", 1, 5)), first);
  assert.notEqual(board(seen("RB-1", 2, 1)), first, "the next game of the series");
  assert.notEqual(board(seen("RB-2", 1, 1)), first, "a tournament's rematch, in a room of its own");
});

test("each game has its own record too", () => {
  const events = [1, 1, 2].map((game, id) => ({ id, game, tick: id, kind: "CARD_PLAYED", text: `${id}`, tone: "event" }));
  const shown = (game) => {
    const state = seen("RB-1", game, 3);
    state.watching.watch.events = events;
    board(state);
    return record;
  };
  const [first, second] = [shown(1), shown(2)];
  assert.deepEqual([first, second].map((r) => r.props.entries.map((e) => e.id)), [[0, 1], [2]]);
  assert.notEqual(first.key, second.key);
});

test("of two contested battlefields, the one whose spell duel is on is marked", () => {
  const marked = (spellDuel) => {
    const state = seen("RB-1", 1, 3);
    const { snapshot } = state.watching.watch.frame;
    snapshot.table.battlefields = ["F1", "F2"].map((id) => ({ battlefieldObjectId: id, cardNo: "业余排练厅", controllerId: null, contested: true, unitsBySide: {} }));
    snapshot.timing = { spellDuel };
    return [...renderToStaticMarkup(onStage(state)).matchAll(/<section class="field [^"]*is-picked[^"]*"[^>]*data-oid="([^"]+)"/g)].map(([, id]) => id);
  };
  assert.deepEqual(marked({ isActive: true, isClosed: false, battlefieldObjectId: "F2" }), ["F2"]);
  assert.deepEqual(marked({ isActive: true, isClosed: true, battlefieldObjectId: "F1" }), ["F1"], "while a spell waits on the chain too");
  assert.deepEqual([marked({ isActive: false, isClosed: false, battlefieldObjectId: null }), marked(undefined)], [[], []]);
});
