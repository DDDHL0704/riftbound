// Run from clients/web with node --test scripts/assembly.test.mjs. Vite resolves the app's TypeScript imports.
import { strict as assert } from "node:assert";
import { test } from "node:test";
import { runnerImport } from "vite";

const load = async (file) => (await runnerImport(file, { configFile: false })).module;
const { buildCommand, initialSelection, objectActions, tapBeforeRecycle } = await load("./src/game/actions.ts");
const { applyChoice, chooseLegend, isRadioChoice, legendReady, legendsOffered, neededPower, needsConfirm, offeredCosts, payingRecycles, paymentLine, pickDetail, priced, rewind, targetOptions, toggleCost, toggleLegendRune } = await load("./src/ui/table/pick.ts");

const recycle = (rune) => `RECYCLE_RUNE:${rune}`;
const tap = (rune) => `TAP_RUNE:${rune}`;
const destroy = (id) => ({ id: `DESTROY_FRIENDLY_UNIT:${id}`, label: `摧毁友方单位：${id}` });
const grave = (id) => ({ id: `RECYCLE_GRAVEYARD_CARD:${id}`, label: `回收废牌堆：${id}` });
const bindings = [["sourceObjectId", "selectedSource"], ["targetObjectId", "selectedTarget"], ["optionalCosts", "selectedOptionalCosts"]].map(([field, source]) => ({ field, source }));

/**
 * An assembly as the server offers it: `cost` is its own, `extra` what it takes `count` of besides. `runes` are those on
 * the table by color, `ready` the ones not exhausted, which are no way to pay (`taps`) where the pool has the mana, `pool`
 * and `rainbow` the power already gained, `legends` what 雷克顿 takes for his 2 mana.
 */
function assembly({ cost, units = ["U1", "U2"], extra = [], count = 0, runes = {}, ready = [], taps = ready, pool = {}, rainbow = 0, legends = {}, objects, ...requirement }) {
  const req = {
    sourceObjectId: "E", composable: true, targetChoices: units.map((id) => ({ id, label: id })),
    optionalCostChoices: [{ id: cost, label: "装配" }], requiredOptionalCosts: [cost], additionalCostChoices: extra, requiredAdditionalCostChoiceCount: count,
    paymentResourceChoices: [...Object.keys(runes).map((id) => ({ id: recycle(id), label: "回收符文支付" })), ...taps.map((id) => ({ id: tap(id), label: "横置符文支付" })), ...Object.keys(legends).map((id) => ({ id, label: "横置传奇" }))],
    paymentResourcePowerByChoice: Object.fromEntries([...Object.entries(runes).map(([id, trait]) => [recycle(id), { trait, power: 1 }]), ...Object.entries(legends).map(([id, takes]) => [id, { mana: 2, ...takes }])]),
    availablePowerByTrait: pool, availableRainbowPower: rainbow, availablePower: rainbow + Object.values(pool).reduce((a, n) => a + n, 0),
    manaCost: 0, availableMana: 0, powerCost: 1, powerCostByTrait: {}, experienceCost: 0,
    ...requirement,
  };
  const prompt = { promptId: "p", candidates: [
    { action: "ASSEMBLE_EQUIPMENT", label: "装配", enabled: true, metadata: { sourceRequirements: [req] }, commandTemplate: { cmdType: "ASSEMBLE_EQUIPMENT", bindings } },
    { action: "TAP_RUNE", label: "横置符文", enabled: ready.length > 0, sources: ready.map((id) => ({ id, label: id })) },
  ] };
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

test("an assembly taken back and put on the same unit is paid with the runes picked before", () => {
  const axe = (more) => answer(assembly({ cost: "ASSEMBLE_RED", powerCostByTrait: { red: 1 }, runes: { R1: "red", R2: "red", R3: "red" }, ...more }), "U1");
  const runes = (pick) => [costs(pick).slice(1), pick.sel.legend ?? []];
  const swap = (pick, from, to) => [recycle(from), recycle(to)].reduce(toggleCost, pick);
  const swapped = swap(axe(), "R1", "R3");
  const again = answer(rewind(swapped, 0), "U1");
  assert.deepEqual(runes(again), [[recycle("R3")], []]);
  // It can be changed from there as before.
  assert.deepEqual(runes(swap(again, "R3", "R2")), [[recycle("R2")], []]);
  // Another unit starts over, and so does the first one after it.
  const other = answer(rewind(swapped, 0), "U2");
  assert.deepEqual([runes(other), runes(answer(rewind(other, 0), "U1"))], [[[recycle("R1")], []], [[recycle("R1")], []]]);
  // So does the same unit with another cost of its own.
  const one = { extra: ["A", "B"].map(grave), count: 1 };
  const buried = swap(answer(axe(one), grave("A").id), "R1", "R3");
  const back = (k, ...ids) => costs(answer(rewind(buried, k), ...ids)).slice(1);
  assert.deepEqual([back(1, grave("A").id), back(0, "U1", grave("A").id), back(1, grave("B").id)], [[grave("A").id, recycle("R3")], [grave("A").id, recycle("R3")], [grave("B").id, recycle("R1")]]);
  // The legend chosen to pay comes along.
  const legend = { [RENEKTON]: { requiredRecycleRunePowerByTrait: { red: 2 } } };
  const paid = chooseLegend(swap(axe({ manaCost: 1, ready: ["R1"], legends: legend, ...mana(0, 0) }), "R2", "R3"), RENEKTON);
  assert.deepEqual(runes(answer(rewind(paid, 0), "U1")), runes(paid));
  assert.deepEqual(runes(paid)[1].at(-1), RENEKTON);
});

test("武装 that 发条魔灵 made a unit is offered itself, and waits for the player as it goes on nothing", () => {
  const sword = (...tags) => assembly({ cost: "ASSEMBLE_RED", powerCostByTrait: { red: 1 }, pool: { red: 1 }, units: ["E", "U1"], objects: { E: { objectId: "E", tags } } });
  const alive = sword("CARD_TYPE:UNIT", "CARD_TYPE:EQUIPMENT");
  assert.deepEqual(offered(alive), ["E", "U1"]);
  assert.deepEqual(["E", "U1"].map((id) => needsConfirm(answer(alive, id))), [true, true]);
  assert.deepEqual(command(answer(alive, "E")), { cmdType: "ASSEMBLE_EQUIPMENT", sourceObjectId: "E", targetObjectId: "E", optionalCosts: ["ASSEMBLE_RED"] });
  assert.equal(needsConfirm(answer(sword("CARD_TYPE:EQUIPMENT"), "U1")), false);
});

const RENEKTON = "LEGEND_RESOURCE:L:POWER_SPEND:red:2";
const TWO_RED = { [RENEKTON]: { powerSpend: "POWER_SPEND:red:2", requiredRecycleRunePowerByTrait: {} } };
const mana = (any, unit) => ({ availableManaBySource: { UNRESTRICTED: any, UNIT_PLAY_OR_UNIT_ABILITY_ONLY: unit }, availableMana: any + unit });
const [ANY, UNIT] = ["UNRESTRICTED", "UNIT_PLAY_OR_UNIT_ABILITY_ONLY"].map((kind) => `MANA_SOURCE:${kind}:`);
/** The ways to pay the mana on offer, and the one chosen. */
const ways = (pick) => offeredCosts(pick).map((c) => c.label);
const way = (pick) => offeredCosts(pick).find((c) => pick.sel.optionalCosts.includes(c.id))?.label;

test("a legend paying an assembly's mana takes its power first, and the rest is made up from runes", () => {
  // 枯萎战斧, a unit by now: 1 mana and 1 red, with 2 red gained and a red rune ready.
  const axe = answer(assembly({ cost: "ASSEMBLE_RED", manaCost: 1, powerCostByTrait: { red: 1 }, pool: { red: 2 }, runes: { R1: "red" }, ready: ["R1"], legends: TWO_RED, ...mana(0, 0) }), "U1");
  assert.deepEqual([costs(axe), ways(axe)], [["ASSEMBLE_RED", tap("R1")], []]);
  const paid = chooseLegend(axe, RENEKTON);
  assert.deepEqual([costs(paid), paymentLine(paid)], [["ASSEMBLE_RED", UNIT + 1, RENEKTON, recycle("R1")], { text: "需回收符文支付 1 红色符能 · 已选 1", short: false }]);
  // The rune is tapped before it goes, as with every payment.
  assert.deepEqual(buildCommand(paid.action, tapBeforeRecycle(paid.action, paid.sel)).optionalCosts, ["ASSEMBLE_RED", UNIT + 1, tap("R1"), RENEKTON, recycle("R1")]);
  assert.deepEqual(costs(chooseLegend(paid, null)), costs(axe));
  // Without that rune the red is missing, and the assembly held back.
  assert.equal(paymentLine(toggleCost(paid, recycle("R1"))).short, true);
});

test("a rune the player took for an assembly stays when a legend pays, and when he is left out again", () => {
  const RED = { [RENEKTON]: { requiredRecycleRunePowerByTrait: { red: 2 } } };
  const axe = (...runes) => answer(assembly({ cost: "ASSEMBLE_RED", manaCost: 1, powerCostByTrait: { red: 1 }, runes: Object.fromEntries(runes.map((id) => [id, "red"])), ready: [runes.at(-1)], legends: RED, ...mana(0, 0) }), "U1");
  const paidBy = (pick) => [pick.sel.optionalCosts.filter((c) => c.startsWith("RECYCLE")), pick.sel.legend ?? []];
  const swap = (pick, from, to) => [recycle(from), recycle(to)].reduce(toggleCost, pick);
  const first = axe("R1", "R2", "R3", "R4");
  assert.deepEqual(paidBy(first), [[recycle("R1")], []]);
  const swapped = swap(first, "R1", "R4");
  const legend = chooseLegend(swapped, RENEKTON);
  assert.deepEqual(paidBy(legend), [[recycle("R4")], [recycle("R1"), recycle("R2"), RENEKTON]]);
  assert.deepEqual([paidBy(chooseLegend(legend, null)), paymentLine(legend).short], [[[recycle("R4")], []], false]);
  // One taken by itself still gives way to the legend's.
  assert.deepEqual(paidBy(chooseLegend(first, RENEKTON)), [[recycle("R3")], [recycle("R1"), recycle("R2"), RENEKTON]]);
  // So does the player's where the legend cannot do without it.
  const short = chooseLegend(swap(axe("R1", "R2"), "R1", "R2"), RENEKTON);
  assert.deepEqual([paidBy(short), paymentLine(short).short], [[[], [recycle("R1"), recycle("R2"), RENEKTON]], true]);
});

test("runes still ready are known where the pool has the mana, though none is a way to pay", () => {
  const axe = (...ready) => answer(assembly({ cost: "ASSEMBLE_RED", manaCost: 1, powerCostByTrait: { red: 1 }, runes: { R1: "red", R2: "red" }, ready, taps: [], ...mana(1, 1) }), "U1");
  const sent = (pick) => tapBeforeRecycle(pick.action, pick.sel).optionalCosts;
  // The exhausted one goes, and the ready one stays for its mana.
  assert.deepEqual([ways(axe("R1")), sent(axe("R1"))], [["花 1 点单位专用法力", "花 1 点普通法力"], [UNIT + 1, recycle("R2")]]);
  // With ready ones only, the one that goes is tapped first, and the ways say so.
  assert.deepEqual([ways(axe("R1", "R2")), sent(axe("R1", "R2"))], [["花 1 点单位专用法力，横置 1 枚符文", "花 1 点普通法力，横置 1 枚符文"], [UNIT + 1, recycle("R1"), tap("R1")]]);
});

test("the player says which mana pays for an assembly, where that leaves something else", () => {
  const axe = (more) => answer(assembly({ cost: "ASSEMBLE_1_MANA", manaCost: 1, powerCost: 0, ...more }), "U1");
  const both = axe(mana(1, 2));
  assert.deepEqual([ways(both), way(both), costs(both)], [["花 1 点单位专用法力", "花 1 点普通法力"], "花 1 点单位专用法力", ["ASSEMBLE_1_MANA", UNIT + 1]]);
  assert.ok(needsConfirm(both) && offeredCosts(both).every((c) => isRadioChoice(both.action, c.id)));
  const other = toggleCost(both, ANY + 1);
  assert.deepEqual([way(other), costs(other)], ["花 1 点普通法力", ["ASSEMBLE_1_MANA", ANY + 1]]);
  assert.deepEqual(costs(toggleCost(other, UNIT + 1)), costs(both));
  // A rune can be tapped to keep what is for units only.
  const kept = toggleCost(axe({ ...mana(0, 2), ready: ["A", "B"] }), ANY + 1);
  assert.deepEqual([way(kept), costs(kept)], ["花 1 点普通法力，横置 1 枚符文", ["ASSEMBLE_1_MANA", ANY + 1, tap("A")]]);
  // Ready runes the legend recycles are tapped first, whichever mana pays.
  const two = chooseLegend(axe({ ...mana(0, 0), runes: { A: "red", B: "red" }, ready: ["A", "B"], legends: { [RENEKTON]: { requiredRecycleRunePowerByTrait: { red: 2 } } } }), RENEKTON);
  assert.deepEqual(ways(two), ["花 1 点单位专用法力，横置 2 枚符文", "花 1 点普通法力，横置 2 枚符文"]);
  const sent = toggleCost(two, ANY + 1);
  assert.deepEqual(tapBeforeRecycle(sent.action, sent.sel).optionalCosts.filter((c) => c.startsWith("TAP")).sort(), [tap("A"), tap("B")]);
  // Nothing is asked where one kind only can pay, or the server says there is no choice.
  for (const more of [mana(1, 0), mana(0, 2), { availableMana: 2 }]) assert.deepEqual([ways(axe(more)), costs(axe(more))], [[], ["ASSEMBLE_1_MANA"]]);
});

test("mana that goes by the unit is split anew on each, and needs the legend on some only", () => {
  // 海克斯科技护手: 3 mana less the unit's might, and 1 power of any color.
  const gauntlet = (more) => assembly({ cost: "ASSEMBLE_3_ANY_POWER", rainbow: 1, units: ["WEAK", "STRONG"], manaCost: 0, manaCostByTargetObjectId: { WEAK: 2, STRONG: 0 }, ...more });
  const pick = gauntlet({ ...mana(1, 2), ready: ["A"] });
  const weak = answer(pick, "WEAK");
  assert.deepEqual(ways(weak), ["花 2 点单位专用法力", "花 1 点单位专用法力和 1 点普通法力", "花 2 点普通法力，横置 1 枚符文"]);
  assert.deepEqual(costs(toggleCost(weak, "MANA_SOURCE:UNIT_PLAY_OR_UNIT_ABILITY_ONLY:1,UNRESTRICTED:1")).slice(1), ["MANA_SOURCE:UNIT_PLAY_OR_UNIT_ABILITY_ONLY:1,UNRESTRICTED:1"]);
  assert.deepEqual([ways(answer(pick, "STRONG")), costs(answer(pick, "STRONG"))], [[], ["ASSEMBLE_3_ANY_POWER"]]);
  // With no mana at all the one legend payment there is goes by itself where there is mana to pay, and is not offered where there is none.
  const broke = gauntlet({ pool: { red: 2 }, legends: TWO_RED });
  const [needs, free] = ["WEAK", "STRONG"].map((id) => answer(broke, id));
  assert.deepEqual([costs(needs), needsConfirm(needs), legendReady(needs)], [["ASSEMBLE_3_ANY_POWER", RENEKTON], true, true]);
  assert.deepEqual([costs(free), legendsOffered(free), needsConfirm(free)], [["ASSEMBLE_3_ANY_POWER"], [], false]);
});

test("a legend that takes any two runes waits for them, and has them recycled before it pays", () => {
  // 纳祖芒陀斧: 1 mana.
  const L = "LEGEND_RESOURCE:L:AUTO";
  const axe = answer(assembly({ cost: "ASSEMBLE_1_MANA", manaCost: 1, powerCost: 0, runes: { R1: "red", O1: "orange", R2: "red" }, legends: { [L]: { requiredRecycleRuneCount: 2 } } }), "U1");
  assert.deepEqual([costs(axe), legendReady(axe)], [["ASSEMBLE_1_MANA", L], false]);
  const paid = [recycle("R1"), recycle("O1")].reduce(toggleLegendRune, axe);
  assert.deepEqual([costs(paid), legendReady(paid)], [["ASSEMBLE_1_MANA", recycle("R1"), recycle("O1"), L], true]);
});
