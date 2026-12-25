// Run from clients/web with node --test scripts/payment.test.mjs. Vite resolves the app's TypeScript imports.
// What a payment asked for by the server lacks, the runes that make it up, and the box that offers it, drawn without a browser.
import { strict as assert } from "node:assert";
import { test } from "node:test";
import { createElement } from "react";
import { renderToStaticMarkup } from "react-dom/server";
import { runnerImport } from "vite";

const deaf = { addEventListener() {} };
Object.assign(globalThis, deaf, {
  window: globalThis,
  document: { ...deaf, querySelector: () => null, documentElement: { dataset: {} } },
  location: new URL("http://127.0.0.1/"),
  matchMedia: () => ({ ...deaf, matches: false }),
});
const load = async (path) => (await runnerImport(path, { configFile: false })).module;
const { duePayment, payCommands, recycledFor, runesInWords, stillShort, swapRune } = await load("./src/ui/table/payment.ts");
const { PayPanel } = await load("./src/ui/table/PayPanel.tsx");
const { decide } = await load("./src/ai/policy.ts");

const [SKILL, WARD, MIGHTY, TEMPERED] = ["TRIGGER_COST_CONFIRMATION", "TRIGGER_TARGET_COST", "MIGHTY_SKILL_COST", "TEMPERED_EQUIPMENT_PAYMENT"];
const recycle = (id) => `RECYCLE_RUNE:${id}`;
const tap = (id) => `TAP_RUNE:${id}`;
const list = (ids) => ids.map((id) => ({ id, label: id }));

/**
 * The runes on the table, named by color and number ("blue1"); those in `ready` are not tapped yet. `offered` are the ones
 * the server lets the payment recycle, with a step for each power the pool lacks (`steps`).
 */
function asked({ window = SKILL, cost, pool = {}, runes = [], ready = [], offered = runes, steps = 0, answers = ["PAY", "DECLINE"], skills = [], experience = 0 }) {
  const trait = (id) => id.replace(/\d+$/, "");
  const objects = Object.fromEntries(runes.map((id) => [id, { objectId: id, cardNo: "OGN·089/298", tags: ["CARD_TYPE:RUNE", `COLOR:${trait(id)}`], isExhausted: !ready.includes(id), ownerId: "甲" }]));
  const resources = [...ready.map(tap), ...offered.map(recycle)];
  const candidates = [
    {
      action: "PAY_COST",
      enabled: true,
      metadata: { paymentId: "P", paymentWindow: window, cost: { mana: 0, power: 0, powerByTrait: {}, ...cost }, paymentChoices: list(answers), paymentResourceChoices: list(resources), serverPaymentState: "PENDING" },
      selectionSteps: [{ role: "target", choices: list(answers) }, ...Array.from({ length: steps }, () => ({ role: "target", choices: list(window === MIGHTY ? resources : offered.map(recycle)) }))],
    },
    { action: "RECYCLE_RUNE", enabled: runes.length > 0, sources: list(runes) },
    ...skills.map((action) => ({ action, enabled: true, sources: list(["LEGEND"]) })),
  ];
  const prompt = { promptId: "p", actionable: true, candidates };
  const player = { id: "甲", experience, objects, runePool: { mana: 0, power: 0, untypedPower: 0, powerByTrait: {}, ...pool } };
  const due = duePayment(prompt, player, objects);
  const recycled = recycledFor(due);
  return {
    due,
    recycled: recycled.map((id) => id.slice(13)),
    short: stillShort(due, recycled),
    words: runesInWords(due, recycled),
    commands: payCommands(due, [answers[0]], recycled),
    html: renderToStaticMarkup(createElement(PayPanel, { prompt, objects, player, onHover: () => {} })),
    computer: decide(prompt, { players: { 甲: player }, timing: { turnPlayerId: "甲" } }, "甲", "normal").map((o) => o.cmd),
  };
}
const choices = (cmd) => cmd.paymentChoiceIds;

test("one power of a color takes one rune of that color, a tapped one before a ready one", () => {
  // 艾娃: the window counts the blue power in the whole.
  const ava = asked({ cost: { power: 1, powerByTrait: { blue: 1 } }, runes: ["blue1", "blue2", "red1"], ready: ["blue1"], offered: ["blue2", "blue1"], steps: 1 });
  assert.deepEqual(ava.recycled, ["blue2"]);
  assert.equal(ava.words, "回收 1 枚蓝色符文");
  assert.deepEqual(ava.commands, [{ cmdType: "PAY_COST", paymentId: "P", paymentWindow: SKILL, paymentChoiceIds: ["PAY", "RECYCLE_RUNE:blue2"] }]);
  assert.match(ava.html, /回收 1 枚蓝色符文并支付 1 蓝色符能/);
  assert.doesNotMatch(ava.html, /只能选择放弃/);
  assert.deepEqual(ava.computer.map(choices), [["PAY", "RECYCLE_RUNE:blue2"], ["DECLINE"]]);
});

test("power of another color in the pool does not cover it", () => {
  const red = { power: 1, powerByTrait: { red: 1 } };
  const skill = { cost: { power: 1, powerByTrait: { blue: 1 } }, runes: ["blue1"], steps: 1 };
  assert.deepEqual(asked({ ...skill, pool: red }).recycled, ["blue1"]);
  assert.match(asked({ ...skill, pool: red }).html, /法力池：0 法力，1 红色符能/);
  // Power of any color does, and so does its own.
  for (const pool of [{ power: 1, untypedPower: 1 }, { power: 1, powerByTrait: { blue: 1 } }]) {
    const covered = asked({ ...skill, pool, offered: [], steps: 0 });
    assert.deepEqual([covered.recycled, covered.short, choices(covered.commands[0])], [[], "", ["PAY"]]);
  }
});

test("power of any color takes any runes, as many as the pool lacks", () => {
  // 能量枢纽: four, with one in the pool.
  const hub = asked({ cost: { power: 4 }, pool: { power: 1, powerByTrait: { green: 1 } }, runes: ["red1", "blue1", "yellow1", "green1"], steps: 3 });
  assert.deepEqual(hub.recycled, ["red1", "blue1", "yellow1"]);
  assert.match(hub.html, /回收 1 枚红色、1 枚蓝色、1 枚黄色符文并支付 4 符能/);
});

test("one of a color and one of any never take the same rune twice, nor two of the wrong color", () => {
  // 便携传送门 aimed at 法盾: 1 orange in the whole of 2.
  const portal = { cost: { power: 2, powerByTrait: { orange: 1 } }, steps: 2 };
  assert.deepEqual(asked({ ...portal, runes: ["red1", "red2", "orange1"] }).recycled, ["red1", "orange1"]);
  assert.deepEqual(asked({ ...portal, runes: ["orange1", "orange2"] }).recycled, ["orange1", "orange2"]);
  const reds = asked({ ...portal, runes: ["red1", "red2"] });
  assert.deepEqual([reds.recycled.length, reds.short], [1, "橙色符能还差 1 点"]);
  // The other window names the two apart.
  assert.deepEqual(asked({ window: WARD, cost: { power: 1, powerByTrait: { orange: 1 } }, runes: ["red1", "red2", "orange1"], steps: 2 }).recycled, ["red1", "orange1"]);
});

test("mana is tapped for first, from the rune that is recycled anyway", () => {
  // 不朽凤凰: 1 mana and 1 red.
  const cost = { mana: 1, power: 1, powerByTrait: { red: 1 } };
  const one = asked({ cost, runes: ["blue1", "red1"], ready: ["blue1", "red1"], offered: ["red1"], steps: 1 });
  assert.deepEqual(choices(one.commands[0]), ["TAP_RUNE:red1", "PAY", "RECYCLE_RUNE:red1"]);
  assert.match(one.html, /横置 1 枚符文，回收 1 枚红色符文并支付 1 法力 \+ 1 红色符能/);
  // 禁忌秘术 from the graveyard: 1 mana and 2 red, which its window names apart from the power of any color.
  const arcana = asked({ window: WARD, cost: { mana: 1, powerByTrait: { red: 2 } }, runes: ["red1", "red2", "blue1"], ready: ["red1"], offered: ["red2", "red1"], steps: 2 });
  assert.deepEqual(choices(arcana.commands[0]), ["TAP_RUNE:red1", "PAY", "RECYCLE_RUNE:red2", "RECYCLE_RUNE:red1"]);
  assert.match(arcana.html, /回收 2 枚红色符文并支付 1 法力 \+ 2 红色符能/);
});

test("only a payment that cannot be made says so, with what is missing", () => {
  const cost = { mana: 2, power: 1, powerByTrait: { blue: 1 } };
  const none = asked({ cost, runes: ["red1"], ready: ["red1"], offered: [] });
  assert.equal(none.short, "法力还差 1 点，蓝色符能还差 1 点");
  assert.match(none.html, /只能选择放弃/);
  assert.match(none.html, /<button class="btn btn--wide btn--primary" disabled="">/);
  assert.deepEqual(none.computer.map(choices), [["DECLINE"]]);
  // A legend or an item that makes power may still do it.
  assert.match(asked({ cost, runes: [], skills: ["LEGEND_ACT"] }).html, /先用技能补上，或者放弃/);
  assert.equal(asked({ window: WARD, cost: { experience: 2 }, experience: 1 }).short, "经验还差 1 点");
});

test("power kept for equipment counts where the server counts it", () => {
  const kept = { equipmentOnlyPower: 1 };
  const portal = { cost: { power: 2, powerByTrait: { orange: 1 } }, pool: kept, runes: ["red1", "red2"] };
  // 便携传送门 is equipment: one step for two power.
  assert.deepEqual([asked({ ...portal, steps: 1 }).recycled, asked({ ...portal, steps: 1 }).short], [["red1"], ""]);
  // A unit's skill has a step for each.
  assert.deepEqual(asked({ ...portal, runes: ["red1", "orange1"], steps: 2 }).recycled, ["red1", "orange1"]);
  assert.equal(asked({ window: WARD, cost: { power: 1 }, pool: kept }).short, "符能还差 1 点");
});

test("the player swaps the runes to recycle, and the button says which go", () => {
  const { due } = asked({ cost: { power: 2, powerByTrait: { blue: 1 } }, runes: ["blue1", "blue2", "red1", "red2"], steps: 2 });
  const swap = (chosen, id) => swapRune(due, chosen.map(recycle), recycle(id)).map((x) => x.slice(13));
  const auto = recycledFor(due).map((id) => id.slice(13));
  assert.deepEqual(auto, ["blue1", "blue2"]);
  // Another color goes for the one of any color; one of the same color takes the place of its like.
  assert.deepEqual(swap(auto, "red1").sort(), ["blue1", "red1"]);
  assert.deepEqual(swap(["blue1", "red1"], "red2").sort(), ["blue1", "red2"]);
  assert.deepEqual(swap(["blue1", "red1"], "blue2").sort(), ["blue2", "red1"]);
  // One taken out gives way to the next, and there is always enough.
  assert.deepEqual(swap(["blue1", "red1"], "blue1").sort(), ["blue2", "red1"]);
  assert.equal(runesInWords(due, ["RECYCLE_RUNE:red1", "RECYCLE_RUNE:blue1"]), "回收 1 枚蓝色、1 枚红色符文");
  // The only blue rune stays.
  const only = asked({ cost: { power: 2, powerByTrait: { blue: 1 } }, runes: ["blue1", "red1", "red2"], steps: 2 });
  assert.deepEqual(swapRune(only.due, only.recycled.map(recycle), recycle("blue1")), only.recycled.map(recycle));
  assert.equal((only.html.match(/type="checkbox"/g) ?? []).length, 3);
  assert.equal((only.html.match(/disabled="" checked=""|checked="" disabled=""/g) ?? []).length, 1);
});

test("runes that are all alike are not laid out to choose from", () => {
  const cost = { power: 1, powerByTrait: { blue: 1 } };
  assert.doesNotMatch(asked({ cost, runes: ["blue1", "blue2"], steps: 1 }).html, /checkbox/);
  assert.match(asked({ cost, runes: ["blue1", "blue2"], ready: ["blue1"], steps: 1 }).html, /（已横置）/);
});

test("菲奥娜 is paid with a yellow rune out of all that are offered, in words that name the color", () => {
  const cost = { powerByTrait: { yellow: 1 } };
  const runes = ["red1", "yellow1", "yellow2"];
  const fiora = asked({ window: MIGHTY, cost, runes, ready: ["yellow1"], steps: 4, answers: ["SPEND_POWER:yellow:1", "DECLINE"] });
  assert.deepEqual(choices(fiora.commands[0]), ["SPEND_POWER:yellow:1", "RECYCLE_RUNE:yellow2"]);
  assert.match(fiora.html, /回收 1 枚黄色符文并支付 1 黄色符能/);
  assert.deepEqual(choices(fiora.computer[0]), ["SPEND_POWER:yellow:1", "RECYCLE_RUNE:yellow2"]);
  const paid = asked({ window: MIGHTY, cost, runes, pool: { power: 1, powerByTrait: { yellow: 1 } }, steps: 3, answers: ["SPEND_POWER:yellow:1", "DECLINE"] });
  assert.deepEqual(choices(paid.commands[0]), ["SPEND_POWER:yellow:1"]);
});

test("百炼 takes no runes in its payment, so they are recycled ahead of it", () => {
  const tempered = { window: TEMPERED, cost: { mana: 1, powerByTrait: { red: 1 } }, runes: ["red1", "blue1"], ready: ["red1"], offered: [], answers: ["PAY", "UNABLE_TO_PAY"] };
  const pay = { cmdType: "PAY_COST", paymentId: "P", paymentWindow: TEMPERED };
  const asks = asked(tempered);
  assert.deepEqual(asks.commands, [
    { cmdType: "TAP_RUNE", sourceObjectId: "red1", sourceObjectIds: ["red1"] },
    { cmdType: "RECYCLE_RUNE", sourceObjectId: "red1", sourceObjectIds: ["red1"] },
    { ...pay, paymentChoiceIds: ["PAY"] },
  ]);
  // The computer goes a step at a time, asked again after each.
  assert.deepEqual(asks.computer, [asks.commands[0], { ...pay, paymentChoiceIds: ["UNABLE_TO_PAY"] }]);
  // Being unable to pay stays open when it is so.
  const poor = asked({ ...tempered, runes: ["blue1"], ready: ["blue1"] });
  assert.deepEqual(poor.computer.map(choices), [["UNABLE_TO_PAY"]]);
  assert.match(poor.html, /<button class="btn btn--wide">UNABLE_TO_PAY<\/button>/);
  // Its cost is that of equipment.
  assert.equal(asked({ ...tempered, cost: { powerByTrait: { red: 1 } }, runes: [], ready: [], pool: { equipmentOnlyPower: 1 } }).short, "");
});
