// Run from clients/web with node --test scripts/combatDamage.test.mjs. Vite resolves the app's TypeScript imports.
import { strict as assert } from "node:assert";
import { test } from "node:test";
import { runnerImport } from "vite";

const { damageProblem } = (await runnerImport("./src/game/combatDamage.ts", { configFile: false })).module;

/** Units as name: [points given, points to lethal, ranks (0 bulwark, 1 ordinary, 2 back row)]. */
const problem = (units, immune = []) =>
  damageProblem(Object.keys(units), (t) => units[t][0], Object.fromEntries(Object.entries(units).map(([t, u]) => [t, u[1]])), (t) => units[t][2] ?? [1], new Set(immune));

test("a unit in the back row waits until the one in front has lethal", () => {
  // 9 points on 11 to lethal and a back row unit with 2: 7 + 2 is refused, 9 + 0 is taken.
  assert.deepEqual(problem({ front: [7, 11], back: [2, 2, [2]] }), { first: "front" });
  assert.equal(problem({ front: [9, 11], back: [0, 2, [2]] }), null);
  assert.equal(problem({ front: [2, 2], back: [3, 5, [2]] }), null);
});

test("bulwark comes first, and a unit with both bulwark and back row may be either", () => {
  assert.deepEqual(problem({ wall: [0, 3, [0]], other: [4, 4] }), { first: "wall" });
  assert.equal(problem({ both: [0, 3, [0, 2]], other: [4, 4] }), null);
  assert.equal(problem({ both: [3, 3, [0, 2]], other: [1, 4] }), null);
  // Neither first (one was hit before it) nor last (one is still short).
  assert.deepEqual(problem({ both: [1, 3, [0, 2]], done: [4, 4], other: [0, 4] }), { first: "both" });
});

test("the same rank goes in any order, one lethal before the next", () => {
  assert.equal(problem({ a: [0, 3], b: [4, 4] }), null);
  assert.deepEqual(problem({ a: [2, 3], b: [1, 4] }), { first: "a" });
});

test("nothing over lethal while another unit can still take damage", () => {
  assert.deepEqual(problem({ a: [5, 3], b: [0, 4] }), { first: "b" });
  assert.deepEqual(problem({ a: [5, 3], b: [0, 4], c: [1, 4] }), { first: "c" });
});

test("what is left once all have lethal goes to one unit, a last one", () => {
  assert.equal(problem({ a: [3, 3], b: [6, 4] }), null);
  assert.equal(problem({ a: [4, 3], b: [5, 4] }), "last");
  assert.equal(problem({ front: [5, 3], back: [2, 2, [2]] }), "last");
  assert.equal(problem({ front: [3, 3], back: [4, 2, [2]] }), null);
});

test("a unit that cannot be dealt damage is left out", () => {
  assert.equal(problem({ stone: [0, 0], a: [2, 3] }, ["stone"]), null);
  assert.equal(problem({ stone: [2, 0], a: [2, 3] }, ["stone"]), null);
});

/** The server's own check (CoreRuleEngine.TrySelectCombatDamagePriorities), word for word. */
function serverTakes(units) {
  const all = Object.values(units).map(([damage, lethal, ranks]) => ({ damage, lethal, ranks }));
  if (all.filter((u) => u.damage > 0 && u.damage < u.lethal).length > 1) return false;
  const over = all.filter((u) => u.damage > u.lethal);
  if (over.length > 1 || (over.length === 1 && all.some((u) => u !== over[0] && u.damage < u.lethal))) return false;
  for (let cutoff = 0; cutoff <= 2; cutoff++)
    for (const last of over.length ? over[0].ranks : [-1])
      if (
        all.every((u) =>
          u.ranks.some((rank) => (u.damage <= 0 || rank <= cutoff) && (u.damage >= u.lethal || rank >= cutoff) && (!over.length || (u === over[0] ? rank === last : rank <= last))),
        )
      )
        return true;
  return false;
}

test("a plan can be sent exactly when the server takes its order", () => {
  const ranks = [[0], [1], [2], [0, 2]];
  let refused = 0;
  let seen = 0;
  const each = (units, left) => {
    if (left) {
      for (const r of ranks) for (const lethal of [1, 2]) for (let damage = 0; damage <= 3; damage++) each({ ...units, [`u${left}`]: [damage, lethal, r] }, left - 1);
      return;
    }
    seen++;
    const takes = serverTakes(units);
    if (!takes) refused++;
    assert.equal(problem(units) === null, takes, JSON.stringify(units));
  };
  each({}, 1);
  each({}, 2);
  each({}, 3);
  assert.ok(refused > 1000 && seen - refused > 1000, `${refused} of ${seen} refused`);
});
