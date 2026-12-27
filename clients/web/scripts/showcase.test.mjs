// Run from clients/web with node --test scripts/showcase.test.mjs. Vite resolves the app's TypeScript imports.
// 亮出 is asked as a step of its own before a play is paid. The requirements are in the server's own words.
import { strict as assert } from "node:assert";
import { test } from "node:test";
import { runnerImport } from "vite";

const load = async (path) => (await runnerImport(path, { configFile: false })).module;
Object.assign(globalThis, { localStorage: { getItem: () => null, setItem: () => {} } });
const { buildCommand, initialSelection, objectActions } = await load("./src/game/actions.ts");
const { applyChoice, droppedChoice, needsConfirm, offeredCosts, rewind, skipDeadTargets, skipped, toggleCost } = await load("./src/ui/table/pick.ts");

const [CARD, FOE, MINE, HAND] = ["甲-MAIN-RAD-082-167-1", "乙-MAIN-OGN-044-298-1", "甲-MAIN-OGN-039-298-1", "甲-MAIN-OGN-039-298-2"];
const RUNES = [1, 2, 3].map((n) => `甲-RUNE-OGN-126-298-${n}`);
const list = (...ids) => ids.map((id) => ({ id, label: id, objectIds: [id] }));
const show = (...ids) => ids.map((id) => ({ id: `SHOWCASE:${id}`, label: "亮出：卡莎", reason: "亮出：确认打出时锁定此牌信息；可以不选" }));

const bind = (field, source, more) => ({ field, source, ...more });
const commandTemplate = {
  cmdType: "PLAY_CARD",
  bindings: [bind("sourceObjectId", "selectedSource"), bind("targetObjectIds", "selectedTargets"), bind("destination", "selectedDestination", { omitEmpty: true }), bind("optionalCosts", "selectedOptionalCosts", { asArray: true, omitEmpty: true })],
};
/** The play as the page has it when it starts. */
function playing(requirement) {
  const req = { sourceObjectId: CARD, composable: true, manaCost: 4, availableMana: 4, targetChoicesByIndex: {}, minTargetCount: 0, maxTargetCount: 0, ...requirement };
  const [action] = objectActions({ promptId: "p", candidates: [{ action: "PLAY_CARD", enabled: true, commandTemplate, metadata: { sourceRequirements: [req] } }] }).get(CARD);
  return skipDeadTargets({ action, sel: initialSelection(action), step: 0, group: [] });
}
const now = (pick) => pick.action.steps[pick.step];
const take = (pick, id) => {
  const c = now(pick).choices.find((x) => x.id === id || x.id === `SHOWCASE:${id}`);
  assert.ok(c, `${id} is not on offer`);
  return skipDeadTargets(applyChoice(pick, now(pick), c.id));
};
const pass = (pick) => {
  assert.equal(now(pick).required, false);
  return skipDeadTargets(skipped(pick));
};
const sent = ({ action, sel }) => {
  const { targetObjectIds, optionalCosts = [] } = buildCommand(action, sel);
  return [targetObjectIds, optionalCosts];
};
const done = (pick) => pick.step === pick.action.steps.length;

const roar = (...shown) => playing({ targetScopeLabel: "任意单位", minTargetCount: 1, maxTargetCount: 1, targetChoicesByIndex: { 0: list(FOE, MINE) }, optionalCostChoices: show(...shown) });

test("洪荒咆哮 asks what to show once its target is chosen, and does not go on by itself", () => {
  const aimed = take(roar(HAND, MINE), FOE);
  assert.deepEqual([now(aimed).role, now(aimed).label, now(aimed).skipLabel, now(aimed).choices.length], ["show", "亮出", "不亮出", 2]);
  // It is no box to tick any more.
  assert.deepEqual(offeredCosts(aimed), []);
  assert.deepEqual(sent(take(aimed, HAND)), [[FOE], [`SHOWCASE:${HAND}`]]);
  const without = pass(aimed);
  assert.deepEqual([done(without), sent(without)], [true, [[FOE], []]]);
  // Either answer can still be taken back before it is sent.
  assert.deepEqual([take(aimed, HAND), without].map(needsConfirm), [true, true]);
  // With nothing to show there is nothing to ask, nor to confirm.
  const plain = take(roar(), FOE);
  assert.deepEqual([done(plain), needsConfirm(plain)], [true, false]);
});

test("another card is shown by taking the answer back, and the target stays", () => {
  const chosen = take(take(roar(HAND, MINE), FOE), HAND);
  const back = rewind(chosen, 1);
  assert.deepEqual([now(back).role, back.sel.targets, back.sel.optionalCosts], ["show", [FOE], []]);
  assert.deepEqual(sent(take(back, MINE)), [[FOE], [`SHOWCASE:${MINE}`]]);
  // Aimed anew, it asks again.
  const other = take(rewind(chosen, 0), MINE);
  assert.deepEqual([now(other).role, other.sel.optionalCosts], ["show", []]);
});

test("战前仪式 gets its runes after the equipment is shown, and none without", () => {
  const rite = playing({
    targetScopeLabel: "一名单位，然后符文（需要亮出）", minTargetCount: 1, maxTargetCount: 3,
    targetChoicesByIndex: { 0: list(MINE, FOE), 1: list(...RUNES), 2: list(...RUNES) }, optionalCostChoices: show(HAND),
  });
  assert.deepEqual(rite.action.steps.map((s) => s.label), ["选择一名单位", "亮出", "选择符文", "选择符文"]);
  const aimed = take(rite, MINE);
  assert.deepEqual(sent(take(take(take(aimed, HAND), RUNES[0]), RUNES[2])), [[MINE, RUNES[0], RUNES[2]], [`SHOWCASE:${HAND}`]]);
  const without = pass(aimed);
  assert.deepEqual([done(without), sent(without)], [true, [[MINE], []]]);
  // Taking the choice back brings the runes with it, still after it.
  const again = take(rewind(without, 1), HAND);
  assert.deepEqual([now(again).label, now(again).choices.length], ["选择符文", 3]);
});

test("战前仪式 asks for no runes when there is no equipment to show", () => {
  // The server lists them all the same.
  const rite = playing({
    targetScopeLabel: "一名单位，然后符文（需要亮出）", minTargetCount: 1, maxTargetCount: 3,
    targetChoicesByIndex: { 0: list(MINE, FOE), 1: list(...RUNES), 2: list(...RUNES) }, optionalCostChoices: [],
  });
  assert.deepEqual(rite.action.steps.map((s) => s.label), ["选择一名单位"]);
  const aimed = take(rite, MINE);
  assert.deepEqual([done(aimed), sent(aimed)], [true, [[MINE], []]]);
});

test("an echo asks for its target whether or not a card was shown, and shows nothing of its own", () => {
  const echo = { id: "ECHO", label: "卡牌回响：2 法力" };
  const start = playing({ targetScopeLabel: "任意单位", minTargetCount: 1, maxTargetCount: 1, targetChoicesByIndex: { 0: list(FOE, MINE) }, optionalCostChoices: [...show(HAND), echo], repeatCostChoiceIds: ["ECHO"] });
  for (const answered of [take(take(start, FOE), HAND), pass(take(start, FOE))]) {
    const asked = skipDeadTargets(toggleCost(answered, "ECHO"));
    assert.deepEqual([now(asked).role, now(asked).required], ["target", true]);
    const twice = take(asked, MINE);
    assert.deepEqual([done(twice), twice.action.steps.filter((s) => s.role === "show").length], [true, 1]);
  }
});

test("a card dropped on one of the player's units does not show that unit", () => {
  // 冥顽构装体, which has one place to go.
  const golem = playing({ destinationChoices: [{ id: "BASE:甲", label: "基地" }], optionalCostChoices: show(MINE) });
  assert.equal(now(golem).role, "show");
  assert.equal(droppedChoice(golem, [MINE, "BASE:甲"]), undefined);
  assert.equal(droppedChoice(roar(MINE), [FOE])?.choice.id, FOE);
});
