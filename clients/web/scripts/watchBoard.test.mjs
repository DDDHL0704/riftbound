// Run from clients/web with node --test scripts/watchBoard.test.mjs.
// A watcher who was cut off can be back in another game: its board is a new one, though the same cards lie on it, so nothing
// opened on the last one stays. The watch page's own component, run by React in one that draws nothing.
import { strict as assert } from "node:assert";
import { test } from "node:test";
import { createElement } from "react";
import { flushSync } from "react-dom";
import { createRoot } from "react-dom/client";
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

const player = (id, seat) => ({ id, seat, zones: { hand: [], legendZone: [`${id}-LEGEND`] }, objects: { [`${id}-LEGEND`]: { objectId: `${id}-LEGEND`, cardNo: "戏命师", tags: [] } } });
const seen = (roomId, gameNumber, turnNumber) => ({
  tournamentMatch: null,
  watching: {
    roomId,
    watch: { watchId: "w", seq: turnNumber, events: [], reset: false, frame: { gameNumber, phase: "playing", wins: null, events: [], snapshot: { turnNumber, players: { 甲: player("甲", "1"), 乙: player("乙", "2") }, timing: {}, table: { battlefields: [] } } } },
  },
});

let page;
const Page = ({ state }) => {
  page = Watch({ state });
  return null;
};
const deaf = { addEventListener() {} };
const root = createRoot({ nodeType: 1, tagName: "DIV", ownerDocument: deaf, ...deaf });
/** What React tells the board on the stage by. */
const board = (state) => {
  flushSync(() => root.render(createElement(Page, { state })));
  const stage = page.props.children.find((c) => c?.props?.className === "replay__stage").props.children;
  assert.equal(stage.type.name, "ReplayBoard");
  return stage.key;
};

test("each game a watcher sees has its own board; a drop within one keeps it", () => {
  const first = board(seen("RB-1", 1, 3));
  assert.equal(board(seen("RB-1", 1, 5)), first);
  assert.notEqual(board(seen("RB-1", 2, 1)), first, "the next game of the series");
  assert.notEqual(board(seen("RB-2", 1, 1)), first, "a tournament's rematch, in a room of its own");
});
