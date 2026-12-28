// Run from clients/web with node --test scripts/gpuFx.test.mjs. Vite resolves the app's TypeScript imports.
import { strict as assert } from "node:assert";
import { readFileSync } from "node:fs";
import { test } from "node:test";
import { runnerImport } from "vite";

const { module: plan } = await runnerImport("./src/ui/fx/plan.ts", { configFile: false });
const { module: burn } = await runnerImport("./src/ui/fx/burn.ts", { configFile: false });
const { module: pace } = await runnerImport("./src/ui/fx/pace.ts", { configFile: false });

const CARDS = {
  GIANT: { name: "", category: "英雄单位", colors: ["red"], cost: 10 },
  SCOUT: { name: "", category: "单位", colors: ["blue"], cost: 2 },
  ANVIL: { name: "", category: "装备", colors: ["red"], cost: 7 },
  FIRE: { name: "", category: "法术", colors: ["red"], cost: 2, effect: "对战场上的一名单位造成2点伤害。" },
  RAGE: { name: "", category: "法术", colors: ["red"], cost: 1, effect: "本回合内让一名单位+2战力。" },
  FROST: { name: "", category: "法术", colors: ["blue"], cost: 3, effect: "对一名单位造成3点伤害。" },
};
const asEvents = (list) => list.map(([kind, payload]) => ({ kind, description: "", payload }));
const moments = (...events) => plan.planMoments(asEvents(events), "me", (no) => CARDS[no]);
/** What the server sends when a permanent is played: the event of the unit names the unit, not its card. */
const enters = (id, cardNo, who = "me", standby = false) => [
  ["CARD_PLAYED", { sourceObjectId: id, cardNo, playerId: who, ...(standby ? { playedFromStandby: true } : {}) }],
  ["COST_PAID", { sourceObjectId: id, playerId: who }],
  ["PERMANENT_CONFIRMED", { sourceObjectId: id, cardNo, controllerId: who }],
  [cardNo === "ANVIL" ? "EQUIPMENT_PLAYED_TO_BASE" : "UNIT_PLAYED_TO_BASE", { sourceObjectId: id, unitObjectId: id, playerId: who }],
];
const chain = (sourceObjectId, cardNo, controllerId = "me") => ["STACK_ITEM_ADDED", { sourceObjectId, cardNo, controllerId }];
const resolved = (sourceObjectId, cardNo, controllerId = "me") => ["STACK_ITEM_RESOLVED", { sourceObjectId, cardNo, controllerId }];
const damage = (sourceObjectId, targetObjectId, n = 2) => ["DAMAGE_APPLIED", { sourceObjectId, targetObjectId, damage: n }];
const destroyed = (targetObjectId, by, dealt = by) => ["UNIT_DESTROYED", { targetObjectId, sourceObjectId: by, destructionAttribution: { source: { objectId: dealt } } }];

/** Plays on a local server, batch by batch as a player's page got them; only the names of the players are changed. */
const { cards, plays } = JSON.parse(readFileSync(new URL("./gpuFxEvents.json", import.meta.url), "utf8"));
const played = (name) => {
  const plans = plays[name].map((batch) => plan.planMoments(batch, "me", (no) => cards[no]));
  const all = (key) => plans.flatMap((p) => p[key]);
  return { entered: all("entered").map((c) => c.cardNo), cast: all("cast").map((c) => c.id), hits: all("hits").map(({ target, damage, killed }) => [target, damage, killed]) };
};

test("as the server sends it: a big unit enters", () => {
  assert.deepEqual(played("超能机甲"), { entered: ["OGN·088/298"], cast: [], hits: [] });
});

test("as the server sends it: an ability of a big unit that is in play already is no entrance, nor a spell", () => {
  for (const name of ["阿兹尔", "守门者马杜里"]) assert.deepEqual(played(name), { entered: [], cast: [], hits: [] });
});

test("as the server sends it: 曼舞手雷 hits although it stays to be played again", () => {
  assert.deepEqual(played("曼舞手雷"), { entered: [], cast: ["A-HAND-1"], hits: [["B-HOME-1", 2, false]] });
});

test("as the server sends it: 罪恶快感 hits after the choice of the card that sets its damage", () => {
  assert.deepEqual(played("罪恶快感"), { entered: [], cast: ["A-HAND-1"], hits: [["B-HOME-1", 4, false]] });
});

test("as the server sends it: 完美谢幕 is fire only when damage is what was chosen", () => {
  assert.deepEqual(played("完美谢幕：伤害"), { entered: [], cast: ["A-HAND-1"], hits: [["B-HOME-1", 2, false]] });
  for (const name of ["完美谢幕：抽牌", "完美谢幕：减战力"]) assert.deepEqual(played(name), { entered: [], cast: [], hits: [] });
});

test("as the server sends it: all that are hit at once, and one that is hit six times", () => {
  assert.deepEqual(played("烈火风暴").hits, [["B-HOME-1", 3, true], ["B-HOME-2", 3, false], ["B-HOME-3", 3, true]]);
  assert.deepEqual(played("艾卡西亚暴雨").hits, [["B-HOME-1", 12, true]]);
});

test("a big unit enters with the big entrance; small units, gear and a standby card that turns over do not", () => {
  assert.deepEqual(moments(...enters("g", "GIANT", "opp"), ...enters("s", "SCOUT"), ...enters("a", "ANVIL"), ...enters("t", "GIANT", "me", true)).entered, [{ id: "g", cardNo: "GIANT", mine: false }]);
});

test("only a red spell that deals damage is a fire spell", () => {
  assert.deepEqual(moments(chain("f", "FIRE", "opp"), chain("r", "RAGE"), chain("b", "FROST")).cast, [{ id: "f", cardNo: "FIRE", mine: false }]);
});

test("a fire spell hits each unit once, with all its damage, and burns the ones it destroys", () => {
  assert.deepEqual(moments(resolved("f", "FIRE"), damage("f", "x"), damage("f", "y"), damage("f", "x", 3), destroyed("y", "f")).hits, [
    { source: "f", target: "x", damage: 5, killed: false },
    { source: "f", target: "y", damage: 2, killed: true },
  ]);
});

test("damage from elsewhere to a unit the fire hits keeps its own number, and the death it causes", () => {
  const events = asEvents([resolved("f", "FIRE"), damage("f", "x"), damage("w", "x", 1), destroyed("x", "f", "w")]);
  const { hits, hitBy } = plan.planMoments(events, "me", (no) => CARDS[no]);
  assert.deepEqual(hits, [{ source: "f", target: "x", damage: 2, killed: false }]);
  assert.deepEqual(events.filter((e) => !hitBy.has(e)).map((e) => e.kind), ["STACK_ITEM_RESOLVED", "DAMAGE_APPLIED", "UNIT_DESTROYED"]);
});

test("two fires that hit the same unit each have their number; the one that destroys it is the last", () => {
  assert.deepEqual(moments(resolved("f", "FIRE"), damage("f", "x"), resolved("g", "FIRE"), damage("g", "x", 3), destroyed("x", "g")).hits, [
    { source: "f", target: "x", damage: 2, killed: false },
    { source: "g", target: "x", damage: 3, killed: true },
  ]);
});

test("letting something pass is not a next step", () => {
  assert.equal(moments(["PRIORITY_PASSED", {}], ["FOCUS_PASSED", {}]).any, false);
  assert.equal(moments(["PRIORITY_PASSED", {}], ["TURN_ENDED", {}]).any, true);
});

test("other damage and other deaths keep the effects they have", () => {
  assert.deepEqual(moments(resolved("b", "FROST"), damage("b", "x"), destroyed("x", "b"), resolved("f", "FIRE"), damage("f", "z", 0), damage("w", "v"), destroyed("v", "w")).hits, []);
});

test("a card burns from where it was hit to its far end, and all of it burns", () => {
  const map = burn.burnMap(0.5, 1, 0.7);
  const at = (x, y) => map[Math.round(y * (burn.MAP_H - 1)) * burn.MAP_W + Math.round(x * (burn.MAP_W - 1))];
  assert.equal(map.length, burn.MAP_W * burn.MAP_H);
  assert.ok(Math.abs(Math.min(...map)) < 1e-6 && Math.abs(Math.max(...map) - 1) < 1e-6);
  assert.ok(at(0.5, 0.95) < 0.35 && at(0.5, 0.95) < at(0.5, 0.5) && at(0.5, 0.5) < at(0.5, 0.02));
  assert.deepEqual(burn.burnMap(0.5, 1, 0.7), map);
});

/** Tells a new Pace of a frame, `idle` milliseconds after the last thing that played. */
const clocked = (usual) => {
  const p = new pace.Pace(usual);
  let at = 0;
  return (gap, idle = 0) => p.late(gap, (at += gap + idle));
};
/** How many frames it takes until the device counts as too slow; 0 if it never does. */
const lateAfter = (usual, gaps) => {
  const late = clocked(usual);
  return gaps.findIndex((g) => late(g)) + 1;
};
const run = (n, gap) => Array(n).fill(gap);

test("a device that keeps up is not taken for a slow one, whatever its screen", () => {
  assert.equal(lateAfter(16.7, run(600, 16.7)), 0);
  assert.equal(lateAfter(8.3, run(600, 16.7)), 0);
  assert.equal(lateAfter(33.3, run(600, 33.3)), 0);
});

test("a few late frames or one long halt say nothing", () => {
  assert.equal(lateAfter(16.7, run(20, [...run(15, 16.7), 50, 50]).flat()), 0);
  assert.equal(lateAfter(16.7, [...run(60, 16.7), 2000, ...run(60, 16.7), 900, ...run(60, 16.7)]), 0);
});

test("a whole second of late frames says it, and then a second more is asked for", () => {
  const late = clocked(16.7);
  const at = run(60, 50).map((g, i) => (late(g) ? i + 1 : 0)).filter(Boolean);
  assert.deepEqual(at, [20, 40, 60]);
  // One that shows a few frames a second even while nothing plays is slow, not a slow screen.
  assert.ok(lateAfter(200, run(10, 200)) > 0);
});

test("late frames of effects long apart do not add up", () => {
  const late = clocked(16.7);
  // Each time a third of a second of them, then ten seconds in which nothing plays.
  assert.equal(run(20, 0).some((_, i) => run(7, 50).some((g, k) => late(g, i && !k ? 10_000 : 0))), false);
  // One that shows a frame a second takes its time, but nothing in between is idle.
  assert.equal(lateAfter(16.7, run(6, 1000)), 6);
  // Right after one another they do.
  assert.equal(run(20, 0).some(() => run(7, 50).some((g) => late(g))), true);
});

test("the screen's own pace is read from frames of which some were late", () => {
  assert.equal(pace.usualGap([50, 16.7, 16.7, 33, 16.7, 16.7, 120, 16.7, 16.7, 16.7]), 16.7);
});
