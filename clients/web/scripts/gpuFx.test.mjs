// Run from clients/web with node --test scripts/gpuFx.test.mjs. Vite resolves the app's TypeScript imports.
import { strict as assert } from "node:assert";
import { test } from "node:test";
import { runnerImport } from "vite";

const { module: plan } = await runnerImport("./src/ui/fx/plan.ts", { configFile: false });
const { module: burn } = await runnerImport("./src/ui/fx/burn.ts", { configFile: false });

const CARDS = {
  GIANT: { name: "", category: "英雄单位", colors: ["red"], cost: 10 },
  SCOUT: { name: "", category: "单位", colors: ["blue"], cost: 2 },
  ANVIL: { name: "", category: "装备", colors: ["red"], cost: 7 },
  FIRE: { name: "", category: "法术", colors: ["red"], cost: 2, effect: "对战场上的一名单位造成2点伤害。" },
  RAGE: { name: "", category: "法术", colors: ["red"], cost: 1, effect: "本回合内让一名单位+2战力。" },
  FROST: { name: "", category: "法术", colors: ["blue"], cost: 3, effect: "对一名单位造成3点伤害。" },
};
const moments = (...events) => plan.planMoments(events.map(([kind, payload]) => ({ kind, description: "", payload })), "me", (no) => CARDS[no]);
const chain = (sourceObjectId, cardNo, controllerId = "me") => ["STACK_ITEM_ADDED", { sourceObjectId, cardNo, controllerId }];
const resolved = (sourceObjectId, cardNo, controllerId = "me") => ["STACK_ITEM_RESOLVED", { sourceObjectId, cardNo, controllerId }];
const damage = (sourceObjectId, targetObjectId, n = 2) => ["DAMAGE_APPLIED", { sourceObjectId, targetObjectId, damage: n }];
const destroyed = (targetObjectId) => ["UNIT_DESTROYED", { targetObjectId }];

test("a big unit is shown when it is played and again when it is in play; small units and gear are not", () => {
  const m = moments(chain("g", "GIANT"), chain("s", "SCOUT"), chain("a", "ANVIL"), ["UNIT_PLAYED_TO_BASE", { sourceObjectId: "s", cardNo: "SCOUT", playerId: "me" }], ["UNIT_PLAYED_TO_BATTLEFIELD", { sourceObjectId: "g", cardNo: "GIANT", playerId: "opp" }]);
  assert.deepEqual(m.shown, [{ id: "g", cardNo: "GIANT", mine: true }]);
  assert.deepEqual(m.entered, [{ id: "g", cardNo: "GIANT", mine: false }]);
});

test("only a red spell that deals damage is a fire spell", () => {
  assert.deepEqual(moments(chain("f", "FIRE", "opp"), chain("r", "RAGE"), chain("b", "FROST")).cast, [{ id: "f", cardNo: "FIRE", mine: false }]);
});

test("a fire spell hits each unit once and burns the ones it destroys", () => {
  assert.deepEqual(moments(resolved("f", "FIRE"), damage("f", "x"), damage("f", "y"), damage("f", "x"), destroyed("y")).hits, [
    { source: "f", mine: true, target: "x", killed: false },
    { source: "f", mine: true, target: "y", killed: true },
  ]);
});

test("other damage and other deaths keep the effects they have", () => {
  assert.deepEqual(moments(resolved("b", "FROST"), damage("b", "x"), destroyed("x"), resolved("f", "FIRE"), damage("f", "z", 0), damage("w", "v"), destroyed("v")).hits, []);
});

test("a card burns from where it was hit to its far end, and all of it burns", () => {
  const map = burn.burnMap(0.5, 1, 7);
  const at = (x, y) => map[Math.round(y * (burn.MAP_H - 1)) * burn.MAP_W + Math.round(x * (burn.MAP_W - 1))];
  assert.equal(map.length, burn.MAP_W * burn.MAP_H);
  assert.ok(Math.abs(Math.min(...map)) < 1e-6 && Math.abs(Math.max(...map) - 1) < 1e-6);
  assert.ok(at(0.5, 0.95) < 0.35 && at(0.5, 0.95) < at(0.5, 0.5) && at(0.5, 0.5) < at(0.5, 0.02));
  assert.deepEqual(burn.burnMap(0.5, 1, 7), map);
});
