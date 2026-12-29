// Run from clients/web with node --test scripts/pickPrice.test.mjs. Vite resolves the app's TypeScript imports.
import { strict as assert } from "node:assert";
import { test } from "node:test";
import { createElement } from "react";
import { renderToStaticMarkup } from "react-dom/server";
import { runnerImport } from "vite";

const load = async (file) => (await runnerImport(file, { configFile: false })).module;
const { initialSelection, objectActions, tapBeforeRecycle } = await load("./src/game/actions.ts");
const { applyChoice, asPaid, chooseLegend, legendReady, neededPower, offeredCosts, payingRecycles, paymentLine, pickDetail, plainPlay, priced, quoteStale, rewind, targetCosts, toggleCost, withoutDoubtful, withPowerCut, withQuote } = await load("./src/ui/table/pick.ts");
// The bar is drawn without a browser: this is all it asks of the page.
const deaf = { addEventListener() {}, removeEventListener() {} };
Object.assign(globalThis, deaf, {
  window: globalThis,
  document: { ...deaf, querySelector: () => null, documentElement: { dataset: {} } },
  location: new URL("http://127.0.0.1/"),
  matchMedia: () => ({ ...deaf, matches: false }),
});
const { PickBar } = await load("./src/ui/table/PickBar.tsx");

/* 背水一战 (3 mana, 1 green power, a friendly unit) as the server offered it, with 艾瑞莉娅 and a 强强魄罗 on the table. */
const [IRELIA, PORO, SPELL] = ["甲-CHAMPION-SFD-141-221-01", "甲-MAIN-OGN-052-298-20", "甲-MAIN-OGN-069-298-05"];
const CUT = "TARGETED_SPELL_REDUCTION:cf34e8bd";
const cut = (kind, text) => ({ id: `${CUT}:${kind}`, label: `艾瑞莉娅：减少 ${text}`, objectIds: [IRELIA] });
const [LESS_MANA, LESS_POWER] = [`${CUT}:MANA`, `${CUT}:POWER`];
const recycle = (rune) => `RECYCLE_RUNE:${rune}`;
const unit = (id, label) => ({ id, label });

function play({ runes, requirement = {}, command = "PLAY_CARD" }) {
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
  const prompt = { promptId: "p", candidates: [{ action: command, label: "打出卡牌", enabled: true, sources: [{ id: SPELL }], metadata: { sourceRequirements: [req] }, commandTemplate: { cmdType: command, bindings: [] } }] };
  const action = objectActions(prompt).get(SPELL)[0];
  return { action, sel: initialSelection(action), step: 0, group: [] };
}
const aim = (pick, target) => withPowerCut(applyChoice(pick, pick.action.steps[0], target));
const toggled = (pick, ...ids) => ids.reduce(toggleCost, pick);
const recycled = (pick) => pick.sel.optionalCosts.filter((c) => c.startsWith("RECYCLE_RUNE:"));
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
  // Any target may ask for more by 法盾. A play with none keeps to its printed figure until it is confirmed, or paid in another way.
  const requirement = { targetDependentCosts: undefined, minimumManaCost: 3, optionalCostChoices: [{ id: "ECHO", label: "回响" }] };
  assert.deepEqual([play({ runes: withGreen, requirement }), aim(play({ runes: withGreen, requirement }), PORO)].map(quoteStale), [false, true]);
  const plain = play({ runes: withGreen, requirement: { ...requirement, minTargetCount: 0, maxTargetCount: 0, targetChoicesByIndex: {} } });
  assert.equal(quoteStale(plain), false);
  assert.equal(quoteStale(toggled(plain, "ECHO")), true);
  assert.equal(quoteStale(toggled(plain, "ECHO", "ECHO")), false);
  // An ability is no play: nothing is asked, whatever it is paid with.
  assert.equal(quoteStale(toggled(aim(play({ runes: withGreen, requirement, command: "ACTIVATE_ABILITY" }), PORO), "ECHO")), false);
});

test("a price that takes an extra cost is asked for at once, and nothing goes out at it while the cost is not paid", () => {
  // 粗鲁的海盗: 6 mana, or 4 with a card discarded. Offered at 4, with the runes for that.
  const noTarget = { targetDependentCosts: undefined, minTargetCount: 0, maxTargetCount: 0, targetChoicesByIndex: {}, optionalCostChoices: [], minimumPrintedPowerShortfall: 0, printedPowerCost: 0, printedPowerTraits: [] };
  const runes = Object.fromEntries(Array.from({ length: 6 }, (_, i) => [`R${i}`, "red"]));
  const pirate = play({ runes, requirement: { ...noTarget, manaCost: 6, minimumManaCost: 4, optionalCostChoices: [{ id: "DISCARD:c", label: "弃置" }] } });
  assert.deepEqual([pirate.step >= pirate.action.steps.length, quoteStale(pirate), paymentLine(pirate), plainPlay(pirate)], [true, true, null, false]);
  const full = withQuote(pirate, quote(true, { mana: 6 }));
  assert.deepEqual([quoteStale(full), pickDetail(full)], [false, "6 法力"]);
  const cheap = toggled(full, "DISCARD:c");
  assert.equal(quoteStale(cheap), true);
  assert.equal(pickDetail(withQuote(cheap, quote(true, { mana: 4 }))), "4 法力");
  // The bar holds back a price there are no runes for, until the card is discarded.
  const four = play({ runes: { R1: "red", R2: "red", R3: "red", R4: "red" }, requirement: { ...noTarget, manaCost: 6, minimumManaCost: 4, optionalCostChoices: [{ id: "DISCARD:c", label: "弃置" }] } });
  assert.deepEqual(paymentLine(withQuote(four, quote(false, { mana: 6, missingMana: 2 }))), { text: "还差 2 点法力", short: true });
  // With nothing to choose the requirement's price is the price: it goes out without a quote.
  const vanilla = play({ runes, requirement: { ...noTarget, minimumManaCost: 3 } });
  assert.deepEqual([plainPlay(vanilla), plainPlay(aim(play({ runes, requirement: { ...noTarget, minTargetCount: 1, maxTargetCount: 1, targetChoicesByIndex: { 0: [unit(PORO, "OGN·052/298")] } } }), PORO))], [true, false]);
  // 炫音返场 names its targets by effect: they too may ask for more.
  assert.equal(plainPlay({ ...vanilla, sel: { ...vanilla.sel, modeTargets: { DAMAGE: [PORO] } } }), false);
  assert.equal(plainPlay({ ...vanilla, sel: { ...vanilla.sel, destination: "BASE" } }), false);
});

test("急速 brings its rune along after a price was asked for, and takes it back", () => {
  // 琢珥鱼: 7 mana and 2 orange, 2 less for each strong unit, 急速 for 1 more of each.
  const requirement = {
    targetDependentCosts: undefined, manaCost: 7, minimumManaCost: 5, printedPowerTraits: ["orange"], printedPowerCost: 2, minimumPrintedPowerShortfall: 2,
    hasteReadyPowerTrait: "orange", hasteReadyPowerCost: 1, optionalCostChoices: [{ id: "HASTE_READY", label: "急速" }],
  };
  const orange = Object.fromEntries(Array.from({ length: 8 }, (_, i) => [`O${i}`, "orange"]));
  const priced = (pick, mana, power) => withQuote(pick, quote(true, { mana, powerByTrait: { orange: power }, availablePowerByTrait: { orange: recycled(pick).length } }));
  const fish = aim(play({ runes: orange, requirement }), PORO);
  const asked = priced(fish, 5, 2);
  for (const [pick, answer] of [[fish, (p) => p], [asked, (p) => p], [asked, (p) => priced(p, 6, 3)]]) {
    assert.equal(recycled(pick).length, 2);
    const hasty = answer(toggled(pick, "HASTE_READY"));
    assert.equal(recycled(hasty).length, 3);
    assert.equal(recycled(toggled(hasty, "HASTE_READY")).length, 2);
  }
});

test("the printed figure never holds a play back by itself: the server is asked", () => {
  // 海妖猎手: 2 orange, 1 more for 急速, 1 less for every boon spent. No orange rune is left.
  const requirement = {
    targetDependentCosts: undefined, printedPowerTraits: ["orange"], printedPowerCost: 2, minimumPrintedPowerShortfall: 2,
    hasteReadyPowerTrait: "orange", hasteReadyPowerCost: 1, optionalCostChoices: [{ id: "HASTE_READY", label: "急速" }, { id: "BOON_PLAY_COST:u:3", label: "增益" }],
  };
  const boons = toggled(aim(play({ runes: purple, requirement }), PORO), "HASTE_READY", "BOON_PLAY_COST:u:3");
  assert.deepEqual([quoteStale(boons), paymentLine(boons)], [true, null]);
  assert.equal(paymentLine(withQuote(boons, quote(true, { mana: 4 }))), null);
  // A rune put back to pick another: the line stays up meanwhile and holds the play back once the server says so.
  const plain = { targetDependentCosts: undefined, optionalCostChoices: [] };
  const without = toggled(aim(play({ runes: withGreen, requirement: plain }), PORO), recycle("G1"));
  const text = "还差 1 点绿色符能，勾选要回收的符文";
  assert.deepEqual([quoteStale(without), paymentLine(without)], [true, { text, short: false }]);
  assert.deepEqual(payingRecycles(without).map((c) => c.id), [recycle("G1")]);
  assert.deepEqual(paymentLine(withQuote(without, lacksGreen)), { text, short: true });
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

test("switching back to less mana recycles nothing for power the pool has", () => {
  const green = { availablePowerByTrait: { green: 1 } };
  let pick = aim(play({ runes: withGreen, requirement: { minimumPrintedPowerShortfall: 0, availablePower: 1, ...green } }), IRELIA);
  pick = withQuote(toggled(withQuote(pick, quote(true, { mana: 2, powerByTrait: { green: 1 }, ...green })), LESS_POWER), quote(true, { mana: 3, ...green }));
  pick = toggled(pick, LESS_MANA);
  assert.deepEqual(recycled(pick), []);
  assert.equal(paymentLine(withQuote(pick, quote(true, { mana: 2, powerByTrait: { green: 1 }, ...green }))), null);
});

test("a rune recycled for an extra cost stays on the table once that cost is left out, and is asked about once more", () => {
  const ECHO = "ECHO";
  const runes = { P1: "purple", R1: "red" };
  const spell = play({ runes, requirement: { printedPowerCost: 0, minimumPrintedPowerShortfall: 0, printedPowerTraits: [], optionalCostChoices: [{ id: ECHO, label: "回响" }] } });
  let pick = withQuote(toggled(aim(spell, PORO), ECHO), quote(false, { mana: 5, powerByTrait: { red: 1 }, missingPower: 1 }));
  assert.equal(paymentLine(pick).text, "还差 1 点红色符能，勾选要回收的符文");
  pick = withQuote(toggled(pick, recycle("R1")), quote(true, { mana: 5, powerByTrait: { red: 1 }, availablePowerByTrait: { red: 1 } }));
  assert.deepEqual([recycled(pick), quoteStale(pick)], [[recycle("R1")], false]);
  pick = withQuote(toggled(pick, ECHO), quote(true, { mana: 3, availablePowerByTrait: { red: 1 } }));
  assert.deepEqual([recycled(pick), quoteStale(pick)], [[], true]);
  pick = withQuote(pick, quote(true, { mana: 3 }));
  assert.equal(quoteStale(pick), false);
});

test("a rune the player recycles beyond the need stays recycled, one that helps nothing goes with the cost it was for", () => {
  // 千尾监视者 with 急速 takes two blue; a third is the player's own wish, whether or not a price was asked before.
  const blues = { B1: "blue", B2: "blue", B3: "blue" };
  const requirement = { targetDependentCosts: undefined, printedPowerTraits: ["blue"], hasteReadyPowerTrait: "blue", hasteReadyPowerCost: 1, optionalCostChoices: [{ id: "HASTE_READY", label: "急速" }] };
  const hasty = toggled(aim(play({ runes: blues, requirement }), PORO), "HASTE_READY");
  assert.equal(recycled(hasty).length, 2);
  const paid = withQuote(toggled(hasty, recycle("B3")), quote(true, { mana: 4, powerByTrait: { blue: 2 }, availablePowerByTrait: { blue: 3 } }));
  assert.deepEqual([recycled(paid).length, quoteStale(paid), paymentLine(paid).text], [3, false, "需回收符文支付 2 蓝色符能 · 已选 3"]);
  // 回响 for any power, paid in purple, then left out while green is missing too: purple pays no green.
  const echo = aim(play({ runes: withGreen, requirement: { optionalCostChoices: [{ id: "ECHO", label: "回响" }] } }), PORO);
  const both = withQuote(toggled(echo, "ECHO", recycle("P1")), quote(true, { mana: 3, powerByTrait: { green: 1 }, genericPower: 1, availablePowerByTrait: { green: 1, purple: 1 } }));
  assert.deepEqual(recycled(both), [recycle("G1"), recycle("P1")]);
  const without = withQuote(toggled(both, recycle("G1"), "ECHO"), quote(false, { mana: 3, powerByTrait: { green: 1 }, missingPower: 1, availablePowerByTrait: { purple: 1 } }));
  assert.deepEqual([recycled(without), paymentLine(withQuote(without, lacksGreen)).text], [[], "还差 1 点绿色符能，勾选要回收的符文"]);
});

test("switched to less mana next to a tax, the rune added in the wrong color is let go again", () => {
  const runes = { P1: "purple", P2: "purple", G1: "green" };
  let pick = toggled(aim(play({ runes }), IRELIA), LESS_POWER, recycle("P1"));
  pick = withQuote(pick, quote(true, { mana: 3, genericPower: 1, availablePowerByTrait: { purple: 1 } }));
  pick = toggled(pick, LESS_MANA);
  assert.deepEqual(recycled(pick), [recycle("P1"), recycle("P2")]);
  pick = withQuote(pick, quote(false, { mana: 2, powerByTrait: { green: 1 }, genericPower: 1, missingPower: 1, availablePowerByTrait: { purple: 2 } }));
  assert.deepEqual(recycled(pick), [recycle("P1")]);
  assert.equal(paymentLine(withQuote(pick, quote(false, { mana: 2, powerByTrait: { green: 1 }, genericPower: 1, missingPower: 1, availablePowerByTrait: { purple: 1 } }))).text, "还差 1 点绿色符能，勾选要回收的符文");
});

test("a legend's payment changes the price, so taking it away asks again", () => {
  const legend = ["LEGEND_RESOURCE:renekton:MANA"];
  const pick = aim(play({ runes: purple }), PORO);
  const short = withQuote({ ...pick, sel: { ...pick.sel, legend } }, quote(false, { mana: 3, powerByTrait: { red: 1 }, missingPower: 1 }));
  assert.equal(paymentLine(short).short, true);
  const without = { ...short, sel: { ...short.sel, legend: undefined } };
  assert.equal(quoteStale(without), true);
  assert.equal(paymentLine(without)?.short ?? false, false);
});

test("a rune the legend takes from the play is made up for, and comes back with him gone", () => {
  // 雷克顿 takes two red runes. A unit of red and orange, paid with a red one by itself, then takes the orange one.
  const RENEKTON = "LEGEND_RESOURCE:L:POWER_SPEND";
  const legend = { mana: 2, powerSpend: "POWER_SPEND:red:2", requiredRecycleRunePowerByTrait: { red: 2 } };
  const card = (runes, requirement) => {
    const pick = play({ runes, requirement: { targetDependentCosts: undefined, minTargetCount: 0, maxTargetCount: 0, optionalCostChoices: [], ...requirement } });
    pick.action.requirement.paymentResourcePowerByChoice[RENEKTON] = legend;
    pick.action.legends.push({ id: RENEKTON, label: "横置传奇", runeCount: 0, runesByTrait: { red: 2 } });
    return pick;
  };
  const either = card({ R1: "red", R2: "red", O1: "orange" }, { printedPowerTraits: ["red", "orange"] });
  const paid = chooseLegend(either, RENEKTON);
  assert.deepEqual([recycled(either), paid.sel.legend, recycled(paid), legendReady(paid)], [[recycle("R1")], [recycle("R2"), recycle("R1"), RENEKTON], [recycle("O1")], true]);
  // 急速 on a red one takes two of three red runes: too few for him as well, so the play is short until he is left out.
  const haste = { printedPowerTraits: ["red"], hasteReadyPowerCost: 1, hasteReadyPowerTrait: "red", optionalCostChoices: [{ id: "HASTE_READY", label: "急速" }] };
  const hasty = toggled(card({ R1: "red", R2: "red", R3: "red" }, haste), "HASTE_READY");
  const cost = { mana: 4, powerByTrait: { red: 2 } };
  const short = withQuote(chooseLegend(hasty, RENEKTON), quote(false, { ...cost, missingPower: 1, availablePowerByTrait: { red: 1 } }));
  assert.deepEqual([recycled(hasty).length, recycled(short).length, paymentLine(short).text], [2, 1, "还差 1 点红色符能，可回收的红色符文不够"]);
  const back = chooseLegend(short, null);
  assert.deepEqual([recycled(back).length, back.sel.legend], [2, undefined]);
});

test("where the legend has to pay, no more runes are tapped than his mana leaves open", () => {
  // 雷克顿 takes two red runes for 2 mana, with nothing in the pool.
  const RENEKTON = "LEGEND_RESOURCE:L:POWER_SPEND";
  const unit = (manaCost, runes, ready) => {
    const byChoice = { ...Object.fromEntries(runes.map((id) => [recycle(id), { trait: "red", power: 1 }])), [RENEKTON]: { mana: 2, powerSpend: "POWER_SPEND:red:2", requiredRecycleRunePowerByTrait: { red: 2 } } };
    const paymentResourceChoices = [...ready.map((id) => ({ id: `TAP_RUNE:${id}`, label: "横置符文支付" })), ...Object.keys(byChoice).map((id) => ({ id, label: id }))];
    const noTarget = { targetDependentCosts: undefined, minTargetCount: 0, maxTargetCount: 0, targetChoicesByIndex: {}, optionalCostChoices: [], minimumPrintedPowerShortfall: 0, printedPowerCost: 0, printedPowerTraits: ["red"] };
    const { action, sel } = play({ runes: {}, requirement: { ...noTarget, manaCost, minimumManaCost: manaCost, paymentResourceChoices, paymentResourcePowerByChoice: byChoice } });
    const paid = asPaid({ action, sel });
    return [paid.legend, paid.optionalCosts, action.detail];
  };
  const by = (...runes) => [...runes.map(recycle), RENEKTON];
  // 呸呸魄罗 costs 2: he pays it all with the two exhausted runes, and the ready one stays as it is.
  assert.deepEqual(unit(2, ["R1", "R2", "R3"], ["R3"]), [by("R1", "R2"), [], "2 法力"]);
  assert.deepEqual(unit(3, ["R1", "R2", "R3"], ["R3"]), [by("R1", "R2"), ["TAP_RUNE:R3"], "3 法力 · 自动横置 1 枚符文"]);
  // A ready one he takes is tapped before it goes, as ever.
  assert.deepEqual(unit(2, ["R1", "R2"], ["R2"]), [by("R1", "R2"), ["TAP_RUNE:R2"], "2 法力"]);
  assert.deepEqual(unit(4, ["R1", "R2", "R3"], ["R2", "R3"]), [by("R1", "R2"), ["TAP_RUNE:R3", "TAP_RUNE:R2"], "4 法力 · 自动横置 2 枚符文"]);
});

test("a play declared only to refuse its cost pays nothing, so no price holds it back but none at all", () => {
  const refusal = toggled(aim(play({ runes: purple, command: "REFUSE_PLAY_PAYMENT" }), IRELIA), LESS_MANA);
  assert.deepEqual([refusal.sel.optionalCosts, quoteStale(refusal), paymentLine(refusal)], [[LESS_MANA], true, null]);
  const short = withQuote(refusal, quote(false, { mana: 3, missingMana: 3 }));
  assert.deepEqual([short.sel, quoteStale(short), paymentLine(short), neededPower(short)], [refusal.sel, false, null, 0]);
  // Not to be had, it is left to the server.
  assert.deepEqual([null, { isValid: false, canPay: false }].map((none) => paymentLine(withQuote(refusal, none))), [null, null]);
});

test("a play that comes to nothing cannot be refused, and can with 急速 paid on top (CN 445.1.b)", () => {
  // 不朽铭记 plays 军团后卫 free of its cost.
  const guard = play({ runes: withGreen, requirement: { minTargetCount: 0, maxTargetCount: 0, targetChoicesByIndex: {}, optionalCostChoices: [{ id: "HASTE_READY", label: "急速" }] }, command: "REFUSE_PLAY_PAYMENT" });
  const free = withQuote(guard, quote(true, { mana: 0 }));
  assert.deepEqual([quoteStale(guard), paymentLine(guard), paymentLine(free)], [true, null, { text: "现在不用付费，不能拒付", short: true }]);
  const hasty = toggled(free, "HASTE_READY");
  assert.deepEqual([quoteStale(hasty), paymentLine(hasty)], [true, null]);
  assert.equal(paymentLine(withQuote(hasty, quote(true, { mana: 1, powerByTrait: { red: 1 } }))), null);
  assert.equal(paymentLine(withQuote(hasty, quote(true, { genericPower: 1 }))), null);
  assert.equal(paymentLine(withQuote(toggled(hasty, "HASTE_READY"), quote(true, { mana: 0, experience: 1 }))).short, true);
});

test("the title gives the whole cost as quoted: experience too, and free when there is none", () => {
  const pick = aim(play({ runes: withGreen }), IRELIA);
  const title = (cost) => pickDetail(withQuote(pick, quote(true, cost))).split(" · ")[0];
  assert.equal(title({ mana: 0 }), "免费");
  assert.equal(title({ mana: 2, powerByTrait: { green: 1 }, genericPower: 1, experience: 3 }), "2 法力 + 1 绿色符能 + 1 符能 + 3 经验");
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
  const taxed = withQuote(aim(play({ runes: withGreen }), PORO), quote(false, { mana: 3, powerByTrait: { green: 1 }, genericPower: 1, missingPower: 1, availablePowerByTrait: { green: 1 } }));
  assert.equal(payingRecycles(taxed).length, 4);
  assert.deepEqual(paymentLine(taxed), { text: "还差 1 点符能，勾选要回收的符文", short: true });
  const heavy = withQuote(taxed, quote(false, { mana: 3, genericPower: 6, missingPower: 5 }));
  assert.deepEqual(paymentLine(heavy), { text: "还差 5 点符能，可回收的符文不够", short: true });
  const both = withQuote(aim(play({ runes: { ...withGreen, R1: "red" }, requirement: { printedPowerTraits: ["green", "red"] } }), PORO), quote(false, { mana: 3, powerByTrait: { green: 2 }, missingPower: 1 }));
  assert.deepEqual(payingRecycles(both).map((c) => c.id).sort(), [recycle("G1"), recycle("R1")]);
  assert.equal(paymentLine(both).text, "还差 1 点绿/红色符能，勾选要回收的符文");
  // The tax is paid with a purple rune and the green one was taken off: green is what is missing.
  const swapped = withQuote(toggled(toggled(taxed, recycle("G1")), recycle("P1")), quote(false, { mana: 3, powerByTrait: { green: 1 }, genericPower: 1, missingPower: 1, availablePowerByTrait: { purple: 1 } }));
  assert.equal(paymentLine(swapped).text, "还差 1 点绿色符能，勾选要回收的符文");
  assert.deepEqual(payingRecycles(swapped).map((c) => c.id).sort(), [recycle("G1"), recycle("P1")]);
});

test("a card of two colors is paid with either, whichever the quote settles on, until the player names one", () => {
  // 危险温度: 1 blue or red, 回响 for 1 of any color. The pool has 1 red.
  const [BLUE, RED] = ["PRINTED_POWER:blue:1", "PRINTED_POWER:red:1"];
  const requirement = { targetDependentCosts: undefined, printedPowerTraits: ["blue", "red"], minimumPrintedPowerShortfall: 0, optionalCostChoices: [BLUE, RED, "ECHO"].map((id) => ({ id, label: id })) };
  const card = aim(play({ runes: { P1: "purple", B1: "blue", R1: "red" }, requirement }), PORO);
  const red = { availablePowerByTrait: { red: 1 } };
  const echoed = withQuote(toggled(card, "ECHO"), quote(false, { mana: 4, powerByTrait: { blue: 1 }, genericPower: 1, missingPower: 1, ...red }));
  assert.equal(paymentLine(echoed).text, "还差 1 点符能，勾选要回收的符文");
  assert.equal(payingRecycles(echoed).length, 3);
  // Without 回响 the red in the pool pays it all, though the quote takes the blue that is recycled too.
  const paid = withQuote(toggled(echoed, recycle("B1")), quote(true, { mana: 4, powerByTrait: { blue: 1 }, genericPower: 1, availablePowerByTrait: { red: 1, blue: 1 } }));
  const plain = withQuote(toggled(paid, "ECHO"), quote(true, { mana: 3, powerByTrait: { blue: 1 }, availablePowerByTrait: { red: 1, blue: 1 } }));
  assert.deepEqual([recycled(paid), recycled(plain)], [[recycle("B1")], []]);
  // Named blue, only blue will do; naming red gives blue up.
  const named = withQuote(toggled(card, BLUE), quote(false, { mana: 3, powerByTrait: { blue: 1 }, missingPower: 1, ...red }));
  assert.equal(paymentLine(named).text, "还差 1 点蓝色符能，勾选要回收的符文");
  assert.deepEqual(payingRecycles(named).map((c) => c.id), [recycle("B1")]);
  assert.deepEqual(toggled(named, RED).sel.optionalCosts.filter((c) => [BLUE, RED].includes(c)), [RED]);
});

test("an echo on top of a card of two colors takes either again, or has a color of its own", () => {
  const [GREEN, ECHO, LESS_GREEN] = ["PRINTED_POWER:green:1", "ECHO", "SPELL_POWER_REDUCTION:green:1"];
  const card = (printedPowerTraits, runes) =>
    aim(play({ runes, requirement: { targetDependentCosts: undefined, printedPowerTraits, minimumPrintedPowerShortfall: 0, optionalCostChoices: [GREEN, ECHO, LESS_GREEN].map((id) => ({ id, label: id })) } }), PORO);
  // 预时之门 repeats the card for its own cost: green is named and in the pool, the rest may be red though the quote says blue.
  const gate = withQuote(toggled(card(["blue", "green"], { G1: "green" }), GREEN, ECHO), quote(false, { mana: 2, powerByTrait: { green: 1, blue: 1 }, missingPower: 1, availablePowerByTrait: { green: 1 } }));
  assert.deepEqual([payingRecycles(gate).map((c) => c.id), paymentLine(gate).text], [[recycle("G1")], "还差 1 点蓝/绿色符能，勾选要回收的符文"]);
  // 辛德拉's costs 1 purple: two green in the pool do not pay it, and the purple rune stays with either color named or none.
  const syndra = { mana: 2, powerByTrait: { green: 1, purple: 1 } };
  let pick = withQuote(toggled(card(["green", "purple"], { P1: "purple", G1: "green" }), GREEN, ECHO), quote(false, { ...syndra, missingPower: 1, availablePowerByTrait: { green: 2 } }));
  assert.deepEqual([payingRecycles(pick).map((c) => c.id), paymentLine(pick).text], [[recycle("P1")], "还差 1 点紫色符能，勾选要回收的符文"]);
  pick = withQuote(toggled(pick, recycle("P1")), quote(true, { ...syndra, availablePowerByTrait: { green: 2, purple: 1 } }));
  pick = withQuote(toggled(pick, GREEN), quote(true, { ...syndra, availablePowerByTrait: { green: 2, purple: 1 } }));
  assert.deepEqual([recycled(pick), quoteStale(pick)], [[recycle("P1")], false]);
  // Nor when 实干研究员 takes the card's own power off, and the purple is all that is left.
  pick = withQuote(toggled(pick, LESS_GREEN), quote(true, { mana: 2, powerByTrait: { purple: 1 }, availablePowerByTrait: { green: 1, purple: 1 } }));
  assert.deepEqual([recycled(pick), quoteStale(pick)], [[recycle("P1")], false]);
});

test("one way to take off power gives up the other, and so does 急速 paid in one color", () => {
  for (const kind of ["SPELL_POWER_REDUCTION", "HASTE_READY"]) {
    const [RED, BLUE] = [`${kind}:red`, `${kind}:blue`];
    const card = play({ runes: purple, requirement: { minimumPrintedPowerShortfall: 0, optionalCostChoices: [RED, BLUE].map((id) => ({ id, label: id })) } });
    assert.deepEqual(toggled(aim(card, PORO), RED, BLUE).sel.optionalCosts.filter((c) => c.startsWith(kind)), [BLUE]);
  }
});

test("a rune the player adds on top stays when another choice changes, until it is put back", () => {
  // 危险温度 with one blue rune taken by itself and a second the player adds; then the color of the cost is named.
  const [BLUE, RED] = ["PRINTED_POWER:blue:1", "PRINTED_POWER:red:1"];
  const requirement = { targetDependentCosts: undefined, printedPowerTraits: ["blue", "red"], optionalCostChoices: [BLUE, RED].map((id) => ({ id, label: id })) };
  const card = aim(play({ runes: { B1: "blue", B2: "blue", R1: "red" }, requirement }), PORO);
  assert.deepEqual(recycled(card), [recycle("B1")]);
  const paid = (pick, trait, blue) => withQuote(pick, quote(true, { mana: 3, powerByTrait: { [trait]: 1 }, availablePowerByTrait: { blue } }));
  const two = paid(toggled(card, recycle("B2")), "blue", 2);
  const named = paid(toggled(two, BLUE), "blue", 2);
  assert.deepEqual([recycled(named), quoteStale(named), paymentLine(named).text], [[recycle("B1"), recycle("B2")], false, "需回收符文支付 1 蓝色符能 · 已选 2"]);
  // Naming red leaves the first blue one on the table, not the player's.
  const red = withQuote(toggled(named, RED), quote(false, { mana: 3, powerByTrait: { red: 1 }, missingPower: 1, availablePowerByTrait: { blue: 2 } }));
  assert.deepEqual([recycled(red), paymentLine(red).text], [[recycle("B2")], "还差 1 点红色符能，勾选要回收的符文"]);
  assert.deepEqual(recycled(paid(toggled(toggled(two, recycle("B2")), BLUE), "blue", 1)), [recycle("B1")]);
  // Taken in place of the first, it pays the cost and is no longer on top.
  assert.deepEqual(recycled(withQuote(toggled(two, recycle("B1"), BLUE), quote(true, { mana: 3, availablePowerByTrait: { blue: 1 } }))), []);
});

test("a rune added on top is still the player's after the cost took another color and an echo came and went", () => {
  // 危险温度 with one blue rune taken by itself and a second added, then paid in red.
  const [BLUE, RED, ECHO] = ["PRINTED_POWER:blue:1", "PRINTED_POWER:red:1", "ECHO"];
  const requirement = { targetDependentCosts: undefined, printedPowerTraits: ["blue", "red"], optionalCostChoices: [BLUE, RED, ECHO].map((id) => ({ id, label: id })) };
  let pick = aim(play({ runes: { B1: "blue", B2: "blue", R1: "red" }, requirement }), PORO);
  pick = withQuote(toggled(pick, recycle("B2")), quote(true, { mana: 1, powerByTrait: { blue: 1 }, availablePowerByTrait: { blue: 2 } }));
  pick = withQuote(toggled(pick, RED), quote(false, { mana: 1, powerByTrait: { red: 1 }, missingPower: 1, availablePowerByTrait: { blue: 2 } }));
  const both = { availablePowerByTrait: { blue: 1, red: 1 } };
  const red = quote(true, { mana: 1, powerByTrait: { red: 1 }, ...both });
  pick = withQuote(toggled(pick, recycle("R1")), red);
  const echoed = withQuote(toggled(pick, ECHO), quote(true, { mana: 2, powerByTrait: { red: 1 }, genericPower: 1, ...both }));
  assert.deepEqual([pick, echoed, withQuote(toggled(echoed, ECHO), red)].map(recycled), [1, 2, 3].map(() => [recycle("B2"), recycle("R1")]));
  // The red one was for the cost, so it goes once blue is to pay.
  assert.deepEqual(recycled(withQuote(toggled(pick, BLUE), quote(true, { mana: 1, powerByTrait: { blue: 1 }, ...both }))), [recycle("B2")]);
  // On top of an echo: the quote says red, though the blue rune would do, and the red one is still the one added.
  const plain = quote(true, { mana: 1, powerByTrait: { blue: 1 }, availablePowerByTrait: { blue: 1, purple: 1, red: 1 } });
  pick = withQuote(toggled(aim(play({ runes: { B1: "blue", P1: "purple", R1: "red" }, requirement }), PORO), ECHO), quote(false, { mana: 2, powerByTrait: { blue: 1 }, genericPower: 1, missingPower: 1, availablePowerByTrait: { blue: 1 } }));
  pick = withQuote(toggled(pick, recycle("P1")), quote(true, { mana: 2, powerByTrait: { blue: 1 }, genericPower: 1, availablePowerByTrait: { blue: 1, purple: 1 } }));
  pick = withQuote(toggled(pick, recycle("R1")), quote(true, { mana: 2, powerByTrait: { red: 1 }, genericPower: 1, availablePowerByTrait: { blue: 1, purple: 1, red: 1 } }));
  assert.deepEqual(recycled(withQuote(toggled(pick, ECHO), plain)), [recycle("B1"), recycle("R1")]);
});

test("a rune for power that has a color of its own goes with the cost that asked for it", () => {
  // 距破之舞 for 1 green or purple with two green in the pool. 辛德拉's echo takes purple by its own words, whatever pays the card.
  const [GREEN, SYNDRA] = [{ id: "PRINTED_POWER:green:1", label: "卡面费用：1 绿色符能" }, { id: "ECHO:SOURCE:S", label: "辛德拉回响：2 法力 + 1 紫色符能" }];
  const requirement = { targetDependentCosts: undefined, printedPowerTraits: ["green", "purple"], minimumPrintedPowerShortfall: 0, optionalCostChoices: [GREEN, SYNDRA] };
  const card = aim(play({ runes: { P1: "purple", P2: "purple" }, requirement }), PORO);
  const [mana, pool] = [2, (n) => ({ availablePowerByTrait: { green: 2, purple: n } })];
  for (const named of [[GREEN.id], []]) {
    let pick = withQuote(toggled(card, ...named, SYNDRA.id), quote(false, { mana, powerByTrait: { green: 1, purple: 1 }, missingPower: 1, ...pool(0) }));
    assert.equal(paymentLine(pick).text, "还差 1 点紫色符能，勾选要回收的符文");
    pick = withQuote(toggled(pick, recycle("P1")), quote(true, { mana, powerByTrait: { green: 1, purple: 1 }, ...pool(1) }));
    const without = withQuote(toggled(pick, SYNDRA.id), quote(true, { mana, powerByTrait: { green: 1 }, ...pool(1) }));
    // A second one is the player's own and stays.
    pick = withQuote(toggled(pick, recycle("P2")), quote(true, { mana, powerByTrait: { green: 1, purple: 1 }, ...pool(2) }));
    const own = withQuote(toggled(pick, SYNDRA.id), quote(true, { mana, powerByTrait: { green: 1 }, ...pool(2) }));
    assert.deepEqual([recycled(without), recycled(own)], [[], [recycle("P2")]]);
  }
  // So does the color the player named: green for the card, with an echo in either color on top that the blue in the pool pays.
  const GATE = { id: "ECHO", label: "授予回响：2 法力 + 1 蓝色/绿色符能" };
  const names = ["green", "blue"].map((t) => ({ id: `PRINTED_POWER:${t}:1`, label: t }));
  const blue = (n) => ({ availablePowerByTrait: { blue: 2, green: n } });
  let pick = aim(play({ runes: { G1: "green" }, requirement: { ...requirement, printedPowerTraits: ["blue", "green"], optionalCostChoices: [...names, GATE] } }), PORO);
  pick = withQuote(toggled(pick, names[0].id, GATE.id), quote(false, { mana, powerByTrait: { green: 1, blue: 1 }, missingPower: 1, ...blue(0) }));
  assert.equal(paymentLine(pick).text, "还差 1 点绿色符能，勾选要回收的符文");
  pick = withQuote(toggled(pick, recycle("G1")), quote(true, { mana, powerByTrait: { green: 1, blue: 1 }, ...blue(1) }));
  assert.deepEqual(recycled(withQuote(toggled(pick, names[1].id), quote(true, { mana, powerByTrait: { blue: 2 }, ...blue(1) }))), []);
});

test("a rune taken by itself never becomes the player's, however fast the next one is picked", () => {
  // 危险温度 with one blue rune taken by itself and a second added. Then red is named, and a red rune picked before the new price is there.
  const [BLUE, RED, ECHO] = ["PRINTED_POWER:blue:1", "PRINTED_POWER:red:1", "ECHO"];
  const requirement = { targetDependentCosts: undefined, printedPowerTraits: ["blue", "red"], optionalCostChoices: [BLUE, RED, ECHO].map((id) => ({ id, label: id })) };
  const paid = (pick, trait, pool, more = {}) => withQuote(pick, quote(true, { mana: 1, powerByTrait: { [trait]: 1 }, availablePowerByTrait: pool, ...more }));
  let pick = aim(play({ runes: { B1: "blue", B2: "blue", R1: "red" }, requirement }), PORO);
  pick = paid(toggled(pick, recycle("B2")), "blue", { blue: 2 });
  pick = paid(toggled(pick, RED, recycle("R1")), "red", { blue: 2, red: 1 });
  assert.deepEqual([recycled(pick), quoteStale(pick)], [[recycle("B2"), recycle("R1")], true]);
  const both = { blue: 1, red: 1 };
  pick = paid(pick, "red", both);
  const echoed = paid(toggled(pick, ECHO), "red", both, { genericPower: 1 });
  assert.deepEqual([pick, echoed, paid(toggled(echoed, ECHO), "red", both)].map(recycled), [1, 2, 3].map(() => [recycle("B2"), recycle("R1")]));
  // Picked while the runes of an echo just given up are still there: only the picked one stays.
  const free = { targetDependentCosts: undefined, printedPowerCost: 0, minimumPrintedPowerShortfall: 0, printedPowerTraits: [], optionalCostChoices: [{ id: ECHO, label: ECHO }] };
  let spell = withQuote(toggled(aim(play({ runes: { P1: "purple", R1: "red" }, requirement: free }), PORO), ECHO), quote(false, { mana: 2, genericPower: 1, missingPower: 1 }));
  spell = withQuote(toggled(spell, recycle("P1")), quote(true, { mana: 2, genericPower: 1, availablePowerByTrait: { purple: 1 } }));
  spell = withQuote(toggled(spell, ECHO, recycle("R1")), quote(true, { mana: 1, availablePowerByTrait: { purple: 1, red: 1 } }));
  assert.deepEqual(recycled(spell), [recycle("R1")]);
});

test("a card of two colors with a reduction on it offers both, unless the reduction leaves the named one", () => {
  // 危险温度 repeated by 预时之门 for its own cost, 实干研究员 taking 1 power off: named red, what is left may be blue or red.
  const [RED, GATE] = ["PRINTED_POWER:red:1", "ECHO"];
  const less = (trait) => `SPELL_POWER_REDUCTION:${trait}:1`;
  const ids = [RED, GATE, less("red"), less("blue")];
  const requirement = { targetDependentCosts: undefined, printedPowerTraits: ["blue", "red"], minimumPrintedPowerShortfall: 0, optionalCostChoices: ids.map((id) => ({ id, label: id })) };
  const card = toggled(aim(play({ runes: { R1: "red", B1: "blue", P1: "purple" }, requirement }), PORO), RED, GATE);
  const choices = ["blue", "red"].map((trait) => ({ id: less(trait), label: trait }));
  const left = (pick, trait) => withQuote(pick, quote(false, { mana: 2, powerByTrait: { [trait]: 1 }, missingPower: 1, spellPowerReductionChoices: choices }));
  for (const pick of [left(card, "blue"), left(toggled(card, less("red")), "blue")])
    assert.deepEqual([payingRecycles(pick).map((c) => c.id), paymentLine(pick).text], [[recycle("R1"), recycle("B1")], "还差 1 点蓝/红色符能，勾选要回收的符文"]);
  assert.deepEqual(payingRecycles(left(toggled(card, less("blue")), "red")).map((c) => c.id), [recycle("R1")]);
});

test("a rune only the quoted split of two colors uses is asked about once more", () => {
  // 危险温度 repeated twice over with 2 red in the pool and a blue rune for the third; then its own 回响 is left out.
  const [GATE, ECHO] = ["GATE", "ECHO"];
  const requirement = { targetDependentCosts: undefined, printedPowerTraits: ["blue", "red"], minimumPrintedPowerShortfall: 0, optionalCostChoices: [GATE, ECHO].map((id) => ({ id, label: id })) };
  const pool = { availablePowerByTrait: { red: 2, blue: 1 } };
  let pick = toggled(aim(play({ runes: { B1: "blue" }, requirement }), PORO), GATE, ECHO);
  pick = withQuote(pick, quote(false, { mana: 5, powerByTrait: { red: 2 }, genericPower: 1, missingPower: 1, availablePowerByTrait: { red: 2 } }));
  pick = withQuote(toggled(pick, recycle("B1")), quote(true, { mana: 5, powerByTrait: { red: 2 }, genericPower: 1, ...pool }));
  assert.deepEqual([recycled(pick), withoutDoubtful(pick)], [[recycle("B1")], null]);
  pick = withQuote(toggled(pick, ECHO), quote(true, { mana: 3, powerByTrait: { blue: 1, red: 1 }, ...pool }));
  assert.deepEqual([recycled(pick), quoteStale(pick), recycled(withoutDoubtful(pick))], [[recycle("B1")], false, []]);
  // With no power to spare there is nothing to ask.
  const even = withQuote(toggled(pick, ECHO), quote(true, { mana: 5, powerByTrait: { blue: 1, red: 1 }, genericPower: 1, ...pool }));
  assert.equal(withoutDoubtful(even), null);
});

test("mana a unit brings for the spell leaves as many runes untapped", () => {
  // 借鉴历史 for 4 with four ready runes; 拉克丝 brings 2.
  const LUX = "LUX:SPELL_ONLY";
  const taps = (pick) => pick.sel.optionalCosts.filter((c) => c.startsWith("TAP_RUNE:")).length;
  const runes = { A: "blue", B: "blue", C: "blue", D: "blue" };
  const requirement = { manaCost: 4, minimumManaCost: 4, minimumPrintedPowerShortfall: 0, printedPowerCost: 0, printedPowerTraits: [], optionalCostChoices: [{ id: LUX, label: "拉克丝" }] };
  const card = play({ runes, requirement });
  card.action.requirement.paymentResourcePowerByChoice[LUX] = { mana: 2, spellOnly: true };
  const spell = aim(card, PORO);
  assert.deepEqual([taps(spell), taps(toggled(spell, LUX)), taps(toggled(spell, LUX, LUX))], [4, 2, 4]);
});

test("a rune recycled while ready is tapped first, in place of one that stays", () => {
  const [A, B, C] = ["A", "B", "C"].map((id) => ({ tap: `TAP_RUNE:${id}`, recycle: recycle(id) }));
  const { action } = play({ runes: { A: "red", B: "red", C: "red" } });
  const paid = (costs, ready) => [...tapBeforeRecycle({ ...action, ready }, { targets: [], optionalCosts: costs }).optionalCosts].sort();
  assert.deepEqual(paid([A.tap, B.tap, A.recycle, C.recycle], ["A", "B", "C"]), [A.recycle, C.recycle, A.tap, C.tap]);
  // One already tapped has no mana to give, and a rune that is tapped and recycled anyway needs nothing.
  assert.deepEqual(paid([A.tap, B.tap, C.recycle], ["A", "B"]), [C.recycle, A.tap, B.tap]);
  assert.deepEqual(paid([A.tap, A.recycle], ["A"]), [A.recycle, A.tap]);
});

test("a quote that turns the play down with no figure gives the server's reason until the choices change", () => {
  const refused = withQuote(aim(play({ runes: withGreen }), IRELIA), { isValid: false, canPay: false, message: "" }, "目标减费选择无效或来源已改变。");
  assert.deepEqual(paymentLine(refused), { text: "目标减费选择无效或来源已改变。", short: true });
  assert.equal(paymentLine(toggled(refused, LESS_POWER))?.short ?? false, false);
  // No answer at all (a dropped connection) holds nothing back: confirming asks again.
  assert.equal(paymentLine(withQuote(refused, null))?.short ?? false, false);
});

/* 强制征召 takes a unit of up to 3 might, or any with 5 experience paid on top: here only 艾瑞莉娅 is above that. */
const EXPERIENCE = "SPEND_EXPERIENCE:5";
const drafting = (targetPayment = { requiredOptionalCostsByTargetObjectId: { [IRELIA]: [EXPERIENCE] } }) =>
  play({ runes: withGreen, requirement: { optionalCostChoices: [{ id: EXPERIENCE, label: "消耗 5 经验：移除目标战力上限" }], targetPayment } });
const aimed = (pick, target) => priced(aim(pick, target));
const pays = (pick) => pick.sel.optionalCosts.includes(EXPERIENCE);
/** How the bar shows that cost: whether it is ticked, and whether the player can change it. */
const box = (pick) => {
  const html = renderToStaticMarkup(createElement(PickBar, { pick, cardNo: "OGN·069/298", choices: [], otherActions: [], objects: {}, badges: new Map(), link: null }));
  const input = html.slice(0, html.indexOf("消耗 5 经验")).match(/<input[^>]*>/g).at(-1);
  return [input.includes("checked"), !input.includes("disabled")];
};

test("an extra cost its target cannot do without is paid by itself, for as long as that is the target", () => {
  const large = aimed(drafting(), IRELIA);
  assert.deepEqual([pays(large), targetCosts(large)], [true, [EXPERIENCE]]);
  assert.deepEqual(box(large), [true, false]);
  assert.ok(pays(toggled(large, EXPERIENCE)), "it cannot be taken off");
  assert.ok(pays(toggled(large, recycle("P1"))));
  // Another target taken instead leaves it to the player again, and the first one taken anew asks for it again.
  const small = aimed(rewind(large, 0), PORO);
  assert.deepEqual([pays(small), targetCosts(small), box(small)], [false, [], [false, true]]);
  assert.deepEqual(box(toggled(small, EXPERIENCE)), [true, true]);
  assert.deepEqual([pays(toggled(small, EXPERIENCE)), pays(toggled(small, EXPERIENCE, EXPERIENCE))], [true, false]);
  assert.ok(pays(aimed(rewind(small, 0), IRELIA)));
});

test("a target the server names no cost for leaves every extra cost to the player", () => {
  for (const payment of [null, {}, { spellshieldTaxPowerByTargetObjectId: { [IRELIA]: 1 } }]) {
    const pick = aimed(drafting(payment), IRELIA);
    assert.deepEqual([pays(pick), pays(toggled(pick, EXPERIENCE)), pays(toggled(pick, EXPERIENCE, EXPERIENCE))], [false, true, false]);
  }
});
