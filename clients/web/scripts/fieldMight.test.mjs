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
const both = { name: "both", resolveId: (id) => (id === "virtual:both" ? id : null), load: (id) => (id === "virtual:both" ? 'export { damagePoolAt, fieldMight } from "/src/game/fieldMight.ts"; export { catalogReady, loadCards } from "/src/game/cards.ts";' : null) };
const { module } = await runnerImport("virtual:both", { configFile: false, plugins: [both] });
const { damagePoolAt, fieldMight } = module;
const might = (mine, theirs, pool) => {
  const units = (side, list) => list.map((u, i) => ({ objectId: `${side}${i}`, cardNo: "士兵", ...u }));
  const all = [...units("M", mine), ...units("T", theirs)];
  const bf = { battlefieldObjectId: "B", unitsBySide: { 甲: units("M", mine).map((u) => u.objectId), 乙: units("T", theirs).map((u) => u.objectId) }, faceDownStandbyCount: 0, hiddenStandbyCount: 0 };
  return fieldMight(bf, Object.fromEntries(all.map((u) => [u.objectId, u])), "甲", "乙", false, pool);
};
const totals = (...x) => { const m = might(...x); return m && [m.me, m.opp]; };
const attacks = (effectivePower, more) => ({ effectivePower, isAttacking: true, ...more });
const defends = (effectivePower, more) => ({ effectivePower, isDefending: true, ...more });
/** Asked while the catalog is still on its way. */
const early = { own: totals([attacks(6, { cardNo: "加里奥" })], [defends(4)]), counted: totals([attacks(6, { cardNo: "加里奥" })], [defends(4)], { M0: 0, T0: 4 }) };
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
    assert.deepEqual(totals([attacks(6, { cardNo })], [defends(4)], { M0: 0, T0: 4 }), [0, 4]);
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

test("the server's count is taken only at the battlefield whose damage is being assigned", () => {
  const at = (battle) => damagePoolAt({ timing: { battle } }, "B");
  const damagePool = { M0: 3 };
  assert.equal(at({ battlefieldObjectId: "B", damageAssignment: { isPending: true, damagePool } }), damagePool);
  assert.equal(at({ battlefieldObjectId: "C", damageAssignment: { isPending: true, damagePool } }), undefined);
  assert.equal(at({ battlefieldObjectId: "B", damageAssignment: { isPending: false, damagePool } }), undefined);
  assert.equal(at(undefined), undefined);
});
