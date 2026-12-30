// Run from clients/web with node --test scripts/ruleChoice.test.mjs. Vite resolves the app's TypeScript imports.
import { strict as assert } from "node:assert";
import { test } from "node:test";
import { createElement } from "react";
import { renderToStaticMarkup } from "react-dom/server";
import { runnerImport } from "vite";

const load = async (file) => (await runnerImport(file, { configFile: false })).module;
const { answersOnTable, askedOnTable, namedCards, needsLayout, plainDecline, rescuedUnits, ruleChoiceParts, ruleChoiceTitle, triggerCostTitle } = await load("./src/game/ruleChoice.ts");
const { aimQuantity, answerRound, followedQuantity, forgetQuantity, halfFor, quantityChoice, quantityWords } = await load("./src/game/quantity.ts");
// The decision box's cards are drawn without a browser: loading them only asks for the page's address and script tag.
Object.assign(globalThis, { document: { documentElement: { dataset: {} }, querySelector: () => null, addEventListener() {} }, location: new URL("http://127.0.0.1/") });
const { duplicateBadges } = await load("./src/ui/table/cardChoice.ts");
const { RuleChoiceBody } = await load("./src/ui/table/RuleChoice.tsx");
const { PayPanel } = await load("./src/ui/table/PayPanel.tsx");
const { ruleAnswer } = await load("./src/ui/table/payment.ts");

/* A small table: three of my units (two alike), my runes, two 中娅沙漏, 无尽秘藏, the legend 腕豪, and a unit and a rune of the other player. */
const object = (objectId, cardNo, type, controllerId = "甲") => ({ objectId, cardNo, controllerId, tags: [`CARD_TYPE:${type}`] });
const [A, B, C] = ["甲-MAIN-OGN-210-298-01", "甲-MAIN-OGN-210-298-02", "甲-MAIN-OGN-136-298-03"];
const THEIR_UNIT = "乙-MAIN-OGN-136-298-01";
const LEGEND = "甲-LEGEND-OGN-269-298-01";
const FIELD = "甲-BATTLEFIELD-UNL-206-219-01";
const [GLASS, GLASS_2] = ["甲-MAIN-OGN-077-298-05", "甲-MAIN-OGN-077-298-06"];
const HOARD = "甲-MAIN-VEN-022-07";
const [RED, BLUE] = ["甲-RUNE-UNL-R01-01", "甲-RUNE-UNL-R03-02"];
const objects = Object.fromEntries(
  [
    object(A, "OGN·210/298", "UNIT"),
    object(B, "OGN·210/298", "UNIT"),
    object(C, "OGN·136/298", "UNIT"),
    object(THEIR_UNIT, "OGN·136/298", "UNIT", "乙"),
    object(LEGEND, "OGN·269/298", "LEGEND"),
    object(FIELD, "UNL-206/219", "BATTLEFIELD"),
    object(GLASS, "OGN·077/298", "EQUIPMENT"),
    object(GLASS_2, "OGN·077/298", "EQUIPMENT"),
    object(HOARD, "VEN·022", "EQUIPMENT"),
    object(RED, "UNL-R01", "RUNE"),
    object(BLUE, "UNL-R03", "RUNE"),
  ].map((o) => [o.objectId, o]),
);

/* The options as the server words them. The pool shows only in which of them it offers. */
const sett = (unit, pay, text) => ({ id: `SETT:${unit}:${LEGEND}:${pay}`, label: `莽莽魄罗（${unit}）：${text}，休眠腕豪并消耗增益召回`, objectIds: [unit, LEGEND] });
const settRune = (unit, rune) => sett(unit, `RUNE:${rune}`, `回收符文 ${rune} 支付`);
const GRANT = "AB12".repeat(16);
const weaponRune = (rune) => ({ id: `PAID_RECALL:${A}:${GRANT}:RUNE:${rune}`, label: `回收红色符文 ${rune} 支付，改为移除伤害并休眠召回`, objectIds: [A] });
const weaponPool = { id: `PAID_RECALL:${A}:${GRANT}`, label: "支付 1 点红色符能，改为移除伤害并休眠召回", objectIds: [A] };
const mirrorRune = (rune) => ({ id: `PAY:RUNE:${rune}`, label: `回收符文 ${rune}，支付 1 点符能：获得控制权`, objectIds: [rune] });
const mirrorPool = { id: "PAY:TRAIT:red", label: "支付 1 点红色符能：获得控制权" };
const recycle = (rune) => ({ id: `RECYCLE_RUNE:${rune}`, label: "回收符文获得 1 点符能，之后继续选择", objectIds: [rune] });
const altar = { id: `ALTAR:${A}:${FIELD}`, label: `莽莽魄罗（${A}）：支付 3 点任意符能，鲜血祭坛休眠召回`, objectIds: [A, FIELD] };
const glass = (unit, gear = GLASS) => ({ id: `GEAR:${unit}:${gear}`, label: `莽莽魄罗（${unit}）：由中娅沙漏（${gear}）替换，摧毁沙漏并休眠召回`, objectIds: [unit, gear] });
const hoard = (dying) => ({ id: `GRAVEYARD_BANISH:${dying}:${HOARD}`, label: `${HOARD}：将 ${dying} 进入废牌堆替换为放逐`, objectIds: [dying, HOARD] });
const tap = (rune) => ({ id: `TAP_RUNE:${rune}`, label: "横置符文获得 1 法力，之后继续选择", objectIds: [rune] });
const sacrificeOf = (ally) => ({ id: `SACRIFICE_RECALL:${A}:${ally}`, label: `摧毁友方单位 ${ally}，移除 ${A} 的伤害并休眠召回（此技能每回合限一次）`, objectIds: [...new Set([A, ally])] });
const sacrifice = sacrificeOf(B);
const banish = { id: `BANISH:${A}:0`, label: `莽莽魄罗（${A}）：应用 乙 的惩戒效果，改为放逐`, objectIds: [A] };
const recall = { id: `RECALL:${A}`, label: `莽莽魄罗（${A}）：应用本回合效果，移除伤害并休眠召回`, objectIds: [A, A] };
const GIVE_UP = { id: "DECLINE", label: "放弃由你决定的可选替换" };
const LET_GO = { id: "DECLINE", label: "不支付：尝试无效化该法术" };
/** An option that is the card itself, under its name; the catalog is not loaded here, so a card goes by its number. */
const pick = (id) => ({ id, label: objects[id].cardNo, objectIds: [id] });
const SKIP = { id: "SKIP", label: "不返手" };

const DESTRUCTION = "DESTRUCTION_REPLACEMENT";
const MIRROR = "OPTIONAL_SPELL_CONTROL_PAYMENT";

/** The question laid out: each unit beside its buttons and its rune rows, then the rows and buttons for them all. */
function shown(choices, kind = DESTRUCTION, onTable = objects) {
  const parts = ruleChoiceParts(plainDecline(choices, kind, onTable), onTable, kind);
  // Laid out, so every option is offered as it is; the pool is never weighed against a cost.
  assert.ok(needsLayout(parts));
  const rows = (groups) => Object.fromEntries(groups.map((g) => [g.verb, g.options.map((o) => [o.object.objectId, o.choice.id])]));
  const buttons = (list) => list.map((c) => [c.label, c.id]);
  return { units: parts.rescues.map((r) => ({ unit: r.unit.objectId, buttons: buttons(r.answers), runes: rows(r.groups) })), runes: rows(parts.groups), buttons: buttons(parts.rest) };
}
/** A rune row: every rune answers with the option that recycles it. */
const row = (option, ...runes) => runes.map((r) => [r, option(r).id]);
const NOT_PAID = ["不支付", "DECLINE"];
const GLASS_STAYS = "，OGN·077/298仍会生效";
const BY_SETT = "休眠腕豪并消耗增益召回";

test("腕豪, pool empty: a click on a rune pays with it", () => {
  const settA = (rune) => settRune(A, rune);
  assert.deepEqual(shown([settA(RED), settA(BLUE), GIVE_UP]), {
    units: [{ unit: A, buttons: [], runes: { [`回收一枚符文，${BY_SETT}`]: row(settA, RED, BLUE) } }],
    runes: {},
    buttons: [NOT_PAID],
  });
});

test("腕豪, power in the pool: it can pay instead of a rune", () => {
  const [any, blue] = [sett(A, "ANY", "支付 1 通用符能"), sett(A, "TRAIT:blue", "支付 1 蓝色符能")];
  const [{ buttons, runes }] = shown([any, blue, settRune(A, RED), GIVE_UP]).units;
  assert.deepEqual(buttons, [[`支付 1 点通用符能，${BY_SETT}`, any.id], [`支付 1 点蓝色符能，${BY_SETT}`, blue.id]]);
  assert.deepEqual(Object.keys(runes), [`回收一枚符文，${BY_SETT}`]);
});

test("来路不明的武器, pool empty: a red rune pays", () => {
  const line = "回收一枚红色符文，来路不明的武器移除伤害并休眠召回";
  assert.deepEqual(shown([weaponRune(RED), GIVE_UP]), { units: [{ unit: A, buttons: [], runes: { [line]: row(weaponRune, RED) } }], runes: {}, buttons: [NOT_PAID] });
});

test("来路不明的武器, red power in the pool: it can pay instead", () => {
  const [{ buttons }] = shown([weaponPool, weaponRune(RED), GIVE_UP]).units;
  assert.deepEqual(buttons, [["支付 1 点红色符能，来路不明的武器移除伤害并休眠召回", weaponPool.id]]);
});

/* 来路不明的武器 armed by one player, on a unit the other controls by now: that one calls on it, and the first is asked to pay. */
const calledBy = (grant) => ({ id: `PAID_RECALL:${A}:${grant}`, label: "选择来路不明的武器的召回效果，由技能控制者决定是否支付", objectIds: [A] });
const called = calledBy(GRANT);
const SECOND = "CD34".repeat(16);
const payRune = (rune, ...unit) => ({ id: `PAY:RUNE:${rune}`, label: `回收红色符文 ${rune} 支付，改为移除伤害并休眠召回`, objectIds: [...unit, rune] });
const payPool = (...unit) => ({ id: "PAY", label: "支付 1 点红色符能，改为移除伤害并休眠召回", objectIds: unit });
const NO_RECALL = { id: "DECLINE", label: "不支付召回费用" };
const RECALLED = "来路不明的武器移除伤害并休眠召回";

test("the unit's controller does not pay for the other player's weapon, and the words say so", () => {
  const answer = [`若对手支付，${RECALLED}`, called.id];
  const STILL = "来路不明的武器仍由对手决定";
  // Nothing here is this player's to refuse: which of the two comes first is all that is asked.
  const first = shown([called, banish]);
  assert.deepEqual([first.units[0].buttons[0], first.buttons], [answer, []]);
  // Refusing one's own leaves the weapon: the other player is asked all the same.
  const both = shown([called, settRune(A, RED), GIVE_UP]);
  assert.deepEqual([both.units[0].buttons, both.buttons], [[answer], [[`不支付，${STILL}`, "DECLINE"]]]);
  assert.deepEqual(shown([called, sacrifice, GIVE_UP]).buttons, [[`不使用，${STILL}`, "DECLINE"]]);
  // With 中娅沙漏 there too, whichever of the two goes first can save the unit alone: neither is promised.
  assert.deepEqual(shown([called, settRune(A, RED), glass(A), GIVE_UP]).buttons, [["不支付，其余效果照常处理", "DECLINE"]]);
  assert.deepEqual(shown([called, settRune(A, RED), settRune(B, RED), glass(A), GIVE_UP]).buttons, [["都不支付，其余效果照常处理", "DECLINE"]]);
});

test("the same weapon used twice on a unit answers on the table as it does in the box", () => {
  const twice = [called, calledBy(SECOND)];
  assert.equal(answersOnTable(twice, objects).get(A), called.id);
  assert.equal(answersOnTable([...twice, GIVE_UP], objects).get(A), called.id);
  assert.equal(askedOnTable([...twice, GIVE_UP], objects, DESTRUCTION, (id) => id === A), true);
  // The words name no unit: the same weapon on another one is another answer, in the box too.
  const onB = { ...calledBy(SECOND), id: `PAID_RECALL:${B}:${SECOND}`, objectIds: [B] };
  assert.deepEqual([...answersOnTable([called, onB], objects)].filter(([id]) => objects[id]), [[A, called.id], [B, onB.id]]);
  assert.deepEqual(shown([called, onB]).units.map((u) => u.buttons[0][1]), [called.id, onB.id]);
  // With 中娅沙漏 there as well, a click on the unit could mean either.
  assert.equal(answersOnTable([...twice, glass(A)], objects).has(A), false);
});

test("the same weapon used twice on a unit is offered once, and so is the same banishing spell", () => {
  const answer = [`若对手支付，${RECALLED}`, called.id];
  const twice = [called, calledBy(SECOND)];
  assert.deepEqual(shown(twice), { units: [{ unit: A, buttons: [answer], runes: {} }], runes: {}, buttons: [] });
  // The other one is still left to the opponent, as the first is.
  assert.deepEqual(shown([...twice, settRune(A, RED), GIVE_UP]).buttons, [["不支付，来路不明的武器仍由对手决定", "DECLINE"]]);
  // One's own: a rune is there once, whichever weapon it pays for.
  const again = (option) => ({ ...option, id: option.id.replace(GRANT, SECOND) });
  const own = [weaponPool, weaponRune(RED)];
  assert.deepEqual(shown([...own, ...own.map(again), GIVE_UP]), shown([...own, GIVE_UP]));
  const banishAgain = { ...banish, id: `BANISH:${A}:1` };
  assert.deepEqual(shown([banish, banishAgain, glass(A)]).units, shown([banish, glass(A)]).units);
  // Two 中娅沙漏 are two cards, and another spell is another effect.
  const other = { ...banishAgain, label: banish.label.replace("惩戒", "复仇") };
  assert.equal(shown([banish, other]).units[0].buttons.length, 2);
  assert.deepEqual(shown([glass(A), glass(A, GLASS_2), recall]).units[0].runes, { "摧毁一个OGN·077/298，让OGN·210/298休眠召回": [[GLASS, glass(A).id], [GLASS_2, glass(A, GLASS_2).id]] });
});

test("the weapon's controller is asked for red power or a red rune, a ready one tapped first", () => {
  const line = `回收一枚红色符文，${RECALLED}`;
  const reason = "是否支付来路不明的武器授予的召回费用？";
  const ask = (...unit) => plainDecline([payPool(...unit), payRune(BLUE, ...unit), payRune(RED, ...unit), tap(RED), NO_RECALL], DESTRUCTION, objects);
  const runes = [[`横置并${line}`, tapThen(payRune)], [line, [payRune(BLUE).id]]];
  const folded = [[TAP, [tap(RED).id]], [`仅${line}`, [payRune(RED).id]]];
  // The options name the rune alone: no rune stands there as a unit about to be destroyed.
  const alone = ruleChoiceParts(ask(), objects, DESTRUCTION);
  assert.deepEqual([alone.rescues, rows(alone.groups), rows(alone.moreRows)], [[], runes, folded]);
  assert.deepEqual(alone.rest.map((c) => [c.label, c.id]), [[payPool().label, "PAY"], NOT_PAID]);
  assert.equal(ruleChoiceTitle(DESTRUCTION, reason, objects, ask()).note, reason);
  // With the unit named as well, it all stands beside the unit.
  const beside = ruleChoiceParts(ask(A), objects, DESTRUCTION);
  assert.deepEqual(beside.rescues.map((u) => [u.unit.objectId, u.answers.map((c) => [c.label, c.id]), rows(u.groups)]), [[A, [[`支付 1 点红色符能，${RECALLED}`, "PAY"]], runes]]);
  assert.deepEqual([beside.groups, rows(beside.moreRows), beside.rest.map((c) => [c.label, c.id])], [[], folded, [NOT_PAID]]);
});

test("灵魂折镜: a rune pays even when only one is left, and so does power in the pool", () => {
  const line = "回收一枚符文：获得控制权";
  const letGo = [LET_GO.label, "DECLINE"];
  assert.deepEqual(shown([LET_GO, mirrorRune(BLUE)], MIRROR), { units: [], runes: { [line]: row(mirrorRune, BLUE) }, buttons: [letGo] });
  assert.deepEqual(shown([LET_GO, mirrorPool, mirrorRune(RED), mirrorRune(BLUE)], MIRROR), {
    units: [],
    runes: { [line]: row(mirrorRune, RED, BLUE) },
    buttons: [letGo, [mirrorPool.label, mirrorPool.id]],
  });
});

test("units dying together each stand beside what saves them", () => {
  const choices = [glass(A), settRune(A, RED), glass(B), settRune(B, RED), GIVE_UP];
  assert.deepEqual(rescuedUnits(choices, DESTRUCTION), [A, B]);
  const saved = (unit) => ({ unit, buttons: [["摧毁OGN·077/298，让OGN·210/298休眠召回", glass(unit).id]], runes: { [`回收一枚符文，${BY_SETT}`]: [[RED, settRune(unit, RED).id]] } });
  assert.deepEqual(shown(choices), { units: [saved(A), saved(B)], runes: {}, buttons: [[`都不支付${GLASS_STAYS}`, "DECLINE"]] });
  // Alike cards are numbered in this order; a rune is never one of them.
  assert.deepEqual([...new Set(namedCards([...choices, recycle(BLUE)], objects))], [A, GLASS, LEGEND, B]);
});

/** The cards a question offers, and the buttons beside them. */
function picks(choices, kind) {
  const parts = ruleChoiceParts(plainDecline(choices, kind, objects), objects, kind);
  assert.ok(needsLayout(parts));
  assert.deepEqual([parts.rescues, parts.groups], [[], []]);
  return { cards: parts.cards.map((o) => [o.object.objectId, o.choice.id]), buttons: parts.rest.map((c) => c.label) };
}
const anywhere = () => true;

test("国王诏令 and 飓风席卷: every unit is a card, alike or not, and the table answers", () => {
  const edict = [pick(A), pick(B), pick(C)];
  assert.deepEqual(picks(edict, "KINGS_EDICT_CHOOSE_UNIT"), { cards: [[A, A], [B, B], [C, C]], buttons: [] });
  const sweep = [pick(A), pick(C), pick(THEIR_UNIT), SKIP];
  assert.deepEqual(picks(sweep, "HURRICANE_SWEEP_RETURN_UNIT"), { cards: [[A, A], [C, C], [THEIR_UNIT, THEIR_UNIT]], buttons: ["不返手"] });
  // The way out is only in the box, which waits at the edge all the same, unless a card is out of reach.
  assert.ok(askedOnTable(edict, objects, "KINGS_EDICT_CHOOSE_UNIT", anywhere));
  assert.ok(askedOnTable(sweep, objects, "HURRICANE_SWEEP_RETURN_UNIT", anywhere));
  assert.equal(askedOnTable(sweep, objects, "HURRICANE_SWEEP_RETURN_UNIT", (id) => id !== C), false);
  const title = (kind, reason) => ruleChoiceTitle(kind, reason, objects, []);
  assert.deepEqual(title("KINGS_EDICT_CHOOSE_UNIT", "选择一名不受施法者控制、尚未被选中的单位。"), { title: "选择要摧毁的单位", note: undefined, stack: true });
  assert.deepEqual(title("HURRICANE_SWEEP_RETURN_UNIT", "可以选择一名单位返回其拥有者手牌。"), { title: "选择返回手牌的单位", note: undefined, stack: true });
});

test("阿不思·菲罗斯: the units whose boons can go are cards, on the table too, and 不再消耗 is the quiet way out", () => {
  const KIND = "CONSUME_ANY_NUMBER_OF_BOONS";
  const boons = [pick(A), pick(B), pick(C), { id: "DONE", label: "不再消耗" }];
  assert.deepEqual(picks(boons, KIND), { cards: [[A, A], [B, B], [C, C]], buttons: ["不再消耗"] });
  assert.ok(askedOnTable(boons, objects, KIND, anywhere));
  // With one boon left it is asked the same way.
  assert.deepEqual(picks([pick(C), boons[3]], KIND), { cards: [[C, C]], buttons: ["不再消耗"] });
  const parts = ruleChoiceParts(boons, objects, KIND);
  const box = renderToStaticMarkup(createElement(RuleChoiceBody, { parts, paymentId: "P", paymentWindow: "RULE_REPLACEMENT", objects, onHover() {} }));
  assert.equal(/<button class="([^"]*)"[^>]*>不再消耗</.exec(box)?.[1], "btn btn--wide");
  assert.deepEqual(ruleChoiceTitle(KIND, "选择要消耗的增益，每消耗一个便召出一枚休眠符文。", objects, boons), {
    title: "选择消耗增益的单位",
    note: "每消耗一个，召出一枚休眠符文",
    stack: true,
  });
});

test("other questions that pick a card show the cards too; options that say more keep their words", () => {
  const move = (id) => ({ id: `MOVE:${id}`, label: `${objects[id].cardNo}（${id}）`, objectIds: [id] });
  assert.deepEqual(picks([move(A), move(B), move(C)], "MOVEMENT_SELECTION").cards.map(([, id]) => id), [move(A), move(B), move(C)].map((c) => c.id));
  const copy = (id) => ({ id: `COPY:${id}`, label: `复制 ${objects[id].cardNo}`, objectIds: [id] });
  assert.deepEqual(picks([copy(A), copy(C)], "ATTACHMENT_COPY_SELECTION").cards, [[A, copy(A).id], [C, copy(C).id]]);
  const remove = (id) => ({ id: `REMOVE:${id}`, label: `移除 ${objects[id].cardNo}（3 战力）`, objectIds: [id] });
  assert.deepEqual(ruleChoiceParts([remove(A), remove(C), { id: "CONFIRM", label: "确认剩余 2 个目标", objectIds: [A, C] }], objects, "TARGET_GROUP").cards, []);
});

test("a champion named with its subtitle is still that card, so a hand to discard from is all cards", () => {
  const hand = (id, i, subtitle = "") => ({ id: `HAND:${i}`, label: objects[id].cardNo + subtitle, objectIds: [id] });
  const discard = [hand(A, 0, " - 斥候"), hand(C, 1)];
  assert.deepEqual(picks(discard, "PRIVATE_HAND_DISCARD"), { cards: [[A, "HAND:0"], [C, "HAND:1"]], buttons: [] });
  const move = { id: `MOVE:${A}`, label: `${objects[A].cardNo} - 斥候（${A}）`, objectIds: [A] };
  assert.deepEqual(picks([move], "MOVEMENT_SELECTION").cards, [[A, move.id]]);
});

test("putting a removed target back says so, also when nothing else is left to do", () => {
  const restore = (id) => ({ id: `RESTORE:${id}`, label: `恢复 ${objects[id].cardNo}`, objectIds: [id] });
  const parts = (...ids) => ruleChoiceParts(ids.map(restore), objects, "TARGET_GROUP");
  assert.deepEqual([parts(A, C).cards, parts(A, C).rest.map((c) => c.label)], [[], ["恢复 OGN·210/298", "恢复 OGN·136/298"]]);
  // Two that look alike are told apart as cards, under the same words.
  const [alike] = parts(A, B).groups;
  assert.deepEqual([alike.verb, alike.options.map((o) => o.object.objectId)], ["恢复 OGN·210/298", [A, B]]);
});

test("targets to take out or to put back are buttons that say which, never bare cards beside a 确认", () => {
  // The panel as the rail draws it: the words of its buttons (a card is one too, with its face inside), and its cards.
  const panel = (...choices) => {
    const pay = { action: "PAY_COST", enabled: true, metadata: { paymentWindow: "RULE_REPLACEMENT", paymentId: "P", cost: { mana: 0, power: 0 } }, selectionSteps: [{ role: "target", choices }] };
    const html = renderToStaticMarkup(createElement(PayPanel, { prompt: { promptId: "1", candidates: [pay] }, kind: "TARGET_GROUP", objects, onHover() {} }));
    return { buttons: [...html.matchAll(/<button class="btn[^>]*>([^<]*)</g)].map((m) => m[1]), cards: html.split("choices__slot").length - 1 };
  };
  const remove = (id, might) => ({ id: `REMOVE:${id}`, label: `移除 ${objects[id].cardNo}（${might} 战力）`, objectIds: [id] });
  const restore = (id) => ({ id: `RESTORE:${id}`, label: `恢复 ${objects[id].cardNo}`, objectIds: [id] });
  // 风箱炎息 with its targets no longer in one place: the first round only takes targets out, the last only puts them back.
  assert.deepEqual(panel(remove(A, 2), remove(C, 3)), { buttons: ["移除 OGN·210/298（2 战力）", "移除 OGN·136/298（3 战力）"], cards: 0 });
  assert.deepEqual(panel(restore(A), restore(C)), { buttons: ["恢复 OGN·210/298", "恢复 OGN·136/298"], cards: 0 });
});

test("a standby area over its capacity shows the faces of the cards, numbered as on the table", () => {
  const slots = [A, B, C].map((id) => ({ ...objects[id], isFaceDown: true, damage: 0 }));
  const table = Object.fromEntries(slots.map((o) => [o.objectId, o]));
  const choices = slots.map((o, i) => ({ id: `STANDBY:${i}`, label: o.cardNo, objectIds: [o.objectId] }));
  const badges = duplicateBadges(namedCards(choices, table), table);
  assert.deepEqual([...badges], [[A, 1], [B, 2]]);
  const parts = ruleChoiceParts(choices, table, "STANDBY_CAPACITY_REDUCTION");
  const box = renderToStaticMarkup(createElement(RuleChoiceBody, { parts, paymentId: "P", paymentWindow: "RULE_REPLACEMENT", objects: table, onHover() {}, badges }));
  const cards = box.split('data-link-id="').slice(1).map((card) => [card.slice(0, card.indexOf('"')), /aria-label="([^"]*)"/.exec(card)[1], /card__badge">(\d+)/.exec(card)?.[1]]);
  assert.deepEqual(cards, [[A, "OGN·210/298", "1"], [B, "OGN·210/298", "2"], [C, "OGN·136/298", undefined]]);
  // Plain faces: neither the back nor the darkened face with the 待命 ribbon they have on the table.
  assert.equal(/card--(back|peek)/.test(box), false);
});

test("one 中娅沙漏 for several units asks which of them it saves", () => {
  const choices = [glass(A), glass(B)];
  assert.deepEqual(picks(choices, DESTRUCTION), { cards: [[A, glass(A).id], [B, glass(B).id]], buttons: [] });
  assert.deepEqual(ruleChoiceTitle(DESTRUCTION, "当前可用 0 法力、0 符能。选择先执行的摧毁替换及对象；可选支付可先发动资源技能。", objects, choices), { title: "选择要救的单位", source: GLASS });
  assert.ok(askedOnTable(choices, objects, DESTRUCTION, anywhere));
});

test("several 中娅沙漏: each unit stands beside all of them", () => {
  const line = "摧毁一个OGN·077/298，让OGN·210/298休眠召回";
  const saved = (unit) => ({ unit, buttons: [], runes: { [line]: [[GLASS, glass(unit).id], [GLASS_2, glass(unit, GLASS_2).id]] } });
  const one = [glass(A), glass(A, GLASS_2)];
  assert.deepEqual(shown(one), { units: [saved(A)], runes: {}, buttons: [] });
  assert.ok(askedOnTable(one, objects, DESTRUCTION, anywhere));
  const two = [...one, glass(B), glass(B, GLASS_2)];
  assert.deepEqual(shown(two), { units: [saved(A), saved(B)], runes: {}, buttons: [] });
  assert.equal(askedOnTable(two, objects, DESTRUCTION, anywhere), false);
});

test("莫德凯撒: the friendly units to destroy instead are cards, and destroying itself is only a button", () => {
  const choices = [sacrificeOf(A), sacrificeOf(B), sacrificeOf(C), GIVE_UP];
  const row = { unit: A, buttons: [["摧毁OGN·210/298自己", sacrificeOf(A).id]], runes: { "摧毁一名友方单位，让OGN·210/298休眠召回": [[B, sacrificeOf(B).id], [C, sacrificeOf(C).id]] } };
  assert.deepEqual(shown(choices), { units: [row], runes: {}, buttons: [["不使用", "DECLINE"]] });
  assert.ok(askedOnTable(choices, objects, DESTRUCTION, anywhere));
  // With no other unit there is nothing to click on the table.
  assert.equal(askedOnTable([sacrificeOf(A), GIVE_UP], objects, DESTRUCTION, anywhere), false);
});

test("莫德凯撒 himself never answers on the table, however few other units there are", () => {
  const clicks = (...choices) => Object.fromEntries([...answersOnTable([...choices, GIVE_UP], objects)].filter(([id]) => objects[id]));
  assert.deepEqual(clicks(sacrificeOf(A), sacrificeOf(B), sacrificeOf(C)), { [B]: sacrificeOf(B).id, [C]: sacrificeOf(C).id });
  assert.deepEqual(clicks(sacrificeOf(A), sacrificeOf(B)), { [B]: sacrificeOf(B).id });
  assert.deepEqual(clicks(sacrificeOf(A)), {});
  // Nor for the 中娅沙漏 that could save him instead.
  assert.deepEqual(clicks(glass(A), sacrificeOf(A), sacrificeOf(B)), { [GLASS]: glass(A).id, [B]: sacrificeOf(B).id });
});

test("鲜血祭坛: its runes only fill the pool, and their line says that it takes three", () => {
  const runes = [recycle(RED), recycle(BLUE), GIVE_UP];
  const line = "回收符文，每枚 +1 符能，攒够 3 点可支付鲜血祭坛";
  assert.deepEqual(shown(runes), { units: [], runes: { [line]: row(recycle, RED, BLUE) }, buttons: [NOT_PAID] });
  const paying = shown([altar, ...runes]);
  assert.deepEqual(paying.units, [{ unit: A, buttons: [["支付 3 点任意符能，鲜血祭坛休眠召回", altar.id]], runes: {} }]);
  assert.deepEqual(Object.keys(shown([settRune(A, RED), ...runes]).runes), [line]);
});

/* The runes that fill the pool: RED is ready, BLUE exhausted, so only RED can be tapped. */
const [TAP, BOTH, RECYCLE, ONLY] = ["横置符文，每枚 +1 法力", "横置并回收符文，每枚 +1 法力 +1 符能", "回收符文，每枚 +1 符能", "仅回收符文，每枚 +1 符能"];
const ONE_READY = [recycle(BLUE), tap(RED), recycle(RED)];
/** Each row by its line: what a click on a rune sends, and what right after it. */
const rows = (list) => list.map((g) => [g.verb, ...g.options.map((o) => [o.choice.id, ...(o.then ? [o.then.id] : [])])]);
const laidOut = (choices, kind, mana) => {
  const parts = ruleChoiceParts(choices, objects, kind, mana);
  assert.ok(needsLayout(parts));
  return [rows(parts.groups), rows(parts.moreRows)];
};
const [tapFirst, asItIs] = [[tap(RED).id, recycle(RED).id], [recycle(RED).id]];

test("a ready rune is tapped before it is recycled for power; recycling it as it is stays folded away, with tapping alone", () => {
  // 鲁莽的发明家, then 弹幕时间, which asks for an amount.
  const amounts = [0, 1].map((n) => ({ id: `SPEND_POWER:${n}`, label: `支付 ${n} 点任意特性符能，造成等量伤害` }));
  for (const [kind, ...answers] of [["MODE_INSTRUCTION_PAYMENT", { id: "DECLINE", label: "不支付，跳过此效果" }], ["INSTRUCTION_POWER_PAYMENT", ...amounts]])
    assert.deepEqual(laidOut([...answers, ...ONE_READY], kind, 0), [[[BOTH, tapFirst], [RECYCLE, [recycle(BLUE).id]]], [[TAP, [tap(RED).id]], [ONLY, asItIs]]]);
  // All exhausted, there is one way only.
  assert.deepEqual(laidOut([LET_GO, recycle(RED), recycle(BLUE)], "MODE_INSTRUCTION_PAYMENT", 0), [[[RECYCLE, asItIs, [recycle(BLUE).id]]], []]);
});

/* A ready rune that pays at once: tapped, then answering the same question again, which has it still. */
const tapThen = (option, rune = RED) => [tap(rune).id, option(rune).id];

test("灵魂折镜 and 嚼火者手雷: a ready rune that pays is tapped first, then come the others, and the rest is folded away", () => {
  const redRune = (rune) => ({ id: `PAY_RED:${rune}`, label: "回收炽烈符文并支付 1 点红色符能，改为打出到场上", objectIds: [rune] });
  const keep = { id: "DECLINE", label: "放弃替代，正常弃置" };
  for (const [kind, option, line, ...answers] of [
    [MIRROR, mirrorRune, "回收一枚符文：获得控制权", LET_GO, mirrorPool],
    ["FLAME_CHOMPERS_DISCARD_REPLACEMENT", redRune, "回收一枚红色符文，改为打出到场上", { id: "PAY_RED", label: "支付 1 点红色符能，改为打出到场上" }, keep],
  ]) {
    const both = [...answers, option(BLUE), option(RED)];
    assert.deepEqual(laidOut([...both, tap(RED)], kind, 0), [[[`横置并${line}`, tapThen(option)], [line, [option(BLUE).id]]], [[TAP, [tap(RED).id]], [`仅${line}`, [option(RED).id]]]]);
    // Tapped by itself, the rune still pays.
    assert.deepEqual(laidOut(both, kind, 0), [[[line, [option(BLUE).id], [option(RED).id]]], []]);
    // The only rune is a card as well, never a button.
    assert.deepEqual(laidOut([...answers, option(RED), tap(RED)], kind, 0)[0], [[`横置并${line}`, tapThen(option)]]);
  }
});

test("a ready rune that saves a unit is tapped first, beside each unit; folded away, each line names its unit", () => {
  const settOf = (unit) => (rune) => settRune(unit, rune);
  const line = `回收一枚符文，${BY_SETT}`;
  const beside = (unit) => [[`横置并${line}`, tapThen(settOf(unit))], [line, [settRune(unit, BLUE).id]]];
  const question = (...units) => [...units.flatMap((u) => [settRune(u, BLUE), settRune(u, RED)]), tap(RED), GIVE_UP];
  const drawn = (...units) => {
    const parts = ruleChoiceParts(question(...units), objects, DESTRUCTION);
    assert.deepEqual(parts.rest, [GIVE_UP], "a rune that saves a unit is never a bare button as well");
    return parts;
  };
  const one = drawn(A);
  assert.deepEqual(one.rescues.map((u) => rows(u.groups)), [beside(A)]);
  assert.deepEqual([one.groups, rows(one.moreRows)], [[], [[TAP, [tap(RED).id]], [`仅${line}`, [settRune(A, RED).id]]]]);
  const two = drawn(A, C);
  assert.deepEqual(two.rescues.map((u) => rows(u.groups)), [beside(A), beside(C)]);
  assert.deepEqual(two.moreRows.map((g) => [g.verb, g.unit?.objectId]), [[TAP, undefined], [`仅${line}`, A], [`仅${line}`, C]]);
  // Units that look alike carry their numbers there too.
  const lines = (...units) => {
    const html = renderToStaticMarkup(createElement(RuleChoiceBody, { parts: drawn(...units), objects, onHover() {}, badges: duplicateBadges(namedCards(question(...units), objects), objects) }));
    return [...html.matchAll(/<p class="small muted">([^<]*)<\/p>/g)].map((m) => m[1]);
  };
  assert.deepEqual(lines(A, B).slice(-3), [TAP, `OGN·210/298 1：仅${line}`, `OGN·210/298 2：仅${line}`]);
  assert.deepEqual(lines(A), [`横置并${line}`, line, TAP, `仅${line}`]);
  // With 鲜血祭坛 asking too, its own runes are tapped first as well.
  assert.deepEqual(rows(ruleChoiceParts([settRune(A, RED), recycle(RED), tap(RED), GIVE_UP], objects, DESTRUCTION).groups), [[`${BOTH}，攒够 3 点可支付鲜血祭坛`, tapFirst]]);
});

test("来路不明的武器: the unit stays beside its question when only other runes are left to turn into red, and is no refusal itself", () => {
  // 海克斯异常体 and 远古簇碑 make red of what a rune of another colour gives.
  const refuse = { id: "DECLINE", label: `不支付莽莽魄罗（${A}）的召回费用`, objectIds: [A] };
  const question = [recycle(BLUE), refuse];
  const parts = ruleChoiceParts(question, objects, DESTRUCTION);
  assert.deepEqual(parts.rescues.map((u) => [u.unit.objectId, u.answers, u.groups]), [[A, [], []]]);
  assert.deepEqual([rows(parts.groups), parts.rest], [[[RECYCLE, [recycle(BLUE).id]]], [refuse]]);
  assert.equal(answersOnTable(question, objects).has(A), false);
  // One that can be paid as well is laid out as before.
  const pay = { id: "PAY", label: "支付 1 点红色符能，改为移除伤害并休眠召回", objectIds: [A] };
  const both = ruleChoiceParts([pay, refuse], objects, DESTRUCTION);
  assert.deepEqual([both.rescues.map((u) => u.answers.map((c) => c.id)), both.rest], [[["PAY"]], [refuse]]);
});

test("two units under 来路不明的武器 with one ready red rune between them: no button that leaves the unit open", () => {
  const armed = (unit) => ({ id: `PAID_RECALL:${unit}:${GRANT}:RUNE:${RED}`, label: `回收红色符文 ${RED} 支付，改为移除伤害并休眠召回`, objectIds: [unit] });
  const line = "回收一枚红色符文，来路不明的武器移除伤害并休眠召回";
  const parts = ruleChoiceParts([armed(A), armed(B), tap(RED), GIVE_UP], objects, DESTRUCTION);
  assert.deepEqual(parts.rescues.map((u) => [u.answers, rows(u.groups)]), [A, B].map((unit) => [[], [[`横置并${line}`, [tap(RED).id, armed(unit).id]]]]));
  assert.deepEqual([parts.groups, parts.rest], [[], [GIVE_UP]]);
  assert.deepEqual(parts.moreRows.map((g) => [g.verb, g.unit?.objectId, g.options[0].choice.id]), [[TAP, undefined, tap(RED).id], [`仅${line}`, A, armed(A).id], [`仅${line}`, B, armed(B).id]]);
});

test("a question that takes mana has tapping first, before the pool can pay and after", () => {
  const paying = { id: "PAY:ANY", label: "支付急速：1 法力和 1 点通用符能" };
  for (const answers of [[LET_GO], [LET_GO, paying]])
    assert.deepEqual(laidOut([...answers, ...ONE_READY], "TOKEN_HASTE_PAYMENT", 1), [[[TAP, [tap(RED).id]], [BOTH, tapFirst], [RECYCLE, [recycle(BLUE).id]]], [[ONLY, asItIs]]]);
});

test("an answer names the question that has it, and the next one is asked anew whether it does", () => {
  const prompt = (paymentId, choices, paymentWindow = "RULE_REPLACEMENT") => ({ promptId: paymentId, candidates: [{ action: "PAY_COST", enabled: true, metadata: { paymentId, paymentWindow }, selectionSteps: [{ choices }] }] });
  const sent = (paymentId, id) => ({ cmdType: "PAY_COST", paymentId, paymentWindow: "RULE_REPLACEMENT", paymentChoiceIds: [id] });
  assert.deepEqual(ruleAnswer(prompt("1", [LET_GO, ...ONE_READY]), tap(RED).id), sent("1", tap(RED).id));
  assert.deepEqual(ruleAnswer(prompt("2", [LET_GO, recycle(BLUE), recycle(RED)]), recycle(RED).id), sent("2", recycle(RED).id));
  // The question is over, or another one has come up.
  assert.equal(ruleAnswer(prompt("3", [LET_GO, recycle(BLUE)]), recycle(RED).id), null);
  assert.equal(ruleAnswer(prompt("4", [recycle(RED)], "TRIGGER_COST_CONFIRMATION"), recycle(RED).id), null);
  assert.equal(ruleAnswer({ candidates: [] }, recycle(RED).id), null);
  assert.equal(ruleAnswer(null, recycle(RED).id), null);
});

test("giving up says what it gives up and what applies all the same", () => {
  const words = (...choices) => plainDecline([...choices, GIVE_UP], DESTRUCTION, objects).at(-1).label;
  const [payA, payB] = [settRune(A, RED), settRune(B, RED)];
  assert.equal(words(payA, weaponRune(RED)), "不支付");
  assert.equal(words(sacrifice), "不使用");
  // One click refuses every unit's payment, and what costs no power along with it.
  assert.equal(words(payA, payB), "都不支付");
  assert.equal(words(payA, sacrifice), "都不使用");
  // Nobody is asked about these, so refusing the rest does not keep the 中娅沙漏.
  assert.equal(words(payA, glass(A)), `不支付${GLASS_STAYS}`);
  assert.equal(words(payA, glass(A), glass(B)), `不支付${GLASS_STAYS}`);
  assert.equal(words(sacrifice, glass(A)), `不使用${GLASS_STAYS}`);
  assert.equal(words(payA, banish), "不支付，放逐仍会生效");
  assert.equal(words(payA, recall), "不支付，召回仍会生效");
  // Two 中娅沙漏 for one unit: one of them is used up, whichever it is.
  assert.equal(words(payA, glass(A), glass(A, GLASS_2)), `不支付${GLASS_STAYS}`);
  // Several effects on one unit: the first can leave the others nothing to do.
  assert.equal(words(payA, glass(A), banish), "不支付，其余效果照常处理");
  assert.equal(words(sacrifice, glass(A), hoard(A)), "不使用，其余效果照常处理");
});

test("无尽秘藏 destroyed with the rest banishes them all, itself too: nothing is called back", () => {
  // 瓶中星海 takes it, 莫德凯撒 and another unit.
  const choices = [hoard(HOARD), hoard(A), sacrificeOf(A), sacrificeOf(B), hoard(C), GIVE_UP];
  const { units, buttons } = shown(choices);
  assert.deepEqual(buttons, [["不使用，VEN·022仍会生效", "DECLINE"]]);
  assert.deepEqual(units.map((u) => [u.unit, u.buttons.at(-1)]), [
    [HOARD, ["VEN·022：将 VEN·022 进入废牌堆替换为放逐", hoard(HOARD).id]],
    [A, ["摧毁OGN·210/298自己", sacrificeOf(A).id]],
    [C, ["VEN·022：将 OGN·136/298 进入废牌堆替换为放逐", hoard(C).id]],
  ]);
});

test("a 中娅沙漏 that 发条魔灵 made a unit does not save itself: destroying it is a quiet button", () => {
  const own = glass(GLASS);
  const alone = ["摧毁OGN·077/298自己", own.id];
  // Used for itself it is destroyed in its turn, and what else there is for it may save it then: no end is told.
  assert.deepEqual(shown([own, { ...recall, id: `RECALL:${GLASS}`, objectIds: [GLASS, GLASS] }]).units[0].buttons[0], ["先用OGN·077/298自己的效果", own.id]);
  assert.equal(shown([own, settRune(GLASS, RED), GIVE_UP]).buttons[0][0], `不支付${GLASS_STAYS}`);
  // Dying with another unit, it can save that one only: this is not a pick between two units to save.
  const both = [glass(A), own];
  assert.deepEqual(shown(both).units, [
    { unit: A, buttons: [["摧毁OGN·077/298，让OGN·210/298休眠召回", glass(A).id]], runes: {} },
    { unit: GLASS, buttons: [alone], runes: {} },
  ]);
  assert.equal(ruleChoiceTitle(DESTRUCTION, undefined, objects, both).title, "单位即将被摧毁");
  assert.equal(answersOnTable([own, settRune(A, RED)], objects).has(GLASS), false);
  const box = renderToStaticMarkup(createElement(RuleChoiceBody, { parts: ruleChoiceParts(both, objects, DESTRUCTION), objects, onHover() {} }));
  assert.equal(/<button class="([^"]*)"[^>]*>摧毁OGN·077\/298自己</.exec(box)?.[1], "btn btn--wide");
});

/** The table once 发条魔灵 has made these 中娅沙漏 units. */
const asUnits = (...ids) => ({ ...objects, ...Object.fromEntries(ids.map((id) => [id, object(id, "OGN·077/298", "UNIT")])) });
const [ONE_UNIT, TWO_UNITS] = [asUnits(GLASS), asUnits(GLASS, GLASS_2)];
const ONE_DIES = [glass(GLASS, GLASS), glass(GLASS, GLASS_2)], BOTH_DIE = [...ONE_DIES, glass(GLASS_2, GLASS), glass(GLASS_2, GLASS_2)];

test("a 中娅沙漏 that is a unit, saved by itself or another one: the words tell whose effect goes first, not which one stays", () => {
  const line = (id, other) => ({
    unit: id,
    buttons: [["先用OGN·077/298自己的效果", glass(id, id).id]],
    runes: { "先用另一个OGN·077/298的效果": [[other, glass(id, other).id]] },
  });
  // 索拉卡 beside the second one is asked about only later: what is on offer never tells.
  assert.deepEqual(shown(BOTH_DIE, DESTRUCTION, TWO_UNITS).units, [line(GLASS, GLASS_2), line(GLASS_2, GLASS)]);
  for (const onTable of [ONE_UNIT, TWO_UNITS]) assert.deepEqual(shown(ONE_DIES, DESTRUCTION, onTable).units, [line(GLASS, GLASS_2)]);
  assert.deepEqual(shown([glass(A), ...ONE_DIES], DESTRUCTION, TWO_UNITS).units[1], line(GLASS, GLASS_2));
});

test("another unit is saved for sure, the 中娅沙漏 used for it not always destroyed if that is a unit", () => {
  // RadSimultaneousDestructionFaqTests: 索拉卡 comes back, and so may the 中娅沙漏.
  const saves = "让OGN·210/298休眠召回", uses = `先用OGN·077/298的效果，${saves}`;
  assert.deepEqual(shown([glass(A), glass(GLASS)], DESTRUCTION, ONE_UNIT).units.map((u) => u.buttons[0][0]), [uses, "摧毁OGN·077/298自己"]);
  assert.deepEqual(shown([glass(A), glass(A, GLASS_2)], DESTRUCTION, ONE_UNIT).units[0].runes, {
    [uses]: [[GLASS, glass(A).id]],
    [`摧毁一个OGN·077/298，${saves}`]: [[GLASS_2, glass(A, GLASS_2).id]],
  });
});

test("a click on a plain 中娅沙漏 uses it up, also for one that is a unit; on a unit it might save that one instead", () => {
  const clicks = (choices, onTable) => [...answersOnTable(choices, onTable)].filter(([id]) => objects[id]);
  assert.deepEqual(clicks(ONE_DIES, ONE_UNIT), [[GLASS_2, glass(GLASS, GLASS_2).id]]);
  for (const choices of [ONE_DIES, BOTH_DIE]) assert.deepEqual(clicks(choices, TWO_UNITS), []);
});

test("other questions keep their own words for giving up", () => {
  const haste = [{ id: "PAY:ANY", label: "支付急速：1 法力和 1 点通用符能" }, { id: "DECLINE", label: "不支付急速" }];
  assert.deepEqual(plainDecline(haste, "TOKEN_HASTE_PAYMENT", objects), haste);
  assert.equal(needsLayout(ruleChoiceParts(haste, objects, "TOKEN_HASTE_PAYMENT")), false);
});

test("a card on the table answers only when a single option names it", () => {
  // 弹幕时间: one rune can be tapped or recycled, the other is tapped already.
  const runes = answersOnTable([{ id: "SPEND_POWER:0", label: "支付 0 点任意特性符能，造成等量伤害" }, tap(RED), recycle(RED), recycle(BLUE)], objects);
  assert.deepEqual([runes.has(RED), runes.get(BLUE)], [false, recycle(BLUE).id]);
  // One 中娅沙漏 for two units: each unit answers for itself, the 中娅沙漏 for neither.
  const units = answersOnTable([glass(A), glass(B)], objects);
  assert.deepEqual([units.get(A), units.get(B), units.has(GLASS)], [glass(A).id, glass(B).id, false]);
});

/* Paying by colour: the lower and the upper half of what one number can still be. */
const half = (bucket, min, max, lo, hi) => ({ id: `QUANTITY:SPELL:1:EFFECT:INSTRUCTION_POWER_ALLOCATION%3A${encodeURIComponent(bucket)}:${min}:${max}:${lo}:${hi}`, label: `${lo}–${hi}`, objectIds: ["SPELL"] });
const back = { id: "CANCEL_INSTRUCTION_POWER_ALLOCATION", label: "返回支付菜单，不扣除资源" };
const asked = (...choices) => quantityChoice({ candidates: [{ action: "PAY_COST", enabled: true, metadata: { paymentWindow: "RULE_REPLACEMENT", paymentId: "P" }, selectionSteps: [{ choices }] }] });

test("a number is asked once, and only the rounds that narrow it answer themselves", () => {
  const pick = (q, value, promptId) => {
    assert.ok(answerRound(q, promptId));
    aimQuantity(q, value);
  };
  const total = asked(half("TOTAL", 0, 3, 0, 1), half("TOTAL", 0, 3, 2, 3), back);
  pick(total, 2, "1");
  // The half sent comes back as the next round's range: it follows the pick, and the box still shows 0–3.
  const narrower = asked(half("TOTAL", 2, 3, 2, 2), half("TOTAL", 2, 3, 3, 3), back);
  const followed = followedQuantity(narrower);
  assert.deepEqual([followed.value, followed.from, followed.to], [2, 0, 3]);
  assert.ok(answerRound(narrower, "2"));
  assert.equal(followedQuantity(narrower), null);
  // Two of the first colour out of a total of 2; after a rewind the total is 3, and that colour takes 1 or 2.
  pick(asked(half("red", 0, 2, 0, 1), half("red", 0, 2, 2, 2), back), 2, "3");
  assert.equal(followedQuantity(asked(half("red", 1, 2, 1, 1), half("red", 1, 2, 2, 2), back)), null);
  // A refused answer leaves nothing to follow, and the round can be answered again.
  pick(total, 2, "4");
  forgetQuantity();
  assert.equal(followedQuantity(narrower), null);
  assert.ok(answerRound(total, "4"));
});

test("paying by colour asks for plain numbers, and every step can go back", () => {
  const BARRAGE = "INSTRUCTION_POWER_PAYMENT";
  const total = asked(half("TOTAL", 0, 3, 0, 1), half("TOTAL", 0, 3, 2, 3), back);
  assert.deepEqual([total.min, total.max, total.back], [0, 3, back.id]);
  assert.equal(halfFor(total, 2).id, half("TOTAL", 0, 3, 2, 3).id);
  // Spread damage has nothing to go back to, and an option of any other kind is no number.
  assert.equal(asked(half("TOTAL", 0, 1, 0, 0), half("TOTAL", 0, 1, 1, 1)).back, undefined);
  assert.equal(asked({ id: "CONFIRM_INSTRUCTION_POWER_ALLOCATION", label: "确认分配并支付" }, back), null);

  assert.deepEqual(quantityWords("选择此次支付的符能总量；确认分配前不扣除资源。"), { title: "按颜色分配，共支付几点" });
  assert.deepEqual(quantityWords("此次共支付 3 点符能：选择其中使用的红色符能数量；确认分配前不扣除资源。"), { title: "其中几点用红色符能", note: "共支付 3 点" });
  assert.deepEqual(quantityWords("此次固定支付 2 点符能：选择其中使用的通用符能数量；确认前不扣除资源。"), { title: "其中几点用通用符能", note: "共支付 2 点" });
  // Power turned into mana by colour (海克斯异常体): the button 0 says by itself that none of it goes.
  assert.deepEqual(quantityWords("选择转为法力的通用符能数量（0 表示保留）。"), { title: "几点通用符能转为法力" });
  assert.deepEqual(quantityWords("为 冷面摆渡人 分配伤害；剩余 5 点，每名目标至少 1 点。"), { title: "为 冷面摆渡人 分配伤害", note: "剩余 5 点，每名目标至少 1 点。" });

  const words = (reason) => ruleChoiceTitle(BARRAGE, reason, objects, []);
  assert.deepEqual(words("结算此指令：支付任意数量的符能，随后造成等量伤害；可支付 0 或先获得资源。"), { title: "支付几点符能", note: "付几点，就造成几点伤害", stack: true });
  assert.deepEqual(words("确认支付 3 点符能：通用符能 1、红色符能 2。"), { title: "确认支付 3 点符能", note: "通用符能 1、红色符能 2", stack: true });
  assert.deepEqual(plainDecline([back], BARRAGE, objects), [{ ...back, label: "返回" }]);
});

test("a trigger that plays its own card out of the trash names the card and what it will cost, a plain cost only the card", () => {
  const stack = [{ stackItemId: "T-1", sourceObjectId: "MENDER" }, { stackItemId: "T-2", sourceObjectId: "OTHER" }];
  const asked = (reason) => triggerCostTitle({ paymentId: "TRIGGER-WARD:T-1", paymentChoices: [{ id: "PAY", label: "确认打出", reason }, { id: "DECLINE", label: "放弃此效果" }] }, stack);
  assert.deepEqual(asked("确认从废牌堆打出此牌，或放弃。结算打出时以 0 法力和 1 点黄色符能为基础费用。"), { title: "是否从废牌堆打出", note: "结算时以 1 点黄色符能为基础费用。", source: "MENDER" });
  assert.equal(asked("确认从废牌堆打出此牌，或放弃。结算打出时以 1 法力和 2 点红色符能为基础费用。").note, "结算时以 1 法力和 2 点红色符能为基础费用。");
  assert.deepEqual(asked("服务端支付候选"), { title: "支付费用", source: "MENDER" });
});
