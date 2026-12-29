// Run from clients/web with node --test scripts/fieldMight.test.mjs. Vite resolves the app's TypeScript imports.
import { strict as assert } from "node:assert";
import { test } from "node:test";
import { runnerImport } from "vite";

/* What a unit deals can depend on its text, so the catalog comes in along with it. */
const CARDS = {
  士兵: { category: "单位" },
  加里奥: { category: "英雄单位", effect: "{{壁垒}}（我在战斗中首先承担伤害。）\n我无法造成战斗伤害。" },
  卑鄙之喉: { category: "单位", effect: "此处战力低于我的敌方单位无法造成战斗伤害。" },
  组合拳手: { category: "单位", effect: "当我进攻时，{{眩晕}}一名敌方单位。（被眩晕的单位在本回合内无法造成战斗伤害。）" },
};
globalThis.fetch = async () => Response.json(Object.fromEntries(Object.entries(CARDS).map(([name, card]) => [name, { name, colors: [], ...card }])));
const both = { name: "both", resolveId: (id) => (id === "virtual:both" ? id : null), load: (id) => (id === "virtual:both" ? 'export { fieldMight } from "/src/game/fieldMight.ts"; export { catalogReady, loadCards } from "/src/game/cards.ts";' : null) };
const { module } = await runnerImport("virtual:both", { configFile: false, plugins: [both] });
const { fieldMight } = module;
const might = (mine, theirs) => {
  const units = (side, list) => list.map((u, i) => ({ objectId: `${side}${i}`, cardNo: "士兵", ...u }));
  const all = [...units("M", mine), ...units("T", theirs)];
  const bf = { battlefieldObjectId: "B", unitsBySide: { 甲: units("M", mine).map((u) => u.objectId), 乙: units("T", theirs).map((u) => u.objectId) }, faceDownStandbyCount: 0, hiddenStandbyCount: 0 };
  return fieldMight(bf, Object.fromEntries(all.map((u) => [u.objectId, u])), "甲", "乙");
};
const totals = (...x) => { const m = might(...x); return m && [m.me, m.opp]; };
const attacks = (effectivePower, more) => ({ effectivePower, isAttacking: true, ...more });
const defends = (effectivePower, more) => ({ effectivePower, isDefending: true, ...more });
/** Asked while the catalog is still on its way. */
const early = { own: totals([attacks(6, { cardNo: "加里奥" })], [defends(4)]), counted: totals([attacks(6, { cardNo: "加里奥", combatDamage: 0 })], [defends(4, { combatDamage: 4 })]) };
module.loadCards();
while (!module.catalogReady()) await new Promise((r) => setTimeout(r, 5));

test("the totals add up what each side deals", () => {
  assert.deepEqual(totals([{ effectivePower: 3 }, { effectivePower: 2 }], [{ effectivePower: 4 }]), [5, 4]);
  assert.equal(might([{ effectivePower: 3 }], []), null);
});

test("a stunned unit adds nothing, for players and for watchers", () => {
  assert.deepEqual(totals([{ effectivePower: 3, untilEndOfTurnEffects: ["STUNNED"] }, { effectivePower: 2 }], [{ effectivePower: 4, tags: ["眩晕"] }]), [2, 0]);
});

test("no totals where only the server knows what a unit deals, until it says so", () => {
  for (const cardNo of ["加里奥", "卑鄙之喉"]) {
    assert.equal(might([attacks(6, { cardNo })], [defends(4)]), null);
    assert.deepEqual(totals([attacks(6, { cardNo, combatDamage: 0 })], [defends(4, { combatDamage: 4 })]), [0, 4]);
    // Out of a battle the server sends none.
    assert.equal(might([{ effectivePower: 6, cardNo, combatDamage: null }], [{ effectivePower: 4 }]), null);
  }
  assert.deepEqual(totals([{ effectivePower: 3, cardNo: "组合拳手" }], [{ effectivePower: 4 }]), [3, 4]);
});

test("no totals without the cards' texts either, unless the server counted", () => {
  assert.deepEqual(early, { own: null, counted: [0, 4] });
  assert.equal(might([{ effectivePower: 3 }], [{ effectivePower: 4, cardNo: "资料里没有的牌" }]), null);
});

test("a side is wiped out by the damage dealt to it, not by the might it faces", () => {
  const { forecast } = might([attacks(5), attacks(1, { tags: ["眩晕"] })], [defends(5), defends(1)]);
  assert.deepEqual(forecast.wiped, { me: true, opp: false });
  assert.equal(forecast.holder, "opp");
});

test("what the server says a unit deals goes before its might", () => {
  const { me, opp, forecast } = might([attacks(5, { combatDamage: 0 })], [defends(2, { combatDamage: 2 })]);
  assert.deepEqual([me, opp, forecast.wiped], [0, 2, { me: false, opp: false }]);
});

test("what a unit is spared, or takes twice, counts in what kills it", () => {
  const NEXT = "PREVENT_NEXT_DAMAGE_THIS_TURN";
  const TWICE = "DAMAGE_RECEIVED_DOUBLED_THIS_TURN";
  const spared = (points, tick = 1) => `DAMAGE_PREVENTION_THIS_TURN:${tick}:0:0:${points}`;
  /** Whether a side hit by so much damage is wiped out; null where the page does not say. */
  const falls = (damage, ...units) => {
    const { forecast } = might([attacks(99, { combatDamage: damage })], units.map(([power, ...untilEndOfTurnEffects]) => defends(power, { untilEndOfTurnEffects })));
    if (forecast) assert.equal(forecast.holder, forecast.wiped.opp ? "me" : "opp");
    return forecast && forecast.wiped.opp;
  };
  assert.equal(falls(4, [3]), true);
  // 反击风暴: none of the next damage, however many times over.
  assert.equal(falls(4, [3, NEXT]), false);
  assert.equal(falls(40, [3, NEXT, `${NEXT}:2`, `${NEXT}:3`]), false);
  // 忍法！气合盾: so many points of it, those of several added up.
  assert.deepEqual([falls(9, [3, spared(7)]), falls(10, [3, spared(7)])], [false, true]);
  assert.deepEqual([falls(11, [3, spared(7), spared(2, 5)]), falls(12, [3, spared(7), spared(2, 5)])], [false, true]);
  // 莲花陷阱: half is enough, the odd point rounded up, once for each.
  assert.deepEqual([falls(2, [5, TWICE]), falls(3, [5, TWICE])], [false, true]);
  assert.deepEqual([falls(1, [5, TWICE, `${TWICE}:2`]), falls(2, [5, TWICE, `${TWICE}:2`])], [false, true]);
  // Each unit by its own.
  assert.deepEqual([falls(4, [5, TWICE], [2]), falls(5, [5, TWICE], [2])], [false, true]);

  // Points spared and damage doubled: its controller settles which goes first, so there is nothing to say yet.
  assert.equal(falls(9, [3, spared(7), TWICE]), null);
  // With all of it warded off, whichever goes first leaves the unit alive. So does another unit that takes none.
  assert.equal(falls(9, [3, NEXT, spared(7), TWICE]), false);
  assert.equal(falls(9, [3, spared(7), TWICE], [3, NEXT]), false);
});

test("a unit without might still needs one point", () => {
  const { forecast } = might([attacks(3)], [defends(3), defends(0)]);
  assert.equal(forecast.wiped.opp, false);
});
