// Run from clients/web with node --test scripts/record.test.mjs.
// The match record keeps every line and draws part of them: the table's own hook, run by React over a list of rows that
// are each 20 px high in a box of 200.
import { strict as assert } from "node:assert";
import { beforeEach, test } from "node:test";
import { createElement, useRef, useState } from "react";
import { flushSync } from "react-dom";
import { createRoot } from "react-dom/client";
import { runnerImport } from "vite";

const deaf = { addEventListener() {}, removeEventListener() {} };
const store = { getItem: () => null, setItem() {}, removeItem() {} };
Object.assign(globalThis, deaf, {
  window: globalThis,
  document: { ...deaf, body: {}, documentElement: { dataset: {}, style: { setProperty() {} } }, querySelector: () => null },
  localStorage: store,
  sessionStorage: store,
  location: new URL("http://127.0.0.1/"),
  HTMLIFrameElement: class {},
});
const { DRAWN, useDrawnRows } = (await runnerImport("./src/ui/table/drawnRows.ts", { configFile: false })).module;
// The page's own client and the rail that draws its log share what both import.
const both = {
  name: "both",
  resolveId: (id) => (id === "virtual:both" ? "\0both" : null),
  load: (id) => (id === "\0both" ? 'export { GameClient } from "/src/net/client.ts"; export { Records } from "/src/ui/Rail.tsx";' : null),
};
const { GameClient, Records } = (await runnerImport("virtual:both", { configFile: false, plugins: [both] })).module;
const { logRows } = (await runnerImport("./src/game/logGroups.ts", { configFile: false })).module;

const ROW = 20;
let from, nearTop, change;
/** The box as the page would have it: row n of the whole record sits `n - from` rows down. */
const list = {
  scrollTop: 0,
  clientHeight: 200,
  querySelector() {
    const first = from;
    return { getBoundingClientRect: () => ({ top: (first - from) * ROW - list.scrollTop }) };
  },
};
/** The row at the top edge of the box. */
const reading = () => from + list.scrollTop / ROW;
const Record = () => {
  const [{ count, away }, set] = useState({ count: 1400, away: false });
  const box = useRef(list);
  change = async (more) => {
    flushSync(() => set((now) => ({ ...now, ...more })));
    await new Promise((r) => setTimeout(r, 5));
  };
  ({ from, nearTop } = useDrawnRows(box, count, away));
  return null;
};
/** The reader scrolls to a row that is drawn. */
const scrollTo = async (row) => {
  list.scrollTop = (row - from) * ROW;
  flushSync(() => nearTop());
  await new Promise((r) => setTimeout(r, 5));
};
beforeEach(() => {
  list.scrollTop = DRAWN * ROW - list.clientHeight;
  flushSync(() => createRoot({ nodeType: 1, tagName: "DIV", ownerDocument: deaf, ...deaf }).render(createElement(Record)));
});

test("the log keeps every line of a long match", () => {
  const client = new GameClient();
  for (let i = 0; i < 1400; i++) client.pushLog([{ tick: i, game: 1, kind: "PRIORITY_PASSED", text: `${i}`, tone: "event" }]);
  const { log } = client.getState();
  assert.deepEqual([log.length, log[0].text, log.at(-1).text], [1400, "0", "1399"]);
});

/** A step of the game as the server tells of it: 甲 plays a card. */
const step = (gameNumber, step) => ({
  roomId: "RB-1",
  playerId: "甲",
  serverTick: step,
  eventPosition: { gameNumber, step, previousStep: step - 1, turnNumber: 1, turnPlayerId: "甲", nextTurnNumber: 1, nextTurnPlayerId: "甲" },
  payload: [{ kind: "CARD_PLAYED", description: `第 ${gameNumber} 局第 ${step} 步`, payload: { playerId: "甲", cardNo: "赐面守侍" } }],
});
const seated = () => {
  const client = new GameClient();
  client.state = { ...client.state, roomId: "RB-1", handle: "甲" };
  return client;
};

test("a step that the history brought before its own message came in is written down once, and still plays out", () => {
  const client = seated();
  client.takeEvents(step(1, 4));
  // What the history adds is the same lines, tagged with the same game and step.
  client.pushLog(client.eventEntries(step(1, 5)));
  const { plays } = client.state;
  client.takeEvents(step(1, 5));
  assert.deepEqual(client.state.log.map((e) => [e.game, e.step]), [[1, 4], [1, 5]]);
  assert.equal(client.state.plays, plays);
  assert.equal(client.state.eventBatches.length, 2);
  client.takeEvents(step(1, 6));
  client.takeEvents(step(2, 5));
  assert.deepEqual(client.state.log.map((e) => [e.game, e.step]), [[1, 4], [1, 5], [1, 6], [2, 5]]);
});

test("taking back a rewind says which turn it restored; going back before a play keeps the server's words", () => {
  const client = seated();
  const back = (at, targetStep, turnNumber) => ({ ...step(1, at), payload: [{ kind: "MATCH_REWOUND", description: `回到第 ${targetStep} 步之前`, payload: { targetStep, turnNumber } }] });
  for (const m of [step(1, 1), step(1, 2), back(3, 2, 1), back(4, 3, 5)]) client.takeEvents(m);
  assert.deepEqual(client.state.log.slice(2).map((e) => e.text), ["回到第 2 步之前", "已恢复到第 5 回合"]);
});

test("the next game of a series starts a record of its own, on its newest line", () => {
  const client = seated();
  for (const m of [step(1, 1), step(1, 2), step(2, 3)]) client.takeEvents(m);
  const shown = (series) => {
    let drawn;
    const Page = () => {
      drawn = Records({ state: client.state, snapshot: { players: { 甲: {}, 乙: {} }, series }, objects: {} });
      return null;
    };
    flushSync(() => createRoot({ nodeType: 1, tagName: "DIV", ownerDocument: deaf, ...deaf }).render(createElement(Page)));
    const log = drawn.props.children.find((c) => c?.props?.entries);
    return { key: log.key, steps: log.props.entries.map((e) => e.step) };
  };
  const [first, second] = [shown({ gameNumber: 1 }), shown({ gameNumber: 2 })];
  assert.deepEqual([first.steps, second.steps], [[1, 2], [3]]);
  assert.notEqual(first.key, second.key, "what was opened and how far it was scrolled belong to the last game");
  assert.deepEqual(shown(null).steps, [1, 2], "a match of one game");
});

test("while it follows the match only the newest rows are drawn", async () => {
  assert.equal(from, 1400 - DRAWN);
  await change({ count: 1450 });
  assert.equal(from, 1450 - DRAWN);
  await change({ count: 30 });
  assert.equal(from, 0);
});

test("going up draws earlier rows, all the way to the first, and the row being read stays put", async () => {
  await change({ away: true });
  for (let steps = 0; from > 0; steps++) {
    assert.ok(steps < 20);
    const row = from + 5;
    const before = from;
    await scrollTo(row);
    assert.equal(from, Math.max(0, before - DRAWN));
    assert.equal(reading(), row);
  }
  await scrollTo(0);
  assert.equal(reading(), 0);
});

test("one jump to the very top, before it is known that the reader left the newest row, draws earlier rows too", async () => {
  const top = from;
  await scrollTo(top);
  assert.equal(from, top);
  await change({ away: true });
  assert.equal(from, top - DRAWN);
  assert.equal(reading(), top);
});

test("new rows leave what is being read alone, and going back to the newest draws only those again", async () => {
  await change({ away: true });
  await scrollTo(from + 5);
  const held = from;
  const row = reading();
  await change({ count: 1500 });
  assert.deepEqual([from, reading()], [held, row]);
  await change({ away: false });
  assert.equal(from, 1500 - DRAWN);
});

test("what is drawn is counted in rows, not in the steps they come from, and opening one moves no other", () => {
  const line = (text, folded = false) => ({ entry: { id: text, text }, count: 1, folded });
  const groups = [
    { key: 1, depth: 0, lines: [line("a"), line("a1", true), line("a2", true), line("a3")] },
    { key: 2, depth: 0, lines: [line("b"), line("b1", true)] },
    { key: 3, depth: 0, lines: [line("c")] },
  ];
  const seen = (opened) => {
    const { rows, count } = logRows(groups, new Set(opened));
    return [count, rows.map((r) => `${r.entry.text}${r.at}`).join(" "), rows.filter((r) => r.first && r.folds).map((r) => r.entry.text).join("")];
  };
  assert.deepEqual(seen([]), [4, "a0 a31 b2 c3", "ab"]);
  assert.deepEqual(seen([1, 2]), [4, "a0 a10 a20 a31 b2 b12 c3", "ab"]);
});
