// Run from clients/web with node --test scripts/linkedPicks.test.mjs. Vite resolves the app's TypeScript imports.
import { strict as assert } from "node:assert";
import { test } from "node:test";
import { runnerImport } from "vite";

const load = async (file) => (await runnerImport(file, { configFile: false })).module;
const { buildCommand, initialSelection, objectActions } = await load("./src/game/actions.ts");
const { aheadStep, applyChoice, carryPick, droppedChoice, placeFiltered, rewind, skipDeadTargets, skipped, targetOptions, targetTaken, toggleCost } = await load("./src/ui/table/pick.ts");
const { decide } = await load("./src/ai/policy.ts");

const list = (...ids) => ids.map((id) => ({ id, label: id }));
const bindings = [["sourceObjectId", "selectedSource"], ["targetObjectIds", "selectedTargets"], ["optionalCosts", "selectedOptionalCosts"]].map(([field, source]) => ({ field, source }));
const prompt = (requirement, promptId = "p") => ({
  promptId,
  actionable: true,
  view: { type: "MAIN_ACTION" },
  candidates: [{ action: "PLAY_CARD", enabled: true, label: "打出", commandTemplate: { cmdType: "PLAY_CARD", bindings }, metadata: { sourceRequirements: [{ sourceObjectId: "SPELL", ...requirement }] } }],
});

function play(requirement) {
  const [action] = objectActions(prompt(requirement)).get("SPELL");
  return { action, sel: initialSelection(action), step: 0, group: [] };
}
const now = (pick) => pick.action.steps[pick.step];
const labels = (pick) => pick.action.steps.map((s) => s.label);
/** What the table offers at a step, the current one unless named. */
const offered = (pick, step = now(pick)) => placeFiltered(pick, step, targetOptions(pick, step)?.choices ?? step.choices).map((c) => c.id);
const answer = (pick, id) => applyChoice(pick, now(pick), id);
const sent = (pick) => buildCommand(pick.action, pick.sel);

/* 残酷复活: SMALL can be brought back for either unit, BIG only for LARGE. */
const destroy = (id) => `DESTROY_FRIENDLY_UNIT:${id}`;
const sacrifices = [["ALLY", "SMALL"], ["LARGE", "BIG", "SMALL"]];
const revival = (...units) => {
  const costs = units.map(([unit]) => ({ id: destroy(unit), label: `摧毁友方单位：${unit}` }));
  return {
    minTargetCount: 1,
    maxTargetCount: 1,
    targetScopeLabel: "己方废牌堆牌",
    targetChoicesByIndex: { 0: list("BIG", "SMALL").filter((c) => units.some(([, ...back]) => back.includes(c.id))) },
    optionalCostChoices: costs,
    additionalCostChoices: costs,
    requiredAdditionalCostChoiceCount: 1,
    targetObjectIdsByAdditionalCost: Object.fromEntries(units.map(([unit, ...back]) => [destroy(unit), back])),
  };
};

test("残酷复活: the unit brought back leaves only those that pay for it", () => {
  const pick = play(revival(...sacrifices));
  assert.deepEqual(offered(pick), ["BIG", "SMALL"]);
  assert.deepEqual(offered(answer(pick, "BIG")), [destroy("LARGE")]);
  assert.deepEqual(offered(answer(pick, "SMALL")), [destroy("ALLY"), destroy("LARGE")]);
});

test("残酷复活: the unit destroyed may be chosen first and leaves only what it pays for", () => {
  const pick = play(revival(...sacrifices));
  const ahead = aheadStep(pick);
  assert.deepEqual(offered(pick, ahead), [destroy("ALLY"), destroy("LARGE")]);
  const paid = applyChoice(pick, ahead, destroy("ALLY"));
  assert.deepEqual([now(paid).role, offered(paid), aheadStep(paid)], ["target", ["SMALL"], undefined]);
  assert.deepEqual(offered(applyChoice(pick, ahead, destroy("LARGE"))), ["BIG", "SMALL"]);
  // Either order makes the same play.
  const other = answer(answer(pick, "SMALL"), destroy("ALLY"));
  assert.deepEqual(sent(answer(paid, "SMALL")), sent(other));
  assert.deepEqual(sent(other), { cmdType: "PLAY_CARD", sourceObjectId: "SPELL", targetObjectIds: ["SMALL"], optionalCosts: [destroy("ALLY")] });
});

test("残酷复活: taking back the first answer clears the second, and either may come first again", () => {
  const pick = play(revival(...sacrifices));
  const paidFirst = answer(applyChoice(pick, aheadStep(pick), destroy("LARGE")), "BIG");
  const last = rewind(paidFirst, 1);
  assert.deepEqual([last.sel.optionalCosts, last.sel.targets, offered(last)], [[destroy("LARGE")], [], ["BIG", "SMALL"]]);
  const both = rewind(paidFirst, 0);
  assert.deepEqual([both.sel.optionalCosts, both.sel.targets, labels(both)], [[], [], labels(pick)]);
  assert.deepEqual([offered(both), offered(both, aheadStep(both))], [["BIG", "SMALL"], [destroy("ALLY"), destroy("LARGE")]]);
});

test("残酷复活: the same play offered again keeps what was chosen, whichever came first", () => {
  const pick = play(revival(...sacrifices));
  const paid = applyChoice(pick, aheadStep(pick), destroy("ALLY"));
  const again = carryPick(paid, objectActions(prompt(revival(...sacrifices), "q")));
  assert.deepEqual([again.action.promptId, now(again).role, offered(again)], ["q", "target", ["SMALL"]]);
  assert.equal(carryPick(paid, objectActions(prompt(revival(sacrifices[1]), "q"))), null);
});

test("残酷复活: the only unit there is to destroy is taken without asking", () => {
  const pick = play(revival(sacrifices[0]));
  assert.deepEqual([pick.action.requiredCosts, labels(pick), offered(pick)], [[destroy("ALLY")], ["选择己方废牌堆牌"], ["SMALL"]]);
});

test("残酷复活: a server that lists no pairs is asked as before, the target first", () => {
  const { targetObjectIdsByAdditionalCost: _pairs, ...old } = revival(...sacrifices);
  const pick = play(old);
  assert.equal(aheadStep(pick), undefined);
  assert.deepEqual(offered(answer(pick, "BIG")), [destroy("ALLY"), destroy("LARGE")]);
});

/* 虚空来袭: U1 is in 甲's base and U2 at F1; V is at F1 and W in 乙's base. */
const [HOME, AWAY, F1, F2] = ["BASE:甲", "BASE:乙", "BATTLEFIELD:F1", "BATTLEFIELD:F2"];
const assault = {
  minTargetCount: 2,
  maxTargetCount: 2,
  targetScopeLabel: "友方单位，然后敌方单位",
  targetChoicesByIndex: { 0: list("U1", "U2"), 1: list("V", "W") },
  movementDestinationChoicesByIndex: { 0: list(HOME, F1, F2), 1: list(AWAY, F1, F2) },
  movementDestinationChoicesByTargetObjectId: { U1: list(F1, F2), U2: list(HOME, F2), V: list(AWAY, F2), W: list(F1, F2) },
};

test("虚空来袭: each unit is offered the places it can go to, on its own", () => {
  let pick = answer(play(assault), "U1");
  assert.deepEqual([now(pick).role, offered(pick)], ["move", [F1, F2]]);
  assert.deepEqual(offered(answer(play(assault), "U2")), [HOME, F2]);
  pick = answer(answer(pick, F1), "V");
  // V need not go where U1 went, and U1's places say nothing about V's.
  assert.deepEqual(offered(pick), [AWAY, F2]);
  const command = sent(answer(pick, AWAY));
  assert.deepEqual([command.targetObjectIds, command.movementDestinations], [["U1", "V"], [F1, AWAY]]);
});

test("虚空来袭: a server that lists the places by step only offers them all, as before", () => {
  const { movementDestinationChoicesByTargetObjectId: _places, ...old } = assault;
  assert.deepEqual(offered(answer(play(old), "U1")), [HOME, F1, F2]);
});

/* 顽皮触手: any number of enemy units, 8 might between them, to one place. */
const mights = { A: 5, B: 4, C: 3, D: 0 };
const field = Object.fromEntries(Object.entries(mights).map(([objectId, effectivePower]) => [objectId, { objectId, effectivePower, location: { playerId: "乙" } }]));
const tentacles = {
  minTargetCount: 0,
  maxTargetCount: 4,
  targetScopeLabel: "敌方单位",
  targetChoicesByIndex: Object.fromEntries([0, 1, 2, 3].map((i) => [i, list(...Object.keys(mights))])),
  destinationLabel: "移动目的地",
  destinationChoices: list(AWAY, F1, F2),
  destinationChoicesByTargetObjectId: Object.fromEntries(Object.keys(mights).map((id) => [id, list(F1, F2)])),
  targetGroupConstraint: { shareBattlefield: false, shareLocation: false, shareController: true, maxTotalPower: 8 },
  optionalCostChoices: list("ECHO"),
  repeatCostChoiceIds: ["ECHO"],
};
const grab = (objects) => {
  const [action] = objectActions(prompt(tentacles), objects).get("SPELL");
  return { action, sel: initialSelection(action), step: 0, group: [] };
};
const take = (pick, ...ids) => ids.reduce((p, id) => skipDeadTargets(answer(p, id)), pick);
const open = (pick) => offered(pick).filter((id) => !targetTaken(pick, id));

test("顽皮触手: a unit too strong for what the others leave is not offered, and with none left the place is asked for", () => {
  assert.deepEqual(open(grab(field)), ["A", "B", "C", "D"]);
  assert.deepEqual(open(take(grab(field), "A")), ["C", "D"]);
  assert.deepEqual(open(take(grab(field), "D", "B")), ["C"]);
  const full = take(grab(field), "A", "C", "D");
  assert.deepEqual([now(full).role, offered(full)], ["destination", [F1, F2]]);
  // An echo has 8 of its own.
  const echoed = skipDeadTargets(toggleCost(answer(full, F1), "ECHO"));
  assert.deepEqual([open(echoed), open(take(echoed, "B"))], [["A", "B", "C", "D"], ["C", "D"]]);
});

test("顽皮触手: with no unit taken there is no place to ask for, the echo's own neither", () => {
  const none = skipDeadTargets(skipped(grab(field)));
  assert.equal(now(none), undefined, "the play is complete");
  assert.deepEqual([sent(none).targetObjectIds, none.sel.destination], [[], undefined]);
  // An echo that takes a unit has its place to choose, and one that takes none has not.
  const echoed = skipDeadTargets(toggleCost(none, "ECHO"));
  const one = skipDeadTargets(skipped(take(echoed, "B")));
  assert.deepEqual([now(one).role, offered(one)], ["destination", [F1, F2]]);
  const two = skipDeadTargets(skipped(skipDeadTargets(toggleCost(answer(skipDeadTargets(skipped(take(grab(field), "B"))), F1), "ECHO"))));
  assert.equal(now(two), undefined);
  const { targetObjectIds, repeatChoices } = sent(two);
  assert.deepEqual([targetObjectIds, two.sel.destination, repeatChoices.map((r) => [r.targetObjectIds, r.destination])], [["B"], F1, [[[], ""]]]);
});

test("顽皮触手: only units of one player go together", () => {
  const mixed = { ...field, ...Object.fromEntries(["C", "D"].map((id) => [id, { ...field[id], location: { playerId: "丙" } }])) };
  assert.deepEqual([field, mixed].map((objects) => open(take(grab(objects), "C"))), [["A", "B", "D"], ["D"]]);
});

/* 灼热焦土: enemy units at one battlefield, as many as it deals damage there: 6 at 虚空之门, 5 elsewhere. */
const earth = {
  minTargetCount: 0,
  maxTargetCount: 6,
  targetScopeLabel: "敌方单位",
  targetChoicesByIndex: Object.fromEntries([0, 1, 2, 3, 4, 5].map((i) => [i, list(...["G", "P"].flatMap((at) => [1, 2, 3, 4, 5, 6].map((n) => at + n)))])),
  targetGroupConstraint: { shareBattlefield: true, shareLocation: false, shareController: false, maxTotalPower: 0 },
  destinationChoicesByTargetObjectId: Object.fromEntries([1, 2, 3, 4, 5, 6].flatMap((n) => [[`G${n}`, list(F1)], [`P${n}`, list(F2)]])),
  maxTargetCountByFirstTargetObjectId: Object.fromEntries([1, 2, 3, 4, 5, 6].flatMap((n) => [[`G${n}`, 6], [`P${n}`, 5]])),
};

test("灼热焦土: a sixth unit is offered only where six points are dealt", () => {
  const objects = Object.fromEntries(earth.targetChoicesByIndex[0].map(({ id }) => [id, { objectId: id, effectivePower: 3, location: { playerId: "乙" } }]));
  const [action] = objectActions(prompt(earth), objects).get("SPELL");
  const pick = { action, sel: initialSelection(action), step: 0, group: [] };
  assert.deepEqual(open(take(pick, "G1", "G2", "G3", "G4", "G5")), ["G6"]);
  assert.equal(now(take(pick, "P1", "P2", "P3", "P4", "P5")), undefined);
});

/* 阿尔法突袭: a unit, then one enemy for each point of its might at most. */
const strike = {
  minTargetCount: 2,
  maxTargetCount: 4,
  targetScopeLabel: "友方单位，然后敌方单位",
  targetChoicesByIndex: { 0: list("WEAK", "STRONG"), 1: list("V", "W", "X"), 2: list("V", "W", "X"), 3: list("V", "W", "X") },
  maxTargetCountByFirstTargetObjectId: { WEAK: 2, STRONG: 4 },
};

test("阿尔法突袭: no more targets are asked for than the first has points for", () => {
  assert.equal(now(take(play(strike), "WEAK", "V")), undefined);
  const strong = take(play(strike), "STRONG", "V");
  assert.deepEqual([now(strong).role, open(strong)], ["target", ["W", "X"]]);
  assert.equal(now(take(strong, "W", "X")), undefined);
  // The other unit after all: what it takes counts, and the server gets no more than that.
  const changed = take(rewind(strong, 0), "WEAK", "X");
  assert.deepEqual([now(changed), sent(changed).targetObjectIds], [undefined, ["WEAK", "X"]]);
});

test("a card dropped where units lie over each other takes the uppermost it can", () => {
  // Ids under the pointer run from the top down; the server lists its choices in an order of its own.
  const dropped = (requirement, ...ids) => droppedChoice(play(requirement), ids)?.choice.id;
  const spell = { minTargetCount: 1, maxTargetCount: 1, targetChoicesByIndex: { 0: list("A", "B", "C") } };
  assert.deepEqual([dropped(spell, "B", "A", "BASE"), dropped(spell, "A", "B", "BASE")], ["B", "A"]);
  // B is among the choices but starts no legal set of targets, so the one below it is taken.
  assert.equal(dropped({ ...spell, legalTargetSelections: [["A"], ["C"]] }, "B", "C", "A"), "C");
  assert.equal(dropped(spell, "BASE"), undefined);
  // 残酷复活 takes the unit to destroy this way too, ahead of the one to bring back.
  const revive = revival(...sacrifices);
  assert.deepEqual([dropped(revive, "LARGE", "ALLY"), dropped(revive, "ALLY", "LARGE")], [destroy("LARGE"), destroy("ALLY")]);
});

test("the computer opponent only makes plays that go together", () => {
  const seat = (controllerId, ...ids) => ({ objects: Object.fromEntries(ids.map((objectId) => [objectId, { objectId, controllerId }])), runePool: { mana: 0, power: 0 } });
  const snapshot = { players: { 甲: seat("甲", "U1", "U2", "ALLY", "LARGE", "BIG", "SMALL"), 乙: seat("乙", "V", "W") }, timing: { turnPlayerId: "甲" } };
  // The easy level picks at random, so many plays show every pair it makes.
  const plays = (requirement, of) => new Set(Array.from({ length: 80 }, () => decide(prompt(requirement), snapshot, "甲", "easy").map((o) => of(o.cmd).join())).flat());
  assert.deepEqual([...plays(revival(...sacrifices), (cmd) => [...cmd.targetObjectIds, ...cmd.optionalCosts])].sort(), [`BIG,${destroy("LARGE")}`, `SMALL,${destroy("ALLY")}`]);
  const places = Object.entries(assault.movementDestinationChoicesByTargetObjectId).map(([id, choices]) => [id, choices.map((c) => c.id)]);
  const goes = Object.fromEntries(places);
  for (const made of plays(assault, (cmd) => [...cmd.targetObjectIds, ...cmd.movementDestinations])) {
    const [mine, theirs, to, toTheirs] = made.split(",");
    assert.ok(goes[mine].includes(to) && goes[theirs].includes(toTheirs), made);
  }
});

/* 阿兹尔 trades places with a unit. The server wants to know which of its 武装 he may get, and lists them by unit; whether he takes it is asked later. */
const swap = {
  abilityLabel: "阿兹尔：迅捷，支付 1 绿色符能，与受控单位交换位置",
  minTargetCount: 1,
  maxTargetCount: 2,
  targetScopeLabel: "受你控制的公开单位",
  additionalTargetLabel: "确认武装目标",
  targetChoicesByIndex: { 0: list("BARE", "ONE", "TWO") },
  targetChoicesByFirstTarget: { BARE: [], ONE: list("SWORD"), TWO: list("AXE", "SHIELD") },
};
const skillPrompt = (requirement) => {
  const { candidates, ...rest } = prompt(requirement);
  return { ...rest, candidates: candidates.map((c) => ({ ...c, action: "ACTIVATE_ABILITY", commandTemplate: { cmdType: "ACTIVATE_ABILITY", bindings } })) };
};
const using = (requirement) => {
  const [action] = objectActions(skillPrompt(requirement)).get("SPELL");
  return { action, sel: initialSelection(action), step: 0, group: [] };
};

test("阿兹尔: 武装 on the unit he trades places with has to be named, one of its own", () => {
  const pick = using(swap);
  assert.deepEqual([labels(pick), offered(pick)], [["选择受你控制的公开单位", "选择武装"], ["BARE", "ONE", "TWO"]]);
  for (const [unit, gear] of [["ONE", ["SWORD"]], ["TWO", ["AXE", "SHIELD"]]]) {
    const next = skipDeadTargets(answer(pick, unit));
    assert.deepEqual([now(next)?.label, offered(next), targetOptions(next, now(next)).canSkip], ["选择武装", gear, false]);
    assert.deepEqual(sent(answer(next, gear.at(-1))).targetObjectIds, [unit, gear.at(-1)]);
    // Another unit instead: its own 武装 then.
    assert.deepEqual([rewind(next, 1).sel.targets, offered(rewind(next, 0))], [[unit], ["BARE", "ONE", "TWO"]]);
  }
});

test("阿兹尔: a unit without any is asked for nothing more", () => {
  const next = skipDeadTargets(answer(using(swap), "BARE"));
  assert.deepEqual([now(next), next.trail, sent(next).targetObjectIds], [undefined, ["BARE", false], ["BARE"]]);
  // None on the table: the unit is all there is to choose.
  const bare = using({ ...swap, maxTargetCount: 1, targetChoicesByFirstTarget: { BARE: [], ONE: [], TWO: [] } });
  assert.deepEqual(labels(bare), ["选择受你控制的公开单位"]);
});

test("阿兹尔: the computer names 武装 of the unit it takes, and none for one without", () => {
  // He is at a battlefield, they are at home.
  const board = { players: { 甲: { objects: Object.fromEntries([["SPELL", 6, "BATTLEFIELD"], ["BARE", 1, "BASE"], ["ONE", 2, "BASE"], ["TWO", 3, "BASE"]].map(([objectId, effectivePower, zone]) => [objectId, { objectId, controllerId: "甲", effectivePower, location: { zone } }])), runePool: { mana: 0, power: 0 } } }, timing: { turnPlayerId: "甲" } };
  const seen = new Set(["easy", "normal"].flatMap((level) => Array.from({ length: 100 }, () => decide(skillPrompt(swap), board, "甲", level)[0].cmd.targetObjectIds.join())));
  const legal = ["BARE", "ONE,SWORD", "TWO,AXE", "TWO,SHIELD"];
  assert.ok([...seen].every((x) => legal.includes(x)) && seen.size === legal.length, [...seen].join(" | "));
});

/* 被遗忘的路标: exhaust another unit to move one that is ready. */
const signpost = (...units) => {
  const tire = (id) => `EXHAUST_FRIENDLY_UNIT:${id}`;
  const costs = units.map((id) => ({ id: tire(id), label: `让${id}变为休眠状态` }));
  return {
    minTargetCount: 1,
    maxTargetCount: 1,
    targetScopeLabel: "服务端目标",
    targetChoicesByIndex: { 0: list("A", "B", "C").map((c) => ({ ...c, reason: "移动另一名友方单位" })) },
    additionalCostChoices: costs,
    requiredAdditionalCostChoiceCount: 1,
    additionalCostChoiceIdsByTargetObjectId: Object.fromEntries(["A", "B", "C"].map((id) => [id, units.filter((x) => x !== id).map(tire)])),
  };
};

test("被遗忘的路标: the unit that moves is not the one exhausted for it", () => {
  const pick = using(signpost("A", "B", "C"));
  assert.deepEqual([labels(pick), offered(pick)], [["移动另一名友方单位", "让友方单位变为休眠状态"], ["A", "B", "C"]]);
  const moved = answer(pick, "B");
  assert.deepEqual(offered(moved), ["EXHAUST_FRIENDLY_UNIT:A", "EXHAUST_FRIENDLY_UNIT:C"]);
  assert.deepEqual(offered(answer(rewind(moved, 0), "A")), ["EXHAUST_FRIENDLY_UNIT:B", "EXHAUST_FRIENDLY_UNIT:C"]);
  // The only ready unit is exhausted without asking, so another one has to move.
  const one = using(signpost("A"));
  assert.deepEqual([labels(one).length, offered(one), sent(answer(one, "C")).optionalCosts], [1, ["B", "C"], ["EXHAUST_FRIENDLY_UNIT:A"]]);
});
