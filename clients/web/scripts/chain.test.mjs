// Run from clients/web with node --test scripts/chain.test.mjs. Vite resolves the app's TypeScript imports.
import { strict as assert } from "node:assert";
import { test } from "node:test";
import { createElement } from "react";
import { renderToStaticMarkup } from "react-dom/server";
import { runnerImport } from "vite";

const load = async (file) => (await runnerImport(file, { configFile: false })).module;
Object.assign(globalThis, { addEventListener() {}, document: { documentElement: { dataset: {} }, querySelector: () => null, addEventListener() {} }, location: new URL("http://127.0.0.1/") });
const { chainRows } = await load("./src/game/chainOrder.ts");
const { ChainChip, ChainViewer } = await load("./src/ui/table/ChainViewer.tsx");
const { recordLine } = await load("./src/game/endReason.ts");

const spell = (n, controllerId, cardNo, targets = [], valid = targets.map(() => true)) => ({ stackItemId: `STACK-${n}-${cardNo}`, sourceObjectId: cardNo, controllerId, cardNo, effectKind: "X", targetObjectIds: targets, targetValidity: valid });
const RESOLVING = { stackItemId: "STACK-1-大营救", controllerId: "甲", sourceObjectId: "大营救", cardNo: "大营救" };
const table = (stack, resolvingSpell = null) => ({ stack, timing: { resolvingSpell }, players: { 甲: { id: "甲" }, 乙: { id: "乙" } } });
const view = (snapshot, objects = {}) => renderToStaticMarkup(createElement(ChainViewer, { snapshot, objects, meId: "甲", oppName: "乙", open: true, onClose() {}, onHover() {} }));
const chip = (snapshot) => renderToStaticMarkup(createElement(ChainChip, { snapshot, meId: "甲", open: false, onToggle() {} }));
const targets = (html) => [...html.matchAll(/<span class="(cardref[^"]*)"[^>]*>([^<]*)<\/span>/g)].map((m) => [m[2], m[1].includes("is-void")]);

test("a spell in the middle of resolving goes before the chain, without a place in its order", () => {
  const stack = [spell(2, "乙", "下"), spell(3, "乙", "上")];
  assert.deepEqual(chainRows(table(stack, RESOLVING)).map((r) => [r.item.cardNo, r.resolving]), [["大营救", true], ["上", false], ["下", false]]);
  const html = view(table(stack, RESOLVING));
  assert.deepEqual([...html.matchAll(/chainview__ord">([^<]*)</g)].map((m) => m[1]), ["…", "1", "2"]);
  assert.equal(html.match(/结算中/g).length, 1);
  assert.deepEqual(chainRows(table(stack)).map((r) => r.item.cardNo), ["上", "下"]);
});

test("the way into the chain is there for a resolving spell alone, and counts only what waits", () => {
  const text = (html) => html.replace(/<[^>]*>/g, "");
  assert.equal(text(chip(table([], RESOLVING))), "结算中");
  assert.equal(text(chip(table([spell(2, "乙", "上")], RESOLVING))), "1结算链");
  assert.equal(chip(table([])), "");
});

test("a spell aimed at another on the chain says which, struck through once that one is gone", () => {
  const first = spell(1, "甲", "蛮荒之力"), second = spell(2, "乙", "风之障壁", [first.stackItemId]);
  assert.deepEqual(targets(view(table([first, second]))), [["蛮荒之力", false]]);
  // Countered by something else, its card lies in the graveyard.
  const late = spell(2, "乙", "风之障壁", [first.stackItemId], [false]);
  assert.deepEqual(targets(view(table([late]), { 蛮荒之力: { objectId: "蛮荒之力", cardNo: "蛮荒之力" } })), [["蛮荒之力", true]]);
  // A face-down source stays unnamed.
  const masked = { ...first, cardNo: "HIDDEN", effectKind: "HIDDEN" };
  assert.deepEqual(targets(view(table([masked, second]))), [["未公开的效果", false]]);
});

test("the record says whose pick it was", () => {
  assert.equal(recordLine({ kind: "RULE_CHOICE_SELECTED", description: "选择了先锋中士", payload: { playerId: "乙", kind: "KEEP_TWO_UNIT", objectId: "x", cardName: "先锋中士" } }), "乙 选择了「先锋中士」");
});
