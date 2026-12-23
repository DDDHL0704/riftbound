// Run from clients/web with node --test scripts/triggerOrder.test.mjs. Vite resolves the app's TypeScript imports.
// The box that orders the skills waiting for the chain, drawn without a browser.
import { strict as assert } from "node:assert";
import { test } from "node:test";
import { createElement } from "react";
import { renderToStaticMarkup } from "react-dom/server";
import { runnerImport } from "vite";

const deaf = { addEventListener() {} };
Object.assign(globalThis, deaf, {
  window: globalThis,
  document: { ...deaf, querySelector: () => null, documentElement: { dataset: {} } },
  location: new URL("http://127.0.0.1/"),
  matchMedia: () => ({ ...deaf, matches: false }),
});
const { TriggerPanel } = (await runnerImport("./src/ui/Rail.tsx", { configFile: false })).module;

const box = (triggers, reorderableTriggerIds, objects = {}) =>
  renderToStaticMarkup(createElement(TriggerPanel, { objects, prompt: { promptId: "1", candidates: [{ action: "ORDER_TRIGGERS", enabled: true, metadata: { orderedTriggerIds: triggers.map((t) => t.triggerId), triggers, reorderableTriggerIds } }] } }));

/** One list of the box per group, one word per row: its number and skill, and the arrows that work. */
const drawn = (groups, reorderableTriggerIds) => {
  const html = box(groups.flatMap((ids, orderGroup) => ids.map((triggerId) => ({ triggerId, orderGroup, effectKind: triggerId }))), reorderableTriggerIds);
  return [...html.matchAll(/<ol class="order" start="(\d+)">(.*?)<\/ol>/g)].map(([, start, rows]) =>
    [...rows.matchAll(/<li.*?<\/li>/g)].map(([row], i) => `${+start + i}${row.match(/order__name">([^<]+)/)[1]}${[...row.matchAll(/<button( disabled="")?[^>]*>(.)/g)].map(([, off, arrow]) => (off ? "" : arrow)).join("")}`).join(" "),
  );
};

test("only skills of one group trade places, and each group is a list of its own", () => {
  // Two 戏精远见家 die in the cleanup; 约德尔探险家 saw the spell played before that.
  assert.deepEqual(drawn([["远见家", "远见家二"], ["探险家"]], ["远见家", "远见家二"]), ["1远见家↓ 2远见家二↑", "3探险家"]);
  assert.deepEqual(drawn([["甲", "乙", "丙"], ["丁", "戊"]], ["甲", "乙", "丙", "丁", "戊"]), ["1甲↓ 2乙↑↓ 3丙↑", "4丁↓ 5戊↑"], "the last of a group does not go past it");
});

test("the other player's skills stand where they are", () => {
  assert.deepEqual(drawn([["对手一", "对手二"], ["甲", "乙"]], ["甲", "乙"]), ["1对手一 2对手二", "3甲↓ 4乙↑"]);
});

test("a row says what the skill does, but not the card's name twice", () => {
  // The catalog is not loaded here: a card goes by its number.
  const html = box(["UNL-062/219", "打出卡牌：抽牌"].map((summary, i) => ({ triggerId: `${i}`, orderGroup: 0, sourceObjectId: "seer", summary })), ["0", "1"], { seer: { objectId: "seer", cardNo: "UNL-062/219" } });
  assert.deepEqual([...html.matchAll(/<small>(.*?)<\/small>/g)].map(([, words]) => words), ["打出卡牌：抽牌"]);
});
