// Run from clients/web with node --test scripts/policy.test.mjs. Vite resolves the app's TypeScript imports.
import { strict as assert } from "node:assert";
import { test } from "node:test";
import { runnerImport } from "vite";

const load = async (file) => (await runnerImport(file, { configFile: false })).module;
const { decide } = await load("./src/ai/policy.ts");

/* 甲 is the practice opponent, with three units and a 武装 (W1); 乙 has a unit (V) and a 武装 (W2). */
const seat = (controllerId, ...ids) => ({ objects: Object.fromEntries(ids.map((objectId) => [objectId, { objectId, controllerId }])), runePool: { mana: 0, power: 0 } });
const snapshot = { players: { 甲: seat("甲", "U1", "U2", "U3", "W1"), 乙: seat("乙", "V", "W2") }, timing: { turnPlayerId: "甲" } };
const list = (...ids) => ids.map((id) => ({ id, label: id }));

test("a rule choice is answered with one option, and only an ordinary payment recycles a rune for what the pool lacks", () => {
  const answers = (ids, paymentWindow, resources) => {
    const steps = [{ role: "target", choices: list(...ids) }, ...(resources ? [{ role: "resource", choices: list(...resources) }] : [])];
    const pay = { action: "PAY_COST", enabled: true, metadata: { cost: { mana: 0, power: 1 }, paymentWindow }, selectionSteps: steps };
    return decide({ promptId: "p", actionable: true, candidates: [pay] }, snapshot, "甲", "easy").map((o) => o.cmd.paymentChoiceIds);
  };
  // 腕豪 with an empty pool: the option itself recycles the rune.
  assert.deepEqual(answers(["SETT:U1:L:RUNE:R1", "SETT:U1:L:RUNE:R2", "DECLINE"], "RULE_REPLACEMENT"), [["SETT:U1:L:RUNE:R1"], ["DECLINE"]]);
  // 鲜血祭坛 with an empty pool: recycling only fills the pool and is asked again, so it is no answer.
  assert.deepEqual(answers(["RECYCLE_RUNE:R1", "DECLINE"], "RULE_REPLACEMENT"), [["DECLINE"]]);
  assert.deepEqual(answers(["PAY", "DECLINE"], "TRIGGER_COST", ["RECYCLE_RUNE:R1", "RECYCLE_RUNE:R2"]), [["PAY", "RECYCLE_RUNE:R1"], ["DECLINE"]]);
  assert.deepEqual(answers(["PAY", "DECLINE"], "TRIGGER_COST", []), [["DECLINE"]]);
});
