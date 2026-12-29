// Run from clients/web with node --test scripts/noTargets.test.mjs. Vite resolves the app's TypeScript imports.
// A spell that finds nothing to aim at waits for the player's word instead of going out on nothing.
import { strict as assert } from "node:assert";
import { test } from "node:test";
import { runnerImport } from "vite";

const all = { name: "all", resolveId: (id) => (id === "virtual:all" ? id : null), load: (id) => (id === "virtual:all" ? 'export { initialSelection, objectActions } from "/src/game/actions.ts"; export { needsConfirm, nothingToTake } from "/src/ui/table/pick.ts"; export { catalogReady, loadCards } from "/src/game/cards.ts";' : null) };
let arrive;
const catalog = new Promise((r) => (arrive = r));
globalThis.fetch = async () => {
  await catalog;
  return Response.json({
    "SFD·080/221": { name: "风箱炎息", category: "法术", colors: ["blue"], cost: 1 },
    "OGN·201/298": { name: "反转时间线", category: "法术", colors: ["purple"], cost: 3 },
    "UNL-052/219": { name: "娜美", category: "英雄单位", colors: ["green"], cost: 3 },
    "SFD·043/221": { name: "禁军之墙", category: "法术", colors: ["green"], cost: 2 },
    "OGN·153/298": { name: "公开行动", category: "法术", colors: ["orange"], cost: 5 },
    "OGN·062/298": { name: "增援", category: "法术", colors: ["blue"], cost: 5 },
  });
};
const { module: page } = await runnerImport("virtual:all", { configFile: false, plugins: [all] });
const arrived = async () => {
  page.loadCards();
  arrive();
  while (!page.catalogReady()) await new Promise((r) => setTimeout(r, 5));
};

const bindings = [{ field: "sourceObjectId", source: "selectedSource", required: true }, { field: "targetObjectIds", source: "selectedTargets", asArray: true, omitEmpty: false }];
const begun = (cardNo, targets, max, more) => {
  const req = { targetScope: "BATTLEFIELD_UNIT", ...more, sourceObjectId: "C1", cardNo, composable: true, manaCost: 1, availableMana: 1, minTargetCount: 0, maxTargetCount: max, targetChoicesByIndex: Object.fromEntries(Array.from({ length: max }, (_, i) => [i, targets.map((id) => ({ id, label: id }))])) };
  const [action] = page.objectActions({ promptId: "p", candidates: [{ action: "PLAY_CARD", enabled: true, commandTemplate: { cmdType: "PLAY_CARD", bindings }, metadata: { sourceRequirements: [req] } }] }).get("C1");
  const pick = { action, sel: page.initialSelection(action), step: 0, group: [] };
  return [page.nothingToTake(pick), page.needsConfirm(pick)];
};

// 禁军之墙 takes any number, and with no unit to take the server says it takes none.
const WALL = ["SFD·043/221", [], 0, { targetScope: "FRIENDLY_BATTLEFIELD_UNIT", targetGroupConstraint: { shareBattlefield: true } }];

test("in a game gone on with, a spell is asked about before the card list is there", async () => {
  assert.deepEqual([begun("SFD·080/221", [], 3), begun(...WALL), begun("OGN·201/298", [], 0)], [[true, true], [true, true], [false, false]]);
  await arrived();
});

test("a spell with no target to take is asked about, a unit or a spell that takes none goes at once", () => {
  assert.deepEqual(begun("SFD·080/221", [], 3), [true, true]);
  assert.deepEqual(begun("SFD·080/221", ["U1"], 3), [false, false]);
  assert.deepEqual(begun("OGN·201/298", [], 0), [false, false]);
  assert.deepEqual(begun("UNL-052/219", [], 1), [false, false]);
});

test("a spell of any number of targets is asked about too, one that looks through the deck is not", () => {
  assert.deepEqual(begun(...WALL), [true, true]);
  assert.deepEqual(begun("SFD·043/221", ["U1"], 1, WALL[3]), [false, false]);
  // 公开行动 puts no limit on them, so its scope alone tells.
  assert.deepEqual(begun("OGN·153/298", [], 0, { targetScope: "FRIENDLY_UNIT" }), [true, true]);
  assert.deepEqual(begun("OGN·062/298", [], 0, { targetScope: "FRIENDLY_MAIN_DECK_CARD" }), [false, false]);
});
