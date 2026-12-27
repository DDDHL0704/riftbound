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
  document: { ...deaf, body: {}, querySelector: () => null },
  localStorage: store,
  sessionStorage: store,
  location: { search: "" },
  HTMLIFrameElement: class {},
});
const { DRAWN, useDrawnRows } = (await runnerImport("./src/ui/table/drawnRows.ts", { configFile: false })).module;
const { GameClient } = (await runnerImport("./src/net/client.ts", { configFile: false })).module;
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
  for (let i = 0; i < 1400; i++) client.pushLog([{ tick: i, kind: "PRIORITY_PASSED", text: `${i}`, tone: "event" }]);
  const { log } = client.getState();
  assert.deepEqual([log.length, log[0].text, log.at(-1).text], [1400, "0", "1399"]);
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
