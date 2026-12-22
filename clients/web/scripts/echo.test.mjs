// Run from clients/web with node --test scripts/echo.test.mjs. Vite resolves the app's TypeScript imports.
import { strict as assert } from "node:assert";
import { test } from "node:test";
import { runnerImport } from "vite";

const load = async (file) => (await runnerImport(file, { configFile: false })).module;
const { buildCommand, initialSelection, objectActions } = await load("./src/game/actions.ts");
const { applyChoice, carryPick, chosenTargets, offeredCosts, placeFiltered, quoteStale, rewind, skipDeadTargets, skipped, targetOptions, targetTaken, toggleCost, withPowerCut, withQuote } = await load("./src/ui/table/pick.ts");

const list = (...ids) => ids.map((id) => ({ id, label: id }));
const bindings = [["sourceObjectId", "selectedSource"], ["mode", "selectedMode"], ["targetObjectIds", "selectedTargets"], ["destination", "selectedDestination"], ["optionalCosts", "selectedOptionalCosts"]].map(([field, source]) => ({ field, source }));
const prompt = (requirements, promptId = "p") => ({
  promptId,
  candidates: [{ action: "PLAY_CARD", enabled: true, label: "打出", commandTemplate: { cmdType: "PLAY_CARD", bindings }, metadata: { sourceRequirements: requirements.map((r) => ({ sourceObjectId: "SPELL", ...r })) } }],
});
/** The play as the menu starts it: the card's first way to be played, unless another is named. */
const play = (requirements, index = 0) => {
  const action = objectActions(prompt(requirements)).get("SPELL")[index];
  return skipDeadTargets({ action, sel: initialSelection(action), step: 0, group: [] });
};
const now = (pick) => pick.action.steps[pick.step];
/** What the table offers at the current step. */
const offered = (pick) => placeFiltered(pick, now(pick), targetOptions(pick, now(pick))?.choices ?? now(pick).choices).filter((c) => !targetTaken(pick, c.id)).map((c) => c.label);
/** Answers steps one after another, by what the table calls each choice. */
const answer = (pick, ...labels) => labels.reduce((p, label) => skipDeadTargets(applyChoice(p, now(p), now(p).choices.find((c) => c.label === label).id)), pick);
const tick = (pick, ...ids) => ids.reduce(toggleCost, pick);
const done = (pick) => pick.step >= pick.action.steps.length;
/** The command as it is sent. A field left undefined would reach the server as null over the binary protocol, and it refuses that. */
const sent = (pick) => {
  const command = buildCommand(pick.action, pick.sel);
  assert.deepEqual(JSON.parse(JSON.stringify(command)), command);
  return command;
};
const repeats = (pick) => sent(pick).repeatChoices;
/** The bar's row of steps: what was answered, the step it is at in brackets, what is still to come. */
const row = (pick) =>
  pick.action.steps.flatMap((s, i) => {
    if (i >= pick.step) return i === pick.step ? [`[${s.label}]`] : [s.label];
    const id = pick.trail[i];
    return id === false ? [] : [s.role === "repeat" ? s.label : s.choices.find((c) => c.id === id)?.label ?? "不选"];
  });

const target = (ids, more = {}) => ({ minTargetCount: 1, maxTargetCount: 1, targetScopeLabel: "单位", targetChoicesByIndex: { 0: list(...ids) }, ...more });
const echo = (...ids) => ({ optionalCostChoices: ids.map((id) => ({ id, label: "卡牌回响：2 法力" })), repeatCostChoiceIds: ids });

/* 大幕渐起: ready a unit. */
const curtain = { cardNo: "UNL·009/219", ...target(["A", "B"]), ...echo("ECHO") };

test("an echo paid for asks for its own target in the same row, and may take the same unit again", () => {
  const first = answer(play([curtain]), "A");
  assert.deepEqual([done(first), repeats(first)], [true, undefined]);
  const asked = tick(first, "ECHO");
  assert.deepEqual([row(asked), offered(asked)], [["A", "回响", "[选择单位]"], ["A", "B"]]);
  const other = answer(asked, "B");
  assert.deepEqual([done(other), row(other)], [true, ["A", "回响", "B"]]);
  const command = sent(other);
  assert.deepEqual([command.targetObjectIds, command.repeatChoices], [["A"], [{ mode: "", targetObjectIds: ["B"], destination: "", movementDestinations: [] }]]);
  assert.deepEqual(repeats(answer(asked, "A"))[0].targetObjectIds, ["A"]);
  assert.deepEqual([...chosenTargets(other.sel)], ["A", "B"]);
});

test("an echo given up takes its choices along, and leaves those of another", () => {
  const twice = { ...curtain, ...echo("ECHO", "ECHO:SOURCE:S") };
  const both = answer(tick(answer(tick(answer(play([twice]), "A"), "ECHO"), "B"), "ECHO:SOURCE:S"), "A");
  assert.deepEqual([row(both), repeats(both).map((r) => r.targetObjectIds)], [["A", "回响", "B", "回响", "A"], [["B"], ["A"]]]);
  const one = tick(both, "ECHO");
  assert.deepEqual([done(one), row(one), repeats(one).map((r) => r.targetObjectIds)], [true, ["A", "回响", "A"], [["A"]]]);
  const none = tick(one, "ECHO:SOURCE:S");
  assert.deepEqual([row(none), repeats(none)], [["A"], undefined]);
  // Given up while it still asks.
  assert.deepEqual(row(tick(tick(one, "ECHO"), "ECHO")), ["A", "回响", "A"]);
});

test("each answer of an echo is taken back by itself, with what came after it", () => {
  const twice = { ...curtain, ...echo("ECHO", "ECHO:SOURCE:S") };
  const both = answer(tick(answer(tick(answer(play([twice]), "A"), "ECHO"), "B"), "ECHO:SOURCE:S"), "A");
  // The first echo's target: the second one stays paid for and asks again.
  const again = rewind(both, 2);
  assert.deepEqual([row(again), again.sel.optionalCosts, offered(again)], [["A", "回响", "[选择单位]", "回响"], ["ECHO", "ECHO:SOURCE:S"], ["A", "B"]]);
  assert.deepEqual(row(answer(again, "A")), ["A", "回响", "A", "回响", "[选择单位]"]);
  assert.deepEqual(row(rewind(both, 4)), ["A", "回响", "B", "回响", "[选择单位]"]);
  // The echo itself is given up; the play's own target starts everything over, as ever.
  assert.deepEqual([row(rewind(both, 1)), rewind(both, 1).sel.optionalCosts], [["A", "回响", "A"], ["ECHO:SOURCE:S"]]);
  assert.deepEqual([row(rewind(both, 0)), rewind(both, 0).sel], [["[选择单位]"], { targets: [], optionalCosts: [] }]);
});

/* 火箭轰击: 4 damage to a unit in a base, or destroy an equipment. */
const rocket = [
  { cardNo: "SFD·077/221", mode: "BASE_UNIT_DAMAGE_4", modeLabel: "对基地单位造成 4 点伤害", ...target(["U1", "U2"], { targetScopeLabel: "基地单位" }), ...echo("ECHO") },
  { cardNo: "SFD·077/221", mode: "DESTROY_EQUIPMENT", modeLabel: "摧毁一件装备", ...target(["E1", "E2"], { targetScopeLabel: "装备" }), ...echo("ECHO") },
];

test("a card of several effects asks which one its echo has, then what that one needs", () => {
  const asked = tick(answer(play(rocket), "U1"), "ECHO");
  assert.deepEqual([row(asked), offered(asked)], [["U1", "回响", "[选择效果]"], ["对基地单位造成 4 点伤害", "摧毁一件装备"]]);
  const equipment = answer(asked, "摧毁一件装备");
  assert.deepEqual([row(equipment), offered(equipment)], [["U1", "回响", "摧毁一件装备", "[选择装备]"], ["E1", "E2"]]);
  const other = answer(equipment, "E2");
  assert.deepEqual(repeats(other).map((r) => [r.mode, r.targetObjectIds]), [["DESTROY_EQUIPMENT", ["E2"]]]);
  assert.equal(sent(other).mode, "BASE_UNIT_DAMAGE_4");
  // Another effect has other targets.
  const back = rewind(other, 2);
  assert.deepEqual([row(back), offered(answer(back, "对基地单位造成 4 点伤害"))], [["U1", "回响", "[选择效果]"], ["U1", "U2"]]);
  assert.deepEqual(row(rewind(other, 3)), ["U1", "回响", "摧毁一件装备", "[选择装备]"]);
  // With no equipment on the table there is one effect, and nothing to ask about it.
  assert.deepEqual(row(tick(answer(play([rocket[0]]), "U1"), "ECHO")), ["U1", "回响", "[选择基地单位]"]);
});

/* 完美谢幕: four effects, each once; an echo for 1 mana, for 1 power and for both. */
const ECHOES = ["ECHO", "ECHO:PRINTED:2", "ECHO:PRINTED:3"];
const finale = [
  ["DRAW_1", "抽 1 张", { minTargetCount: 0, maxTargetCount: 0, targetChoicesByIndex: {} }],
  ["BATTLEFIELD_UNIT_DAMAGE_2", "战场 2 伤害", target(["F1", "F2"])],
  ["BASE_UNIT_DAMAGE_3", "基地 3 伤害", target(["B1"])],
  ["BATTLEFIELD_UNIT_POWER_MINUS_4", "战场单位战力 -4", target(["F1", "F2"])],
].map(([mode, modeLabel, targets]) => ({ cardNo: "UNL·182/219", mode, modeLabel, ...targets, ...echo(...ECHOES), requiresDistinctRepeatModes: true }));

test("where each time must have another effect, the ones used are gone and the last one is taken by itself", () => {
  let pick = tick(play(finale), ECHOES[1]);
  assert.deepEqual([row(pick), offered(pick)], [["回响", "[选择效果]"], ["战场 2 伤害", "基地 3 伤害", "战场单位战力 -4"]]);
  pick = tick(answer(pick, "战场单位战力 -4", "F2"), ECHOES[0]);
  assert.deepEqual(offered(pick), ["战场 2 伤害", "基地 3 伤害"]);
  pick = tick(answer(pick, "战场 2 伤害", "F2"), ECHOES[2]);
  // Which one it is reads in the row, with nothing of its own to take back.
  assert.deepEqual(row(pick), ["回响", "战场单位战力 -4", "F2", "回响", "战场 2 伤害", "F2", "回响 · 基地 3 伤害", "[选择单位]"]);
  pick = answer(pick, "B1");
  assert.deepEqual(repeats(pick).map((r) => [r.mode, r.targetObjectIds]), [["BATTLEFIELD_UNIT_POWER_MINUS_4", ["F2"]], ["BATTLEFIELD_UNIT_DAMAGE_2", ["F2"]], ["BASE_UNIT_DAMAGE_3", ["B1"]]]);
  // Taken back up to the first echo's effect, the later ones choose again from what is left then.
  const again = answer(rewind(pick, 1), "基地 3 伤害", "B1");
  assert.deepEqual([row(again).slice(3), offered(again)], [["回响", "[选择效果]", "回响"], ["战场 2 伤害", "战场单位战力 -4"]]);
  // With the first echo given up, its effect is free for the one being asked about.
  assert.deepEqual(offered(rewind(again, 0)), ["战场 2 伤害", "基地 3 伤害", "战场单位战力 -4"]);
});

test("an echo with no effect left for it is not offered", () => {
  const ids = (pick) => offeredCosts(pick).map((c) => c.id);
  // Nothing in a base or on a battlefield but one unit: two effects in all.
  const two = finale.slice(0, 2);
  assert.deepEqual(ids(play(two)), ECHOES);
  const pick = answer(tick(play(two), ECHOES[0]), "F1");
  assert.deepEqual([row(pick), ids(pick)], [["回响 · 战场 2 伤害", "F1"], [ECHOES[0]]]);
  assert.deepEqual(ids(tick(pick, ECHOES[0])), ECHOES);
});

/* 风箱炎息: up to three units in one place. A and B are at F1, C and D in a base. */
const bellows = {
  cardNo: "SFD·080/221",
  minTargetCount: 0,
  maxTargetCount: 3,
  targetScopeLabel: "单位",
  targetChoicesByIndex: Object.fromEntries([0, 1, 2].map((i) => [i, list("A", "B", "C", "D")])),
  destinationChoicesByTargetObjectId: { A: list("F1"), B: list("F1"), C: list("BASE"), D: list("BASE") },
  ...echo("ECHO"),
};

test("an echo's units share a place of their own, and are left out on their own", () => {
  const first = answer(play([bellows]), "A", "B");
  assert.deepEqual([done(first), row(first)], [true, ["A", "B"]]);
  const asked = tick(first, "ECHO");
  assert.deepEqual([row(asked).slice(0, 4), offered(asked)], [["A", "B", "回响", "[选择单位 1]"], ["A", "B", "C", "D"]]);
  const away = answer(asked, "C");
  assert.deepEqual(offered(away), ["D"]);
  assert.deepEqual(repeats(answer(away, "D"))[0].targetObjectIds, ["C", "D"]);
  // Left empty after one, though the play itself has two.
  const left = skipDeadTargets(skipped(away));
  assert.deepEqual([done(left), repeats(left)[0].targetObjectIds], [true, ["C"]]);
});

/* 诱饵: an enemy unit to a place with others of its side. */
const bait = {
  cardNo: "SFD·129/221",
  ...target(["V", "W"], { targetScopeLabel: "敌方单位" }),
  destinationLabel: "移动目的地",
  destinationChoices: list("BASE:乙", "BATTLEFIELD:F1", "BATTLEFIELD:F2"),
  destinationChoicesByTargetObjectId: { V: list("BATTLEFIELD:F1", "BATTLEFIELD:F2"), W: list("BASE:乙", "BATTLEFIELD:F2") },
  ...echo("ECHO"),
};

test("an echo that moves a unit asks where that one goes", () => {
  const asked = tick(answer(play([bait]), "V", "BATTLEFIELD:F1"), "ECHO");
  const aimed = answer(asked, "W");
  assert.deepEqual([now(aimed).role, offered(aimed)], ["destination", ["BASE:乙", "BATTLEFIELD:F2"]]);
  const pick = answer(aimed, "BASE:乙");
  const command = sent(pick);
  assert.deepEqual([command.targetObjectIds, command.destination], [["V"], "BATTLEFIELD:F1"]);
  assert.deepEqual(command.repeatChoices.map((r) => [r.targetObjectIds, r.destination]), [[["W"], "BASE:乙"]]);
  assert.deepEqual(row(rewind(pick, 4)), ["V", "BATTLEFIELD:F1", "回响", "W", "[移动目的地]"]);
});

test("a move of each unit on its own goes for the echo's units too", () => {
  // 虚空来袭 with an echo given to it.
  const places = list("F1", "F2", "BASE");
  const assault = {
    ...target(["U", "V"], { minTargetCount: 1 }),
    movementDestinationChoicesByIndex: { 0: places },
    movementDestinationChoicesByTargetObjectId: { U: list("F1", "F2"), V: list("F2", "BASE") },
    ...echo("ECHO"),
  };
  const aimed = answer(tick(answer(play([assault]), "U", "F1"), "ECHO"), "V");
  assert.deepEqual([now(aimed).role, offered(aimed)], ["move", ["F2", "BASE"]]);
  const pick = answer(aimed, "BASE");
  const command = sent(pick);
  assert.deepEqual([command.movementDestinations, command.repeatChoices[0].movementDestinations, command.repeatChoices[0].targetObjectIds], [["F1"], ["BASE"], ["V"]]);
});

test("a spell of two effects chooses two for its echo, each with its targets", () => {
  // 炫音返场 with an echo from 预时之门.
  const encore = {
    cardNo: "RAD·152/167",
    requiredModeCount: 2,
    modeChoices: [
      { mode: "DAMAGE", minTargetCount: 1, maxTargetCount: 1, targetChoicesByIndex: { 0: list("X", "Y") } },
      { mode: "MINIONS", minTargetCount: 0, maxTargetCount: 0, targetChoicesByIndex: {} },
      { mode: "MIGHT", minTargetCount: 0, maxTargetCount: 1, targetChoicesByIndex: { 0: list("X", "Y") } },
    ],
    ...echo("ECHO:GRANTED:1"),
  };
  const asked = tick(answer(play([encore]), "X"), "ECHO:GRANTED:1");
  assert.deepEqual(offered(asked), ["伤害＋随从", "伤害＋战力", "随从＋战力"]);
  const pick = answer(asked, "伤害＋战力", "Y", "X");
  const command = sent(pick);
  assert.deepEqual(command.modeChoices, [{ mode: "DAMAGE", targetObjectIds: ["X"] }, { mode: "MINIONS", targetObjectIds: [] }]);
  assert.deepEqual(command.repeatChoices.map((r) => [r.targetObjectIds, r.modeChoices]), [[[], [{ mode: "DAMAGE", targetObjectIds: ["Y"] }, { mode: "MIGHT", targetObjectIds: ["X"] }]]]);
  assert.deepEqual([...chosenTargets(pick.sel)], ["X", "Y"]);
});

test("only the ways to play the card that are paid alike are ways to repeat it", () => {
  // The same card played from the graveyard for its flow cost.
  const flow = rocket.map((r) => ({ ...r, flowCostChoiceId: "FLOW:1" }));
  assert.deepEqual(offered(tick(answer(play([...rocket, ...flow], 2), "U1"), "ECHO")).length, 2);
});

test("a card discarded for one more time gives way to another", () => {
  // 怒吼清算: discard a card to do it again, once.
  const [ONE, TWO] = ["DISCARD_HAND_CARD:h1", "DISCARD_HAND_CARD:h2"];
  const first = answer(tick(answer(play([{ ...curtain, ...echo(ONE, TWO) }]), "A"), ONE), "B");
  const other = tick(first, TWO);
  assert.deepEqual([other.sel.optionalCosts, row(other)], [[TWO], ["A", "回响", "[选择单位]"]]);
  // A card's own echoes add up.
  assert.deepEqual(tick(play(finale), ECHOES[0], ECHOES[1]).sel.optionalCosts, ECHOES.slice(0, 2));
});

test("an echo with nothing to choose, or none of its own, asks nothing", () => {
  const draw = { cardNo: "OGN·048/298", minTargetCount: 0, maxTargetCount: 0, targetChoicesByIndex: {}, ...echo("ECHO") };
  const drawn = tick(play([draw]), "ECHO");
  assert.deepEqual([done(drawn), drawn.action.steps, repeats(drawn)], [true, [], undefined]);
  // A server that does not say which costs repeat takes the same targets again, as before.
  const { repeatCostChoiceIds: _ids, ...old } = curtain;
  const same = tick(answer(play([old]), "A"), "ECHO");
  assert.deepEqual([done(same), row(same), repeats(same)], [true, ["A"], undefined]);
});

test("the price is asked for once every choice is made, and again when an echo aims elsewhere", () => {
  const paid = (pick) => withQuote(pick, { isValid: true, canPay: true, message: "", cost: { mana: 4, missingMana: 0, missingPower: 0, missingExperience: 0 } });
  const first = answer(play([curtain]), "A");
  // A target may add to the cost (法盾), so it is asked for before the player confirms.
  assert.equal(quoteStale(first), true);
  const asked = tick(paid(first), "ECHO");
  assert.equal(quoteStale(asked), false);
  const echoed = answer(asked, "B");
  assert.deepEqual([quoteStale(echoed), quoteStale(paid(echoed))], [true, false]);
  const back = rewind(paid(echoed), 2);
  assert.equal(quoteStale(back), false);
  assert.deepEqual([quoteStale(answer(back, "A")), quoteStale(answer(back, "B"))], [true, false]);
});

test("a unit only the echo aims at counts for what the spell costs less", () => {
  // 艾瑞莉娅 is IRELIA: a spell aimed at her costs 1 less.
  const CUT = "TARGETED_SPELL_REDUCTION:x";
  const cuts = ["MANA", "POWER"].map((kind) => ({ id: `${CUT}:${kind}`, label: kind, objectIds: ["IRELIA"] }));
  const spell = { ...curtain, ...target(["A", "IRELIA"]), minimumPrintedPowerShortfall: 1, printedPowerCost: 1, optionalCostChoices: [...curtain.optionalCostChoices, ...cuts] };
  const first = withPowerCut(answer(play([spell]), "A"));
  assert.deepEqual(offeredCosts(first).map((c) => c.id), ["ECHO"]);
  const aimed = withPowerCut(answer(tick(first, "ECHO"), "IRELIA"));
  assert.deepEqual([offeredCosts(aimed).length, aimed.sel.optionalCosts], [3, [`${CUT}:POWER`, "ECHO"]]);
  // Settled once: neither taken a second time nor put back when the player takes the other.
  assert.deepEqual(withPowerCut(aimed).sel.optionalCosts, aimed.sel.optionalCosts);
  const mana = tick(aimed, `${CUT}:MANA`);
  assert.deepEqual(withPowerCut(mana).sel.optionalCosts, mana.sel.optionalCosts);
});

test("the same play offered again keeps what its echo does", () => {
  const pick = answer(tick(answer(play(rocket), "U1"), "ECHO"), "摧毁一件装备", "E1");
  const kept = carryPick(pick, objectActions(prompt(rocket, "q")));
  assert.deepEqual([kept.action.promptId, row(kept), repeats(kept).map((r) => [r.mode, r.targetObjectIds])], ["q", ["U1", "回响", "摧毁一件装备", "E1"], [["DESTROY_EQUIPMENT", ["E1"]]]]);
  // With one equipment gone the offer is another one.
  assert.equal(carryPick(pick, objectActions(prompt([rocket[0], { ...rocket[1], ...target(["E2"]) }], "q"))), null);
});
