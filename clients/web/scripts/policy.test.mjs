// Run from clients/web with node --test scripts/policy.test.mjs. Vite resolves the app's TypeScript imports.
import { strict as assert } from "node:assert";
import { test } from "node:test";
import { runnerImport } from "vite";

/* The computer reads what a card does from its text, so the catalog comes in along with it: spells that may be played at nothing, and one that may not. */
const SPELLS = {
  顽皮触手: "移动任意数量的敌方单位到同一位置，这些单位的控制者必须相同且总计战力不超过 8。",
  风箱炎息: "{{迅捷}}（可在你的回合或法术对决中打出。）\n{{回响1蓝色}}（你可以选择支付此额外费用，以重复此法术效果，并做出不同的选择。）\n对同一位置的最多三名单位各造成1点伤害。",
  星芒凝汇: "对最多两名单位各造成6点伤害。",
  星落: "进行两次：\n    对一名单位造成3点伤害。（可以选择不同的单位。）",
  不和箴言: "将任意数量的具有序理特性的敌方单位返回其所属的手牌，这些单位总计战力不得高于5。",
  闪现: "{{反应}}（可在任意时机打出，甚至先于其他法术和技能的结算。）\n将最多两名友方单位从战场上移动到基地。",
  禁军之墙: "{{迅捷}}（可在你的回合或法术对决中打出。）\n将一处战场上任意数量的友方单位移动到其所属的基地。",
  往日阴影: "让最多两名单位从任意废牌堆返回其所属的手牌。",
  加速之门: "让最多四个单位、装备或符文变为活跃状态。",
  公开行动: "{{迅捷}}（可在你的回合或法术对决中打出。）\n你可以选择任意数量拥有增益的友方单位，消耗他们身上的增益，以此让他们变为活跃状态。然后，给予所有友方单位增益。",
  废物利用: "{{迅捷}}（可在你的回合或法术对决中打出。）\n你可以选择摧毁最多一件装备。抽一张牌。",
  处置命令: "{{反应}}（可在任意时机打出，甚至先于其他法术和技能的结算。）\n从下列中选择一个 —\n— 从对手的废牌堆里总共选择最多三张牌。让其拥有者将其回收。\n— 抽一张牌。",
  海克斯爆破雷区: "{{迅捷}}（可在你的回合或法术对决中打出。）\n摧毁任意数量的友方“炸弹”指示物。在回合结束时，将同样数量的“炸弹”指示物打出到一处单一战场。",
  炫音返场: "选择两个效果 —\n- 对一名单位造成2点伤害。\n- 打出两名1{{S}}的“随从”单位指示物。\n- 给予最多两名单位在本回合内{{S}}+1。\n- 查看你主牌堆顶部的两张牌，抽取其中一张，并将另一张回收。",
  时空断裂: "支付任意数量的符能，作为打出此牌的额外费用。\n放逐同样数量的你所控制的单位，然后，于每个所放逐的单位，其所属者将其打出回到相同位置或到其基地，无视其费用。（顺序由你决定。）",
  透体圣光: "{{迅捷}}（可在你的回合或法术对决中打出。）\n对战场上的一名单位造成2点伤害，然后对最多另一名单位造成2点伤害。",
};
/* Units whose skills ask for cards, and what those skills may play. */
const unit = (cost, power, effect, powerCost) => ({ category: "单位", cost, power, powerCost, effect });
const spell = (cost, effect) => ({ category: "法术", cost, effect });
const CARDS = {
  海渊巨兽: unit(7, 8, "当你打出我时，让另一名友方单位和一名敌方单位返回其所属的手牌。", 2),
  祸心陌客: unit(2, 2, "{{待命}}（支付{{A}}正面朝下放置此牌，之后可支付{{0}}将其当作反应牌打出。）\n当你打出我时，选择一处战场。如果该处有不少于四名单位，则你可以选择让该处的一名敌方单位返回其所属的手牌。"),
  菲兹: unit(3, 3, "当你打出我时，你可以选择从你的废牌堆中打出一个法力费用不高于{{3}}的法术，无需支付其法力费用（仍需支付所有符能费用）。打出该法术后，将其回收。", 1),
  咂魂者: unit(8, 5, "当你打出我时，你可以选择从废牌堆中打出一名单位，无视其法力费用（仍需支付所有符能费用）。", 2),
  兰博: unit(4, 4, "你的“机械”属性单位获得{{强攻}}。（如果它是进攻方，则{{S}}+1。）\n当我征服一处战场时，你可以选择回收另一名友方单位，以此从废牌堆中打出一名“机械”属性单位，将其所需法力费用减去被回收单位的战力。"),
  先见机甲: unit(2, 2, "你的“机械”属性单位获得{{预知}}。（当你打出我时，查看主牌堆顶部的一张牌，你可以选择将其回收。）"),
  泡泡机: unit(3, 3, "当你打出我时，让另一名友方“机械”属性单位变为活跃状态。"),
  铁甲先锋: unit(6, 6, "{{绝念}}—打出两名3{{S}}的“机器人”到你的基地。（当我被摧毁后，发动此效果。）", 1),
  狂热粉丝: unit(2, 2, "当我防守时，你可以选择摧毁我，以此将一名进攻方单位移动到其基地。"),
  海洋亚龙: unit(8, 7, "你可以选择将我打出到一处开放的战场。\n当你打出我时，你可以选择让一名非“龙”属性的单位返回其所属的手牌。", 2),
  远古巨龙: unit(12, 10, "你造成的任意数量伤害，都足以将敌方单位摧毁。\n当你打出我时，在每个位置选择最多一名敌方单位。对其造成1点伤害。", 4),
  影分身: unit(0, 0, "当我进攻时，你可以选择从你的废牌堆中放逐一名单位。若如此做，则给予我在本回合内{{强攻4}}。（如果我是进攻方，则{{S}}+4。）"),
  虚空索敌: spell(3, "{{迅捷}}（可在你的回合或法术对决中打出。）\n对战场上的一名单位造成4点伤害，然后抽一张牌。"),
  "“敲”诈": spell(1, "{{反应}}（可在任意时机打出，甚至先于其他法术和技能的结算。）\n让一名单位在本回合内{{S}}-1，不得低于1{{S}}。抽一张牌。"),
  愁云使者: { category: "传奇", effect: "当你或一名盟友据守一处战场时，你可以选择让我变为休眠状态，以此抽一张牌。" },
  李青: unit(6, 6, "{{坚守}}（如果我是防守方，则{{S}}+1。）\n{{横置}}：给予我增益。（我获得一个{{S}}+1增益。）\n我可以拥有不限数量的增益。"),
  海克斯方程式: { category: "装备", cost: 2, effect: "此牌以休眠状态进场。\n{{横置}}：强化另一件装备。（如果其未被强化，则变为已强化状态。）" },
  锐雯: unit(5, 5, "当另一名友方单位变为休眠状态时，给予我在本回合内{{S}}+1。\n让一名友方单位变为休眠状态：让一名单位变为活跃状态。此技能每回合仅能使用一次。"),
  冰原饿狼: unit(4, 4, "支付{{黄色}}：让我变为活跃状态，给予我在本回合内{{S}}+1。仅可在你本回合内已选择过敌方单位后使用，且每回合仅限使用一次。"),
  Z型驱动: { category: "装备", cost: 3, effect: "{{装配1蓝色}}（支付{{1}}和{{蓝色}}：将此牌贴附到你控制的一名单位上。）\n支付{{3}}和{{蓝色}}，放逐此牌：打出所有因此牌效果被放逐的单位，无视费用。（只有在未贴附时才能使用。）" },
  发光石: { category: "装备", cost: 2, effect: "解除此牌的强化，{{横置}}：选择一名玩家。该玩家获得此牌的控制权，并将其召回。（将其送到该玩家的基地。）\n在你回合结束时，摧毁此牌，并对你控制的所有单位各造成5点伤害。" },
  炼金男爵: { category: "传奇", effect: "当你或一名友方玩家据守一处战场时，你可以选择让我变为休眠状态，以此打出一个休眠的“金币”装备指示物。" },
  魔法鲜豆: { category: "装备", cost: 2, effect: "当你在法术对决期间打出单位时，你可以选择让此装备变为休眠状态，以此抽一张牌。" },
  灵魂之轮: { category: "装备", cost: 2, effect: "当你将一名友方单位选为目标时，你可以选择支付{{1}}并让此牌变为休眠状态，以此抽一张牌。" },
  罡风: spell(1, "{{反应}}（可在任意时机打出，甚至先于其他法术和技能的结算。）\n让战场上一名不高于3{{S}}的单位返回其所属的手牌。"),
  冥火销魂: spell(3, "放逐一名不高于3{{S}}的单位或一件装备。\n{{燃烧2}}。（将你主牌堆顶部的两张牌放入你的废牌堆。）"),
  血钱: spell(2, "{{迅捷}}（可在你的回合或法术对决中打出。）\n摧毁战场上一名不高于2{{S}}的单位。如果是敌方单位，则打出一个休眠的“金币”装备指示物。如果是友方单位，则打出两个休眠的“金币”装备指示物。"),
  逝水如镜: spell(2, "让一名战场上的单位或一件装备变为{{瞬息}}。（在其控制者的下个回合开始阶段，结算得分之前将其摧毁。）"),
  妖异狐火: spell(3, "{{迅捷}}（可在你的回合或法术对决中打出。）\n摧毁一处战场中任意数量的单位，这些单位总计战力不得高于4。"),
  "忍法！气合盾": spell(2, "{{反应}}（可在任意时机打出，甚至先于其他法术和技能的结算。）\n选择一名单位。抵挡该单位在本回合内将受到的7点伤害。（对手可以分配额外战斗伤害来摧毁该单位。）"),
  反击风暴: spell(2, "{{反应}}（可在任意时机打出，甚至先于其他法术和技能的结算。）\n选择一名单位，在本回合内，抵挡该单位下一次受到的伤害。抽一张牌。"),
  卡牌骗术: spell(1, "{{迅捷}}（可在你的回合或法术对决中打出。）\n查看你主牌堆顶部的三张牌。选择其中一张加入手牌，并回收其余的卡牌。"),
  月神恩赐: spell(3, "{{反应}}（可在任意时机打出，甚至先于其他法术和技能的结算。）\n弃置一张手牌，然后抽两张牌。"),
  强制征召: spell(5, "你可以选择消耗5经验，作为打出此牌的额外费用。\n选择战场上一名不高于3{{S}}的敌方单位。如果你支付了该额外费用，则改为选择战场上的任意一名敌方单位。你获得其控制权、将其变为休眠状态、并将其召回。"),
  恶意收购: { category: "专属法术", cost: 5, effect: "{{待命}}（支付{{A}}正面朝下放置此牌，之后可支付{{0}}将其当作反应牌打出。）\n获得战场上一名敌方单位的控制权。让其变为活跃状态。（如果该战场上存在其他敌方单位，则开始战斗。否则征服此战场。）\n回合结束时，失去该单位的控制权，然后将它召回。（把它送回基地，此行动不算作移动。）" },
  据为己有: spell(8, "{{迅捷}}（可在你的回合或法术对决中打出。）\n选择战场上的一名敌方单位，获得它的控制权并将其召回。（将其送到你的基地。此动作不被视为移动。）"),
  择日再战: spell(1, "{{反应}}（可在任意时机打出，甚至先于其他法术和技能的结算。）\n让一名友方单位返回其所属的手牌，然后让其拥有者召出一枚休眠的符文。"),
  强买强卖: spell(2, "{{反应}}（可在任意时机打出，甚至先于其他法术和技能的结算。）\n{{回响2}}（你可以选择支付此额外费用，以重复此法术效果。）\n选择一个法术，除非其控制者选择支付{{2}}，否则无效化该法术。"),
};
for (const [name, effect] of Object.entries(SPELLS)) CARDS[name] = { category: "法术", effect };
globalThis.fetch = async () => Response.json(Object.fromEntries(Object.entries(CARDS).map(([name, card]) => [name, { name, colors: [], ...card }])));
const both = { name: "both", resolveId: (id) => (id === "virtual:both" ? id : null), load: (id) => (id === "virtual:both" ? 'export { asking, decide, keepUndone, paid, takenBack } from "/src/ai/policy.ts"; export { catalogReady, loadCards } from "/src/game/cards.ts";' : null) };
const { module } = await runnerImport("virtual:both", { configFile: false, plugins: [both] });
const { asking, decide, keepUndone, paid, takenBack } = module;
module.loadCards();
while (!module.catalogReady()) await new Promise((r) => setTimeout(r, 5));

/* 甲 is the practice opponent, with three units and a 武装 (W1); 乙 has a unit (V) and a 武装 (W2). */
const seat = (controllerId, ...ids) => ({ objects: Object.fromEntries(ids.map((objectId) => [objectId, { objectId, controllerId }])), runePool: { mana: 0, power: 0 } });
const snapshot = { players: { 甲: seat("甲", "U1", "U2", "U3", "W1"), 乙: seat("乙", "V", "W2") }, timing: { turnPlayerId: "甲" } };
const list = (...ids) => ids.map((id) => ({ id, label: id }));

/** How the computer plays a card with this requirement: its targets, then the place chosen. */
function plays(requirement, level = "normal", undone) {
  const bindings = [["sourceObjectId", "selectedSource"], ["targetObjectIds", "selectedTargets"], ["destination", "selectedDestination"]].map(([field, source]) => ({ field, source }));
  const card = { action: "PLAY_CARD", enabled: true, label: "打出", commandTemplate: { cmdType: "PLAY_CARD", bindings }, metadata: { sourceRequirements: [{ sourceObjectId: "SPELL", ...requirement }] } };
  const options = decide({ promptId: "p", actionable: true, view: { type: "MAIN_ACTION" }, candidates: [card] }, snapshot, "甲", level, undone);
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
  // Where only the first of them moves (升龙踢), the second has no say.
  assert.deepEqual(plays({ ...move, movementTargetIndex: 0, minTargetCount: 2, maxTargetCount: 2, targetChoicesByIndex: { 0: list("U2"), 1: list("U3") } }), [["U2", "U3", near]]);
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

test("a rule choice is answered with one option, and only an ordinary payment recycles the runes the server says are missing", () => {
  const answers = (ids, paymentWindow, resources = []) => {
    const steps = [{ role: "target", choices: list(...ids) }];
    const metadata = { cost: { mana: 0, power: 1 }, paymentWindow, missingPower: 1, payable: resources.length > 0, paymentResourceChoices: list(...resources) };
    const pay = { action: "PAY_COST", enabled: true, metadata, selectionSteps: steps };
    return decide({ promptId: "p", actionable: true, candidates: [pay] }, snapshot, "甲", "easy").map((o) => o.cmd.paymentChoiceIds);
  };
  // 腕豪 with an empty pool: the option itself recycles the rune.
  assert.deepEqual(answers(["SETT:U1:L:RUNE:R1", "SETT:U1:L:RUNE:R2", "DECLINE"], "RULE_REPLACEMENT"), [["SETT:U1:L:RUNE:R1"], ["DECLINE"]]);
  // 鲜血祭坛 with an empty pool: recycling only fills the pool and is asked again, so it is no answer.
  assert.deepEqual(answers(["RECYCLE_RUNE:R1", "DECLINE"], "RULE_REPLACEMENT"), [["DECLINE"]]);
  assert.deepEqual(answers(["PAY", "DECLINE"], "TRIGGER_COST", ["RECYCLE_RUNE:R1", "RECYCLE_RUNE:R2"]), [["PAY", "RECYCLE_RUNE:R1"], ["DECLINE"]]);
  assert.deepEqual(answers(["PAY", "DECLINE"], "TRIGGER_COST"), [["DECLINE"]]);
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

test("a ready rune is tapped before it is recycled, for an assembly, an ability and a play alike", async () => {
  const bindings = [["targetObjectId", "selectedTarget"], ["optionalCosts", "selectedOptionalCosts"]].map(([field, source]) => ({ field, source }));
  const sends = (action, ready, requirement) => {
    const req = {
      sourceObjectId: "U1", manaCost: 0, availableMana: 0, powerCost: 1, powerCostByTrait: { red: 1 }, availablePower: 0, availablePowerByTrait: {}, targetChoices: list("U1"),
      paymentResourceChoices: list("RECYCLE_RUNE:R1"), paymentResourcePowerByChoice: { "RECYCLE_RUNE:R1": { trait: "red", power: 1 } }, ...requirement,
    };
    const candidates = [
      { action, enabled: true, label: action, commandTemplate: { cmdType: action, bindings }, metadata: { sourceRequirements: [req] } },
      { action: "TAP_RUNE", enabled: true, label: "横置符文", sources: list(...ready) },
    ];
    return decide({ promptId: "p", actionable: true, view: { type: "MAIN_ACTION" }, candidates }, snapshot, "甲", "normal").filter((o) => o.cmd.cmdType === action);
  };
  const costs = (...given) => sends(...given).map((o) => o.cmd.optionalCosts);
  const both = [["TAP_RUNE:R1", "RECYCLE_RUNE:R1"]];
  // 锯齿短匕 takes 1 red and no mana, so the server lists no rune to tap for it.
  assert.deepEqual([costs("ASSEMBLE_EQUIPMENT", ["R1"]), costs("ASSEMBLE_EQUIPMENT", [])], [both, [["RECYCLE_RUNE:R1"]]]);
  assert.deepEqual(costs("ACTIVATE_ABILITY", ["R1"], { powerCost: 0 }), both);
  // The play is priced by what it recycles, and the tap the server adds gives way to that of the rune that goes.
  const [card] = sends("PLAY_CARD", ["R1", "R2"], { manaCost: 1, minimumManaCost: 1, powerCost: 0, minimumPrintedPowerShortfall: 1, printedPowerCost: 1, printedPowerTraits: ["red"] });
  const asked = [];
  const cmd = await paid(card, async ({ optionalCosts }) => {
    asked.push(optionalCosts);
    return { quote: { isValid: true, canPay: true, message: "", cost: { mana: 1, missingMana: 0, missingPower: 0, missingExperience: 0 } }, added: ["TAP_RUNE:R2"] };
  });
  assert.deepEqual([asked, cmd.optionalCosts], [[["RECYCLE_RUNE:R1"]], both[0]]);
});

test("a card is put on standby with the rune recycled that its cost is short of", () => {
  const bindings = [["sourceObjectId", "selectedSource"], ["destination", "selectedDestination"], ["optionalCosts", "selectedOptionalCosts"]].map(([field, source]) => ({ field, source }));
  const costs = (power, ready, option = "STANDBY_A") => {
    const req = {
      sourceObjectId: "U1", manaCost: 0, powerCost: 1, destinationChoices: list("BATTLEFIELD:F"), optionalCostChoices: list(option), requiredOptionalCostChoiceCount: 1,
      costsByChoice: { [option]: { mana: 0, power: option === "STANDBY_A" ? 1 : 0 } },
      paymentResourceChoices: list("RECYCLE_RUNE:R1", "RECYCLE_RUNE:R2"), paymentResourcePowerByChoice: { "RECYCLE_RUNE:R1": { trait: "red", power: 1 }, "RECYCLE_RUNE:R2": { trait: "red", power: 1 } },
    };
    const candidates = [
      { action: "HIDE_CARD", enabled: true, label: "布置待命", commandTemplate: { cmdType: "HIDE_CARD", bindings }, metadata: { sourceRequirements: [req] } },
      { action: "TAP_RUNE", enabled: true, label: "横置符文", sources: list(...ready) },
    ];
    const board = { ...snapshot, players: { ...snapshot.players, 甲: { ...snapshot.players.甲, runePool: { mana: 0, power } } } };
    const options = decide({ promptId: "p", actionable: true, view: { type: "MAIN_ACTION" }, candidates }, board, "甲", "normal");
    return options.filter((o) => o.cmd.cmdType === "HIDE_CARD").map((o) => o.cmd.optionalCosts);
  };
  assert.deepEqual(costs(0, []), [["STANDBY_A", "RECYCLE_RUNE:R1"]]);
  // An exhausted rune goes before a ready one, and a ready one gives its mana first.
  assert.deepEqual(costs(0, ["R1"]), [["STANDBY_A", "RECYCLE_RUNE:R2"]]);
  assert.deepEqual(costs(0, ["R1", "R2"]), [["STANDBY_A", "TAP_RUNE:R1", "RECYCLE_RUNE:R1"]]);
  // Power at hand pays for it, and one that is free takes none.
  assert.deepEqual([costs(1, []), costs(0, [], "STANDBY_FREE")], [[["STANDBY_A"]], [["STANDBY_FREE"]]]);
});

/* 甲 has U1 and the stronger U2 in its base, both exhausted, U3 at a battlefield and D1 in its graveyard; 乙 has V and the stronger W, and D2 in its. */
const thing = (objectId, controllerId, effectivePower, zone = "BASE", isExhausted = false) => ({ objectId, controllerId, effectivePower, isExhausted, location: { zone } });
const table = (...things) => ({ ...snapshot, players: Object.fromEntries(["甲", "乙"].map((id) => [id, { ...seat(id), objects: Object.fromEntries(things.filter((o) => o.controllerId === id).map((o) => [o.objectId, o])) }])) });
const full = table(
  thing("U1", "甲", 2, "BASE", true), thing("U2", "甲", 3, "BASE", true), thing("U3", "甲", 4, "BATTLEFIELD"), thing("E1", "甲", 0), thing("D1", "甲", 2, "GRAVEYARD"),
  thing("V", "乙", 2, "BATTLEFIELD"), thing("W", "乙", 3, "BATTLEFIELD"), thing("X", "乙", 5), thing("E2", "乙", 0), thing("D2", "乙", 6, "GRAVEYARD"),
);

test("武装 is moved to another unit by the legend, never put back on its own", () => {
  const worn = (objectId, on) => ({ ...thing(objectId, "甲", 0), attachedToObjectId: on });
  const board = (...gear) => table(thing("U1", "甲", 2), thing("U2", "甲", 3), ...gear);
  /** What each level of the computer aims the ability at, over many tries. */
  const aims = (position, units, gear, cmdType = "LEGEND_ACT") => {
    const bindings = [["targetObjectIds", "selectedTargets"]].map(([field, source]) => ({ field, source }));
    const req = { sourceObjectId: "LEGEND", abilityLabel: "横置：重贴附已贴附武装", minTargetCount: 2, maxTargetCount: 2, targetChoicesByIndex: { 0: list(...units), 1: list(...gear) } };
    const prompt = { promptId: "p", actionable: true, view: { type: "MAIN_ACTION" }, candidates: [{ action: cmdType, enabled: true, label: "技能", commandTemplate: { cmdType, bindings }, metadata: { sourceRequirements: [req] } }] };
    return ["normal", "easy"].map((level) => [...new Set(Array.from({ length: 60 }, () => decide(prompt, position, "甲", level).map((o) => o.cmd.targetObjectIds.join()).join()))].sort());
  };
  // U1 comes first in the list, but has the only 武装.
  assert.deepEqual(aims(board(worn("G1", "U1")), ["U1", "U2"], ["G1"]), [["U2,G1"], ["U2,G1"]]);
  assert.deepEqual(aims(board(worn("G1", "U1"), worn("G2", "U2")), ["U1", "U2"], ["G1", "G2"]), [["U1,G2"], ["U1,G2", "U2,G1"]]);
  // 魄罗熔炉 takes loose 武装, too.
  assert.deepEqual(aims(board(worn("G1", "U1"), worn("G2")), ["U1"], ["G1", "G2"]), [["U1,G2"], ["U1,G2"]]);
  // Nothing to move: the legend stays ready.
  assert.deepEqual(aims(board(worn("G1", "U1"), worn("G2", "U1")), ["U1"], ["G1", "G2"]), [[""], [""]]);
  // A unit that borrowed the ability; and 武装 that is a unit for now goes on none, itself or another.
  assert.deepEqual(aims(board(worn("G1", "U1")), ["U1", "U2"], ["G1"], "ACTIVATE_ABILITY"), [["U2,G1"], ["U2,G1"]]);
  const alive = { ...worn("G1"), tags: ["CARD_TYPE:UNIT", "CARD_TYPE:EQUIPMENT"] };
  assert.deepEqual(aims(board(alive, worn("G2")), ["G1", "U1"], ["G1", "G2"]), [["G1,G2"], ["G1,G2", "U1,G2"]]);
  assert.deepEqual(aims(board(alive), ["G1", "U1"], ["G1"]), [[""], [""]]);
});

test("破败王者之刃 never goes on the unit destroyed for it, by either level", () => {
  const cost = (id) => `DESTROY_FRIENDLY_UNIT:${id}`;
  const bindings = [["sourceObjectId", "selectedSource"], ["targetObjectId", "selectedTarget"], ["optionalCosts", "selectedOptionalCosts"]].map(([field, source]) => ({ field, source }));
  const assembles = (byTarget, undone, board = snapshot) => {
    const units = Object.keys(byTarget);
    const req = {
      sourceObjectId: "BLADE", targetChoices: list(...units), additionalCostChoices: list(...units.map(cost)), requiredAdditionalCostChoiceCount: 1,
      additionalCostChoiceIdsByTargetObjectId: Object.fromEntries(units.map((id) => [id, byTarget[id].map(cost)])),
    };
    const prompt = { promptId: "p", actionable: true, view: { type: "MAIN_ACTION" }, candidates: [{ action: "ASSEMBLE_EQUIPMENT", enabled: true, label: "装配", commandTemplate: { cmdType: "ASSEMBLE_EQUIPMENT", bindings }, metadata: { sourceRequirements: [req] } }] };
    return ["normal", "easy"].map((level) => new Set(Array.from({ length: 60 }, () => decide(prompt, board, "甲", level, undone).filter((o) => o.cmd.cmdType === "ASSEMBLE_EQUIPMENT").map((o) => `${o.cmd.targetObjectId} for ${o.cmd.optionalCosts}`)).flat()));
  };
  assert.deepEqual(assembles({ U1: ["U1"] }).map((s) => s.size), [0, 0]);
  const [normal, easy] = assembles({ U1: ["U1", "U2"], U2: ["U1", "U2"] });
  assert.deepEqual([normal.size, easy.has(`U1 for ${cost("U1")}`), easy.has(`U2 for ${cost("U2")}`)], [0, false, false]);
  // A blade that is a unit itself would go on nothing.
  const alive = { ...snapshot, players: { ...snapshot.players, 甲: { ...snapshot.players.甲, objects: { ...snapshot.players.甲.objects, BLADE: { objectId: "BLADE", controllerId: "甲", tags: ["CARD_TYPE:UNIT", "CARD_TYPE:EQUIPMENT"] } } } } };
  assert.deepEqual([alive, snapshot].map((board) => assembles({ U1: ["U2"], U2: ["U1"] }, undefined, board).map((s) => s.size)), [[0, 0], [0, 2]]);
  // Taken back once, as the unit left while it was paid for, it is not tried again; on another unit it still is.
  const cancelled = (playerId) => ({ kind: "ASSEMBLY_CANCELLED", description: "", payload: { playerId, sourceObjectId: "BLADE", targetObjectId: "U1" } });
  const undone = (...events) => new Set(takenBack(events, "甲"));
  assert.deepEqual(assembles({ U1: ["U2"], U2: ["U1"] }, undone(cancelled("甲")))[1], new Set([`U2 for ${cost("U1")}`]));
  assert.equal(undone(cancelled("乙"), { ...cancelled("甲"), kind: "COST_PAID" }).size, 0);
});

test("a play the server took back is not tried again at the same place, by either level", () => {
  const cancelled = (playerId) => ({ kind: "AMBUSH_CANCELLED", description: "", payload: { playerId, destination: "BATTLEFIELD:F1" } });
  const undone = new Set(takenBack([cancelled("甲")], "甲", { cmdType: "PLAY_CARD", sourceObjectId: "SPELL", destination: "BATTLEFIELD:F1" }));
  const places = (...ids) => ["normal", "easy"].map((level) => plays({ destinationChoices: list(...ids) }, level, undone).flat());
  assert.deepEqual(places("BATTLEFIELD:F1"), [[], []]);
  assert.deepEqual(places("BATTLEFIELD:F1", "BATTLEFIELD:F2"), [["BATTLEFIELD:F2"], ["BATTLEFIELD:F2"]]);
  // The other player's says nothing of its own, and without a card played there is none to leave out.
  assert.deepEqual([takenBack([cancelled("乙")], "甲", { cmdType: "PLAY_CARD", sourceObjectId: "SPELL" }), takenBack([cancelled("甲")], "甲")], [[], []]);
});

test("what was taken back is left alone for the turn, and may be tried again in the next", () => {
  const first = keepUndone({ turn: 0, attempts: new Set() }, 5, []);
  const once = keepUndone(first, 5, ["PLAY_CARD SPELL BATTLEFIELD:F1"]);
  const twice = keepUndone(once, 5, ["ASSEMBLE_EQUIPMENT GEAR U1"]);
  assert.deepEqual([first, once, twice, keepUndone(twice, 5, [])].map((u) => u.attempts.size), [0, 1, 2, 2]);
  const places = (undone) => ["normal", "easy"].map((level) => plays({ destinationChoices: list("BATTLEFIELD:F1") }, level, undone.attempts).flat());
  assert.deepEqual([places(twice), places(keepUndone(twice, 6, []))], [[[], []], [["BATTLEFIELD:F1"], ["BATTLEFIELD:F1"]]]);
  // Heard of only once the turn was over, it is of the turn before.
  assert.equal(keepUndone(once, 6, ["PLAY_CARD SPELL BATTLEFIELD:F1"]).attempts.size, 0);
});

test("no cost is paid for an ability that would change nothing, by either level", () => {
  /** What the two levels aim an ability of `source` at, over many tries: "" for a use without target, and nothing at all where it is left. */
  const uses = (abilityLabel, position, ids, { source = "SELF", ...more } = {}) => {
    const targets = ids.length ? { minTargetCount: 1, maxTargetCount: 1, targetChoicesByIndex: { 0: list(...ids) } } : { minTargetCount: 0, maxTargetCount: 0 };
    const bindings = [["targetObjectIds", "selectedTargets"]].map(([field, from]) => ({ field, source: from }));
    const ability = { action: "ACTIVATE_ABILITY", enabled: true, label: "技能", commandTemplate: { cmdType: "ACTIVATE_ABILITY", bindings }, metadata: { sourceRequirements: [{ sourceObjectId: source, abilityLabel, ...targets, ...more }] } };
    const prompt = { promptId: "p", actionable: true, view: { type: "MAIN_ACTION" }, candidates: [ability] };
    const seen = ["normal", "easy"].map((level) => [...new Set(Array.from({ length: 60 }, () => decide(prompt, position, "甲", level).map((o) => o.cmd.targetObjectIds.join())).flat())].sort());
    assert.deepEqual(...seen);
    return seen[0];
  };
  const at = (objectId, controllerId, field, more = {}) => ({ ...thing(objectId, controllerId, 3), tags: ["CARD_TYPE:UNIT"], location: field ? { zone: "BATTLEFIELD", battlefieldObjectId: field } : { zone: "BASE" }, ...more });

  // 阿兹尔 trades places with a unit somewhere else, at another battlefield too.
  const swap = "阿兹尔：迅捷，支付 1 绿色符能，与受控单位交换位置";
  assert.deepEqual(uses(swap, table(at("SELF", "甲"), at("U1", "甲"), at("U2", "甲", "F1")), ["SELF", "U1", "U2"]), ["U2"]);
  assert.deepEqual(uses(swap, table(at("SELF", "甲", "F2"), at("U1", "甲", "F2"), at("U2", "甲", "F1")), ["SELF", "U1", "U2"]), ["U2"]);
  assert.deepEqual(uses(swap, table(at("SELF", "甲"), at("U1", "甲")), ["SELF", "U1"]), []);
  // 武装 on the unit is named after it, wherever the table has it.
  const armed = { maxTargetCount: 2, targetChoicesByFirstTarget: { U1: list("G1"), U2: list("G2") } };
  const bearers = table(at("SELF", "甲"), at("U1", "甲"), at("U2", "甲", "F1"), { ...thing("G1", "甲", 0), attachedToObjectId: "U1" }, { ...thing("G2", "甲", 0), attachedToObjectId: "U2" });
  assert.deepEqual(uses(swap, bearers, ["U1", "U2"], armed), ["U2,G2"]);
  assert.deepEqual(uses(swap, bearers, ["U1"], armed), []);

  // What gets ready has to be exhausted, and is not the other player's.
  const tired = { isExhausted: true };
  const rose = table(at("SELF", "甲"), at("U1", "甲"), at("U2", "甲", "F1", tired), at("V", "乙", "F1", tired));
  for (const label of ["猩红玫瑰：消耗 3 经验并横置，让一名单位变为活跃状态", "解除强化、支付 1 符能并横置：使一名单位活跃", "横置：让一名单位活跃"]) {
    assert.deepEqual(uses(label, rose, ["U1", "U2", "V"]), ["U2"]);
    assert.deepEqual(uses(label, rose, ["U1", "V"]), []);
  }
  assert.deepEqual(uses("锐雯 · 弃暗投明", rose, ["U1", "U2", "V"], { cardNo: "锐雯" }), ["U2"]);
  for (const label of ["乌迪尔：活跃自身", "1任意符能：让我变为活跃状态"]) {
    assert.deepEqual(uses(label, table(at("SELF", "甲")), []), []);
    assert.deepEqual(uses(label, table(at("SELF", "甲", null, tired)), []), [""]);
  }
  // 冰原饿狼 gets might besides.
  assert.deepEqual(uses("冰原饿狼", table(at("SELF", "甲")), [], { cardNo: "冰原饿狼" }), [""]);

  // One 增益 is all a unit takes, except 李青. 幻彩飞禽 gives might to those that have it.
  const boon = { boonCount: 1 };
  const monk = table(at("SELF", "甲", null, boon), at("U1", "甲", null, boon), at("U2", "甲"), at("V", "乙"));
  assert.deepEqual(uses("支付 1 并横置：给予友方单位增益", monk, ["SELF", "U1", "U2", "V"]), ["U2"]);
  assert.deepEqual(uses("支付 1 并横置：给予友方单位增益", monk, ["SELF", "U1"]), []);
  assert.deepEqual(uses("竞技场人气王：横置，给予我增益", monk, []), []);
  assert.deepEqual(uses("竞技场人气王：横置，给予我增益", table(at("SELF", "甲")), []), [""]);
  assert.deepEqual(uses("李青：横置，给予我增益", table(at("SELF", "甲", null, { ...boon, cardNo: "李青" })), []), [""]);
  assert.deepEqual(uses("幻彩飞禽：横置，给予单位增益；已有增益则本回合战力+2", monk, ["U1"]), ["U1"]);

  // Stunned once is stunned; and 懊悔法球 leaves one might.
  const stunned = { untilEndOfTurnEffects: ["STUNNED"] };
  assert.deepEqual(uses("无情潜伏者：横置，眩晕一名敌方单位", table(at("V", "乙", null, stunned), at("W", "乙")), ["V", "W"]), ["W"]);
  assert.deepEqual(uses("乌迪尔：眩晕单位", table(at("SELF", "甲", "F1"), at("V", "乙", "F1", stunned)), ["SELF", "V"]), []);
  const orb = "懊悔法球：横置，让一名单位本回合战力-1，最低1";
  assert.deepEqual(uses(orb, table(at("U1", "甲"), at("V", "乙", null, { effectivePower: 1 }), at("W", "乙")), ["U1", "V", "W"]), ["W"]);
  assert.deepEqual(uses(orb, table(at("U1", "甲"), at("V", "乙", null, { effectivePower: 1 })), ["U1", "V"]), []);

  // Gear: 强化 only what is not, and 发光石 goes to the other player.
  assert.deepEqual(uses("海克斯方程式", table(at("G1", "甲", null, { isEmpowered: true }), at("G2", "甲")), ["G1", "G2"], { cardNo: "海克斯方程式" }), ["G2"]);
  assert.deepEqual(uses("强化（2法力）", table(at("SELF", "甲")), [], { cardNo: "海克斯方程式" }), [""]);
  assert.deepEqual(uses("发光石", table(at("SELF", "甲")), ["甲", "乙"], { cardNo: "发光石" }), ["乙"]);

  // 提灯亚龙 has to be at a battlefield, and the other player to have a unit somewhere else.
  const call = "提灯亚龙：横置，选择一名对手移动其单位";
  assert.deepEqual(uses(call, table(at("SELF", "甲", "F1"), at("V", "乙")), ["乙"]), ["乙"]);
  assert.deepEqual(uses(call, table(at("SELF", "甲", "F1"), at("V", "乙", "F1"), at("U1", "甲")), ["乙"]), []);
  assert.deepEqual(uses(call, table(at("SELF", "甲"), at("V", "乙", "F1")), ["乙"]), []);

  // 守门者马杜里 stays where it is unless it is stronger than all of them there together.
  const maduli = (might, ...fields) => uses("守门者马杜里：支付 1 紫色符能，结算时战力超过该处敌方总战力才移动", table({ ...at("SELF", "甲"), effectivePower: might }, at("V1", "乙", "F1"), at("V2", "乙", "F1"), at("W", "乙", "F2"), at("U1", "甲", "F2")), fields);
  assert.deepEqual(maduli(6, "F1", "F2"), ["F2"]);
  assert.deepEqual(maduli(7, "F1"), ["F1"]);
  assert.deepEqual(maduli(3, "F1", "F2"), []);

  // Z型驱动 plays what lies in exile.
  const exile = (...ids) => { const board = table(at("SELF", "甲"), at("U1", "甲", null, { location: { zone: "BANISHED" } })); board.players.甲.zones = { banished: ids }; return board; };
  assert.deepEqual(uses("Z型驱动", exile(), [], { cardNo: "Z型驱动" }), []);
  assert.deepEqual(uses("Z型驱动", exile("U1"), [], { cardNo: "Z型驱动" }), [""]);
});

/** The plays the computer would make of a card, best first; the board is `full` unless another is given. */
const casting = (cardNo, requirement, level = "normal", board = full) => {
  const bindings = [["sourceObjectId", "selectedSource"], ["mode", "selectedMode"], ["targetObjectIds", "selectedTargets"], ["destination", "selectedDestination"], ["optionalCosts", "selectedOptionalCosts"]].map(([field, source]) => ({ field, source }));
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

/**
 * What an option is sent as when the server prices it so: `tax` power of any color for each of these targets, `own` of the
 * card's color, with `pool` power there to pay any of it. Null when the computer gives it up. `asks` are the targets priced.
 */
const sent = async (option, { tax = {}, own = {}, pool = 0, asks = [] } = {}) => {
  const cmd = await paid(option, async ({ targetObjectIds: ids, optionalCosts = [] }) => {
    asks.push(ids.join());
    const available = {};
    for (const id of optionalCosts) if (id.startsWith("RECYCLE_RUNE:")) available[COLORS[id[13]]] = (available[COLORS[id[13]]] ?? 0) + 1;
    const genericPower = ids.reduce((n, id) => n + (tax[id] ?? 0), 0);
    const missingPower = Math.max(0, genericPower + Object.entries(own).reduce((n, [t, power]) => n + Math.max(0, power - (available[t] ?? 0)), 0) - pool);
    return { quote: { isValid: true, canPay: !missingPower, message: "", cost: { missingMana: 0, missingPower, missingExperience: 0, genericPower, powerByTrait: own, availablePowerByTrait: available, availableRainbowPower: pool } }, added: ["TAP_RUNE:T"] };
  });
  return cmd && [cmd.targetObjectIds, ...(own.blue ? [cmd.optionalCosts] : [])];
};
const COLORS = { B: "blue", R: "red" };

test("a unit that costs more to aim at comes last, and is left out where its price cannot be paid", async () => {
  const shielded = (...tags) => ({ ...full, players: { ...full.players, 乙: { ...full.players.乙, objects: { ...full.players.乙.objects, W: { ...full.players.乙.objects.W, tags } } } } });
  const taxed = { tax: { W: 1 } };
  for (const board of [shielded("CARD_TYPE:UNIT", "法盾"), shielded("法盾2")]) {
    const [both] = casting("风箱炎息", bellows("V", "W"), "normal", board);
    assert.deepEqual([await sent(both, taxed), await sent(both, { ...taxed, pool: 1 })], [[["V"]], [["V", "W"]]]);
    // Where 世界之壳 lets 法盾 count for nothing, the quote is the only one to say so.
    assert.deepEqual(await sent(both), [["V", "W"]]);
    for (const level of LEVELS) {
      const [alone, ...others] = casting("风箱炎息", bellows("W"), level, board);
      assert.deepEqual([await sent(alone, taxed), await sent(alone), others], [null, [["W"]], []]);
      const made = casting("风箱炎息", bellows("W"), level, asked(board));
      assert.deepEqual(await Promise.all(made.map((o) => sent(o, taxed))), [null, [[]]]);
    }
  }
  // Its own unit is free to aim at, and so is a card that has the shield only while it is on the table.
  const own = table({ ...thing("U1", "甲", 2, "BASE", true), tags: ["法盾"] }, { ...thing("D1", "甲", 2, "GRAVEYARD"), tags: ["法盾"] });
  assert.deepEqual([targets(casts("加速之门", upTo(1, "U1"), "normal", own)), targets(casts("往日阴影", upTo(1, "D1"), "normal", own))], [[["U1"]], [["D1"]]]);
});

test("法盾 that shows only in the price keeps no other unit safe", async () => {
  // 踏苔蜥 has it from a level: nothing on the table says so, and here it is the stronger one.
  for (const level of LEVELS) {
    const [spell] = casting("风箱炎息", bellows("V", "W"), level);
    assert.deepEqual(await sent(spell, { tax: { W: 1 } }), [["V"]]);
    assert.deepEqual(await sent(spell, { tax: { V: 1, W: 1 } }), null);
  }
  const [doors] = casting("不和箴言", upTo(3, "V", "W", "X"));
  assert.deepEqual(await sent(doors, { tax: { V: 1, X: 2 } }), [["W"]]);
  // One that has to have both its targets is given up at the first price, and so is one that lacks more than targets add.
  const asks = [];
  const [pair] = casting("透体圣光", { ...upTo(2, "V", "W"), minTargetCount: 2 });
  assert.deepEqual([await sent(pair, { tax: { V: 1 }, asks }), await sent(spellAt(["V", "W"]), { own: { blue: 1 }, asks })], [null, null]);
  assert.equal(asks.length, 2);
  // 废物利用 draws a card even at nothing.
  const [scrap] = casting("废物利用", upTo(1, "E2"));
  assert.deepEqual(await sent(scrap, { tax: { E2: 1 } }), [[]]);
});

const spellAt = (ids) => casting("风箱炎息", bellows(...ids))[0];

test("power of the card's color that only the quote finds missing is recycled too, and none for what targets add", async () => {
  // 星芒凝汇 is offered for one blue less than its two while it could take a unit of its own at 沙蚀墓穴 along.
  const comet = (...runes) => {
    const ids = runes.map((id) => `RECYCLE_RUNE:${id}`);
    const price = { printedPowerCost: 2, printedPowerTraits: ["blue"], minimumPrintedPowerShortfall: 1, targetDependentCosts: true };
    return casting("星芒凝汇", { ...upTo(2, "V", "W"), ...price, paymentResourceChoices: list(...ids), paymentResourcePowerByChoice: Object.fromEntries(ids.map((id) => [id, { trait: COLORS[id[13]], power: 1 }])) })[0];
  };
  const own = { blue: 2 };
  const paidWith = (...runes) => ["TAP_RUNE:T", ...runes.map((id) => `RECYCLE_RUNE:${id}`)];
  assert.deepEqual(await sent(comet("B1", "R1", "B2", "B3"), { own }), [["W", "V"], paidWith("B1", "B2")]);
  assert.deepEqual(await sent(comet("B1", "R1", "R2"), { own }), null);
  assert.deepEqual(await sent(comet("B1", "B2", "B3"), { own, tax: { V: 1 } }), [["W"], paidWith("B1", "B2")]);
});

test("星落 hits a unit twice where there is no other to hit", async () => {
  const starfall = (...ids) => ({ ...upTo(2, ...ids), minTargetCount: 2, allowsRepeatedTargets: true });
  const falls = (ids, board, level) => targets(casts("星落", starfall(...ids), level, board));
  assert.deepEqual([falls(["V"]), falls(["V", "W"]), falls(["U1", "V"]), falls(["U1"])], [[["V", "V"]], [["W", "V"]], [["V", "V"]], []]);
  assert.deepEqual(falls(["V"], full, "easy"), [["V", "V"]]);
  // Twice at one that is free to aim at, rather than once at one with 法盾.
  const warded = table(thing("V", "乙", 2, "BATTLEFIELD"), { ...thing("W", "乙", 3, "BATTLEFIELD"), tags: ["法盾"] });
  assert.deepEqual(falls(["V", "W"], warded), [["V", "V"]]);
  // Its own unit is no such unit, nor is the easy computer sure to aim at the other player's first.
  assert.deepEqual(falls(["U1"], full, "easy"), []);
  for (let i = 0; i < 30; i++) assert.notDeepEqual(falls(["U1", "V"], full, "easy"), [["U1", "U1"]]);
  // Nor when the other one turns out to cost too much.
  for (let i = 0; i < 30; i++) {
    const [fall] = casting("星落", starfall("U1", "W"), "easy");
    assert.deepEqual(await sent(fall, { tax: { W: 1 } }), null);
    const [three] = casting("星落", starfall("U1", "V", "W"), "easy");
    const hit = (await sent(three, { tax: { W: 1 } }))?.[0] ?? [];
    assert.ok(!hit.includes("W") && hit.join() !== "U1,U1", hit.join());
  }
  // Any other spell takes a unit once.
  assert.deepEqual(casts("透体圣光", { ...upTo(2, "V"), minTargetCount: 2 }), []);
});

test("星落 hits the unit next to one whose 法盾 shows only in the price", async () => {
  // 踏苔蜥 has it from a level. It is W, the stronger one, or V.
  const [fall] = casting("星落", { ...upTo(2, "V", "W"), minTargetCount: 2, allowsRepeatedTargets: true });
  assert.deepEqual([await sent(fall, { tax: { W: 1 } }), await sent(fall, { tax: { V: 1 } }), await sent(fall, { tax: { V: 1, W: 1 } })], [[["V", "V"]], [["W", "W"]], null]);
});

test("prices are asked for slowly, only so many for one action, and only while its prompt is there", async (t) => {
  // A browser makes days out of a time far in the past, where Node waits for nothing.
  const wait = setTimeout, waits = [];
  t.after(() => (globalThis.setTimeout = wait));
  globalThis.setTimeout = (then, ms) => (waits.push(ms), wait(then, ms));
  const answer = { quote: { isValid: true, canPay: true }, added: [] };
  let here = true, sent = [];
  const ask = asking(async () => (sent.push(Date.now()), answer), () => here, 4, 25);
  assert.deepEqual([await ask({}, []), await ask({}, []), await ask({}, [])], [answer, answer, answer]);
  // A timer may be a little early by the clock.
  assert.ok(sent[1] - sent[0] >= 23 && sent[2] - sent[1] >= 23, String(sent));
  here = false;
  assert.equal((await ask({}, [])).quote, null);
  here = true;
  assert.equal((await ask({}, [])).quote, null);
  assert.equal(sent.length, 3);
  assert.ok(waits.every((ms) => ms >= 0 && ms <= 25), String(waits));
});

test("a spell with one target goes to the next one when the first costs too much", async () => {
  const one = (cardNo, ids, level, board) => casting(cardNo, { ...upTo(1, ...ids), minTargetCount: 1 }, level, board)[0];
  const asks = [];
  // The strongest one, X, costs 1 more, and the next one 2: neither shows on the table.
  assert.deepEqual(await sent(one("冥火销魂", ["V", "W", "X"]), { tax: { X: 1, W: 2 }, asks }), [["V"]]);
  assert.deepEqual(asks, ["X", "W", "V"]);
  assert.deepEqual(await sent(one("冥火销魂", ["V", "W", "X"]), { tax: { X: 1, W: 1, V: 1 } }), null);
  // It keeps the card rather than turn to its own unit; the easy computer may have aimed at that one from the start.
  for (const level of LEVELS) {
    for (let i = 0; i < 20; i++) {
      const spell = one("冥火销魂", ["U1", "W"], level);
      assert.deepEqual(await sent(spell, { tax: { W: 1 } }), spell.cmd.targetObjectIds[0] === "U1" ? [["U1"]] : null);
    }
  }
  // With two targets, its own unit taken at first stays while the other one is replaced.
  for (let i = 0; i < 30; i++) {
    const [spell] = casting("透体圣光", { ...upTo(2, "U1", "V", "W"), minTargetCount: 2 }, "easy");
    const first = spell.cmd.targetObjectIds;
    const expected = !first.includes("W") ? first.toSorted() : first.includes("U1") ? ["U1", "V"] : null;
    assert.deepEqual((await sent(spell, { tax: { W: 1 } }))?.[0].toSorted() ?? null, expected);
  }
  // One of the two effects of 炫音返场 is such a spell.
  const damage = (...ids) => ({ mode: "DAMAGE", ...upTo(1, ...ids), minTargetCount: 1 });
  const encore = (level, ...modeChoices) => casting("炫音返场", { requiredModeCount: 2, modeChoices }, level)[0];
  const hits = (cmd) => cmd && cmd.modeChoices.map((m) => m.targetObjectIds.join());
  const dear = async (cmd) => ({ quote: { isValid: true, canPay: !hits(cmd).includes("W"), cost: { missingPower: 1, genericPower: 1, powerByTrait: {} } }, added: [] });
  const tokens = encore("normal", damage("V", "W"), { mode: "MINIONS", ...upTo(0) });
  assert.deepEqual([hits(tokens.cmd), hits(await paid(tokens, dear))], [["W", ""], ["V", ""]]);
  // Its own unit, taken to be made stronger, is not hurt in the place of the other.
  for (const level of LEVELS) {
    for (let i = 0; i < 20; i++) {
      const both = encore(level, damage("U1", "W"), { mode: "MIGHT", ...upTo(2, "U1", "W") });
      assert.deepEqual(hits(await paid(both, dear)), hits(both.cmd)[0] === "U1" ? ["U1", "U1"] : null);
    }
  }
  // No other target helps where the card itself cannot be paid.
  asks.length = 0;
  assert.deepEqual(await sent(one("冥火销魂", ["V", "W"]), { own: { blue: 1 }, asks }), null);
  assert.deepEqual(asks, ["W"]);
});

test("a price that did not come is told from one that cannot be paid", async () => {
  const none = { quote: null, added: [] };
  assert.equal(await paid(spellAt(["V", "W"]), async () => none), undefined);
  assert.equal(await sent(spellAt(["V", "W"]), { tax: { V: 1, W: 1 } }), null);
  // The prices ran out on the way to one that can be paid.
  let left = 1;
  const taxed = { quote: { isValid: true, canPay: false, cost: { missingPower: 1, genericPower: 1, powerByTrait: {} } }, added: [] };
  assert.equal(await paid(spellAt(["V", "W"]), async () => (left-- > 0 ? taxed : none)), undefined);
  // One that needs no price goes out without asking.
  const [plain] = casting("公开行动", upTo(0));
  assert.equal(await paid(plain, () => assert.fail("asked")), plain.cmd);
});

test("one copy of a card speaks for the others that are offered alike", () => {
  const copy = (sourceObjectId, manaCost = 1) => ({ ...bellows("V", "W"), sourceObjectId, manaCost });
  const [first, second, cheaper] = casting("风箱炎息", [copy("S1"), copy("S2"), copy("S3", 0)]).map((o) => [o.key, o.play.same]);
  assert.notEqual(first[0], second[0]);
  assert.equal(first[1], second[1]);
  assert.notEqual(first[1], cheaper[1]);
});

test("the easy computer takes units with 法盾 last, so that the others are still hit", async () => {
  const board = table(thing("V", "乙", 2, "BATTLEFIELD"), { ...thing("W", "乙", 3, "BATTLEFIELD"), tags: ["法盾"] }, thing("X", "乙", 1, "BATTLEFIELD"));
  for (let i = 0; i < 30; i++) {
    const [spell] = casting("风箱炎息", bellows("W", "V", "X"), "easy", board);
    assert.deepEqual((await sent(spell, { tax: { W: 1 } }))[0].sort(), ["V", "X"]);
    // One target alone is the one that costs nothing.
    assert.notEqual(targets(casts("虚空索敌", upTo(1, "W", "V"), "easy", board))[0][0], "W");
  }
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

test("a target that takes an extra cost has it paid, and any other goes without", () => {
  // Only 乙's V is above the 3 might 强制征召 takes at no more than its price. The easy computer takes either.
  const drafts = (byTarget, ...ids) => {
    const [cmd] = casts("强制征召", { ...upTo(1, ...ids), minTargetCount: 1, optionalCostChoices: list("SPEND_EXPERIENCE:5"), targetPayment: byTarget && { requiredOptionalCostsByTargetObjectId: byTarget } }, "easy");
    return [...cmd.targetObjectIds, ...cmd.optionalCosts].join();
  };
  const above = { V: ["SPEND_EXPERIENCE:5"] };
  assert.deepEqual([drafts(above, "V"), drafts(above, "W"), drafts(undefined, "V")], ["V,SPEND_EXPERIENCE:5", "W", "V"]);
  assert.deepEqual([...new Set(Array.from({ length: 60 }, () => drafts(above, "V", "W")))].sort(), ["V,SPEND_EXPERIENCE:5", "W"]);
});

test("a spell that takes control of a unit goes at the other player's strongest", () => {
  for (const name of ["强制征召", "恶意收购", "据为己有"]) {
    assert.deepEqual(targets(casts(name, { ...upTo(1, "U3", "V", "W"), minTargetCount: 1 })), [["W"]], name);
    assert.deepEqual(casts(name, { ...upTo(1, "U3"), minTargetCount: 1 }), [], name);
  }
});

test("a second target a spell can do without is still left out", () => {
  const pierce = { minTargetCount: 1, ...upTo(2, "V", "W") };
  assert.deepEqual(targets(casts("透体圣光", pierce)), [["W"]]);
});

test("a spell that hurts and then draws goes at the other player's unit", () => {
  for (const name of ["虚空索敌", "“敲”诈"]) {
    assert.deepEqual(targets(casts(name, { ...upTo(1, "U3", "V", "W"), minTargetCount: 1 })), [["W"]]);
    assert.deepEqual(casts(name, { ...upTo(1, "U3"), minTargetCount: 1 }), []);
  }
  // With 法盾 the stronger one costs power to aim at.
  const warded = table(thing("V", "乙", 2, "BATTLEFIELD"), { ...thing("W", "乙", 3, "BATTLEFIELD"), tags: ["法盾"] }, thing("U3", "甲", 4, "BATTLEFIELD"));
  const shot = (...ids) => targets(casts("虚空索敌", { ...upTo(1, ...ids), minTargetCount: 1 }, "normal", warded));
  assert.deepEqual([shot("U3", "V", "W"), shot("U3", "W")], [[["V"]], [["W"]]]);
  // These ward off damage, which does its own unit good and is nothing for the other player's.
  for (const name of ["反击风暴", "忍法！气合盾"]) {
    assert.deepEqual(targets(casts(name, { ...upTo(1, "U3", "V"), minTargetCount: 1 })), [["U3"]]);
    assert.deepEqual(casts(name, { ...upTo(1, "V"), minTargetCount: 1 }), []);
  }
});

/* 甲's skills ask for cards: the source S is a card of that name, the others are those of `cards` and lie where they are put. */
const card = (objectId, cardNo, controllerId = "甲", zone = "GRAVEYARD", effectivePower = 0) => ({ ...thing(objectId, controllerId, effectivePower, zone), cardNo, tags: [`CARD_TYPE:${CARDS[cardNo].category === "单位" ? "UNIT" : "SPELL"}`] });
const at = (field, o) => ({ ...o, location: { zone: "BATTLEFIELD", zoneKind: "battlefield", battlefieldObjectId: field } });
const site = (objectId) => ({ objectId, location: { zone: "BATTLEFIELD", zoneKind: "battlefield-site" } });
/** The cards taken of those a skill offers at each step, the fewest and the most it takes being `count`. */
const takes = (skill, steps, count, cards, { level = "normal", runes = 0, ...metadata } = {}) => {
  const board = table(card("S", skill, "甲", "BATTLEFIELD", 4), ...cards.filter((o) => o.controllerId));
  for (const o of cards.filter((x) => !x.controllerId)) board.players.甲.objects[o.objectId] = o;
  board.table = { battlefields: cards.filter((o) => !o.controllerId).map(({ objectId }) => ({ battlefieldObjectId: objectId, unitsBySide: Object.groupBy(cards.filter((o) => o.location.battlefieldObjectId === objectId).map((o) => o.objectId), (id) => cards.find((o) => o.objectId === id).controllerId) })) };
  board.players.甲.zones = { baseRunes: Array.from({ length: runes }, (_, i) => `R${i}`) };
  const asks = { action: "CHOOSE_CARDS", enabled: true, metadata: { choiceId: "C", choiceWindow: "TRIGGER_CONFIRMATION", requiredCount: count[0], maxCount: count[1], sourceObjectId: "S", ...metadata }, selectionSteps: steps.map((ids) => ({ role: "target", label: "选择目标", required: count[0] > 0, choices: list(...ids) })) };
  const view = { type: "CARD_CHOICE", title: "选择卡牌", message: "请选择要处理的卡牌" };
  return decide({ promptId: "p", actionable: true, view, candidates: [asks] }, board, "甲", level)[0].cmd.chosenObjectIds;
};
const over = (n, pick) => [...new Set(Array.from({ length: n }, () => pick().join()))].sort();

test("targets asked for one after the other are each taken from their own step", () => {
  const units = [card("A", "先见机甲", "甲", "BASE", 5), card("B", "先见机甲", "甲", "BASE", 2), at("F1", card("V", "先见机甲", "乙", "BATTLEFIELD", 3)), at("F2", card("W", "先见机甲", "乙", "BATTLEFIELD", 6))];
  // 海渊巨兽: one of its own goes back to hand and one of the other player's.
  const behemoth = (level) => takes("海渊巨兽", [["A", "B"], ["V", "W"]], [2, 2], units, { level });
  assert.deepEqual(behemoth("normal"), ["B", "W"]);
  assert.deepEqual(over(80, () => behemoth("easy")), ["A,V", "A,W", "B,V", "B,W"]);
  // 祸心陌客: a battlefield, then a unit there.
  const stranger = (level, theirs = ["V", "W"], cards = [site("F0"), site("F1"), site("F2"), ...units]) => takes("祸心陌客", [["F0", "F1", "F2"], theirs], [1, 2], cards, { level });
  assert.deepEqual(stranger("normal"), ["F1", "V"]);
  assert.deepEqual(over(80, () => stranger("easy")), ["F1,V", "F2,W"]);
  assert.deepEqual(stranger("normal", []), ["F0"]);
  // It does something only where four units stand, whoever's they are, and one of them is the other player's.
  const crowd = (field) => ["1", "2", "3", "4"].map((n) => at(field, card(`${field}-${n}`, "先见机甲", "甲", "BATTLEFIELD", 1)));
  const sites = [site("F0"), site("F1"), site("F2"), ...units, ...crowd("F0")];
  assert.deepEqual(stranger("normal", ["V", "W"], sites), ["F1", "V"]);
  for (const level of LEVELS) assert.deepEqual(over(40, () => stranger(level, ["V", "W"], [...sites, ...crowd("F2").slice(1)])), ["F2,W"]);
});

test("of the units a skill may hit one at each place, the strongest there is taken, and no two of one place", () => {
  const units = [thing("A", "乙", 2, "BATTLEFIELD"), thing("B", "乙", 5, "BATTLEFIELD"), thing("C", "乙", 1, "BATTLEFIELD"), thing("D", "乙", 3, "BASE"), { ...thing("E", "乙", 9, "BASE"), tags: ["法盾"] }];
  const ids = units.map((o) => o.objectId);
  const dragon = (level, exclusiveChoiceGroups, max = 3) => takes("远古巨龙", ids.slice(0, max).map(() => ids), [0, max], units, { level, exclusiveChoiceGroups });
  const groups = [["A", "B"], ["D", "E"]];
  assert.deepEqual(dragon("normal", groups), ["B", "D", "C"]);
  const easy = over(80, () => dragon("easy", groups).sort());
  assert.deepEqual(easy, ["A,C,D", "B,C,D"]);
  // No more than the server takes, though there are more places.
  assert.deepEqual(dragon("normal", groups, 2), ["B", "D"]);
  assert.deepEqual(dragon("normal", groups, 1), ["B"]);
  // Any other choice of several is answered as ever.
  for (const level of LEVELS) assert.deepEqual(dragon(level), []);
});

test("an effect that has the cards chosen before it plays them gets the dearest that can still be paid for", () => {
  // 前来相助 with its echo: 3 mana less each, chosen one at a time and paid for once the spell is done.
  const HELP = "《前来相助》要求再次打出 · 费用减少 3，仍需支付符能";
  const hand = Object.entries({ A: "先见机甲", B: "李青", C: "狂热粉丝", D: "咂魂者", E: "锐雯" }).map(([id, name]) => card(id, name, "甲", "HAND"));
  const choose = (level, { mana, runes = 0, chosen = [], reason = HELP, count = 0, ids = hand.map((o) => o.objectId) }) => {
    const board = table(...hand);
    Object.assign(board.players.甲, { runePool: { mana, power: 0 }, zones: { baseRunes: Array.from({ length: runes }, (_, i) => `R${i}`) } });
    board.stack = chosen.map((cardNo) => ({ cardNo, controllerId: "甲", deckPlayPendingCard: { parentStackItemId: "S" } }));
    board.timing = { ...board.timing, pendingEffectPlay: { playerId: "甲", step: "CHOOSE_CARDS", reason } };
    const asks = { action: "CHOOSE_CARDS", enabled: true, metadata: { choiceId: "C", choiceWindow: "EFFECT_PLAY", requiredCount: count, maxCount: 1 }, selectionSteps: [{ role: "target", required: count > 0, choices: list(...ids) }] };
    const [first, ...rest] = decide({ promptId: "p", actionable: true, view: { type: "CARD_CHOICE" }, candidates: [asks] }, board, "甲", level);
    assert.deepEqual([first.cmd.cmdType, first.cmd.choiceId, first.cmd.choiceWindow, rest], ["CHOOSE_CARDS", "C", "EFFECT_PLAY", []]);
    return first.cmd.chosenObjectIds;
  };
  // 李青 comes to 3; 咂魂者 takes power as well and is left alone.
  assert.deepEqual(choose("normal", { mana: 1, runes: 2 }), ["B"]);
  assert.deepEqual(choose("normal", { mana: 2 }), ["E"]);
  // What was chosen before is paid for first.
  assert.deepEqual(choose("normal", { mana: 5, chosen: ["李青"], ids: ["A", "C", "E"] }), ["E"]);
  assert.deepEqual(choose("normal", { mana: 3, chosen: ["李青"], ids: ["E"] }), []);
  assert.deepEqual(over(60, () => choose("easy", { mana: 2 })), ["A", "C", "E"]);
  // Z型驱动 plays all of its units for nothing: one has to be chosen, whatever it costs.
  for (const level of LEVELS) assert.deepEqual(choose(level, { mana: 0, reason: "《Z型驱动》要求再次打出 · 忽略一切费用，按正常步骤选择并打出", count: 1, ids: ["D"] }), ["D"]);
});

test("a skill that plays a spell of the graveyard takes the dearest that does some good", () => {
  const spells = Object.entries({ T: "卡牌骗术", H: "虚空索敌", M: "月神恩赐", R: "择日再战", C: "强买强卖" }).map(([id, name]) => card(id, name));
  const fizz = (ids, ...units) => LEVELS.map((level) => takes("菲兹", [ids], [0, 1], [...spells, ...units], { level }).join());
  const enemy = (zone, ...tags) => { const o = card("V", "先见机甲", "乙", zone, 3); return { ...o, tags: [...o.tags, ...tags] }; };
  // What harms is taken while the other player has a unit where it looks, and free to aim at: its own would be hit instead.
  assert.deepEqual(takes("菲兹", [["T", "H"]], [0, 1], [...spells, enemy("BATTLEFIELD")]), ["H"]);
  assert.deepEqual(fizz(["T", "H"], enemy("BASE")), ["T", "T"]);
  assert.deepEqual(fizz(["H"], enemy("BATTLEFIELD", "法盾")), ["", ""]);
  // One stronger than the spell may take is no target for it, and its own unit would go instead.
  const gust = (power) => fizz(["G"], card("G", "罡风"), card("V", "先见机甲", "乙", "BATTLEFIELD", power), card("U", "先见机甲", "甲", "BATTLEFIELD", 2));
  const foxfire = (power) => fizz(["X"], card("X", "妖异狐火"), card("V", "先见机甲", "乙", "BATTLEFIELD", power));
  assert.deepEqual([gust(3), gust(4), foxfire(4), foxfire(5)], [["G", "G"], ["", ""], ["X", "X"], ["", ""]]);
  // Equipment has no such limit, nor a place it has to be: one of the other player's is enough, and its own is not.
  const gear = (controllerId, ...tags) => ({ ...card("E", "魔法鲜豆", controllerId, "BASE"), tags: ["CARD_TYPE:EQUIPMENT", ...tags] });
  const strong = card("V", "先见机甲", "乙", "BASE", 4);
  for (const name of ["冥火销魂", "逝水如镜"]) {
    const only = (...things) => fizz(["X"], card("X", name), strong, ...things);
    assert.deepEqual([only(gear("乙")), only(gear("甲")), only(gear("乙", "法盾")), only()], [["X", "X"], ["", ""], ["", ""], ["", ""]], name);
  }
  assert.deepEqual(fizz(["X"], card("X", "冥火销魂"), { ...strong, effectivePower: 3 }), ["X", "X"]);
  // 血钱 only makes some.
  for (const name of ["罡风", "血钱"]) assert.deepEqual(fizz(["X"], card("X", name), strong, gear("乙")), ["", ""], name);
  // Discarding for two cards harms nobody on the table.
  assert.deepEqual(takes("菲兹", [["T", "M"]], [0, 1], spells), ["M"]);
  // There is nothing to counter, and it does not send its own unit home.
  assert.deepEqual(fizz(["R", "C"], enemy("BATTLEFIELD")), ["", ""]);
  // 咂魂者 plays a unit.
  assert.deepEqual(takes("咂魂者", [["A", "B"]], [0, 1], [card("A", "先见机甲"), card("B", "铁甲先锋")]), ["B"]);
});

test("兰博 gives up a unit only for one that is no weaker and can be paid", () => {
  const buried = [card("P", "先见机甲"), card("B", "泡泡机"), card("K", "铁甲先锋")];
  const own = (...powers) => powers.map((power, i) => card(`U${i}`, "狂热粉丝", "甲", "BASE", power));
  const front = card("F", "狂热粉丝", "甲", "BATTLEFIELD", 1);
  for (const level of LEVELS) {
    const first = (units, runes) => takes("兰博", [["P", "B", "K"]], [0, 1], [...buried, ...units], { level, runes }).join();
    // 泡泡机 costs one more than the unit of might two leaves off, 先见机甲 none; 铁甲先锋 asks for power.
    assert.equal(first(own(5, 2), 0), "P");
    assert.equal(first(own(3), 0), "B");
    assert.equal(first(own(4), 9), "");
    // The only unit to spare holds a battlefield.
    assert.equal(first([front], 9), "");
    // Then the weakest of the base goes, or none.
    const second = (units) => takes("兰博", [["F", ...units.map((o) => o.objectId)]], [0, 1], [front, ...units], { level, choiceWindow: "TRIGGER_COST_CONFIRMATION" });
    assert.deepEqual([second(own(5, 2, 3)), second([])], [["U1"], []]);
  }
  assert.equal(takes("兰博", [["P", "B", "K"]], [0, 1], [...buried, ...own(2)], { runes: 1 }).join(), "B");
});

test("a card for no more than its source exhausted is drawn", () => {
  const asked = (skill) => LEVELS.map((level) => takes(skill, [["S"]], [0, 1], [], { level, runes: 5, choiceWindow: "TRIGGER_COST_CONFIRMATION" }).join());
  assert.deepEqual([asked("愁云使者"), asked("魔法鲜豆")], [["S", "S"], ["S", "S"]]);
  // One costs mana as well, the other makes a 金币.
  assert.deepEqual([asked("灵魂之轮"), asked("炼金男爵")], [["", ""], ["", ""]]);
});

test("runes made ready for nothing are its own exhausted ones, as many as it may", () => {
  const runes = [["R1", "甲", false], ["R2", "甲", true], ["V1", "乙", true], ["R3", "甲", true], ["R4", "甲", true]].map(([id, whose, exhausted]) => thing(id, whose, 0, "BASE", exhausted));
  const readied = (most, offered, choiceWindow = "END_STEP_RUNE_TARGETS") =>
    LEVELS.map((level) => takes("李青", Array(most).fill(offered.map((o) => o.objectId)), [0, most], offered, { level, choiceWindow, reason: "选择至多指定数量的符文变为活跃状态" }).join(" "));
  assert.deepEqual(readied(2, runes), ["R2 R3", "R2 R3"]);
  assert.deepEqual(readied(4, runes), ["R2 R3 R4", "R2 R3 R4"]);
  assert.deepEqual(readied(2, runes, "MOVEMENT_DISCARD_RUNE_TARGETS"), ["R2 R3", "R2 R3"], "彗 asks the same after equipment is discarded");
  assert.deepEqual(readied(2, runes.slice(0, 1).concat(runes[2])), ["", ""], "nothing of its own is exhausted");
});

test("other optional skills are still passed up", () => {
  const cards = [card("A", "先见机甲", "甲", "BASE", 2), at("F1", card("V", "先见机甲", "乙", "BATTLEFIELD", 3)), card("D", "先见机甲")];
  for (const level of LEVELS) {
    // One destroys its own unit, one sends back any unit, one banishes a card of the graveyard, one exhausts the legend.
    assert.deepEqual(takes("狂热粉丝", [["V"]], [0, 1], cards, { level }), []);
    assert.deepEqual(takes("海洋亚龙", [["A", "V"]], [0, 1], cards, { level }), []);
    assert.deepEqual(takes("影分身", [["D"]], [0, 1], cards, { level }), []);
    assert.deepEqual(takes("先见机甲", [["A"]], [0, 1], cards, { level, choiceWindow: "TRIGGER_COST_CONFIRMATION" }), []);
    // Its reason does not make it one: this sentence comes with every skill that may take a target.
    assert.deepEqual(takes("海洋亚龙", [["A", "V"]], [0, 1], cards, { level, reason: "常驻牌已入场：选择打出技能的目标并确认法盾费用，随后双方可以响应。" }), []);
  }
});
