// Run from clients/web with node --test scripts/triggerCost.test.mjs. Vite resolves the app's TypeScript imports.
// What the payment box of a trigger says is paid when more than mana and power is, or nothing at all.
import { strict as assert } from "node:assert";
import { test } from "node:test";
import { createElement } from "react";
import { renderToStaticMarkup } from "react-dom/server";
import { runnerImport } from "vite";

globalThis.fetch = async () =>
  Response.json({
    "VEN·145": { name: "沙漠死神", category: "传奇", colors: [], effect: "当你打出一个法力费用不低于{{7}}的单位、装备或主动技能时，你可以选择让我变为休眠状态，以此让最多两枚符文变为活跃状态。" },
    "SFD·144/221": { name: "灵魂之轮", category: "装备", colors: [], effect: "当你将一名友方单位选为目标时，你可以选择支付{{1}}并让此牌变为休眠状态，以此抽一张牌。" },
    "SFD·195/221": { name: "刀锋舞者", category: "传奇", colors: [], effect: "当你将一名友方单位选为目标时，你可以选择让我变为休眠状态并支付{{A}}，以此让该单位变为活跃状态。\n当你征服一处战场时，你可以选择支付{{1}}，以此让我变为活跃状态。" },
    "RAD·057/167": { name: "皮城向导机器人", category: "单位", colors: [], effect: "当你打出一张卡牌时，你可以选择让我的基础战力在本回合内变为等同于该卡牌的法力费用。" },
  });
Object.assign(globalThis, { document: { documentElement: { dataset: {} }, querySelector: () => null, addEventListener() {} }, location: new URL("http://127.0.0.1/") });
const all = { name: "all", resolveId: (id) => (id === "virtual:all" ? id : null), load: (id) => (id === "virtual:all" ? 'export { triggerCostTitle } from "/src/game/ruleChoice.ts"; export { PayPanel } from "/src/ui/table/PayPanel.tsx"; export { catalogReady, loadCards } from "/src/game/cards.ts";' : null) };
const { module: page } = await runnerImport("virtual:all", { configFile: false, plugins: [all] });
const { PayPanel, triggerCostTitle } = page;
page.loadCards();
while (!page.catalogReady()) await new Promise((r) => setTimeout(r, 5));

test("a trigger that has its own card exhausted says so on the button, one that takes nothing says no price", () => {
  const asked = (cardNo, window, cost, label = "支付 0 符能") => {
    const paymentId = `${window === "TRIGGER_TARGET_COST" ? "TRIGGER-WARD" : "TRIGGER-COST"}:T-1`;
    const [stack, choices] = [[{ stackItemId: "T-1", sourceObjectId: "SOURCE", cardNo }], [{ id: "PAY", label }, { id: "DECLINE", label: "放弃此效果" }]];
    const metadata = { paymentId, paymentWindow: window, cost, usablePool: { mana: 9, power: 9, powerByTrait: {} }, serverPaymentState: "PENDING" };
    const pay = { action: "PAY_COST", enabled: true, metadata, selectionSteps: [{ role: "target", required: true, choices }] };
    const html = renderToStaticMarkup(createElement(PayPanel, { prompt: { promptId: "1", candidates: [pay] }, objects: {}, stack, onHover() {} }));
    return [triggerCostTitle(metadata, stack).title, /<button[^>]*>([^<]*)</.exec(html)[1]];
  };
  const [TARGETS, COST] = ["TRIGGER_TARGET_COST", "TRIGGER_COST_CONFIRMATION"];
  assert.deepEqual(asked("VEN·145", TARGETS, { mana: 0, power: 0 }), ["支付费用", "横置「沙漠死神」"]);
  // With a 法盾 on a target to pay for as well.
  assert.deepEqual(asked("VEN·145", TARGETS, { mana: 0, power: 1 }, "支付 1 符能"), ["支付费用", "支付 1 符能，横置「沙漠死神」"]);
  assert.equal(asked("SFD·144/221", COST, { mana: 1, power: 0 }, "支付 1 法力")[1], "支付 1 法力，横置「灵魂之轮」");
  // 刀锋舞者 is exhausted for the one trigger, and readied by the other.
  assert.equal(asked("SFD·195/221", COST, { mana: 0, power: 1 }, "支付 1 符能")[1], "支付 1 符能，横置「刀锋舞者」");
  assert.equal(asked("SFD·195/221", COST, { mana: 1, power: 0 }, "支付 1 法力")[1], "支付 1 法力");
  // 皮城向导机器人 only changes its might.
  assert.deepEqual(asked("RAD·057/167", TARGETS, { mana: 0, power: 0 }), ["是否发动", "发动"]);
});
