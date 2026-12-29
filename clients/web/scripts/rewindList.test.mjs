// Run from clients/web with node --test scripts/rewindList.test.mjs.
// The steps a rewind can go back before are read apart from the snapshot: what may be clicked while they are not the current ones.
import { strict as assert } from "node:assert";
import { test } from "node:test";
import { createElement } from "react";
import { renderToStaticMarkup } from "react-dom/server";
import { runnerImport } from "vite";

const store = { getItem: () => null, setItem() {}, removeItem() {} };
Object.assign(globalThis, { window: globalThis, addEventListener() {}, removeEventListener() {}, document: { addEventListener() {}, documentElement: { dataset: {}, style: { setProperty() {} } }, querySelector: () => null }, localStorage: store, sessionStorage: store, location: new URL("http://127.0.0.1/") });
const { RewindPicker, RewindRequestBar } = (await runnerImport("./src/ui/Rewind.tsx", { configFile: false })).module;

const steps = (...at) => at.map((step) => ({ step, turnNumber: 2, playerId: "乙", description: `第 ${step} 步` }));
/** 甲's page, whose snapshot tells of steps 3, 5 and 8, with the list as last read. */
const state = (rewindList) => ({ session: null, snapshot: { rewindTargetCount: 3, lastRewindTargetStep: 8 }, rewindList });
const read = (...at) => state({ gameNumber: 1, targets: steps(...at) });
const buttons = (html) => Object.fromEntries([...html.matchAll(/<button([^>]*)>(.*?)<\/button>/g)].map(([, attrs, words]) => [words.replace(/<[^>]+>/g, ""), !/disabled/.test(attrs)]));
const prompt = { rewindCandidates: ["ACCEPT_REWIND", "REJECT_REWIND", "CANCEL_REWIND"].map((action) => ({ action })) };
const bar = (page, requesterPlayerId = "乙") => renderToStaticMarkup(createElement(RewindRequestBar, { req: { requestStep: 9, requesterPlayerId, targetStep: 5 }, state: page, prompt, meId: "甲" }));
const picker = (page) => renderToStaticMarkup(createElement(RewindPicker, { state: page, meId: "甲", onClose() {} }));

test("a rewind is agreed to only once its step can be read; refusing and reading again wait for nothing", () => {
  assert.match(bar(read(3, 5, 8)), /回到 第 2 回合 · 对手第 5 步 之前/);
  assert.deepEqual(buttons(bar(read(3, 5, 8))), { 同意: true, 拒绝: true });
  assert.deepEqual(buttons(bar(state(null))), { 同意: false, 拒绝: true });
  assert.deepEqual(buttons(bar(state("failed"))), { 再读一次: true, 同意: false, 拒绝: true });
  assert.deepEqual(buttons(bar(state("failed"), "甲")), { 再读一次: true, 撤回: true });
});

test("a list that has grown or gone back since it was read offers nothing until the new one is here", () => {
  assert.equal(Object.keys(buttons(picker(read(3, 5, 8)))).length, 4);
  for (const old of [read(3, 5), read(3, 5, 7), read(3, 5, 8, 10)]) {
    assert.deepEqual(buttons(picker(old)), { 关闭: true });
    assert.deepEqual(buttons(bar(old)), { 同意: false, 拒绝: true });
  }
});
