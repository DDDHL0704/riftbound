// Run from clients/web with node --test scripts/moves.test.mjs. Vite resolves the app's TypeScript imports.
import { strict as assert } from "node:assert";
import { test } from "node:test";
import { runnerImport } from "vite";

const { buildCommand, initialSelection, joinMoves, moveFee, objectActions } = (await runnerImport("./src/game/actions.ts", { configFile: false })).module;

const [ROAMER, WALKER, HOME] = ["甲-MAIN-1", "甲-MAIN-2", "甲-MAIN-3"];
const [A, B, NEST] = ["BATTLEFIELD:甲-战场", "BATTLEFIELD:乙-战场", "BATTLEFIELD:巢穴"];
const way = (sourceObjectId, origin, mode, modeLabel, ids, required = []) => ({
  sourceObjectId, origin, mode, modeLabel, composable: true, requiredOptionalCosts: required,
  optionalCostChoices: required.map((id) => ({ id, label: "游走" })),
  destinationChoices: ids.map((id) => ({ id, label: id })),
});
const bindings = [
  { field: "sourceObjectId", source: "selectedSource", required: true },
  { field: "origin", source: "requirementMetadata", required: true, metadataKeys: ["origin"] },
  { field: "destination", source: "selectedDestination" },
  { field: "optionalCosts", source: "selectedOptionalCosts", asArray: true, omitEmpty: true },
];
/** The moves as the server lists them: going home first, then the nest, then 游走. */
const movesOf = (...sourceRequirements) =>
  joinMoves(
    objectActions({
      promptId: "p",
      candidates: [{ action: "MOVE_UNIT", label: "移动单位", enabled: true, sources: [], metadata: { sourceRequirements }, commandTemplate: { cmdType: "MOVE_UNIT", bindings } }],
    }),
  );
const go = (action, destination) => buildCommand(action, { ...initialSelection(action), destination });

test("a unit that may go home and roam has one move, to every place it can reach", () => {
  const actions = movesOf(
    way(ROAMER, "BATTLEFIELD", "BATTLEFIELD_TO_BASE", "战场 -> 基地", ["BASE"]),
    way(ROAMER, A, "ROAM", "游走", [B], ["ROAM"]),
    way(WALKER, "BATTLEFIELD", "BATTLEFIELD_TO_BASE", "战场 -> 基地", ["BASE"]),
  );
  const moves = actions.get(ROAMER);
  assert.deepEqual(moves.map((a) => a.label), ["移动"]);
  assert.deepEqual(moves[0].steps.map((s) => s.choices.map((c) => c.id)), [["BASE", B]]);
  assert.deepEqual(moves[0].requirement.destinationChoices.map((c) => c.id), ["BASE", B]);
  assert.deepEqual(actions.get(WALKER)[0].requirement.destinationChoices.map((c) => c.id), ["BASE"], "one with a single way keeps it");
});

test("each place is sent the way the server offered it", () => {
  const [move] = movesOf(
    way(ROAMER, "BATTLEFIELD", "BATTLEFIELD_TO_BASE", "战场 -> 基地", ["BASE"]),
    way(ROAMER, A, "BARON_NEST_MOVE_STATIC", "男爵巢穴", [NEST]),
    way(ROAMER, A, "ROAM", "游走", [B, NEST], ["ROAM"]),
  ).get(ROAMER);
  assert.deepEqual(move.steps[0].choices.map((c) => c.id), ["BASE", NEST, B], "a place reached in two ways is listed once");
  assert.deepEqual(go(move, "BASE"), { cmdType: "MOVE_UNIT", sourceObjectId: ROAMER, origin: "BATTLEFIELD", destination: "BASE" });
  assert.deepEqual(go(move, B), { cmdType: "MOVE_UNIT", sourceObjectId: ROAMER, origin: A, destination: B, optionalCosts: ["ROAM"] });
  assert.deepEqual(go(move, NEST), { cmdType: "MOVE_UNIT", sourceObjectId: ROAMER, origin: A, destination: NEST }, "the nest needs no 游走");
});

test("the other things a unit can do stay beside its one move", () => {
  const prompt = {
    promptId: "p",
    candidates: [
      {
        action: "MOVE_UNIT", label: "移动单位", enabled: true, sources: [], commandTemplate: { cmdType: "MOVE_UNIT", bindings },
        metadata: { sourceRequirements: [way(ROAMER, "BATTLEFIELD", "BATTLEFIELD_TO_BASE", "战场 -> 基地", ["BASE"]), way(ROAMER, A, "ROAM", "游走", [B], ["ROAM"]), way(HOME, "BASE", "BASE_TO_BATTLEFIELD", "基地 -> 战场", [A, B])] },
      },
      { action: "ACTIVATE_ABILITY", label: "启动技能", enabled: true, sources: [{ id: ROAMER }], commandTemplate: { cmdType: "ACTIVATE_ABILITY", bindings: [] } },
    ],
  };
  const actions = joinMoves(objectActions(prompt));
  assert.deepEqual(actions.get(ROAMER).map((a) => a.cmdType), ["MOVE_UNIT", "ACTIVATE_ABILITY"]);
  assert.deepEqual(go(actions.get(HOME)[0], B), { cmdType: "MOVE_UNIT", sourceObjectId: HOME, origin: "BASE", destination: B });
});

test("the main battlefield the server lists with 游走 is no place on any table: it is never offered", () => {
  const nowhere = "BATTLEFIELD:甲-MAIN";
  const [move] = movesOf(way(ROAMER, "BATTLEFIELD", "BATTLEFIELD_TO_BASE", "战场 -> 基地", ["BASE"]), way(ROAMER, A, "ROAM", "游走", [B, nowhere], ["ROAM"])).get(ROAMER);
  assert.deepEqual(move.steps[0].choices.map((c) => c.id), ["BASE", B]);
  assert.deepEqual(move.requirement.destinationChoices.map((c) => c.id), ["BASE", B]);
  // The other battlefield gone, 游走 leads nowhere.
  const alone = movesOf(way(ROAMER, "BATTLEFIELD", "BATTLEFIELD_TO_BASE", "战场 -> 基地", ["BASE"]), way(ROAMER, A, "ROAM", "游走", [nowhere], ["ROAM"]));
  assert.deepEqual(alone.get(ROAMER).map((a) => a.steps[0].choices.map((c) => c.id)), [["BASE"]]);
});

test("a move says what it costs: 重力场 once however many go, 搜魔人巡管 for each after the first", () => {
  const fees = { manaPerMoveByDestination: { [A]: 0, [B]: 1 }, powerPerMoveByDestination: { [A]: 0, [B]: 1 }, powerPerExtraUnitByDestination: { [A]: 1, [B]: 1 } };
  const move = { candidate: { metadata: fees } };
  assert.deepEqual([1, 2, 3].map((n) => moveFee(move, A, n)), ["", "1 符能", "2 符能"]);
  assert.deepEqual([1, 2, 3].map((n) => moveFee(move, B, n)), ["1 法力 + 1 符能", "1 法力 + 2 符能", "1 法力 + 3 符能"]);
  assert.equal(moveFee(move, "BASE", 3), "");
  assert.equal(moveFee({ candidate: {} }, B, 2), "", "a server that names none");
});
