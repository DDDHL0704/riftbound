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
const { duePayment, payCommand, pickedShort, runesInWords, toggleRune } = await load("./src/ui/table/payment.ts");
const { PayPanel } = await load("./src/ui/table/PayPanel.tsx");
const { decide } = await load("./src/ai/policy.ts");

const [SKILL, WARD, MIGHTY, TEMPERED] = ["TRIGGER_COST_CONFIRMATION", "TRIGGER_TARGET_COST", "MIGHTY_SKILL_COST", "TEMPERED_EQUIPMENT_PAYMENT"];
const recycle = (id) => `RECYCLE_RUNE:${id}`;
const tap = (id) => `TAP_RUNE:${id}`;
const list = (ids) => ids.map((id) => ({ id, label: id }));

/**
 * The runes on the table, named by color and number ("blue1"); those in `ready` are not tapped yet. `offered` are the ones
 * the server lets the payment recycle. `mana` and `power` are how many it says to tap and recycle, `payable` whether the
 * first so many pay it, and `pool` what may go into it; the player's own pool, which the page is not to go by, is empty.
 */
function asked({ window = SKILL, cost, mana = 0, power = 0, payable = true, pool = {}, runes = [], ready = [], offered = runes, answers = ["PAY", "DECLINE"], skills = [], experience = 0 }) {
  const trait = (id) => id.replace(/\d+$/, "");
  const objects = Object.fromEntries(runes.map((id) => [id, { objectId: id, cardNo: "OGN·089/298", tags: ["CARD_TYPE:RUNE", `COLOR:${trait(id)}`], isExhausted: !ready.includes(id), ownerId: "甲" }]));
  const resources = [...ready.map(tap), ...offered.map(recycle)];
  const metadata = {
    paymentId: "P",
    paymentWindow: window,
    cost: { mana: 0, power: 0, powerByTrait: {}, ...cost },
    missingMana: mana,
    missingPower: power,
    payable,
    usablePool: { mana: 0, power: 0, powerByTrait: {}, ...pool },
    paymentChoices: list(answers),
    paymentResourceChoices: list(resources),
    paymentResourcePowerByChoice: Object.fromEntries(offered.map((id) => [recycle(id), { power: 1, trait: trait(id) }])),
    serverPaymentState: "PENDING",
  };
  const candidates = [
    { action: "PAY_COST", enabled: true, metadata, selectionSteps: [{ role: "target", choices: list(answers) }] },
    { action: "RECYCLE_RUNE", enabled: runes.length > 0, sources: list(runes) },
    ...skills.map((action) => ({ action, enabled: true, sources: list(["LEGEND"]) })),
  ];
  const prompt = { promptId: "p", actionable: true, candidates };
  const player = { id: "甲", experience, objects, runePool: { mana: 0, power: 0, untypedPower: 0, powerByTrait: {} } };
  const due = duePayment(prompt, player, objects);
  return {
    due,
    first: due.first.map(runeOf),
    command: payCommand(due, [answers[0]], due.first),
    html: renderToStaticMarkup(createElement(PayPanel, { prompt, objects, player, onHover: () => {} })),
    computer: decide(prompt, { players: { 甲: player }, timing: { turnPlayerId: "甲" } }, "甲", "normal").map((o) => o.cmd),
  };
}
const runeOf = (id) => id.slice(id.indexOf(":") + 1);
const choices = (cmd) => cmd.paymentChoiceIds;
const payButton = (html) => html.match(/<button class="btn btn--wide btn--primary"[^>]*>/)[0];

test("a skill that takes a color is paid with the first rune the server lists, in one press", () => {
  // 艾娃
  const ava = asked({ cost: { power: 1, powerByTrait: { blue: 1 } }, power: 1, runes: ["blue1", "blue2", "red1"], ready: ["blue1"], offered: ["blue2", "blue1"] });
  assert.deepEqual(ava.command, { cmdType: "PAY_COST", paymentId: "P", paymentWindow: SKILL, paymentChoiceIds: ["PAY", "RECYCLE_RUNE:blue2"] });
  assert.match(ava.html, /回收 1 枚蓝色符文并支付 1 蓝色符能/);
  assert.doesNotMatch(ava.html, /只能选择放弃/);
  assert.deepEqual(ava.computer.map(choices), [["PAY", "RECYCLE_RUNE:blue2"], ["DECLINE"]]);
});

test("power of another color in the pool leaves the gap the server names", () => {
  const skill = { cost: { power: 1, powerByTrait: { blue: 1 } }, pool: { powerByTrait: { red: 1 } }, runes: ["blue1"] };
  const short = asked({ ...skill, power: 1 });
  assert.deepEqual(short.first, ["blue1"]);
  assert.match(short.html, /法力池：0 法力，1 红色符能/);
});

test("what is kept for certain cards pays where the server says it may, and is written as part of the pool", () => {
  // 不朽凤凰 with mana and power that only a unit may use.
  const phoenix = { cost: { mana: 1, power: 1, powerByTrait: { red: 1 } }, runes: ["red1"], ready: ["red1"] };
  const covered = asked({ ...phoenix, pool: { mana: 1, power: 1 } });
  assert.deepEqual([covered.due.short, choices(covered.command)], ["", ["PAY"]]);
  assert.match(covered.html, /法力池：1 法力，1 符能）/);
  assert.match(covered.html, />支付 1 法力 \+ 1 红色符能</);
  assert.doesNotMatch(covered.html, /放弃。|checkbox/);
  assert.deepEqual(covered.computer.map(choices), [["PAY"], ["DECLINE"]]);
});

test("power of any color takes the first runes of whatever color, as many as are missing", () => {
  // 能量枢纽: four, with one in the pool.
  const hub = asked({ cost: { power: 4 }, power: 3, pool: { powerByTrait: { green: 1 } }, runes: ["red1", "blue1", "yellow1", "green1"] });
  assert.deepEqual(hub.first, ["red1", "blue1", "yellow1"]);
  assert.match(hub.html, /回收 1 枚红色、1 枚蓝色、1 枚黄色符文并支付 4 符能/);
});

test("one of a color and one of any are two runes, however the window writes the cost", () => {
  // 便携传送门 aimed at 法盾 counts the orange in the whole of 2; the other window names the two apart.
  const mixed = { power: 2, runes: ["orange1", "red1", "red2"] };
  for (const [window, cost] of [[SKILL, { power: 2, powerByTrait: { orange: 1 } }], [WARD, { power: 1, powerByTrait: { orange: 1 } }]]) {
    const portal = asked({ ...mixed, window, cost });
    assert.deepEqual(choices(portal.command), ["PAY", "RECYCLE_RUNE:orange1", "RECYCLE_RUNE:red1"]);
    assert.match(portal.html, /回收 1 枚橙色、1 枚红色符文并支付 1 橙色符能 \+ 1 符能/);
  }
});

test("runes are tapped before any is recycled, the same one if it comes to that", () => {
  const cost = { mana: 1, power: 1, powerByTrait: { red: 1 } };
  const one = asked({ cost, mana: 1, power: 1, runes: ["red1"], ready: ["red1"] });
  assert.deepEqual(choices(one.command), ["TAP_RUNE:red1", "PAY", "RECYCLE_RUNE:red1"]);
  assert.match(one.html, /横置并回收 1 枚红色符文并支付 1 法力 \+ 1 红色符能/);
  const two = asked({ cost, mana: 1, power: 1, runes: ["blue1", "red1"], ready: ["blue1"], offered: ["red1"] });
  assert.deepEqual(choices(two.command), ["TAP_RUNE:blue1", "PAY", "RECYCLE_RUNE:red1"]);
  assert.match(two.html, /横置 1 枚符文，回收 1 枚红色符文并支付/);
});

test("a rune recycled while ready is tapped first though no mana is asked, and its mana counts where some is", () => {
  const cost = { power: 1, powerByTrait: { red: 1 } };
  const ready = asked({ cost, power: 1, runes: ["red1", "blue1"], ready: ["red1", "blue1"], offered: ["red1"] });
  assert.deepEqual(choices(ready.command), ["TAP_RUNE:red1", "PAY", "RECYCLE_RUNE:red1"]);
  assert.match(ready.html, /横置并回收 1 枚红色符文并支付 1 红色符能/);
  // Two mana and a red one: the red rune brings one of them, so one other is tapped and not two.
  const both = asked({ cost: { ...cost, mana: 2 }, mana: 2, power: 1, runes: ["blue1", "blue2", "red1"], ready: ["blue1", "blue2", "red1"], offered: ["red1"] });
  assert.deepEqual(choices(both.command), ["TAP_RUNE:red1", "TAP_RUNE:blue1", "PAY", "RECYCLE_RUNE:red1"]);
  assert.match(both.html, /横置 1 枚符文，横置并回收 1 枚红色符文并支付/);
  // Exhausted ones go as they are, beside a ready one.
  const mixed = asked({ cost: { power: 2 }, power: 2, runes: ["red1", "blue1"], ready: ["blue1"] });
  assert.deepEqual(choices(mixed.command), ["TAP_RUNE:blue1", "PAY", "RECYCLE_RUNE:red1", "RECYCLE_RUNE:blue1"]);
  assert.match(mixed.html, /横置并回收 1 枚蓝色符文，回收 1 枚红色符文并支付/);
});

test("only a payment that cannot be made says so, with what is missing", () => {
  const cost = { mana: 2, power: 1, powerByTrait: { blue: 1 } };
  const none = asked({ cost, mana: 2, power: 1, payable: false, runes: ["red1"], ready: ["red1"], offered: [] });
  assert.equal(none.due.short, "法力还差 1 点，蓝色符能还差 1 点");
  assert.match(none.html, /只能选择放弃/);
  assert.match(payButton(none.html), /disabled/);
  assert.deepEqual(none.computer.map(choices), [["DECLINE"]]);
  // One rune of the color, where another of any is still missing.
  const half = asked({ cost: { power: 2, powerByTrait: { blue: 1 } }, power: 2, payable: false, runes: ["blue1"] });
  assert.equal(half.due.short, "符能还差 1 点");
  // The button that cannot be pressed does not speak of the rune there is.
  assert.match(half.html, />支付 1 蓝色符能 \+ 1 符能</);
  // A legend or an item that makes power may still do it.
  assert.match(asked({ cost, mana: 2, power: 1, payable: false, skills: ["LEGEND_ACT"] }).html, /先用技能补上，或者放弃/);
  assert.equal(asked({ window: WARD, cost: { experience: 2 }, payable: false, experience: 1 }).due.short, "经验还差 1 点");
});

test("the player picks other runes to recycle, and the button says which go", () => {
  const { due, html } = asked({ cost: { power: 2, powerByTrait: { blue: 1 } }, power: 2, runes: ["blue1", "blue2", "red1", "red2"] });
  const click = (picked, id) => toggleRune(due, picked.map(recycle), recycle(id)).map(runeOf).sort();
  assert.equal((html.match(/type="checkbox"/g) ?? []).length, 4);
  // No more go than it takes: another color takes the place of the one of any color, one of the same color that of its like.
  assert.deepEqual(click(["blue1", "blue2"], "red1").length, 2);
  assert.equal(pickedShort(due, click(["blue1", "blue2"], "red1").map(recycle)), "");
  assert.deepEqual(click(["blue1", "red1"], "red2"), ["blue1", "red2"]);
  assert.deepEqual(click(["blue1", "red1"], "blue2"), ["blue2", "red1"]);
  assert.equal(runesInWords(due, ["blue1", "red1"].map(recycle)), "回收 1 枚蓝色、1 枚红色符文");
  // Taking the blue one out for a red one leaves the color missing, and it says so.
  assert.deepEqual(click(["blue1", "red1"], "blue1"), ["red1"]);
  assert.equal(pickedShort(due, ["red1"].map(recycle)), "还要选 1 枚符文");
  assert.deepEqual(click(["red1"], "red2"), ["red1", "red2"]);
  assert.equal(pickedShort(due, ["red1", "red2"].map(recycle)), "还差 1 枚蓝色符文");
});

test("a color that the usable pool makes up for may be left out of the runes picked", () => {
  // 便携传送门 aimed at 法盾, with a point missing. The orange rune goes by default.
  const portal = (pool, picked) => pickedShort(asked({ cost: { power: 2, powerByTrait: { orange: 1 } }, power: 1, pool, runes: ["orange1", "red1"] }).due, [recycle(picked)]);
  // Power that only equipment may use is of any color, so either rune will do.
  assert.equal(portal({ power: 1 }, "orange1"), "");
  assert.equal(portal({ power: 1 }, "red1"), "");
  assert.equal(portal({ powerByTrait: { orange: 1 } }, "red1"), "");
  assert.equal(portal({ powerByTrait: { red: 1 } }, "red1"), "还差 1 枚橙色符文");
});

test("runes that are all alike, or all needed, are not laid out to choose from", () => {
  const cost = { power: 1, powerByTrait: { blue: 1 } };
  assert.doesNotMatch(asked({ cost, power: 1, runes: ["blue1", "blue2"] }).html, /checkbox/);
  assert.match(asked({ cost, power: 1, runes: ["blue1", "blue2"], ready: ["blue1"] }).html, /（已横置）/);
  assert.doesNotMatch(asked({ cost: { power: 2 }, power: 2, runes: ["blue1", "red1"] }).html, /checkbox/);
});

test("of runes that are as good as each other, no more are laid out than the payment takes", () => {
  const runes = ["red1", "red2", "red3", "red4", "orange1", "orange2", "orange3"], ready = ["red3", "red4", "orange1", "orange2", "orange3"];
  const chips = (html) => [...html.matchAll(/<input type="checkbox"( checked="")?\/>[^<]*(（已横置）)?/g)].map(([text, on]) => [/已横置/.test(text), Boolean(on)]);
  const one = asked({ window: WARD, cost: { power: 1 }, power: 1, runes, ready });
  assert.deepEqual(chips(one.html), [[true, true], [false, false], [false, false]]);
  const two = asked({ window: WARD, cost: { power: 2 }, power: 2, runes, ready });
  assert.deepEqual(chips(two.html), [[true, true], [true, true], [false, false], [false, false], [false, false], [false, false]]);
});

test("菲奥娜 is paid with a yellow rune, and none is laid out once the pool pays", () => {
  const spend = { window: MIGHTY, cost: { powerByTrait: { yellow: 1 } }, answers: ["SPEND_POWER:yellow:1", "DECLINE"] };
  // She is offered every rune there is, those of use first.
  const runes = ["yellow1", "yellow2", "red1"];
  const fiora = asked({ ...spend, power: 1, runes, ready: ["yellow2"] });
  assert.deepEqual(choices(fiora.command), ["SPEND_POWER:yellow:1", "RECYCLE_RUNE:yellow1"]);
  assert.match(fiora.html, /回收 1 枚黄色符文并支付 1 黄色符能/);
  assert.equal((fiora.html.match(/type="checkbox"/g) ?? []).length, 2);
  assert.deepEqual(choices(fiora.computer[0]), ["SPEND_POWER:yellow:1", "RECYCLE_RUNE:yellow1"]);
  const covered = asked({ ...spend, pool: { powerByTrait: { yellow: 1 } }, runes, ready: ["yellow2"] });
  assert.deepEqual(choices(covered.command), ["SPEND_POWER:yellow:1"]);
  assert.doesNotMatch(covered.html, /checkbox|回收/);
  assert.match(asked({ ...spend, power: 1, payable: false, runes: ["red1"] }).html, /黄色符能还差 1 点，只能选择放弃/);
});

test("runes that are of no use are not recycled for a payment that cannot be made", () => {
  // 便携传送门 aimed at 法盾 with 1 red in the pool lacks an orange, and the red runes on the table do not help.
  const portal = asked({ cost: { power: 2, powerByTrait: { orange: 1 } }, power: 1, payable: false, pool: { powerByTrait: { red: 1 } }, runes: ["red1", "red2"], offered: [] });
  assert.match(portal.html, /橙色符能还差 1 点，只能选择放弃/);
  assert.match(payButton(portal.html), /disabled/);
  assert.doesNotMatch(portal.html, /checkbox|回收/);
  assert.deepEqual(portal.computer, [{ cmdType: "PAY_COST", paymentId: "P", paymentWindow: SKILL, paymentChoiceIds: ["DECLINE"] }]);
});

test("百炼 can be left unpaid until the pool covers it", () => {
  const tempered = { window: TEMPERED, cost: { mana: 1 }, runes: ["red1"], ready: ["red1"], offered: [], answers: ["PAY", "UNABLE_TO_PAY"] };
  // With a rune to tap the player may still leave it. Once it has been tapped, the server takes the payment only.
  const open = asked({ ...tempered, mana: 1 });
  assert.match(open.html, /横置 1 枚符文并支付 1 法力/);
  assert.match(open.html, /<button class="btn btn--wide">UNABLE_TO_PAY<\/button>/);
  const covered = asked({ ...tempered, ready: [], pool: { mana: 1 } });
  assert.match(covered.html, />支付 1 法力</);
  assert.doesNotMatch(covered.html, /UNABLE_TO_PAY/);
  // Without one it is all that is left.
  const poor = asked({ ...tempered, ready: [], mana: 1, payable: false });
  assert.match(poor.html, /<button class="btn btn--wide">UNABLE_TO_PAY<\/button>/);
  assert.deepEqual(poor.computer.map(choices), [["UNABLE_TO_PAY"]]);
});

test("a rule choice is paid as it stands, whatever else its question says", () => {
  const rule = asked({ window: "RULE_REPLACEMENT", cost: { mana: 2, power: 2 }, mana: 2, power: 2, payable: false, runes: ["red1"], ready: ["red1"] });
  assert.deepEqual([rule.due.short, choices(rule.command)], ["", ["PAY"]]);
  assert.deepEqual(rule.computer.map(choices), [["PAY"], ["DECLINE"]]);
});
