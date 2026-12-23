// Run from clients/web with node --test scripts/policy.test.mjs. Vite resolves the app's TypeScript imports.
import { strict as assert } from "node:assert";
import { test } from "node:test";
import { runnerImport } from "vite";

/* The computer reads what a card does from its text, so the catalog comes in along with it: spells that may be played at nothing, and one that may not. */
const SPELLS = {
  顽皮触手: "移动任意数量的敌方单位到同一位置，这些单位的控制者必须相同且总计战力不超过 8。",
  风箱炎息: "{{迅捷}}（可在你的回合或法术对决中打出。）\n{{回响1蓝色}}（你可以选择支付此额外费用，以重复此法术效果，并做出不同的选择。）\n对同一位置的最多三名单位各造成1点伤害。",
  星芒凝汇: "对最多两名单位各造成6点伤害。",
  不和箴言: "将任意数量的具有序理特性的敌方单位返回其所属的手牌，这些单位总计战力不得高于5。",
  闪现: "{{反应}}（可在任意时机打出，甚至先于其他法术和技能的结算。）\n将最多两名友方单位从战场上移动到基地。",
  禁军之墙: "{{迅捷}}（可在你的回合或法术对决中打出。）\n将一处战场上任意数量的友方单位移动到其所属的基地。",
  往日阴影: "让最多两名单位从任意废牌堆返回其所属的手牌。",
  加速之门: "让最多四个单位、装备或符文变为活跃状态。",
  公开行动: "{{迅捷}}（可在你的回合或法术对决中打出。）\n你可以选择任意数量拥有增益的友方单位，消耗他们身上的增益，以此让他们变为活跃状态。然后，给予所有友方单位增益。",
  废物利用: "{{迅捷}}（可在你的回合或法术对决中打出。）\n你可以选择摧毁一件装备，然后抽一张牌。",
  处置命令: "{{反应}}（可在任意时机打出，甚至先于其他法术和技能的结算。）\n从下列中选择一个 —\n— 从对手的废牌堆里总共选择最多三张牌。让其拥有者将其回收。\n— 抽一张牌。",
  海克斯爆破雷区: "{{迅捷}}（可在你的回合或法术对决中打出。）\n摧毁任意数量的友方“炸弹”指示物。在回合结束时，将同样数量的“炸弹”指示物打出到一处单一战场。",
  炫音返场: "选择两个效果 —\n- 对一名单位造成2点伤害。\n- 打出两名1{{S}}的“随从”单位指示物。\n- 给予最多两名单位在本回合内{{S}}+1。\n- 查看你主牌堆顶部的两张牌，抽取其中一张，并将另一张回收。",
  时空断裂: "支付任意数量的符能，作为打出此牌的额外费用。\n放逐同样数量的你所控制的单位，然后，于每个所放逐的单位，其所属者将其打出回到相同位置或到其基地，无视其费用。（顺序由你决定。）",
  透体圣光: "{{迅捷}}（可在你的回合或法术对决中打出。）\n对战场上的一名单位造成2点伤害，然后对最多另一名单位造成2点伤害。",
};
globalThis.fetch = async () => Response.json(Object.fromEntries(Object.entries(SPELLS).map(([name, effect]) => [name, { name, category: "法术", colors: [], effect }])));
const both = { name: "both", resolveId: (id) => (id === "virtual:both" ? id : null), load: (id) => (id === "virtual:both" ? 'export { decide } from "/src/ai/policy.ts"; export { catalogReady, loadCards } from "/src/game/cards.ts";' : null) };
const { module } = await runnerImport("virtual:both", { configFile: false, plugins: [both] });
const { decide } = module;
module.loadCards();
while (!module.catalogReady()) await new Promise((r) => setTimeout(r, 5));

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

/* 甲 has U1 and the stronger U2 in its base, both exhausted, U3 at a battlefield and D1 in its graveyard; 乙 has V and the stronger W, and D2 in its. */
const thing = (objectId, controllerId, effectivePower, zone = "BASE", isExhausted = false) => ({ objectId, controllerId, effectivePower, isExhausted, location: { zone } });
const table = (...things) => ({ ...snapshot, players: Object.fromEntries(["甲", "乙"].map((id) => [id, { ...seat(id), objects: Object.fromEntries(things.filter((o) => o.controllerId === id).map((o) => [o.objectId, o])) }])) });
const full = table(
  thing("U1", "甲", 2, "BASE", true), thing("U2", "甲", 3, "BASE", true), thing("U3", "甲", 4, "BATTLEFIELD"), thing("E1", "甲", 0), thing("D1", "甲", 2, "GRAVEYARD"),
  thing("V", "乙", 2, "BATTLEFIELD"), thing("W", "乙", 3, "BATTLEFIELD"), thing("X", "乙", 5), thing("E2", "乙", 0), thing("D2", "乙", 6, "GRAVEYARD"),
);
/** The plays the computer would make of a card, best first; the board is `full` unless another is given. */
const casting = (cardNo, requirement, level = "normal", board = full) => {
  const bindings = [["sourceObjectId", "selectedSource"], ["mode", "selectedMode"], ["targetObjectIds", "selectedTargets"], ["destination", "selectedDestination"]].map(([field, source]) => ({ field, source }));
  const reqs = [requirement].flat().map((r) => ({ sourceObjectId: "SPELL", cardNo, minTargetCount: 0, ...r }));
  const card = { action: "PLAY_CARD", enabled: true, label: "打出", commandTemplate: { cmdType: "PLAY_CARD", bindings }, metadata: { sourceRequirements: reqs } };
  const type = board.timing.pendingEffectPlay ? "EFFECT_PLAY" : "MAIN_ACTION";
  return decide({ promptId: "p", actionable: true, view: { type }, candidates: [card] }, board, "甲", level);
};
const casts = (...x) => casting(...x).map((o) => o.cmd);
const targets = (cmds) => cmds.map((c) => c.targetObjectIds);
/** The same choices at each of `n` steps, as the server lists them. */
const upTo = (n, ...ids) => ({ maxTargetCount: n, targetChoicesByIndex: Object.fromEntries(Array.from({ length: n }, (_, i) => [i, list(...ids)])) });
const LEVELS = ["easy", "normal"];
/** Up to three units in one place: 甲's are in its base, 乙's V and W at a battlefield. */
const bellows = (...ids) => ({ ...upTo(3, ...ids), destinationChoicesByTargetObjectId: { U1: list("BASE:甲"), U2: list("BASE:甲"), V: list("BATTLEFIELD:F1"), W: list("BATTLEFIELD:F1") } });
/** The same board with an effect waiting for 甲 to play the card. */
const asked = (board) => ({ ...board, timing: { ...board.timing, pendingEffectPlay: { playerId: "甲" } } });

test("a spell that may go without a target takes every one that suits it, and is kept while none does", () => {
  for (const level of LEVELS) {
    const taken = (...x) => targets(casts(x[0], x[1], level, x[2])).map((ids) => [...ids].sort());
    // Harm goes to the other player's units, those in one place.
    assert.deepEqual(taken("风箱炎息", bellows("U1", "U2", "V", "W")), [["V", "W"]]);
    assert.deepEqual(taken("风箱炎息", bellows("U1", "U2")), []);
    assert.deepEqual(taken("不和箴言", upTo(1, "V")), [["V"]]);
    // With nobody to take the server lists no step at all: for any number of targets not even a number.
    assert.deepEqual(taken("风箱炎息", bellows()), []);
    assert.deepEqual(taken("不和箴言", upTo(0)), []);
    assert.deepEqual([taken("海克斯爆破雷区", upTo(0)), taken("时空断裂", upTo(0))], [[], []]);
    // What gets ready is its own and exhausted; what comes back from a graveyard is its own too.
    assert.deepEqual(taken("加速之门", upTo(4, "U1", "U2", "U3", "E1", "V")), [["U1", "U2"]]);
    assert.deepEqual(taken("往日阴影", upTo(2, "D1", "D2")), [["D1"]]);
    assert.deepEqual(taken("往日阴影", upTo(2, "D2")), []);
    // Its own bombs are not blown up, nor its own units taken off a battlefield.
    const wall = { ...upTo(1, "U3"), destinationChoicesByTargetObjectId: { U3: list("BATTLEFIELD:F1") } };
    assert.deepEqual([taken("海克斯爆破雷区", upTo(1, "E1")), taken("闪现", upTo(2, "U3")), taken("禁军之墙", wall)], [[], [], []]);
  }
  // The strongest first.
  assert.deepEqual(targets(casts("加速之门", upTo(4, "U1", "U2"))), [["U2", "U1"]]);
});

test("units are only moved home by 顽皮触手, never from there to a battlefield", () => {
  const places = { V: list("BASE:乙", "BATTLEFIELD:F2"), W: list("BASE:乙", "BATTLEFIELD:F2"), X: list("BATTLEFIELD:F1", "BATTLEFIELD:F2") };
  const tentacles = (...ids) => ({ ...upTo(ids.length, ...ids), targetGroupConstraint: { shareController: true, maxTotalPower: 8 }, destinationLabel: "移动目的地", destinationChoices: list("BATTLEFIELD:F1", "BATTLEFIELD:F2", "BASE:乙"), destinationChoicesByTargetObjectId: places });
  for (const level of LEVELS) {
    const cmds = casts("顽皮触手", tentacles("X", "V", "W"), level);
    assert.deepEqual([targets(cmds).map((ids) => [...ids].sort()), cmds.map((c) => c.destination)], [[["V", "W"]], ["BASE:乙"]]);
    assert.deepEqual(casts("顽皮触手", tentacles("X"), level), []);
  }
});

test("a spell that does something else as well is played for that when no target suits it", () => {
  for (const level of LEVELS) {
    assert.deepEqual([targets(casts("废物利用", upTo(1, "E1", "E2"), level)), targets(casts("废物利用", upTo(1, "E1"), level)), targets(casts("废物利用", upTo(1), level))], [[["E2"]], [[]], [[]]]);
    assert.deepEqual([targets(casts("公开行动", upTo(1, "U1"), level)), targets(casts("公开行动", upTo(0), level))], [[["U1"]], [[]]]);
    // 处置命令 has two ways: the other player's graveyard is left alone, a card is drawn.
    const ways = [{ mode: "DRAW", modeLabel: "抽 1 张", ...upTo(0) }, { mode: "RECYCLE", modeLabel: "回收", ...upTo(3, "D2") }];
    assert.deepEqual(casts("处置命令", ways, level).map((c) => c.mode), ["DRAW"]);
  }
});

test("each of the two effects of 炫音返场 goes to the side it is good for", () => {
  const encore = (hit, raised) => ({
    requiredModeCount: 2,
    modeChoices: [
      { mode: "DAMAGE", minTargetCount: 1, ...upTo(1, ...hit) },
      { mode: "MINIONS", minTargetCount: 0, ...upTo(0) },
      { mode: "MIGHT", minTargetCount: 0, ...upTo(2, ...raised) },
    ],
  });
  const chosen = (...x) => casts("炫音返场", encore(...x)).map((c) => c.modeChoices.map((m) => `${m.mode} ${m.targetObjectIds}`.trim()).join(" + "));
  assert.deepEqual(chosen(["U3", "V", "W"], ["U1", "U3", "V"]), ["DAMAGE W + MINIONS", "DAMAGE W + MIGHT U3,U1", "MINIONS + MIGHT U3,U1"]);
  // Each effect's targets are priced like any other, so the play is quoted before it is made.
  const quoted = (...x) => casting("炫音返场", encore(...x)).map((o) => !o.play.plain);
  assert.deepEqual([quoted(["V"], []), casting("公开行动", upTo(0)).map((o) => o.play.plain)], [[true], [true]]);
  // Only its own units are out, so none is hurt; with only the other player's, none is made stronger.
  assert.deepEqual([chosen(["U3"], ["U3"]), chosen(["V"], ["V"])], [["MINIONS + MIGHT U3"], ["DAMAGE V + MINIONS"]]);
});

test("a play that has to be made is made at nothing rather than at the wrong target", () => {
  for (const level of LEVELS) assert.deepEqual(targets(casts("风箱炎息", upTo(3, "U1"), level, asked(full))), [[]]);
});

test("a unit that costs more to aim at is left out, and the rest are taken", () => {
  const shielded = (...tags) => ({ ...full, players: { ...full.players, 乙: { ...full.players.乙, objects: { ...full.players.乙.objects, W: { ...full.players.乙.objects.W, tags } } } } });
  for (const level of LEVELS) {
    for (const board of [shielded("CARD_TYPE:UNIT", "法盾"), shielded("法盾2")]) {
      assert.deepEqual(targets(casts("风箱炎息", bellows("V", "W"), level, board)), [["V"]]);
      assert.deepEqual(casts("风箱炎息", bellows("W"), level, board), []);
      assert.deepEqual(targets(casts("风箱炎息", bellows("W"), level, asked(board))), [[]]);
    }
  }
  // Its own unit is free to aim at, and so is a card that has the shield only while it is on the table.
  const own = table({ ...thing("U1", "甲", 2, "BASE", true), tags: ["法盾"] }, { ...thing("D1", "甲", 2, "GRAVEYARD"), tags: ["法盾"] });
  assert.deepEqual([targets(casts("加速之门", upTo(1, "U1"), "normal", own)), targets(casts("往日阴影", upTo(1, "D1"), "normal", own))], [[["U1"]], [["D1"]]]);
});

test("a play that has to be made ends with one at nothing, for when its targets cannot be paid", () => {
  const encore = { requiredModeCount: 2, modeChoices: [{ mode: "DAMAGE", minTargetCount: 1, ...upTo(1) }, { mode: "MINIONS", minTargetCount: 0, ...upTo(0) }, { mode: "MIGHT", minTargetCount: 0, ...upTo(2, "U1") }] };
  for (const level of LEVELS) {
    const made = targets(casts("风箱炎息", bellows("V", "W"), level, asked(full)));
    assert.deepEqual([made.map((ids) => [...ids].sort()).at(0), made.at(-1)], [["V", "W"], []]);
    const both = casting("炫音返场", encore, level, asked(full));
    assert.deepEqual(both.map((o) => o.cmd.modeChoices.map((m) => m.targetObjectIds.length)), [[0, 1], [0, 0]]);
    // Refused with its targets, it is not taken for tried without them.
    assert.equal(new Set(both.map((o) => o.key)).size, 2);
  }
});

test("its own unit is not hurt to bring the price of a spell down", () => {
  // 星芒凝汇 is one power short, and a unit of its own at 沙蚀墓穴 takes one off: every choice that can be paid has that unit.
  const cheaper = { ...upTo(2, "U3", "V", "W"), legalTargetSelections: [["U3"], ["U3", "V"], ["U3", "W"], ["V", "U3"], ["W", "U3"]] };
  assert.deepEqual(casts("星芒凝汇", cheaper), []);
  assert.deepEqual(targets(casts("星芒凝汇", { ...cheaper, legalTargetSelections: [[], ["V"], ["W"], ["V", "W"], ["W", "V"], ...cheaper.legalTargetSelections] })), [["W", "V"]]);
});

test("a second target a spell can do without is still left out", () => {
  const pierce = { minTargetCount: 1, ...upTo(2, "V", "W") };
  assert.deepEqual(targets(casts("透体圣光", pierce)), [["W"]]);
});
