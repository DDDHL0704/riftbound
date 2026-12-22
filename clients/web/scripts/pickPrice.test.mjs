// Run from clients/web with node --test scripts/pickPrice.test.mjs. Vite resolves the app's TypeScript imports.
import { strict as assert } from "node:assert";
import { test } from "node:test";
import { runnerImport } from "vite";

const load = async (file) => (await runnerImport(file, { configFile: false })).module;
const { initialSelection, objectActions } = await load("./src/game/actions.ts");
const { applyChoice, offeredCosts, payingRecycles, paymentLine, quoteStale, rewind, toggleCost, withPowerCut, withQuote } = await load("./src/ui/table/pick.ts");

/* 背水一战 (3 mana, 1 green power, a friendly unit) as the server offered it, with 艾瑞莉娅 and a 强强魄罗 on the table. */
const [IRELIA, PORO, SPELL] = ["甲-CHAMPION-SFD-141-221-01", "甲-MAIN-OGN-052-298-20", "甲-MAIN-OGN-069-298-05"];
const CUT = "TARGETED_SPELL_REDUCTION:cf34e8bd";
const cut = (kind, text) => ({ id: `${CUT}:${kind}`, label: `艾瑞莉娅：减少 ${text}`, objectIds: [IRELIA] });
const [LESS_MANA, LESS_POWER] = [`${CUT}:MANA`, `${CUT}:POWER`];
const recycle = (rune) => `RECYCLE_RUNE:${rune}`;
const unit = (id, label) => ({ id, label });

function play({ runes, requirement = {} }) {
  const ids = Object.keys(runes);
  const req = {
    sourceObjectId: SPELL, cardNo: "OGN·069/298", composable: true,
    manaCost: 3, minimumManaCost: 2, availableMana: 0,
    minimumPrintedPowerShortfall: 1, printedPowerCost: 1, printedPowerTraits: ["green"], availablePower: 0, availablePowerByTrait: {},
    minTargetCount: 1, maxTargetCount: 1, targetScopeLabel: "友方单位",
    targetChoicesByIndex: { 0: [unit(PORO, "OGN·052/298"), unit(IRELIA, "SFD·141/221")] },
    optionalCostChoices: [cut("MANA", "1 法力"), cut("POWER", "1 符能")],
    paymentResourceChoices: ids.flatMap((id) => [{ id: `TAP_RUNE:${id}`, label: "横置符文支付" }, { id: recycle(id), label: "回收符文支付" }]),
    paymentResourcePowerByChoice: Object.fromEntries(ids.map((id) => [recycle(id), { trait: runes[id], power: 1 }])),
    targetDependentCosts: true,
    ...requirement,
  };
  const prompt = { promptId: "p", candidates: [{ action: "PLAY_CARD", label: "打出卡牌", enabled: true, sources: [{ id: SPELL }], metadata: { sourceRequirements: [req] }, commandTemplate: { cmdType: "PLAY_CARD", bindings: [] } }] };
  const action = objectActions(prompt).get(SPELL)[0];
  return { action, sel: initialSelection(action), step: 0, group: [] };
}
const aim = (pick, target) => withPowerCut(applyChoice(pick, pick.action.steps[0], target));
const toggled = (pick, id) => ({ ...pick, sel: { ...pick.sel, optionalCosts: toggleCost(pick, id) } });
const purple = { P1: "purple", P2: "purple", P3: "purple" };
const withGreen = { ...purple, G1: "green" };

/* What the server answered for each. */
const quote = (canPay, cost) => ({ isValid: true, canPay, message: "", cost: { missingMana: 0, missingPower: 0, missingExperience: 0, genericPower: 0, powerByTrait: {}, ...cost } });
const lacksGreen = quote(false, { mana: 3, powerByTrait: { green: 1 }, missingPower: 1 });

test("less power is taken from the start when no rune can pay the power, and only for a spell aimed at her", () => {
  assert.ok(aim(play({ runes: purple }), IRELIA).sel.optionalCosts.includes(LESS_POWER));
  const poro = aim(play({ runes: purple }), PORO);
  assert.deepEqual(offeredCosts(poro), []);
  assert.ok(!poro.sel.optionalCosts.includes(LESS_POWER));
  // With a green rune to recycle, the printed cost can be paid and the choice is left to the player.
  const paid = aim(play({ runes: withGreen }), IRELIA);
  assert.deepEqual(paid.sel.optionalCosts.filter((c) => c.startsWith(CUT)), []);
  assert.ok(paid.sel.optionalCosts.includes(recycle("G1")));
});

test("a price that hangs on the targets is asked for once they are chosen, before the player is told anything", () => {
  const pick = play({ runes: purple });
  assert.equal(quoteStale(pick), false);
  const aimed = aim(pick, PORO);
  assert.equal(quoteStale(aimed), true);
  assert.equal(paymentLine(aimed)?.short ?? false, false);
  assert.equal(quoteStale(withQuote(aimed, lacksGreen)), false);
  // Any other play keeps to its printed figure until it is confirmed.
  const plain = aim(play({ runes: purple, requirement: { targetDependentCosts: undefined, optionalCostChoices: [] } }), PORO);
  assert.equal(quoteStale(plain), false);
  assert.deepEqual(paymentLine(plain), { text: "还差 1 点绿色符能，没有可回收的绿色符文", short: true });
});

test("a play that cannot be paid keeps its targets, says what is missing, and the last one can be taken back", () => {
  const refused = withQuote(aim(play({ runes: purple }), PORO), lacksGreen, "符能不足，无法打出背水一战。");
  assert.deepEqual(refused.sel.targets, [PORO]);
  assert.deepEqual(paymentLine(refused), { text: "还差 1 点绿色符能，没有可回收的绿色符文", short: true });
  assert.deepEqual(payingRecycles(refused), []);
  const again = rewind(refused, 0);
  assert.deepEqual([again.step, again.sel.targets, paymentLine(aim(again, IRELIA))?.short ?? false], [0, [], false]);
  const paid = withQuote(aim(again, IRELIA), quote(true, { mana: 3 }));
  assert.equal(paymentLine(paid), null);
});

test("switching to less power leaves the rune on the table, switching to less mana recycles it again", () => {
  let pick = withQuote(aim(play({ runes: withGreen }), IRELIA), quote(true, { mana: 2, powerByTrait: { green: 1 } }));
  assert.deepEqual(paymentLine(pick), { text: "需回收符文支付 1 绿色符能 · 已选 1", short: false });
  pick = toggled(pick, LESS_POWER);
  assert.ok(!pick.sel.optionalCosts.includes(recycle("G1")));
  assert.equal(quoteStale(pick), true);
  pick = withQuote(pick, quote(true, { mana: 3 }));
  assert.equal(paymentLine(pick), null);
  pick = toggled(pick, LESS_MANA);
  assert.deepEqual([pick.sel.optionalCosts.includes(LESS_POWER), pick.sel.optionalCosts.includes(recycle("G1"))], [false, true]);
});

test("missing mana leaves out the runes still to tap, and stands before missing power", () => {
  const pick = aim(play({ runes: purple, requirement: { minimumManaCost: 1 } }), PORO);
  assert.equal(pick.sel.optionalCosts.filter((c) => c.startsWith("TAP_RUNE:")).length, 1);
  // 5 mana, one rune tapped and two more to tap: the server names the 4 it does not see.
  assert.deepEqual(paymentLine(withQuote(pick, quote(false, { mana: 5, missingMana: 4 }))), { text: "还差 2 点法力", short: true });
  assert.deepEqual(paymentLine(withQuote(pick, quote(false, { mana: 5, missingMana: 4, powerByTrait: { green: 1 }, missingPower: 1, missingExperience: 1 }))), {
    text: "还差 2 点法力、1 点经验、1 点绿色符能，没有可回收的绿色符文",
    short: true,
  });
});

test("runes are offered for the quote's power by color: any for a tax, either color of a two-color card", () => {
  const taxed = withQuote(aim(play({ runes: withGreen }), PORO), quote(false, { mana: 3, powerByTrait: { green: 1 }, genericPower: 1, missingPower: 1 }));
  assert.equal(payingRecycles(taxed).length, 4);
  assert.deepEqual(paymentLine(taxed), { text: "还差 1 点符能，勾选要回收的符文", short: true });
  const heavy = withQuote(taxed, quote(false, { mana: 3, genericPower: 6, missingPower: 5 }));
  assert.deepEqual(paymentLine(heavy), { text: "还差 5 点符能，可回收的符文不够", short: true });
  const both = withQuote(aim(play({ runes: { ...withGreen, R1: "red" }, requirement: { printedPowerTraits: ["green", "red"] } }), PORO), quote(false, { mana: 3, powerByTrait: { green: 2 }, missingPower: 1 }));
  assert.deepEqual(payingRecycles(both).map((c) => c.id).sort(), [recycle("G1"), recycle("R1")]);
  assert.equal(paymentLine(both).text, "还差 1 点绿/红色符能，勾选要回收的符文");
});

test("a quote that turns the play down with no figure gives the server's reason until the choices change", () => {
  const refused = withQuote(aim(play({ runes: withGreen }), IRELIA), { isValid: false, canPay: false, message: "" }, "目标减费选择无效或来源已改变。");
  assert.deepEqual(paymentLine(refused), { text: "目标减费选择无效或来源已改变。", short: true });
  assert.equal(paymentLine(toggled(refused, LESS_POWER))?.short ?? false, false);
  // No answer at all (a dropped connection) holds nothing back: confirming asks again.
  assert.equal(paymentLine(withQuote(refused, null))?.short ?? false, false);
});
