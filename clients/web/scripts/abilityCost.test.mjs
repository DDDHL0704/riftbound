// Run from clients/web with node --test scripts/abilityCost.test.mjs. Vite resolves the app's TypeScript imports.
import { strict as assert } from "node:assert";
import { test } from "node:test";
import { runnerImport } from "vite";

const load = async (file) => (await runnerImport(file, { configFile: false })).module;
const { buildCommand, conversionTaps, initialSelection, objectActions } = await load("./src/game/actions.ts");
const { applyChoice, asPaid, chooseLegend, legendReady, neededPower, payingRecycles, paymentLine, pickDetail, priced, rewind, toggleCost } = await load("./src/ui/table/pick.ts");

const [UNIT, PLAIN, WARDED] = ["U", "V1", "V2"];
const recycle = (rune) => `RECYCLE_RUNE:${rune}`;
const tap = (rune) => `TAP_RUNE:${rune}`;

/** An ability as the server offers it; `runes` are those on the table by color, `ready` the ones not exhausted, `pool` the power already gained. */
function ability({ runes = {}, ready = [], pool = {}, rainbow = 0, command = "ACTIVATE_ABILITY", ...requirement }) {
  const ids = Object.keys(runes);
  const req = {
    sourceObjectId: UNIT, abilityLabel: "技能", composable: true, manaCost: 0, availableMana: 0, powerCost: 0, powerCostByTrait: {},
    availablePower: rainbow + Object.values(pool).reduce((a, n) => a + n, 0), availablePowerByTrait: pool,
    minTargetCount: 0, maxTargetCount: 0, targetChoicesByIndex: {}, optionalCostChoices: [], requiredOptionalCosts: [],
    ...requirement,
    paymentResourceChoices: [...ids.map((id) => ({ id: recycle(id), label: "回收符文支付" })), ...ready.map((id) => ({ id: tap(id), label: "横置符文支付" })), ...(requirement.paymentResourceChoices ?? [])],
    paymentResourcePowerByChoice: { ...Object.fromEntries([...ids.map((id) => [recycle(id), { trait: runes[id], power: 1 }]), ...ready.map((id) => [tap(id), { mana: 1 }])]), ...requirement.paymentResourcePowerByChoice },
  };
  const prompt = { promptId: "p", candidates: [{ action: command, label: "技能", enabled: true, metadata: { sourceRequirements: [req] }, commandTemplate: { cmdType: command, bindings: [{ field: "optionalCosts", source: "selectedOptionalCosts" }] } }] };
  const action = objectActions(prompt).get(UNIT)[0];
  return priced({ action, sel: initialSelection(action), step: 0, group: [] });
}
const aim = (pick, target) => priced(applyChoice(pick, pick.action.steps[0], target));
const recycled = (pick) => pick.sel.optionalCosts.filter((c) => c.startsWith("RECYCLE_RUNE:"));

test("the color an ability costs is recycled from a rune of that color, once the pool gives out", () => {
  // 伊泽瑞尔: 1 blue, back to base.
  const ezreal = (rest) => ability({ powerCostByTrait: { blue: 1 }, runes: { P1: "purple", B1: "blue" }, ...rest });
  const pick = ezreal({});
  assert.deepEqual([recycled(pick), pickDetail(pick)], [[recycle("B1")], "1 蓝色符能"]);
  assert.deepEqual(paymentLine(pick), { text: "需回收符文支付 1 蓝色符能 · 已选 1", short: false });
  assert.deepEqual(payingRecycles(pick).map((c) => c.id), [recycle("B1")]);
  // Blue in the pool pays it, and so does power of any color; purple does not.
  for (const paid of [ezreal({ pool: { blue: 1 } }), ezreal({ rainbow: 1 })]) assert.deepEqual([recycled(paid), neededPower(paid), paymentLine(paid)], [[], 0, null]);
  assert.deepEqual(recycled(ezreal({ pool: { purple: 2 } })), [recycle("B1")]);
  assert.deepEqual(paymentLine(ezreal({ runes: { P1: "purple" } })), { text: "还差 1 点蓝色符能，没有可回收的蓝色符文", short: true });
});

test("each color is a part of its own, next to what any color pays", () => {
  const runes = { P1: "purple", O1: "orange", B1: "blue", O2: "orange" };
  assert.deepEqual(recycled(ability({ powerCostByTrait: { orange: 2 }, runes })), [recycle("O1"), recycle("O2")]);
  const three = ability({ powerCostByTrait: { orange: 1, blue: 1 }, powerCost: 1, runes });
  assert.deepEqual([recycled(three).sort(), pickDetail(three)], [[recycle("B1"), recycle("O1"), recycle("P1")], "1 橙色符能 + 1 蓝色符能 + 1 符能"]);
  // The purple left over in the pool pays the part of any color.
  assert.deepEqual(recycled(ability({ powerCostByTrait: { orange: 1, blue: 1 }, powerCost: 1, pool: { purple: 1 }, runes })), [recycle("O1"), recycle("B1")]);
  const orange = ability({ powerCostByTrait: { orange: 1, blue: 1 }, runes: { O1: "orange", O2: "orange" } });
  assert.deepEqual(paymentLine(orange), { text: "还差 1 点蓝色符能，可回收的蓝色符文不够", short: true });
});

test("a target's 法盾 is paid for once the target is chosen, and no longer when it is taken back", () => {
  // 泽拉斯: 1 red, then a target; the runes already exhausted go first.
  const targets = { minTargetCount: 1, maxTargetCount: 1, targetChoicesByIndex: { 0: [PLAIN, WARDED].map((id) => ({ id, label: id })) }, spellshieldTaxPowerByTargetObjectId: { [WARDED]: 1 } };
  const runes = { P1: "purple", R1: "red", P2: "purple" };
  const xerath = ability({ powerCostByTrait: { red: 1 }, ...targets, ready: ["P1", "R1"], runes });
  assert.deepEqual([recycled(xerath), pickDetail(xerath)], [[], "1 红色符能"]);
  const plain = aim(xerath, PLAIN);
  assert.deepEqual([recycled(plain), pickDetail(plain)], [[recycle("R1")], "1 红色符能"]);
  const warded = aim(xerath, WARDED);
  assert.deepEqual([recycled(warded), pickDetail(warded), paymentLine(warded).text], [[recycle("R1"), recycle("P2")], "1 红色符能 + 1 符能", "需回收符文支付 2 符能 · 已选 2"]);
  assert.deepEqual(recycled(aim(rewind(warded, 0), PLAIN)), [recycle("R1")]);
  // An ability free but for the tax shows what the target makes it cost.
  const legend = aim(ability({ command: "LEGEND_ACT", powerCostByTrait: undefined, ...targets, runes }), WARDED);
  assert.deepEqual([recycled(legend).length, pickDetail(legend)], [1, "1 符能"]);
});

test("runes tapped for mana bring no power", () => {
  // 暗影之魔: 强化 for 2 mana and 1 red.
  const demon = ability({ manaCost: 2, powerCostByTrait: { red: 1 }, runes: { R1: "red", R2: "red", O1: "orange" }, ready: ["R1", "R2", "O1"] });
  assert.deepEqual(demon.sel.optionalCosts, [tap("R1"), tap("R2"), recycle("R1")]);
  assert.deepEqual(paymentLine(demon), { text: "需回收符文支付 1 红色符能 · 已选 1", short: false });
  assert.deepEqual(paymentLine(toggleCost(demon, recycle("R1"))), { text: "还差 1 点红色符能，勾选要回收的符文", short: true });
});

test("the player changes which rune pays, and what is missing says its color", () => {
  const pick = ability({ powerCostByTrait: { blue: 1 }, runes: { B1: "blue", B2: "blue", R1: "red" } });
  const without = toggleCost(pick, recycle("B1"));
  assert.deepEqual([recycled(without), paymentLine(without)], [[], { text: "还差 1 点蓝色符能，勾选要回收的符文", short: true }]);
  assert.deepEqual(recycled(toggleCost(without, recycle("B2"))), [recycle("B2")]);
  assert.equal(paymentLine(toggleCost(pick, recycle("B2"))).text, "需回收符文支付 1 蓝色符能 · 已选 2");
});

test("a price is written out only where the ability's own text does not say it", () => {
  const targets = { minTargetCount: 1, maxTargetCount: 1, targetChoicesByIndex: { 0: [PLAIN, WARDED].map((id) => ({ id, label: id })) }, spellshieldTaxPowerByTargetObjectId: { [WARDED]: 1 } };
  const shade = ability({ abilityLabel: "黑影：迅捷，支付 1 法力和 1 符能并横置，眩晕此处进攻的敌方单位", manaCost: 1, availableMana: 1, powerCost: 1, ...targets, runes: { P1: "purple", G1: "green" } });
  assert.deepEqual([shade, aim(shade, PLAIN), aim(shade, WARDED)].map(pickDetail), [undefined, undefined, "1 法力 + 2 符能"]);
  const empower = (label) => ability({ abilityLabel: label, manaCost: 2, availableMana: 2, powerCostByTrait: { red: 1 }, runes: { R1: "red" } });
  assert.deepEqual([pickDetail(empower("强化（2法力＋1红色符能）")), pickDetail(empower("强化"))], [undefined, "2 法力 + 1 红色符能"]);
  // In the menu as well, where the runes tapped for its mana are still worth a line.
  const { action } = ability({ abilityLabel: "强化（2法力＋1红色符能）", manaCost: 2, powerCostByTrait: { red: 1 }, ready: ["A", "B"] });
  assert.equal(action.detail, "自动横置 2 枚符文");
});

test("a card or unit an ability takes by itself is named next to its price", () => {
  const only = (id, label) => ({ additionalCostChoices: [{ id, label }], requiredAdditionalCostChoiceCount: 1 });
  // 艾克·逆时而行 with one card in hand; a card's name has the separator in it.
  const ekko = (abilityLabel) => ability({ abilityLabel, manaCost: 1, powerCostByTrait: { red: 1 }, runes: { R1: "red" }, ready: ["R1"], ...only("DISCARD_HAND_CARD:C", "弃置锐雯 · 弃暗投明") });
  assert.deepEqual([recycled(ekko("技能")), pickDetail(ekko("技能"))], [[recycle("R1")], "1 法力 + 1 红色符能 · 需弃置锐雯 · 弃暗投明"]);
  assert.equal(pickDetail(ekko("迅捷，支付 1 法力和 1 红色符能，弃置一张手牌：放逐我")), "需弃置锐雯 · 弃暗投明");
  // 锐雯 exhausts the one ready unit there is, and readies one with 法盾.
  const riven = ability({
    abilityLabel: "让一名友方单位变为休眠状态：让一名单位变为活跃状态", ...only("EXHAUST_FRIENDLY_UNIT:U", "让我变为休眠状态"), runes: { P1: "purple" },
    minTargetCount: 1, maxTargetCount: 1, targetChoicesByIndex: { 0: [PLAIN, WARDED].map((id) => ({ id, label: id })) }, spellshieldTaxPowerByTargetObjectId: { [WARDED]: 1 },
  });
  assert.deepEqual([riven, aim(riven, PLAIN), aim(riven, WARDED)].map(pickDetail), ["需让我变为休眠状态", "需让我变为休眠状态", "1 符能 · 需让我变为休眠状态"]);
});

test("a ready rune recycled for 法盾 is tapped first, and none is touched for a target without", () => {
  // 猩红玫瑰: 3 experience, then a target. The server lists the runes as soon as one of the targets has 法盾, and turns them down for the others.
  const rose = (more) => ability({
    abilityId: "CRIMSON_ROSE_EXPERIENCE3_EXHAUST_READY_UNIT", experienceCost: 3, minTargetCount: 1, maxTargetCount: 1, targetChoicesByIndex: { 0: [PLAIN, WARDED].map((id) => ({ id, label: id })) }, spellshieldTaxPowerByTargetObjectId: { [PLAIN]: 0, [WARDED]: 1 },
    runes: { R1: "red" }, ready: ["R1"], ...more,
  });
  const sent = (pick) => buildCommand(pick.action, asPaid(pick)).optionalCosts;
  assert.deepEqual([sent(aim(rose(), WARDED)), sent(aim(rose(), PLAIN))], [[tap("R1"), recycle("R1")], []]);
  // The exhausted one still goes before the ready one.
  const two = { runes: { R1: "red", R2: "red" } };
  assert.deepEqual(sent(aim(rose(two), WARDED)), [recycle("R2")]);
  // Nor when the player had picked a rune for the one before.
  const picked = [recycle("R2"), recycle("R1")].reduce(toggleCost, aim(rose(two), WARDED));
  assert.deepEqual([sent(picked), sent(aim(rewind(picked, 0), PLAIN))], [[tap("R1"), recycle("R1")], []]);
  // What the pool has pays for it.
  assert.deepEqual(sent(aim(rose({ rainbow: 1 }), WARDED)), []);
});

test("a legend paying the mana takes its power first, and its runes before the ability's", () => {
  // 雷克顿 pays 2 mana for 1 red and 1 of any color, out of a pool with 1 of any color; the ability costs 2 mana and 1 red.
  const RENEKTON = "LEGEND_RESOURCE:L:POWER_SPEND";
  const vi = ability({
    manaCost: 2, powerCostByTrait: { red: 1 }, rainbow: 1, runes: { R1: "red", R2: "red" }, ready: ["R1", "R2"],
    paymentResourceChoices: [{ id: RENEKTON, label: "横置传奇" }],
    paymentResourcePowerByChoice: { [RENEKTON]: { mana: 2, powerSpend: "POWER_SPEND:A:1,red:1", requiredRecycleRunePowerByTrait: { red: 1 } } },
  });
  assert.deepEqual([recycled(vi), vi.sel.legend], [[], undefined]);
  const paid = chooseLegend(vi, RENEKTON);
  assert.deepEqual([paid.sel.legend, recycled(paid)], [[recycle("R1"), RENEKTON], [recycle("R2")]]);
  assert.deepEqual([recycled(chooseLegend(paid, null)), chooseLegend(paid, null).sel.legend], [[], undefined]);
});

test("a legend short of runes takes those the player added, and holds the ability back while still short", () => {
  // 暗影之魔 (2 mana, 1 red) with nothing in the pool; 雷克顿 takes two red runes.
  const RENEKTON = "LEGEND_RESOURCE:L:POWER_SPEND";
  const demon = (runes) => ability({
    manaCost: 2, powerCostByTrait: { red: 1 }, runes, ready: Object.keys(runes),
    paymentResourceChoices: [{ id: RENEKTON, label: "横置传奇" }],
    paymentResourcePowerByChoice: { [RENEKTON]: { mana: 2, powerSpend: "POWER_SPEND:red:2", requiredRecycleRunePowerByTrait: { red: 2 } } },
  });
  const added = [recycle("R2"), recycle("R3")].reduce(toggleCost, demon({ R1: "red", R2: "red", R3: "red" }));
  assert.deepEqual(recycled(added), [recycle("R1"), recycle("R2"), recycle("R3")]);
  const paid = chooseLegend(added, RENEKTON);
  assert.deepEqual([paid.sel.legend, recycled(paid)], [[recycle("R1"), recycle("R2"), RENEKTON], [recycle("R3")]]);
  assert.deepEqual([legendReady(paid), paymentLine(paid)], [true, { text: "需回收符文支付 1 红色符能 · 已选 1", short: false }]);
  assert.equal(legendReady(chooseLegend(demon({ R1: "red", P1: "purple" }), RENEKTON)), false);
});

test("mana turned into power beyond what the pool has is made up from runes, and each amount says how many", () => {
  // 黑默丁格 with 远古簇碑's skill. The server lists the runes among the choices too, once they can add to the amount.
  const amount = (n) => `BORROWED_CONVERSION:${n}`;
  const convert = (most, availableMana, ready, more) => ability({
    availableMana, ready, requiredOptionalCostChoiceCount: 1, ...more,
    optionalCostChoices: [...Array.from({ length: most + 1 }, (_, n) => ({ id: amount(n), label: `选择资源转换数量：${n}` })), ...ready.map((id) => ({ id: tap(id), label: "横置符文支付" }))],
  });
  const stele = convert(3, 1, ["A", "B"]);
  const [step] = stele.action.steps;
  assert.deepEqual([stele.action.steps.length, step.label], [1, "选择资源转换数量"]);
  assert.deepEqual(step.choices.map((c) => [c.id, conversionTaps(stele.action, c.id)]), [[amount(0), []], [amount(1), []], [amount(2), [tap("A")]], [amount(3), [tap("A"), tap("B")]]]);
  const sent = (pick, n) => aim(pick, amount(n)).sel.optionalCosts;
  assert.deepEqual([1, 2, 3].map((n) => sent(stele, n)), [[amount(1)], [tap("A"), amount(2)], [tap("A"), tap("B"), amount(3)]]);
  // Priced once more, or taken back and chosen again, it takes no rune more or less.
  assert.deepEqual(priced(aim(stele, amount(3))).sel.optionalCosts, sent(stele, 3));
  assert.deepEqual(sent(rewind(aim(stele, amount(3)), 0), 1), [amount(1)]);
  // Power into mana (海克斯异常体) costs no mana, and no rune is listed for it.
  assert.deepEqual(sent(convert(3, 0, [], { availablePower: 3 }), 3), [amount(3)]);
});

test("the colours to turn into mana are one more choice beside the amounts, never along with one", () => {
  // 海克斯异常体 itself, and 黑默丁格 with its skill, while the pool has power of more than one kind.
  for (const [prefix, words] of [["CONVERT_GENERIC_POWER_TO_MANA:", "转换任意特性符能为法力"], ["BORROWED_CONVERSION:", "选择资源转换数量"]]) {
    const byColour = { id: `${prefix}BY_TRAIT`, label: "自选转为法力的符能颜色和数量" };
    const pick = ability({ availableMana: 0, availablePower: 2, requiredOptionalCostChoiceCount: 1, optionalCostChoices: [...[0, 1, 2].map((n) => ({ id: prefix + n, label: `${words}：${n}` })), byColour] });
    const [step] = pick.action.steps;
    // The step is still named after the amounts.
    assert.deepEqual([pick.action.steps.length, step.label, step.choices.at(-1)], [1, words, byColour]);
    const sent = (from, id) => { const { action, sel } = aim(from, id); return buildCommand(action, sel).optionalCosts; };
    assert.deepEqual([sent(pick, byColour.id), sent(pick, `${prefix}2`)], [[byColour.id], [`${prefix}2`]]);
    // Taken back for the other, only the later choice is sent.
    assert.deepEqual([sent(rewind(aim(pick, `${prefix}2`), 0), byColour.id), sent(rewind(aim(pick, byColour.id), 0), `${prefix}1`)], [[byColour.id], [`${prefix}1`]]);
    assert.deepEqual(conversionTaps(pick.action, byColour.id), []);
  }
});
