// Run from clients/web with node --test scripts/assembly.test.mjs. Vite resolves the app's TypeScript imports.
import { strict as assert } from "node:assert";
import { test } from "node:test";
import { runnerImport } from "vite";

const load = async (file) => (await runnerImport(file, { configFile: false })).module;
const { buildCommand, initialSelection, objectActions } = await load("./src/game/actions.ts");
const { applyChoice, neededPower, needsConfirm, offeredCosts, payingRecycles, paymentLine, pickDetail, priced, rewind, targetOptions, toggleCost } = await load("./src/ui/table/pick.ts");

const recycle = (rune) => `RECYCLE_RUNE:${rune}`;
const tap = (rune) => `TAP_RUNE:${rune}`;
const destroy = (id) => ({ id: `DESTROY_FRIENDLY_UNIT:${id}`, label: `摧毁友方单位：${id}` });
const grave = (id) => ({ id: `RECYCLE_GRAVEYARD_CARD:${id}`, label: `回收废牌堆：${id}` });
const bindings = [["sourceObjectId", "selectedSource"], ["targetObjectId", "selectedTarget"], ["optionalCosts", "selectedOptionalCosts"]].map(([field, source]) => ({ field, source }));

/**
 * An assembly as the server offers it: `cost` is its own, `extra` what it takes `count` of besides. `runes` are those on
 * the table by color, `ready` the ones not exhausted, `pool` and `rainbow` the power already gained.
 */
function assembly({ cost, units = ["U1", "U2"], extra = [], count = 0, runes = {}, ready = [], pool = {}, rainbow = 0, objects, ...requirement }) {
  const req = {
    sourceObjectId: "E", composable: true, targetChoices: units.map((id) => ({ id, label: id })),
    optionalCostChoices: [{ id: cost, label: "装配" }], requiredOptionalCosts: [cost], additionalCostChoices: extra, requiredAdditionalCostChoiceCount: count,
    paymentResourceChoices: [...Object.keys(runes).map((id) => ({ id: recycle(id), label: "回收符文支付" })), ...ready.map((id) => ({ id: tap(id), label: "横置符文支付" }))],
    paymentResourcePowerByChoice: Object.fromEntries(Object.entries(runes).map(([id, trait]) => [recycle(id), { trait, power: 1 }])),
    availablePowerByTrait: pool, availableRainbowPower: rainbow, availablePower: rainbow + Object.values(pool).reduce((a, n) => a + n, 0),
    manaCost: 0, availableMana: 0, powerCost: 1, powerCostByTrait: {}, experienceCost: 0,
    ...requirement,
  };
  const prompt = { promptId: "p", candidates: [{ action: "ASSEMBLE_EQUIPMENT", label: "装配", enabled: true, metadata: { sourceRequirements: [req] }, commandTemplate: { cmdType: "ASSEMBLE_EQUIPMENT", bindings } }] };
  const action = objectActions(prompt, objects).get("E")[0];
  return { action, sel: initialSelection(action), step: 0, group: [] };
}
const now = (pick) => pick.action.steps[pick.step];
const offered = (pick) => (targetOptions(pick, now(pick))?.choices ?? now(pick).choices).map((c) => c.id);
/** Answers steps one after another, then works out the price as the table does. */
const answer = (pick, ...ids) => priced(ids.reduce((p, id) => applyChoice(p, now(p), id), pick));
const command = (pick) => buildCommand(pick.action, pick.sel);
const costs = (pick) => command(pick).optionalCosts;

test("a unit destroyed for an assembly comes on top of its own cost, and may be the one that gets it", () => {
  // 破败王者之刃: 1 yellow and a friendly unit. The server lists which may go for each that gets it.
  const sword = (byTarget) => {
    const units = Object.keys(byTarget);
    const additionalCostChoiceIdsByTargetObjectId = Object.fromEntries(units.map((id) => [id, byTarget[id].map((x) => destroy(x).id)]));
    return assembly({ cost: "ASSEMBLE_YELLOW", powerCostByTrait: { yellow: 1 }, runes: { Y1: "yellow" }, extra: units.map(destroy), count: 1, units, additionalCostChoiceIdsByTargetObjectId });
  };
  const pick = sword({ U1: ["U2", "U3"], U2: ["U1", "U2", "U3"], U3: ["U1", "U2"] });
  assert.deepEqual([pick.action.steps.map((s) => s.label), offered(pick), offeredCosts(pick)], [["选择装配单位", "摧毁友方单位"], ["U1", "U2", "U3"], []]);
  const aimed = answer(pick, "U1");
  assert.deepEqual(offered(aimed), [destroy("U2").id, destroy("U3").id]);
  assert.deepEqual(command(answer(aimed, destroy("U3").id)), { cmdType: "ASSEMBLE_EQUIPMENT", sourceObjectId: "E", targetObjectId: "U1", optionalCosts: ["ASSEMBLE_YELLOW", destroy("U3").id, recycle("Y1")] });
  // Another unit to get it leaves those that go with that one.
  assert.deepEqual(offered(answer(rewind(aimed, 0), "U2")), [destroy("U1").id, destroy("U2").id, destroy("U3").id]);
  // The only unit there is pays with itself, which is named.
  const alone = sword({ U1: ["U1"] });
  assert.deepEqual([alone.action.steps.length, offered(alone)], [1, ["U1"]]);
  const itself = answer(alone, "U1");
  assert.deepEqual([costs(itself), pickDetail(itself)], [["ASSEMBLE_YELLOW", destroy("U1").id, recycle("Y1")], "1 黄色符能 · 需摧毁友方单位：U1"]);
});

test("cards recycled from the graveyard for an assembly come on top of its own cost", () => {
  // 临终仪式: 1 purple and two cards.
  const rites = (...cards) => assembly({ cost: "ASSEMBLE_PURPLE", powerCostByTrait: { purple: 1 }, runes: { P1: "purple" }, extra: cards.map(grave), count: 2 });
  const picked = answer(rites("A", "B", "C"), "U1", grave("A").id, grave("C").id);
  assert.deepEqual([costs(picked), offeredCosts(picked)], [["ASSEMBLE_PURPLE", grave("A").id, grave("C").id, recycle("P1")], []]);
  // The two there are go by themselves, and are named.
  const only = answer(rites("A", "B"), "U1");
  assert.deepEqual([costs(only), pickDetail(only)], [["ASSEMBLE_PURPLE", grave("A").id, grave("B").id, recycle("P1")], "1 紫色符能 · 需回收废牌堆：A、回收废牌堆：B"]);
});

test("power of another color in the pool leaves the color of an assembly to be recycled, from the rune the player picks", () => {
  // 锯齿短匕: 1 red.
  const dagger = (more) => answer(assembly({ cost: "ASSEMBLE_RED", powerCostByTrait: { red: 1 }, runes: { B1: "blue", R1: "red", R2: "red" }, ...more }), "U1");
  const pick = dagger({ pool: { blue: 1 } });
  assert.deepEqual([neededPower(pick), paymentLine(pick), pickDetail(pick)], [1, { text: "需回收符文支付 1 红色符能 · 已选 1", short: false }, "1 红色符能"]);
  assert.deepEqual(payingRecycles(pick).map((c) => c.id), [recycle("R1"), recycle("R2")]);
  const without = toggleCost(pick, recycle("R1"));
  assert.deepEqual(paymentLine(without), { text: "还差 1 点红色符能，勾选要回收的符文", short: true });
  assert.deepEqual(costs(toggleCost(without, recycle("R2"))), ["ASSEMBLE_RED", recycle("R2")]);
  // Red in the pool pays it, and so does power of any color: nothing is left to ask.
  for (const paid of [dagger({ pool: { red: 1 } }), dagger({ rainbow: 1 })]) assert.deepEqual([neededPower(paid), costs(paid)], [0, ["ASSEMBLE_RED"]]);
});

test("the mana of an assembly that goes by the unit is counted once the unit is chosen", () => {
  // 海克斯科技护手: 3 mana less the unit's might, and 1 power of any color. Listed at what the strongest makes it cost.
  const units = { U1: 2, U2: 0 };
  const gauntlet = assembly({ cost: "ASSEMBLE_3_ANY_POWER", runes: { R1: "red" }, ready: ["A", "B", "C"], manaCost: 0, manaCostByTargetObjectId: units });
  assert.deepEqual([pickDetail(gauntlet), gauntlet.sel.optionalCosts], [undefined, []]);
  const weak = answer(gauntlet, "U1");
  assert.deepEqual([pickDetail(weak), costs(weak)], ["2 法力 + 1 符能", ["ASSEMBLE_3_ANY_POWER", tap("A"), tap("B"), recycle("R1")]]);
  const strong = answer(rewind(weak, 0), "U2");
  assert.deepEqual([pickDetail(strong), costs(strong)], ["1 符能", ["ASSEMBLE_3_ANY_POWER", recycle("R1")]]);
  // Mana in the pool goes first.
  assert.deepEqual(costs(answer(assembly({ cost: "ASSEMBLE_3_ANY_POWER", rainbow: 1, ready: ["A", "B"], availableMana: 1, manaCostByTargetObjectId: units }), "U1")), ["ASSEMBLE_3_ANY_POWER", tap("A")]);
  // 枯萎战斧 costs the same on every unit, so the runes it exhausts are named from the start.
  const axe = assembly({ cost: "ASSEMBLE_RED", powerCostByTrait: { red: 1 }, pool: { red: 1 }, ready: ["A"], manaCost: 1, manaCostByTargetObjectId: { U1: 1, U2: 1 } });
  assert.deepEqual([pickDetail(axe), costs(answer(axe, "U2"))], ["自动横置 1 枚符文", ["ASSEMBLE_RED", tap("A")]]);
});

test("an assembly with two ways of paying costs what the one chosen does", () => {
  // 放逐之锋: 1 power of any color, or a friendly unit exhausted, the one that gets it included.
  const exhaust = "EXHAUST_FRIENDLY_UNIT:U1";
  const edge = assembly({
    cost: "ASSEMBLE_ANY_POWER", runes: { G1: "green", P1: "purple" }, requiredOptionalCosts: [], requiredOptionalCostChoiceCount: 1,
    optionalCostChoices: [{ id: "ASSEMBLE_ANY_POWER", label: "装配任意符能" }, { id: exhaust, label: "让友方单位变为休眠状态：U1" }],
    costsByChoice: { ASSEMBLE_ANY_POWER: { mana: 0, power: 1, experience: 0 }, [exhaust]: { mana: 0, power: 0, experience: 0 } },
  });
  assert.deepEqual(offered(answer(edge, "U1")), ["ASSEMBLE_ANY_POWER", exhaust]);
  const paid = answer(edge, "U1", "ASSEMBLE_ANY_POWER");
  assert.deepEqual([neededPower(paid), costs(paid), payingRecycles(paid).length], [1, ["ASSEMBLE_ANY_POWER", recycle("G1")], 2]);
  const tired = answer(edge, "U1", exhaust);
  assert.deepEqual([neededPower(tired), costs(tired)], [0, [exhaust]]);
});

test("an assembly takes the runes of its color, then any", () => {
  const runes = { P1: "purple", B1: "blue", P2: "purple" };
  const both = (more) => costs(answer(assembly({ cost: "ASSEMBLE", powerCost: 2, powerCostByTrait: { blue: 1 }, runes, ...more }), "U1"));
  assert.deepEqual(both(), ["ASSEMBLE", recycle("B1"), recycle("P1")]);
  assert.deepEqual(both({ pool: { purple: 1 } }), ["ASSEMBLE", recycle("B1")]);
  assert.deepEqual(both({ pool: { purple: 1 }, rainbow: 1 }), ["ASSEMBLE"]);
});

test("runes picked for an assembly stay, and others join them only for what they leave open", () => {
  const paid = (more) => answer(assembly({ cost: "ASSEMBLE_RED", powerCostByTrait: { red: 1 }, runes: { R1: "red", R2: "red", B1: "blue" }, ...more }), "U1");
  const runes = (pick) => costs(pick).slice(1);
  const swapped = [recycle("R1"), recycle("R2")].reduce(toggleCost, paid());
  assert.deepEqual([runes(paid()), runes(swapped)], [[recycle("R1")], [recycle("R2")]]);
  // Two picked for a cost of one: both are the player's wish, as with a play.
  assert.deepEqual(runes(toggleCost(swapped, recycle("R1"))), [recycle("R2"), recycle("R1")]);
});

test("武装 that 发条魔灵 made a unit is offered itself, and waits for the player as it goes on nothing", () => {
  const sword = (...tags) => assembly({ cost: "ASSEMBLE_RED", powerCostByTrait: { red: 1 }, pool: { red: 1 }, units: ["E", "U1"], objects: { E: { objectId: "E", tags } } });
  const alive = sword("CARD_TYPE:UNIT", "CARD_TYPE:EQUIPMENT");
  assert.deepEqual(offered(alive), ["E", "U1"]);
  assert.deepEqual(["E", "U1"].map((id) => needsConfirm(answer(alive, id))), [true, true]);
  assert.deepEqual(command(answer(alive, "E")), { cmdType: "ASSEMBLE_EQUIPMENT", sourceObjectId: "E", targetObjectId: "E", optionalCosts: ["ASSEMBLE_RED"] });
  assert.equal(needsConfirm(answer(sword("CARD_TYPE:EQUIPMENT"), "U1")), false);
});
