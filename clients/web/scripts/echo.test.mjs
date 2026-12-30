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

test("an answer taken back leaves the effects settled before it as they were", () => {
  // The last echo had one effect left to take. The first is given up and paid for again, and now its own is the one left.
  let pick = tick(answer(tick(play(finale), ECHOES[0]), "战场 2 伤害", "F1"), ECHOES[1]);
  pick = answer(tick(answer(pick, "战场单位战力 -4", "F1"), ECHOES[2]), "B1");
  pick = answer(tick(pick, ECHOES[0], ECHOES[0]), "F2");
  const all = ["回响", "战场单位战力 -4", "F1", "回响 · 基地 3 伤害", "B1", "回响 · 战场 2 伤害", "F2"];
  assert.deepEqual(row(pick), all);
  const last = rewind(pick, 6);
  assert.deepEqual([row(last), offered(last)], [[...all.slice(0, 6), "[选择单位]"], ["F1", "F2"]]);
  assert.deepEqual(sent(answer(last, "F2")), sent(pick));
  // The one before it keeps its effect too, though the last one's is free again.
  const before = rewind(pick, 4);
  assert.deepEqual([row(before), offered(before)], [[...all.slice(0, 4), "[选择单位]", "回响"], ["B1"]]);
  assert.deepEqual(sent(answer(before, "B1", "F2")), sent(pick));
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

/* 虚空来袭: a friendly unit, then an enemy one, each to a place of its own. U1 is in 甲's base and U2 at F1; V is at F1 and W in 乙's base. */
const [HOME, AWAY, F1, F2] = ["BASE:甲", "BASE:乙", "BATTLEFIELD:F1", "BATTLEFIELD:F2"];
const assault = {
  minTargetCount: 2,
  maxTargetCount: 2,
  targetScopeLabel: "友方单位，然后敌方单位",
  targetChoicesByIndex: { 0: list("U1", "U2"), 1: list("V", "W") },
  movementDestinationChoicesByIndex: { 0: list(HOME, F1, F2), 1: list(AWAY, F1, F2) },
  movementDestinationChoicesByTargetObjectId: { U1: list(F1, F2), U2: list(HOME, F2), V: list(AWAY, F2), W: list(F1, F2) },
  ...echo("ECHO"),
};

test("an echo that moves two units asks where each of its own goes", () => {
  let pick = tick(answer(play([assault]), "U1", F2, "V", AWAY), "ECHO");
  assert.deepEqual([row(pick), offered(pick)], [["U1", F2, "V", AWAY, "回响", "[选择友方单位]", "移到哪里", "选择敌方单位", "移到哪里"], ["U1", "U2"]]);
  pick = answer(pick, "U2");
  assert.deepEqual(offered(pick), [HOME, F2]);
  pick = answer(pick, HOME);
  assert.deepEqual(offered(pick), ["V", "W"]);
  pick = answer(pick, "W");
  assert.deepEqual(offered(pick), [F1, F2]);
  pick = answer(pick, F1);
  const command = sent(pick);
  assert.deepEqual([command.targetObjectIds, command.movementDestinations], [["U1", "V"], [F2, AWAY]]);
  assert.deepEqual(command.repeatChoices, [{ mode: "", targetObjectIds: ["U2", "W"], destination: "", movementDestinations: [HOME, F1] }]);
  // Another enemy unit has other places, and leaves the friendly one where it goes.
  const other = answer(rewind(pick, 7), "V");
  assert.deepEqual([row(other), offered(other)], [["U1", F2, "V", AWAY, "回响", "U2", HOME, "V", "[移到哪里]"], [AWAY, F2]]);
  assert.deepEqual(repeats(answer(other, F2)).map((r) => [r.targetObjectIds, r.movementDestinations]), [[["U2", "V"], [HOME, F2]]]);
});

/* 升龙踢 with 6 experience: an enemy unit to move, then one to stun. V is at F1, W at F2 and X in 乙's base. */
const kick = {
  cardNo: "UNL-038/219",
  minTargetCount: 2,
  maxTargetCount: 2,
  targetScopeLabel: "敌方单位",
  allowsRepeatedTargets: true,
  targetChoicesByIndex: { 0: list("V", "W", "X"), 1: list("V", "W", "X") },
  destinationLabel: "移动目的地",
  destinationChoices: list(AWAY, F1, F2),
  destinationChoicesByTargetObjectId: { V: list(F2), W: list(AWAY, F1), X: list(F1, F2) },
  movementTargetIndex: 0,
  ...echo("ECHO"),
};

test("only the target that moves says where to, in the play and in its echo", () => {
  const moved = answer(play([kick]), "V");
  // W and V can go to no place in common, and the unit moved may be the one stunned.
  assert.deepEqual(offered(moved), ["V", "W", "X"]);
  const aimed = answer(moved, "W");
  assert.deepEqual([now(aimed).role, offered(aimed)], ["destination", [F2]]);
  const asked = answer(tick(answer(aimed, F2), "ECHO"), "W", "V");
  assert.deepEqual([now(asked).role, offered(asked)], ["destination", [AWAY, F1]]);
  const command = sent(answer(asked, F1));
  assert.deepEqual([command.targetObjectIds, command.destination], [["V", "W"], F2]);
  assert.deepEqual(command.repeatChoices.map((r) => [r.targetObjectIds, r.destination]), [[["W", "V"], F1]]);
  // Where the server names no such target, all of them move.
  assert.deepEqual(offered(answer(play([{ ...kick, movementTargetIndex: null }]), "V")), ["V", "X"]);
});

/* 炫音返场 with an echo from 预时之门: two effects, which may take the same unit. */
const GRANTED = "ECHO:GRANTED:1";
const encore = (...units) => ({
  cardNo: "RAD·152/167",
  requiredModeCount: 2,
  allowsRepeatedTargets: true,
  modeChoices: [
    { mode: "DAMAGE", minTargetCount: 1, maxTargetCount: 1, targetChoicesByIndex: { 0: list(...units) } },
    { mode: "MINIONS", minTargetCount: 0, maxTargetCount: 0, targetChoicesByIndex: {} },
    { mode: "MIGHT", minTargetCount: 0, maxTargetCount: 2, targetChoicesByIndex: { 0: list(...units), 1: list(...units) } },
  ],
  ...echo(GRANTED),
});

test("a spell of two effects chooses two for its echo, each with its targets", () => {
  const asked = tick(answer(play([encore("X", "Y")]), "X"), GRANTED);
  assert.deepEqual(offered(asked), ["伤害＋随从", "伤害＋战力", "随从＋战力"]);
  const pick = answer(asked, "伤害＋战力", "Y", "X", "Y");
  const command = sent(pick);
  assert.deepEqual(command.modeChoices, [{ mode: "DAMAGE", targetObjectIds: ["X"] }, { mode: "MINIONS", targetObjectIds: [] }]);
  assert.deepEqual(command.repeatChoices.map((r) => [r.targetObjectIds, r.modeChoices]), [[[], [{ mode: "DAMAGE", targetObjectIds: ["Y"] }, { mode: "MIGHT", targetObjectIds: ["X", "Y"] }]]]);
  assert.deepEqual([...chosenTargets(pick.sel)], ["X", "Y"]);
});

test("one effect takes a unit once, whatever another or the echo does to it", () => {
  const both = (pick) => {
    const hit = answer(pick, "X");
    assert.deepEqual(offered(hit), ["X", "Y"]);
    const raised = answer(hit, "X");
    assert.deepEqual(offered(raised), ["Y"]);
    return answer(raised, "Y");
  };
  const first = both(play([encore("X", "Y")], 1));
  const pick = both(answer(tick(first, GRANTED), "伤害＋战力"));
  const modes = [{ mode: "DAMAGE", targetObjectIds: ["X"] }, { mode: "MIGHT", targetObjectIds: ["X", "Y"] }];
  assert.deepEqual([done(pick), sent(pick).modeChoices, repeats(pick)[0].modeChoices], [true, modes, modes]);
  // With one unit on the table there is no second to ask for, nor after the first is left out.
  assert.ok(done(answer(play([encore("X")], 1), "X", "X")));
  assert.ok(done(skipDeadTargets(skipped(answer(play([encore("X", "Y")], 1), "X")))));
});

test("an effect that has to have a target and finds none is offered neither for the spell nor for its echo", () => {
  // As the server lists them with no unit on the table: +1 can do without one, and the look at the deck chooses later.
  const { modeChoices, ...rest } = encore();
  const alone = { ...rest, modeChoices: [...modeChoices, { mode: "LOOK", minTargetCount: 0, maxTargetCount: 0, deferredDeckChoice: true, targetChoicesByIndex: null }] };
  const ways = (req) => (objectActions(prompt([req])).get("SPELL") ?? []).map((a) => a.effect);
  const left = ["随从＋战力", "随从＋查看", "战力＋查看"];
  assert.deepEqual([ways(alone), offered(tick(play([alone]), GRANTED))], [left, left]);
  // One effect is not two: the card cannot be played.
  assert.deepEqual(ways({ ...rest, modeChoices: modeChoices.slice(0, 2) }), []);
});

test("only the ways to play the card that are paid alike are ways to repeat it", () => {
  // The same card played from the graveyard for its flow cost.
  const flow = rocket.map((r) => ({ ...r, flowCostChoiceId: "FLOW:1" }));
  assert.deepEqual(offered(tick(answer(play([...rocket, ...flow], 2), "U1"), "ECHO")).length, 2);
});

test("an effect that is only repeated as it is, is no way to repeat another", () => {
  // 指令：攻击 with an echo from 预时之门. The server takes no choices for a second look at the deck.
  const attack = [
    { cardNo: "RAD·033/167", mode: "MOVE_DEPLOYED_EQUIPMENT", modeLabel: "移动装备", ...target(["E1", "E2"], { targetScopeLabel: "友方装备" }), ...echo(GRANTED), supportsSeparateExecutions: true },
    { cardNo: "RAD·033/167", mode: "LOOK_EQUIPMENT", modeLabel: "查看牌库", minTargetCount: 0, maxTargetCount: 0, targetChoicesByIndex: {}, ...echo(GRANTED), supportsSeparateExecutions: false },
  ];
  assert.deepEqual(row(tick(answer(play(attack), "E1"), GRANTED)), ["E1", "回响", "[选择友方装备]"]);
  // Such a one has its echo all the same, with nothing to choose, not even a target.
  const looked = tick(play(attack, 1), GRANTED);
  assert.deepEqual([done(looked), looked.sel.optionalCosts, repeats(looked)], [true, [GRANTED], undefined]);
  const only = answer(play([{ ...curtain, supportsSeparateExecutions: false }]), "A");
  const again = tick(only, "ECHO");
  assert.deepEqual([offeredCosts(only).map((c) => c.id), done(again), row(again), repeats(again)], [["ECHO"], true, ["A"], undefined]);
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

/* 艾瑞莉娅 is IRELIA: a spell aimed at her costs 1 less, in mana or in power. */
const [LESS_MANA, LESS_POWER] = ["TARGETED_SPELL_REDUCTION:x:MANA", "TARGETED_SPELL_REDUCTION:x:POWER"];
const cheaper = {
  ...curtain,
  ...target(["A", "IRELIA"]),
  minimumPrintedPowerShortfall: 1,
  printedPowerCost: 1,
  optionalCostChoices: [...curtain.optionalCostChoices, ...[LESS_MANA, LESS_POWER].map((id) => ({ id, label: id, objectIds: ["IRELIA"] }))],
};

test("a unit only the echo aims at counts for what the spell costs less", () => {
  const first = withPowerCut(answer(play([cheaper]), "A"));
  assert.deepEqual(offeredCosts(first).map((c) => c.id), ["ECHO"]);
  const aimed = withPowerCut(answer(tick(first, "ECHO"), "IRELIA"));
  assert.deepEqual([offeredCosts(aimed).length, aimed.sel.optionalCosts], [3, [LESS_POWER, "ECHO"]]);
  // Settled once: neither taken a second time nor put back when the player takes the other.
  assert.deepEqual(withPowerCut(aimed).sel.optionalCosts, aimed.sel.optionalCosts);
  const mana = tick(aimed, LESS_MANA);
  assert.deepEqual(withPowerCut(mana).sel.optionalCosts, mana.sel.optionalCosts);
});

test("what she takes off is offered too when only the effect the echo has can aim at her", () => {
  // 火箭轰击 at an equipment, and its echo at 艾瑞莉娅 in the base: the server lists the two choices with that effect alone.
  const cuts = [LESS_MANA, LESS_POWER].map((id) => ({ id, label: id, objectIds: ["IRELIA"] }));
  // Any other cost that effect alone has is not the echo's to pay.
  const atUnit = { ...rocket[0], ...target(["U1", "IRELIA"], { targetScopeLabel: "基地单位" }), optionalCostChoices: [...rocket[0].optionalCostChoices, { id: "OWN", label: "OWN" }, ...cuts] };
  const ids = (pick) => offeredCosts(pick).map((c) => c.id);
  const asked = answer(tick(answer(play([atUnit, rocket[1]], 1), "E1"), "ECHO"), "对基地单位造成 4 点伤害");
  assert.deepEqual([ids(asked), ids(answer(asked, "U1"))], [["ECHO"], ["ECHO"]]);
  const aimed = answer(asked, "IRELIA");
  assert.deepEqual(ids(aimed), ["ECHO", LESS_MANA, LESS_POWER]);
  const less = tick(aimed, LESS_MANA);
  assert.deepEqual([sent(less).optionalCosts, sent(tick(less, LESS_POWER)).optionalCosts], [["ECHO", LESS_MANA], ["ECHO", LESS_POWER]]);
  assert.deepEqual([tick(less, "ECHO"), rewind(less, 2), answer(rewind(less, 3), "U1")].map((p) => p.sel.optionalCosts), [[], ["ECHO"], ["ECHO"]]);
  // Aimed at her twice over, each choice is there once.
  assert.deepEqual(ids(answer(tick(answer(play([atUnit, rocket[1]]), "IRELIA"), "ECHO"), "对基地单位造成 4 点伤害", "IRELIA")), ["ECHO", "OWN", LESS_MANA, LESS_POWER]);
});

test("what she takes off goes with the echo aimed at her, or once that aims at another", () => {
  const paid = (pick) => pick.sel.optionalCosts;
  const cut = (id, more = {}) => tick(answer(tick(answer(play([{ ...cheaper, ...more }]), "A"), "ECHO"), "IRELIA"), id);
  const mana = cut(LESS_MANA);
  assert.deepEqual(paid(mana), ["ECHO", LESS_MANA]);
  assert.deepEqual([tick(mana, "ECHO"), rewind(mana, 1), answer(rewind(mana, 2), "A")].map(paid), [[], [], ["ECHO"]]);
  // Less power left a rune on the table, so that one is recycled again.
  const RUNE = "RECYCLE_RUNE:R";
  const power = cut(LESS_POWER, { paymentResourceChoices: list(RUNE), paymentResourcePowerByChoice: { [RUNE]: { trait: "red", power: 1 } } });
  assert.deepEqual([paid(power), paid(tick(power, "ECHO"))], [["ECHO", LESS_POWER], [RUNE]]);
  // Aimed at by the play as well, she still takes it off.
  const twice = tick(answer(tick(answer(play([cheaper]), "IRELIA"), "ECHO"), "IRELIA"), LESS_MANA);
  assert.deepEqual(paid(tick(twice, "ECHO")), [LESS_MANA]);
});

test("the same play offered again keeps what its echo does", () => {
  const pick = answer(tick(answer(play(rocket), "U1"), "ECHO"), "摧毁一件装备", "E1");
  const kept = carryPick(pick, objectActions(prompt(rocket, "q")));
  assert.deepEqual([kept.action.promptId, row(kept), repeats(kept).map((r) => [r.mode, r.targetObjectIds])], ["q", ["U1", "回响", "摧毁一件装备", "E1"], [["DESTROY_EQUIPMENT", ["E1"]]]]);
  // With one equipment gone the offer is another one.
  assert.equal(carryPick(pick, objectActions(prompt([rocket[0], { ...rocket[1], ...target(["E2"]) }], "q"))), null);
});

/* 时光交错: 5 damage to a unit at a battlefield, for a friendly unit returned to hand. A, B and C are friendly, X is not. */
const back = (id) => ({ id: `RETURN_FRIENDLY_UNIT:${id}`, label: `返回${id}` });
const warp = (...friendly) => ({ cardNo: "RAD·051/167", ...target([...friendly, "X"]), ...echo("ECHO"), additionalCostChoices: friendly.map(back), requiredAdditionalCostChoiceCount: friendly.length && 1, returnCostExcludesTargets: true });
const extras = (pick) => sent(pick).optionalCosts;

test("时光交错: a unit it aims at is not returned for it, unless there is no other", () => {
  const pick = play([warp("A", "B", "C")]);
  assert.deepEqual([row(pick), offered(pick)], [["[选择单位]", "选择费用"], ["A", "B", "C", "X"]]);
  assert.deepEqual([offered(answer(pick, "A")), offered(answer(pick, "X"))], [["返回B", "返回C"], ["返回A", "返回B", "返回C"]]);
  assert.deepEqual(offered(answer(rewind(answer(pick, "A", "返回B"), 0), "B")), ["返回A", "返回C"]);
  // The only friendly unit there is pays, aimed at or not.
  assert.deepEqual(extras(answer(play([warp("A")]), "A")), [back("A").id]);
});

test("时光交错: an echo aimed at the unit to return asks for another, and keeps the rest", () => {
  const paid = tick(answer(play([warp("A", "B", "C")]), "A", "返回B"), "ECHO");
  assert.deepEqual(row(paid), ["A", "返回B", "回响", "[选择单位]"]);
  assert.deepEqual(row(answer(paid, "X")), ["A", "返回B", "回响", "X"]);
  const again = answer(paid, "B");
  assert.deepEqual([row(again), offered(again), extras(again)], [["A", "回响", "B", "[选择费用]"], ["返回C"], ["ECHO"]]);
  const settled = answer(again, "返回C");
  assert.deepEqual([done(settled), extras(settled).sort(), repeats(settled)[0].targetObjectIds], [true, ["ECHO", back("C").id], ["B"]]);
  // Each answer is taken back with those after it.
  assert.deepEqual([row(rewind(settled, 3)), extras(rewind(settled, 3)), offered(rewind(settled, 3))], [row(again), ["ECHO"], ["返回C"]]);
  const echoAgain = rewind(settled, 2);
  assert.deepEqual([row(echoAgain), extras(echoAgain)], [["A", "回响", "[选择单位]", "选择费用"], ["ECHO"]]);
  assert.deepEqual(offered(answer(echoAgain, "X")), ["返回B", "返回C"]);
  assert.deepEqual([row(rewind(settled, 0)), extras(rewind(settled, 0))], [["[选择单位]", "选择费用"], []]);
  assert.deepEqual([row(rewind(settled, 1)), extras(rewind(settled, 1))], [["A", "返回C"], [back("C").id]]);
});

test("时光交错: a unit returned for want of another is asked for again once an echo given up leaves one", () => {
  const twice = { ...warp("A", "B"), ...echo("ECHO", "ECHO:SOURCE:S") };
  const first = answer(tick(answer(play([twice]), "X", "返回A"), "ECHO"), "A", "返回B");
  // The other echo has B, so every friendly unit is aimed at and B may stay the one returned.
  const both = answer(tick(first, "ECHO:SOURCE:S"), "B");
  assert.deepEqual([done(both), row(both)], [true, ["X", "回响", "A", "返回B", "回响", "B"]]);
  const one = tick(both, "ECHO");
  assert.deepEqual([row(one), offered(one), extras(one)], [["X", "回响", "B", "[选择费用]"], ["返回A"], ["ECHO:SOURCE:S"]]);
  // What it costs taken back is all there is to choose again, and by now either will do.
  const other = rewind(both, 3);
  assert.deepEqual([row(other), offered(other), extras(other)], [["X", "回响", "A", "回响", "B", "[选择费用]"], ["返回A", "返回B"], ["ECHO", "ECHO:SOURCE:S"]]);
});

test("时光交错: with the only two units aimed at one after the other, either may be returned", () => {
  const both = answer(tick(answer(play([warp("A", "B")]), "A", "返回B"), "ECHO"), "B");
  assert.deepEqual([row(both), extras(both)], [["A", "返回B", "回响", "B"], [back("B").id, "ECHO"]]);
  const other = rewind(both, 1);
  assert.deepEqual([row(other), offered(other)], [["A", "回响", "B", "[选择费用]"], ["返回A", "返回B"]]);
  const settled = answer(other, "返回A");
  assert.deepEqual([done(settled), extras(settled).sort(), sent(settled).targetObjectIds, repeats(settled)[0].targetObjectIds], [true, ["ECHO", back("A").id], ["A"], ["B"]]);
  // Taken back before the echo has its target, it is asked for after that one.
  assert.deepEqual(row(rewind(tick(answer(play([warp("A", "B")]), "A", "返回B"), "ECHO"), 1)), ["A", "回响", "[选择单位]", "选择费用"]);
});
