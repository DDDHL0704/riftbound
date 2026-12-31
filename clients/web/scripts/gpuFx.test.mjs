// Run from clients/web with node --test scripts/gpuFx.test.mjs. Vite resolves the app's TypeScript imports.
import { strict as assert } from "node:assert";
import { readFileSync } from "node:fs";
import { test } from "node:test";
import { runnerImport } from "vite";

const { module: plan } = await runnerImport("./src/ui/fx/plan.ts", { configFile: false });
const { module: spells } = await runnerImport("./src/ui/fx/spell/plan.ts", { configFile: false });
const { module: burn } = await runnerImport("./src/ui/fx/burn.ts", { configFile: false });
const { module: shatter } = await runnerImport("./src/ui/fx/shatter.ts", { configFile: false });
const { module: pace } = await runnerImport("./src/ui/fx/pace.ts", { configFile: false });

const CARDS = {
  GIANT: { name: "", category: "英雄单位", colors: ["red"], cost: 10 },
  SCOUT: { name: "", category: "单位", colors: ["blue"], cost: 2 },
  ANVIL: { name: "", category: "装备", colors: ["red"], cost: 7 },
  FIRE: { name: "", category: "法术", colors: ["red"], cost: 2, effect: "对战场上的一名单位造成2点伤害。" },
  RAGE: { name: "", category: "法术", colors: ["red"], cost: 1, effect: "本回合内让一名单位+2战力。" },
  MUSE: { name: "", category: "法术", colors: ["yellow"], cost: 1, effect: "抽一张牌。" },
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
const chain = (sourceObjectId, cardNo, controllerId = "me", targetObjectIds = []) => ["STACK_ITEM_ADDED", { stackItemId: `STACK-${sourceObjectId}`, sourceObjectId, cardNo, controllerId, targetObjectIds }];
const resolved = (sourceObjectId, cardNo, targetObjectIds = []) => ["STACK_ITEM_RESOLVED", { stackItemId: `STACK-${sourceObjectId}`, sourceObjectId, cardNo, controllerId: "me", targetObjectIds }];
const damage = (sourceObjectId, targetObjectId, n = 2) => ["DAMAGE_APPLIED", { sourceObjectId, targetObjectId, damage: n }];
const destroyed = (targetObjectId, by, dealt = by, instanceId = `STACK-${dealt}`) => ["UNIT_DESTROYED", { targetObjectId, sourceObjectId: by, destructionAttribution: { source: { objectId: dealt }, instanceId } }];
const hit = (source, target, color, deed, damage = 0, end = {}) => ({ source, target, color, deed, damage, killed: false, banished: false, led: "", ...end });

/** Plays on a local server, batch by batch as a player's page got them; only the names of the players are changed. */
const { cards, plays } = JSON.parse(readFileSync(new URL("./gpuFxEvents.json", import.meta.url), "utf8"));
const played = (name) => {
  const plans = plays[name].map((batch) => plan.planMoments(batch, "me", (no) => cards[no]));
  const all = (key) => plans.flatMap((p) => p[key]);
  return { entered: all("entered").map((c) => c.cardNo), cast: all("cast").map((c) => c.id), hits: all("hits").map(({ target, damage, killed }) => [target, damage, killed]) };
};
const deeds = (name) => plays[name].flatMap((batch) => plan.planMoments(batch, "me", (no) => cards[no]).hits).map((h) => [h.target, h.deed, h.led]);

/** What the preview plays was recorded from a local server, too: every batch of events as it came. */
const previewed = (name) => {
  const [, ...steps] = JSON.parse(readFileSync(new URL(`../src/dev/recorded/${name}.json`, import.meta.url), "utf8"));
  const plans = steps.map(({ events }) => ({ events, ...plan.planMoments(events, "你", (no) => cards[no]) }));
  return {
    cast: plans.flatMap((p) => p.cast).map((c) => c.color),
    hits: plans.flatMap((p) => p.hits).map((h) => [h.target, h.deed, h.damage, ...(h.killed ? ["killed"] : []), ...(h.banished ? ["banished"] : [])]),
    fallen: plans.flatMap((p) => p.fallen),
    acts: plans.flatMap((p) => p.acts).map((a) => [a.source, a.target, a.deed, a.damage, ...(a.killed ? ["killed"] : [])]),
    aimed: plans.flatMap((p) => [...p.aimed]).map((e) => e.payload.sourceObjectId),
    // Those have a light of their own instead of a burst.
    lit: plans.flatMap((p) => p.events.filter((e) => p.lit.has(e))).map((e) => [e.kind, e.payload.targetObjectId]),
    // Told at once by the page itself: all but what the spells bring.
    plain: plans.flatMap((p) => p.events.filter((e) => ["DAMAGE_APPLIED", "UNIT_DESTROYED"].includes(e.kind) && !p.hitBy.has(e)).map((e) => [e.kind, e.payload.targetObjectId, p.broken.has(e)])),
  };
};

/** What its spells do, and what else there is to tell. */
const spelled = (name) => {
  const { cast, hits, fallen, plain } = previewed(name);
  return { cast, hits, fallen, plain };
};

test("as the server sends it: what spells of each color do to units, from bad to good", () => {
  assert.deepEqual(spelled("blue"), {
    cast: ["blue", "blue", "blue"],
    hits: [["B-HOME-1", "weaken", 0], ["B-HOME-2", "harm", 8, "killed"], ["B-HOME-1", "harm", 1], ["B-HOME-3", "harm", 4]],
    fallen: [],
    plain: [],
  });
  assert.deepEqual(previewed("green").hits, [["A-HOME-1", "help", 0], ["B-HOME-1", "weaken", 0], ["B-HOME-2", "harm", 0, "killed"], ["A-HOME-2", "move", 0]]);
  assert.deepEqual(previewed("yellow").hits, [["A-HOME-1", "help", 0], ["B-HOME-2", "harm", 0, "killed"], ["B-HOME-1", "harm", 0, "killed"]]);
  assert.deepEqual(previewed("purple").hits, [["B-HOME-2", "move", 0], ["A-HOME-2", "move", 0], ["HIDDEN", "move", 0], ["B-HOME-3", "banish", 0, "banished"]]);
});

test("a unit that goes back to the opponent's hand, which the server hides, is the one that the board has lost", () => {
  const board = (mine, theirs) => ({ players: { me: { objects: Object.fromEntries(mine.map((id) => [id, {}])) }, opp: { objects: Object.fromEntries(theirs.map((id) => [id, {}])) } } });
  const { hits } = moments(resolved("f", "FIRE"), ["UNIT_RETURNED_TO_HAND", { sourceObjectId: "f", targetObjectId: "x" }], ["UNIT_RETURNED_TO_HAND", { sourceObjectId: "f", targetObjectId: "HIDDEN" }]);
  assert.deepEqual(spells.named(hits, board(["x"], ["y", "z", "w"]), board(["x"], ["w"])).map((h) => h.target), ["x", "y", "z"]);
  assert.deepEqual(spells.named(hits, board(["x"], ["w"]), board(["x"], ["w"])).map((h) => h.target), ["x"]);
});

test("as the server sends it: units that a spell makes hit each other are hit and destroyed by the spell", () => {
  assert.deepEqual(spelled("orange"), {
    cast: ["orange", "orange", "orange"],
    hits: [["A-HOME-2", "help", 0], ["B-HOME-2", "harm", 11, "killed"], ["A-HOME-2", "harm", 7], ["A-HOME-1", "harm", 7], ["B-HOME-3", "harm", 9, "killed"]],
    fallen: [],
    plain: [],
  });
});

test("as the server sends it: units fall in battle, and all of that is told at once", () => {
  const { cast, hits, fallen, plain } = previewed("battle");
  assert.deepEqual([cast, hits, fallen], [[], [], ["A-BASE-1", "B-HOME-1", "B-HOME-2"]]);
  assert.deepEqual(plain, [
    ["DAMAGE_APPLIED", "B-HOME-1", true],
    ["DAMAGE_APPLIED", "B-HOME-2", true],
    ["DAMAGE_APPLIED", "A-BASE-1", true],
    ["DAMAGE_APPLIED", "A-BASE-1", true],
    ["UNIT_DESTROYED", "A-BASE-1", true],
    ["UNIT_DESTROYED", "B-HOME-1", true],
    ["UNIT_DESTROYED", "B-HOME-2", true],
  ]);
});

test("as the server sends it: abilities do things to units as a unit enters, by whichever deals the damage", () => {
  const { hits, acts, lit, plain } = previewed("enter");
  assert.deepEqual(hits, []);
  assert.deepEqual(acts, [
    ["A-HAND-1", "B-HOME-1", "harm", 6],
    ["A-HAND-2", "B-HOME-2", "harm", 1],
    ["A-HAND-2", "B-HOME-3", "harm", 1],
    ["A-HAND-4", "B-HOME-1", "weaken", 0],
    ["A-HAND-3", "B-HOME-3", "harm", 6, "killed"],
    ["B-HOME-3", "A-HAND-3", "harm", 6, "killed"],
    ["A-HAND-5", "B-HOME-4", "harm", 0, "killed"],
    ["A-HAND-6", "A-HOME-1", "harm", 3],
    ["A-HAND-6", "A-HOME-2", "harm", 3],
    ["A-HAND-6", "B-HOME-1", "harm", 3],
    ["A-HAND-6", "B-HOME-2", "harm", 3],
  ]);
  // All of it is still told at once.
  assert.deepEqual(lit, plain.map(([kind, id]) => [kind, id]));
});

test("as the server sends it: abilities that are used, of units, gear and a legend; the light goes only once they resolve", () => {
  const { acts, aimed } = previewed("use");
  assert.deepEqual(acts, [
    ["A-HOME-1", "B-HOME-1", "harm", 3],
    ["A-HOME-2", "B-HOME-4", "harm", 3],
    ["A-BASE-1", "B-HOME-2", "weaken", 0],
    ["A-BASE-2", "B-HOME-1", "harm", 2],
    ["A-BASE-3", "B-HOME-4", "weaken", 0],
    ["A-LEGEND-1", "A-HOME-3", "move", 0],
    ["A-BASE-4", "A-HOME-1", "move", 0],
  ]);
  assert.deepEqual(aimed, acts.map(([source]) => source));
});

test("as the server sends it: what dies does something, one after the other, and so does a battlefield; what is destroyed for a cost is hit by nothing", () => {
  const { acts, lit, plain } = previewed("last");
  assert.deepEqual(acts, [
    ["A-BASE-1", "B-HOME-1", "harm", 2, "killed"],
    ["B-HOME-1", "B-HOME-2", "harm", 4, "killed"],
    ["B-HOME-1", "B-HOME-3", "harm", 4],
    ["B-HOME-1", "B-HOME-4", "harm", 4],
    ["A-HOME-1", "B-HOME-4", "harm", 4, "killed"],
    ["B-FIELD", "B-HOME-3", "harm", 1],
  ]);
  assert.deepEqual(plain.map(([kind, id]) => [kind, id]).filter(([kind, id]) => !lit.some((l) => l[0] === kind && l[1] === id)), [["UNIT_DESTROYED", "A-HOME-1"]]);
});

test("as the server sends it: neither a battle nor what a spell does is an ability", () => {
  for (const name of ["battle", "red", "blue", "green", "yellow", "purple", "orange", "gear", "conquer"]) assert.deepEqual([previewed(name).acts, previewed(name).lit], [[], []], name);
});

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

test("as the server sends it: 完美谢幕 goes at a unit, or not, as was chosen", () => {
  assert.deepEqual(played("完美谢幕：伤害"), { entered: [], cast: ["A-HAND-1"], hits: [["B-HOME-1", 2, false]] });
  assert.deepEqual(played("完美谢幕：减战力"), { entered: [], cast: ["A-HAND-1"], hits: [["B-HOME-1", 0, false]] });
  assert.deepEqual(played("完美谢幕：抽牌"), { entered: [], cast: [], hits: [] });
});

test("as the server sends it: all that are hit at once, and one that is hit six times", () => {
  assert.deepEqual(played("烈火风暴").hits, [["B-HOME-1", 3, true], ["B-HOME-2", 3, false], ["B-HOME-3", 3, true]]);
  assert.deepEqual(played("艾卡西亚暴雨").hits, [["B-HOME-1", 12, true]]);
});

test("as the server sends it: 月之降临 weakens the unit that it moved, where that is now", () => {
  assert.deepEqual(deeds("月之降临"), [["B-BASE-1", "weaken", "A-FIELD"]]);
});

test("as the server sends it: 虹吸能量 does nothing to a unit whose might is 1 already", () => {
  assert.deepEqual(deeds("虹吸能量：战力 2"), [["B-HOME-1", "weaken", ""]]);
  // All that is left is its target, the battlefield.
  assert.deepEqual(deeds("虹吸能量：战力 1"), [["B-FIELD", "touch", ""]]);
});

test("as the server sends it: 存在焦虑 with its echo takes the unit back to the hand, on both sides", () => {
  assert.deepEqual(deeds("存在焦虑：单位的一方"), [["A-BASE-1", "move", ""]]);
  assert.deepEqual(deeds("存在焦虑：施放的一方"), [["HIDDEN", "move", ""]]);
});

test("as the server sends it: 火箭轰击 gets to all the gear that it destroys, its echo's too, and to each once", () => {
  assert.deepEqual(deeds("火箭轰击的回响：两件装备"), [["B-BASE-2", "touch", ""], ["B-BASE-3", "touch", ""]]);
  assert.deepEqual(deeds("火箭轰击的回响：单位和装备"), [["B-BASE-1", "harm", ""], ["B-BASE-2", "touch", ""]]);
});

test("as the server sends it: a spell from standby comes from that battlefield, one from the hand does not", () => {
  const from = (name) => plays[name].flatMap((batch) => plan.planMoments(batch, "me", (no) => cards[no]).cast).map((c) => c.revealed?.payload.battlefieldObjectId);
  assert.deepEqual(from("走开：从待命区"), ["A-FIELD"]);
  assert.deepEqual(from("月之降临"), [undefined]);
});

test("a big unit enters with the big entrance; small units, gear and a standby card that turns over do not", () => {
  const { entered, arrived } = moments(...enters("g", "GIANT", "opp"), ...enters("s", "SCOUT"), ...enters("a", "ANVIL"), ...enters("t", "GIANT", "me", true));
  assert.deepEqual(entered, [{ id: "g", cardNo: "GIANT", mine: false }]);
  // They light up on their place instead; gear does not.
  assert.deepEqual(arrived.map((u) => [u.id, u.turned]), [["s", false], ["t", true]]);
});

test("as the server sends it: every other unit lights up in its own color, wherever it comes from, and tokens in none", () => {
  const arrived = (steps, me = "me") => steps.flatMap((events) => plan.planMoments(events, me, (no) => cards[no]).arrived).map((u) => [u.id, u.colors.join(), ...(u.turned ? ["turned"] : [])]);
  const preview = (name) => JSON.parse(readFileSync(new URL(`../src/dev/recorded/${name}.json`, import.meta.url), "utf8")).map((step) => step.events);
  const tokens = (id, n) => Array.from({ length: n }, (_, i) => [`${id}-TOKEN-00${i + 1}`, ""]);
  // The last one is a big unit.
  assert.deepEqual(arrived(preview("small"), "你"), [["A-HAND-1", "red"], ["A-HAND-2", "blue"], ["A-HAND-3", "orange"], ["A-HAND-4", "yellow"], ["A-HAND-5", "green"], ...tokens("A-HAND-6", 2), ...tokens("A-HAND-7", 4)]);
  assert.deepEqual(arrived(preview("theirs"), "你"), [["A-HAND-1", "red"], ["A-HAND-2", "purple"], ["A-HAND-3", "orange", "turned"]]);
  assert.deepEqual(arrived(plays["不死军团：从废牌堆"]), [["A-HOME-1", "red"]]);
  assert.deepEqual(arrived(plays["厄努克牛群：从待命区"]), [["A-HAND-1", "orange", "turned"]]);
  assert.deepEqual(arrived(plays["狩猎律动：放逐再打出"]), [["A-BASE-1", "blue"]]);
  // Taking the looks of another card is no entrance.
  assert.deepEqual(arrived(plays["赐面守侍：两个映像"]), [["A-HAND-2", "blue"], ...tokens("A-HAND-2", 2)]);
});

test("a spell gathers in its first color when it has targets or is about to deal damage", () => {
  const { cast } = moments(chain("f", "FIRE", "opp"), chain("r", "RAGE", "me", ["x"]), chain("b", "FROST"), chain("m", "MUSE"));
  assert.deepEqual(cast, [
    { id: "f", cardNo: "FIRE", mine: false, color: "red" },
    { id: "r", cardNo: "RAGE", mine: true, color: "red" },
    { id: "b", cardNo: "FROST", mine: true, color: "blue" },
  ]);
});

test("a spell hits each unit once, with all its damage, and slays the ones it destroys", () => {
  assert.deepEqual(moments(resolved("f", "FIRE"), damage("f", "x"), damage("f", "y"), damage("f", "x", 3), destroyed("y", "f")).hits, [hit("f", "x", "red", "harm", 5), hit("f", "y", "red", "harm", 2, { killed: true })]);
});

test("of all that a spell does to a unit the worst is what shows", () => {
  const power = (target, powerDelta) => ["POWER_MODIFIED_UNTIL_END_OF_TURN", { sourceObjectId: "f", targetObjectId: target, powerDelta }];
  const { hits } = moments(resolved("f", "FIRE"), power("x", 2), damage("f", "x"), power("y", -1), ["UNIT_READIED", { sourceObjectId: "f", targetObjectId: "y" }], ["UNIT_BANISHED", { sourceObjectId: "f", targetObjectId: "x" }]);
  assert.deepEqual(hits, [hit("f", "x", "red", "harm", 2, { banished: true }), hit("f", "y", "red", "weaken")]);
});

test("a spell that does nothing the layer knows still gets to its targets", () => {
  assert.deepEqual(moments(resolved("r", "RAGE", ["x", "y"])).hits, [hit("r", "x", "red", "touch"), hit("r", "y", "red", "touch")]);
  assert.deepEqual(moments(resolved("f", "FIRE", ["x", "y"]), damage("f", "x")).hits, [hit("f", "x", "red", "harm", 2)]);
});

test("damage from elsewhere to a unit a spell hits keeps its own number, and the death it causes", () => {
  const events = asEvents([resolved("f", "FIRE"), damage("f", "x"), damage("w", "x", 1), destroyed("x", "f", "w")]);
  const { hits, hitBy } = plan.planMoments(events, "me", (no) => CARDS[no]);
  assert.deepEqual(hits, [hit("f", "x", "red", "harm", 2)]);
  assert.deepEqual(events.filter((e) => !hitBy.has(e)).map((e) => e.kind), ["STACK_ITEM_RESOLVED", "DAMAGE_APPLIED", "UNIT_DESTROYED"]);
});

test("two spells that hit the same unit each have their number; the one that destroys it is the last", () => {
  assert.deepEqual(moments(resolved("f", "FIRE"), damage("f", "x"), resolved("g", "FROST"), damage("g", "x", 3), destroyed("x", "g")).hits, [hit("f", "x", "red", "harm", 2), hit("g", "x", "blue", "harm", 3, { killed: true })]);
});

test("letting something pass is not a next step", () => {
  assert.equal(moments(["PRIORITY_PASSED", {}], ["FOCUS_PASSED", {}]).any, false);
  assert.equal(moments(["PRIORITY_PASSED", {}], ["TURN_ENDED", {}]).any, true);
});

test("other damage and other deaths keep the effects they have", () => {
  assert.deepEqual(moments(resolved("f", "FIRE"), damage("f", "z", 0), damage("w", "v"), destroyed("v", "w")).hits, []);
});

test("a card burns from where it was hit to its far end, and all of it burns", () => {
  const map = burn.burnMap(0.5, 1, 0.7);
  const at = (x, y) => map[Math.round(y * (burn.MAP_H - 1)) * burn.MAP_W + Math.round(x * (burn.MAP_W - 1))];
  assert.equal(map.length, burn.MAP_W * burn.MAP_H);
  assert.ok(Math.abs(Math.min(...map)) < 1e-6 && Math.abs(Math.max(...map) - 1) < 1e-6);
  assert.ok(at(0.5, 0.95) < 0.35 && at(0.5, 0.95) < at(0.5, 0.5) && at(0.5, 0.5) < at(0.5, 0.02));
  assert.deepEqual(burn.burnMap(0.5, 1, 0.7), map);
});

test("the pieces a card breaks into are the whole of it", () => {
  const area = (shape) => Math.abs(shape.reduce((sum, p, i) => sum + p.x * shape[(i + 1) % shape.length].y - shape[(i + 1) % shape.length].x * p.y, 0)) / 2;
  for (const many of [10, 20]) {
    const pieces = shatter.cutUp(100, 140, { x: 0, y: 36 }, many);
    assert.ok(pieces.length <= many && Math.abs(pieces.reduce((sum, p) => sum + area(p), 0) - 14000) < 1);
  }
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

test("late frames in which the table changed say nothing, those in between do", () => {
  // Units played in a row, as a phone had them with a quarter of its speed: what is late there is the page, with every change.
  const played = (gap) => [[133, 1], [gap], [gap], [66, 1], [67, 1], [gap], [150, 1], [150, 1]];
  const lateIn = (gap) => {
    const p = new pace.Pace(16.7);
    let at = 0;
    return Array(12).fill(played(gap)).flat().some(([time, changed]) => {
      at += time;
      if (changed) p.table(at - 5);
      return p.late(time, at);
    });
  };
  assert.deepEqual([lateIn(16.7), lateIn(50)], [false, true]);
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
