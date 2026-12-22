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

/** How the computer plays a card with this requirement: its targets, then the place chosen. */
function plays(requirement, level = "normal") {
  const bindings = [["sourceObjectId", "selectedSource"], ["targetObjectIds", "selectedTargets"], ["destination", "selectedDestination"]].map(([field, source]) => ({ field, source }));
  const card = { action: "PLAY_CARD", enabled: true, label: "打出", commandTemplate: { cmdType: "PLAY_CARD", bindings }, metadata: { sourceRequirements: [{ sourceObjectId: "SPELL", ...requirement }] } };
  const options = decide({ promptId: "p", actionable: true, view: { type: "MAIN_ACTION" }, candidates: [card] }, snapshot, "甲", level);
  return options.map(({ cmd }) => [...cmd.targetObjectIds, ...(cmd.destination ? [cmd.destination] : [])]);
}

test("targets that belong together are taken together, as the server lists them", () => {
  // 取放自如: a unit, then a 武装 of that unit's controller.
  const takeUp = {
    minTargetCount: 2,
    maxTargetCount: 2,
    targetChoicesByIndex: { 0: list("U1", "V"), 1: list("W2", "W1") },
    legalTargetSelections: [["U1", "W1"], ["V", "W2"]],
  };
  assert.deepEqual(plays(takeUp), [["U1", "W1"]]);
  // The easy level picks at random: over these many plays it takes either pair, and never another.
  const seen = new Set(Array.from({ length: 60 }, () => plays(takeUp, "easy").join()));
  assert.deepEqual([...seen].sort(), ["U1,W1", "V,W2"]);
});

test("an optional target is left out only where the play may stop there", () => {
  const upToTwo = { minTargetCount: 1, maxTargetCount: 2, targetChoicesByIndex: { 0: list("U1"), 1: list("W1") } };
  assert.deepEqual(plays({ ...upToTwo, legalTargetSelections: [["U1"], ["U1", "W1"]] }), [["U1"]]);
  assert.deepEqual(plays({ ...upToTwo, legalTargetSelections: [["U1", "W1"]] }), [["U1", "W1"]]);
  // No list: the targets constrain nothing between them.
  assert.deepEqual(plays({ ...upToTwo, legalTargetSelections: [] }), [["U1"]]);
});

test("the place chosen is one every target can move to", () => {
  const [base, near, far] = ["BASE:甲", "BATTLEFIELD:F1", "BATTLEFIELD:F2"];
  const move = {
    destinationChoices: list(base, near, far),
    destinationChoicesByTargetObjectId: { U1: list(near, far), U2: list(near), U3: list(base, far) },
  };
  assert.deepEqual(plays({ ...move, minTargetCount: 1, maxTargetCount: 1, targetChoicesByIndex: { 0: list("U2") } }), [["U2", near]]);
  assert.deepEqual(plays({ ...move, minTargetCount: 2, maxTargetCount: 2, targetChoicesByIndex: { 0: list("U1"), 1: list("U3") } }), [["U1", "U3", far]]);
  // U3 cannot go where U2 goes, so U1 goes with it.
  assert.deepEqual(plays({ ...move, minTargetCount: 2, maxTargetCount: 2, targetChoicesByIndex: { 0: list("U2"), 1: list("U3", "U1") } }), [["U2", "U1", near]]);
});

test("asked for a unit, the computer loses its weakest and sends the other player's strongest back to hand", () => {
  const units = (power) => {
    const at = (controllerId) => ({ ...seat(controllerId), objects: Object.fromEntries(Object.entries(power).filter(([id]) => (id === "V" || id === "W") === (controllerId === "乙")).map(([objectId, effectivePower]) => [objectId, { objectId, controllerId, effectivePower }])) });
    return { 甲: at("甲"), 乙: at("乙") };
  };
  const answers = (choiceKind, power, ...more) => {
    const pay = { action: "PAY_COST", enabled: true, metadata: { paymentWindow: "RULE_REPLACEMENT" }, selectionSteps: [{ role: "target", choices: [...list(...Object.keys(power)), ...more] }] };
    const asked = { ...snapshot, players: units(power), timing: { ...snapshot.timing, pendingPayment: { playerId: "甲", choiceKind } } };
    return decide({ promptId: "p", actionable: true, candidates: [pay] }, asked, "甲", "normal").map((o) => o.cmd.paymentChoiceIds[0]);
  };
  const SKIP = { id: "SKIP", label: "不返手" };
  assert.deepEqual(answers("KINGS_EDICT_CHOOSE_UNIT", { U1: 4, U2: 1, U3: 2 }), ["U2"]);
  assert.deepEqual(answers("EACH_PLAYER_DESTROY_OWN_UNIT", { U1: 4, U2: 1, U3: 2 }), ["U2"]);
  assert.deepEqual(answers("HURRICANE_SWEEP_RETURN_UNIT", { U1: 9, V: 2, W: 5 }, SKIP), ["W", "SKIP"]);
  // Only its own units are out: none goes back.
  assert.deepEqual(answers("HURRICANE_SWEEP_RETURN_UNIT", { U1: 9, U2: 1 }, SKIP), ["SKIP"]);
});

test("targets that no longer go together are cut down to some that do, and confirmed", () => {
  // As the server asks: those left can go, and once they fit each other the ones that fit in come back before it can be confirmed.
  const settle = (at) => {
    const fits = (ids) => new Set(ids.map((id) => at[id])).size < 2;
    let left = Object.keys(at);
    for (let round = 0; round < 12; round++) {
      const back = fits(left) ? Object.keys(at).filter((id) => !left.includes(id) && fits([...left, id])) : [];
      const ids = [...left.map((id) => `REMOVE:${id}`), ...back.map((id) => `RESTORE:${id}`), ...(fits(left) && !back.length ? ["CONFIRM"] : [])];
      const pay = { action: "PAY_COST", enabled: true, metadata: { paymentWindow: "RULE_REPLACEMENT" }, selectionSteps: [{ role: "target", choices: list(...ids) }] };
      const asked = { ...snapshot, timing: { ...snapshot.timing, pendingPayment: { playerId: "甲", choiceKind: "TARGET_GROUP" } } };
      const [verb, id] = decide({ promptId: "p", actionable: true, candidates: [pay] }, asked, "甲", "easy")[0].cmd.paymentChoiceIds[0].split(":");
      if (verb === "CONFIRM") return left;
      left = verb === "REMOVE" ? left.filter((x) => x !== id) : [...left, id];
    }
    return "never confirmed";
  };
  assert.deepEqual(settle({ A: "base", B: "field", C: "field" }), ["B", "C"]);
  assert.deepEqual(settle({ A: "base", B: "base", C: "field" }), ["C"]);
  // The last of them left fits with one taken out before.
  assert.deepEqual(settle({ A: "field", B: "base", C: "field" }), ["C", "A"]);
});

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

test("an ability is used with the runes of its color and for the target it takes, or left alone", () => {
  const runes = { P1: "purple", R1: "red", R2: "red" };
  const uses = (colors, requirement = {}) => {
    const ids = Object.keys(runes).filter((id) => colors.includes(runes[id])).map((id) => `RECYCLE_RUNE:${id}`);
    const bindings = [["targetObjectIds", "selectedTargets"], ["optionalCosts", "selectedOptionalCosts"]].map(([field, source]) => ({ field, source }));
    const req = {
      sourceObjectId: "U1", manaCost: 0, availableMana: 0, powerCost: 0, powerCostByTrait: { red: 1 }, availablePower: 0, availablePowerByTrait: {},
      paymentResourceChoices: list(...ids), paymentResourcePowerByChoice: Object.fromEntries(ids.map((id) => [id, { trait: runes[id.slice(13)], power: 1 }])), ...requirement,
    };
    const ability = { action: "ACTIVATE_ABILITY", enabled: true, label: "技能", commandTemplate: { cmdType: "ACTIVATE_ABILITY", bindings }, metadata: { sourceRequirements: [req] } };
    return decide({ promptId: "p", actionable: true, view: { type: "MAIN_ACTION" }, candidates: [ability] }, snapshot, "甲", "normal").map((o) => o.cmd.optionalCosts);
  };
  assert.deepEqual(uses(["purple", "red"]), [["RECYCLE_RUNE:R1"]]);
  assert.deepEqual(uses(["purple"]), []);
  const warded = { minTargetCount: 1, maxTargetCount: 1, targetChoicesByIndex: { 0: list("V") }, spellshieldTaxPowerByTargetObjectId: { V: 1 } };
  assert.deepEqual(uses(["purple", "red"], warded), [["RECYCLE_RUNE:R1", "RECYCLE_RUNE:P1"]]);
  assert.deepEqual(uses(["red"], { ...warded, spellshieldTaxPowerByTargetObjectId: { V: 2 } }), []);
});
