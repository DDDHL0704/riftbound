// Run from clients/web with node --test scripts/actions.test.mjs. Vite resolves the app's TypeScript imports.
import { strict as assert } from "node:assert";
import { test } from "node:test";
import { runnerImport } from "vite";

const { buildCommand, initialSelection, objectActions } = (await runnerImport("./src/game/actions.ts", { configFile: false })).module;

test("a spell of two effects names the targets of each, and still sends the list every play must have", () => {
  // 炫音返场 as the server offers it: two of its effects, the damage with a target.
  const [SPELL, FOE] = ["甲-MAIN-RAD-152-167-02", "乙-MAIN-OGN-013-298-07"];
  const modeChoices = [
    { mode: "DAMAGE", minTargetCount: 1, maxTargetCount: 1, targetChoicesByIndex: { 0: [{ id: FOE, label: "OGN·013/298" }] } },
    { mode: "MINIONS", minTargetCount: 0, maxTargetCount: 0, targetChoicesByIndex: {} },
    { mode: "LOOK", minTargetCount: 0, maxTargetCount: 0, targetChoicesByIndex: null },
  ];
  const requirement = { sourceObjectId: SPELL, cardNo: "RAD·152/167", composable: true, manaCost: 3, requiredModeCount: 2, modeChoices };
  const bindings = [{ field: "sourceObjectId", source: "selectedSource" }, { field: "targetObjectIds", source: "selectedTargets", omitEmpty: true }];
  const prompt = { promptId: "p", candidates: [{ action: "PLAY_CARD", label: "打出卡牌", enabled: true, sources: [{ id: SPELL }], metadata: { sourceRequirements: [requirement] }, commandTemplate: { cmdType: "PLAY_CARD", bindings } }] };
  const actions = objectActions(prompt).get(SPELL);
  assert.deepEqual(actions.map((a) => a.modes.join("+")), ["DAMAGE+MINIONS", "DAMAGE+LOOK", "MINIONS+LOOK"]);
  const command = buildCommand(actions[0], { ...initialSelection(actions[0]), modeTargets: { DAMAGE: [FOE] } });
  assert.deepEqual(command.targetObjectIds, []);
  assert.deepEqual(command.modeChoices, [{ mode: "DAMAGE", targetObjectIds: [FOE] }, { mode: "MINIONS", targetObjectIds: [] }]);
});
