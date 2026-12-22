// Run from clients/web with node --test scripts/ruleChoice.test.mjs. Vite resolves the app's TypeScript imports.
import { strict as assert } from "node:assert";
import { test } from "node:test";
import { runnerImport } from "vite";

const load = async (file) => (await runnerImport(file, { configFile: false })).module;
const { answersOnTable, needsLayout, plainDecline, rescuedUnits, ruleChoiceParts, ruleChoiceTitle } = await load("./src/game/ruleChoice.ts");

/* A small table: two of my units, my runes, the legend 腕豪, and one rune of the other player. */
const object = (objectId, cardNo, type, controllerId = "甲") => ({ objectId, cardNo, controllerId, tags: [`CARD_TYPE:${type}`] });
const [A, B] = ["甲-MAIN-OGN-210-298-01", "甲-MAIN-OGN-210-298-02"];
const LEGEND = "甲-LEGEND-OGN-269-298-01";
const FIELD = "甲-BATTLEFIELD-UNL-206-219-01";
const GLASS = "甲-MAIN-OGN-077-298-05";
const [RED, BLUE] = ["甲-RUNE-UNL-R01-01", "甲-RUNE-UNL-R03-02"];
const THEIR_RED = "乙-RUNE-UNL-R01-01";
const objects = Object.fromEntries(
  [
    object(A, "OGN·210/298", "UNIT"),
    object(B, "OGN·210/298", "UNIT"),
    object(LEGEND, "OGN·269/298", "LEGEND"),
    object(FIELD, "UNL-206/219", "BATTLEFIELD"),
    object(GLASS, "OGN·077/298", "EQUIPMENT"),
    object(RED, "UNL-R01", "RUNE"),
    object(BLUE, "UNL-R03", "RUNE"),
    object(THEIR_RED, "UNL-R01", "RUNE", "乙"),
  ].map((o) => [o.objectId, o]),
);

/* The options as the server words them. The pool shows only in which of them it offers. */
const sett = (unit, pay, text) => ({ id: `SETT:${unit}:${LEGEND}:${pay}`, label: `莽莽魄罗（${unit}）：${text}，休眠腕豪并消耗增益召回`, objectIds: [unit, LEGEND] });
const settRune = (unit, rune) => sett(unit, `RUNE:${rune}`, `回收符文 ${rune} 支付`);
const GRANT = "AB12".repeat(16);
const weaponRune = (rune) => ({ id: `PAID_RECALL:${A}:${GRANT}:RUNE:${rune}`, label: `回收红色符文 ${rune} 支付，改为休眠召回（保留伤害）`, objectIds: [A] });
const weaponPool = { id: `PAID_RECALL:${A}:${GRANT}`, label: "支付 1 点红色符能，改为休眠召回（保留伤害）", objectIds: [A] };
const mirrorRune = (rune) => ({ id: `PAY:RUNE:${rune}`, label: `回收符文 ${rune}，支付 1 点符能：获得控制权`, objectIds: [rune] });
const mirrorPool = { id: "PAY:TRAIT:red", label: "支付 1 点红色符能：获得控制权" };
const recycle = (rune) => ({ id: `RECYCLE_RUNE:${rune}`, label: "回收符文获得 1 点符能，之后继续选择", objectIds: [rune] });
const altar = { id: `ALTAR:${A}:${FIELD}`, label: `莽莽魄罗（${A}）：支付 3 点任意符能，鲜血祭坛休眠召回`, objectIds: [A, FIELD] };
const glass = (unit) => ({ id: `GEAR:${unit}:${GLASS}`, label: `莽莽魄罗（${unit}）：由中娅沙漏（${GLASS}）替换，摧毁沙漏并休眠召回`, objectIds: [unit, GLASS] });
const tap = (rune) => ({ id: `TAP_RUNE:${rune}`, label: "横置符文获得 1 法力，之后继续选择", objectIds: [rune] });
const sacrifice = { id: `SACRIFICE_RECALL:${A}:${B}`, label: `摧毁友方单位 ${B}，移除 ${A} 的伤害并休眠召回（此技能每回合限一次）`, objectIds: [A, B] };
const banish = { id: `BANISH:${A}:0`, label: `莽莽魄罗（${A}）：应用 乙 的惩戒效果，改为放逐`, objectIds: [A] };
const recall = { id: `RECALL:${A}`, label: `莽莽魄罗（${A}）：应用本回合效果，移除伤害并休眠召回`, objectIds: [A, A] };
const GIVE_UP = { id: "DECLINE", label: "不使用可选替换；仍需执行适用的强制替换" };
const LET_GO = { id: "DECLINE", label: "不支付：尝试无效化该法术" };

const DESTRUCTION = "DESTRUCTION_REPLACEMENT";
const MIRROR = "OPTIONAL_SPELL_CONTROL_PAYMENT";

/** The question laid out: each unit beside its buttons and its rune rows, then the rows and buttons for them all. */
function shown(choices, kind = DESTRUCTION) {
  const parts = ruleChoiceParts(plainDecline(choices, kind, objects), objects, kind);
  // Laid out, so every option is offered as it is; the pool is never weighed against a cost.
  assert.ok(needsLayout(parts));
  const rows = (groups) => Object.fromEntries(groups.map((g) => [g.verb, g.options.map((o) => [o.object.objectId, o.choice.id])]));
  const buttons = (list) => list.map((c) => [c.label, c.id]);
  return { units: parts.rescues.map((r) => ({ unit: r.unit.objectId, buttons: buttons(r.answers), runes: rows(r.groups) })), runes: rows(parts.groups), buttons: buttons(parts.rest) };
}
/** A rune row: every rune answers with the option that recycles it. */
const row = (option, ...runes) => runes.map((r) => [r, option(r).id]);
const NOT_PAID = ["不支付", "DECLINE"];
/** The card catalog is not loaded here, so a card goes by its number. */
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

test("来路不明的武器, pool empty: a red rune pays, and the line says when it is the other player's", () => {
  const line = "回收一枚红色符文，来路不明的武器将其召回，保留伤害";
  assert.deepEqual(shown([weaponRune(RED), GIVE_UP]), { units: [{ unit: A, buttons: [], runes: { [line]: row(weaponRune, RED) } }], runes: {}, buttons: [NOT_PAID] });
  assert.deepEqual(shown([weaponRune(THEIR_RED), GIVE_UP]).units[0].runes, { [`对手${line}`]: row(weaponRune, THEIR_RED) });
});

test("来路不明的武器, red power in the pool: it can pay instead", () => {
  const [{ buttons }] = shown([weaponPool, weaponRune(RED), GIVE_UP]).units;
  assert.deepEqual(buttons, [["支付 1 点红色符能，来路不明的武器将其召回，保留伤害", weaponPool.id]]);
});

test("the weapon's controller is asked beside the unit; with the rune already chosen the pool may be empty", () => {
  const ask = [{ id: "PAY", label: "支付 1 点红色符能，改为休眠召回", objectIds: [A] }, { id: "DECLINE", label: "不支付召回费用" }];
  assert.deepEqual(shown(ask), { units: [{ unit: A, buttons: [["支付 1 点红色符能，改为休眠召回", "PAY"]], runes: {} }], runes: {}, buttons: [NOT_PAID] });
  const reason = "是否支付来路不明的武器授予的召回费用？";
  assert.equal(ruleChoiceTitle(DESTRUCTION, reason, objects, ask).note, reason);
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
  const saved = (unit) => ({ unit, buttons: [["由中娅沙漏替换，摧毁沙漏并休眠召回", glass(unit).id]], runes: { [`回收一枚符文，${BY_SETT}`]: [[RED, settRune(unit, RED).id]] } });
  assert.deepEqual(shown(choices), { units: [saved(A), saved(B)], runes: {}, buttons: [[`都不支付${GLASS_STAYS}`, "DECLINE"]] });
});

test("鲜血祭坛: its runes only fill the pool, and their line says that it takes three", () => {
  const runes = [recycle(RED), recycle(BLUE), GIVE_UP];
  const line = "回收符文，每枚 +1 符能，攒够 3 点可支付鲜血祭坛";
  assert.deepEqual(shown(runes), { units: [], runes: { [line]: row(recycle, RED, BLUE) }, buttons: [NOT_PAID] });
  const paying = shown([altar, ...runes]);
  assert.deepEqual(paying.units, [{ unit: A, buttons: [["支付 3 点任意符能，鲜血祭坛休眠召回", altar.id]], runes: {} }]);
  assert.deepEqual(Object.keys(shown([settRune(A, RED), ...runes]).runes), [line]);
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
});

test("other questions keep their own words for giving up", () => {
  const haste = [{ id: "PAY:ANY", label: "支付急速：1 法力和 1 点通用符能" }, { id: "DECLINE", label: "不支付急速" }];
  assert.deepEqual(plainDecline(haste, "TOKEN_HASTE_PAYMENT", objects), haste);
  assert.equal(needsLayout(ruleChoiceParts(haste, objects, "TOKEN_HASTE_PAYMENT")), false);
});

test("a card on the table answers only when a single option names it", () => {
  // 弹幕时间: one rune can be tapped or recycled, the other is tapped already.
  const runes = answersOnTable([{ id: "SPEND_POWER:0", label: "支付 0 点任意特性符能，造成等量伤害" }, tap(RED), recycle(RED), recycle(BLUE)]);
  assert.deepEqual([runes.has(RED), runes.get(BLUE)], [false, recycle(BLUE).id]);
  // One 中娅沙漏 for two units: each unit answers for itself, the 中娅沙漏 for neither.
  const units = answersOnTable([glass(A), glass(B)]);
  assert.deepEqual([units.get(A), units.get(B), units.has(GLASS)], [glass(A).id, glass(B).id, false]);
});

test("弹幕时间: the steps of paying by colour show the server's sentence, which says how much is paid", () => {
  const note = (reason) => ruleChoiceTitle("INSTRUCTION_POWER_PAYMENT", reason, objects, []).note;
  assert.equal(note("结算此指令：支付任意数量的符能，随后造成等量伤害；可支付 0 或先获得资源。"), "付几点，就造成几点伤害");
  const steps = ["选择此次支付的符能总量；确认分配前不扣除资源。", "此次共支付 3 点符能：选择其中使用的红色符能数量；确认分配前不扣除资源。", "确认支付 3 点符能：通用符能 1、红色符能 2。"];
  assert.deepEqual(steps.map(note), steps);
});
