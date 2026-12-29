// Run from clients/web with node --test scripts/powerTable.test.mjs.
// The deck builder's table of power: what its rows say of the cards behind them, drawn to text.
import { strict as assert } from "node:assert";
import { readFileSync } from "node:fs";
import { createRequire } from "node:module";
import { test } from "node:test";
import { runnerImport } from "vite";

const store = { getItem: () => null, setItem() {}, removeItem() {} };
Object.assign(globalThis, { window: globalThis, addEventListener() {}, removeEventListener() {}, document: { addEventListener() {}, documentElement: { dataset: {}, style: { setProperty() {} } }, querySelector: () => null }, localStorage: store, sessionStorage: store, location: new URL("http://127.0.0.1/") });
const costs = JSON.parse(readFileSync(new URL("./rune-costs.json", import.meta.url), "utf8")).cards;
const card = (no, name, colors, effect, more) => [no, { name, colors, category: "单位", effect, runeCosts: costs[no], ...more }];
const CARDS = Object.fromEntries([
  card("OGN·044/298", "小小守护者", ["green"], "你可以选择支付{{绿色}}，作为打出我的额外费用。\n当你打出我时，如果你支付了该额外费用，则抽一张牌。"),
  card("UNL-024/219", "雷恩加尔", ["red"], "{{急速}}（你可以选择额外支付{{1}}和{{红色}}，让我以活跃状态进场。）", { powerCost: 1 }),
  card("UNL-024a/219", "雷恩加尔", ["red"], "{{急速}}", { powerCost: 1 }),
  card("UNL-028a/219", "派克", ["red"], "{{待命}}\n{{游走}}", { sub: "码头屠夫" }),
  card("UNL-145/219", "派克", ["purple"], "{{待命}}\n{{后排}}（我在战斗中最后承担伤害。）", { sub: "深渊再临" }),
  card("UNL-145a/219", "派克", ["purple"], "{{待命}}", { sub: "深渊再临" }),
  card("UNL-182/219", "完美谢幕", ["purple"], "{{回响}} — 支付{{1}}/支付{{A}}/支付{{1}}和{{A}}"),
]);
globalThis.fetch = async () => Response.json(CARDS);
// Drawing to text asks each shared value for its state on a server; the page's have only the one.
const require = createRequire(import.meta.url);
const React = require("react");
const { useSyncExternalStore } = React;
React.useSyncExternalStore = (subscribe, get) => useSyncExternalStore(subscribe, get, get);
const { renderToStaticMarkup } = require("react-dom/server");
const both = {
  name: "both",
  resolveId: (id) => (id === "virtual:both" ? "\0both" : null),
  load: (id) => (id === "\0both" ? 'export { cardInfo, loadCards } from "/src/game/cards.ts"; export { PowerTable } from "/src/ui/PowerTable.tsx";' : null),
};
const { cardInfo, loadCards, PowerTable } = (await runnerImport("virtual:both", { configFile: false, plugins: [both] })).module;
loadCards();
while (!cardInfo("OGN·044/298")) await new Promise((go) => setTimeout(go));

/** The rows behind each color: what they say, and what they say when pointed at. */
const rows = (...mainDeck) => {
  const html = renderToStaticMarkup(React.createElement(PowerTable, { deck: { legendCardNo: "", mainDeck, runeDeck: [], battlefields: [] }, onPeek() {} }));
  return [...html.matchAll(/<li class="db__power-row"(?: title="([^"]*)")?>(.*?)<\/li>/gs)].map(([, title, row]) => [row.replace(/<\/?span[^>]*>/g, "|").replace(/\|+/g, "|"), title ?? null]);
};

test("a cost in a card's text shows that text as it reads now, errata included", () => {
  assert.deepEqual(rows("OGN·044/298"), [["|小小守护者| · 额外费用|1|", "你可以选择支付绿色，作为打出我的额外费用。\n当你打出我时，如果你支付了该额外费用，则抽一张牌。"]]);
});

test("printings of one card are one row, two costs of the same kind on one card are two", () => {
  assert.deepEqual(rows("UNL-024/219", "UNL-024a/219").map(([row, title]) => [row, Boolean(title)]), [["|雷恩加尔| ×2|1|", false], ["|雷恩加尔| ×2| · 急速|1|", true]]);
  assert.deepEqual(rows("UNL-182/219", "UNL-182/219").map(([row]) => row), ["|完美谢幕| ×2| · 回响|1|", "|完美谢幕| ×2| · 回响|1|"]);
});

test("two cards of one name are two rows, told apart by the subtitle", () => {
  const standby = rows("UNL-028a/219", "UNL-145/219", "UNL-145a/219").filter(([row]) => row.includes("待命"));
  assert.deepEqual(standby.map(([row]) => row), ["|派克| ×2| · 待命|1|", "|派克| · 待命|1|"]);
  assert.notEqual(standby[0][1], standby[1][1]);
});
