// Run from clients/web with node --test scripts/railTitle.test.mjs. Vite resolves the app's TypeScript imports.
// What a card choice is called and what its box says: the server calls it 选择卡牌 whatever is on offer. Read off the rail's own elements, as its box needs a page.
import { strict as assert } from "node:assert";
import { test } from "node:test";
import { createElement } from "react";
import { renderToStaticMarkup } from "react-dom/server";
import { runnerImport } from "vite";

const deaf = { addEventListener() {}, removeEventListener() {} };
Object.assign(globalThis, deaf, {
  window: globalThis,
  document: { ...deaf, querySelector: () => null, documentElement: { dataset: {} } },
  location: new URL("http://127.0.0.1/"),
  matchMedia: () => ({ ...deaf, matches: false }),
});
const { Rail } = (await runnerImport("./src/ui/Rail.tsx", { configFile: false })).module;

/** The title at the top of the rail and that of its box, and the sentence below that. The reason comes with the cards on offer. */
const titles = (choiceWindow, message, reason) => {
  const cand = { action: "CHOOSE_CARDS", enabled: true, metadata: { choiceWindow, reason } };
  const player = { zones: {}, objects: {}, runePool: {} };
  const props = {
    state: { handle: "甲", roomId: "RB-1" },
    snapshot: { turnNumber: 3, activePlayerId: "甲", players: { 甲: player, 乙: player }, timing: {}, stack: [] },
    prompt: { promptId: "1", actionable: true, view: { type: "CARD_CHOICE", title: "选择卡牌", message }, candidates: [cand] },
    objects: {},
    cardChoice: { cand, picked: [] },
  };
  let rail;
  renderToStaticMarkup(createElement(() => ((rail = Rail(props)), null)));
  const parts = [];
  const walk = (x) => (Array.isArray(x) ? x.forEach(walk) : x?.props && (parts.push(x), walk(x.props.children)));
  walk(rail);
  const box = parts.find((x) => x.type.name === "DecisionBox").props;
  return [parts.find((x) => x.props.className === "rail__title").props.children, box.title, box.message];
};

test("asked which duel or battle comes first, the rail and its box say it is a battlefield, and what for only once", () => {
  for (const words of ["选择先在哪一处战场开始法术对决", "选择先在哪一处战场开始战斗"]) assert.deepEqual(titles("BATTLEFIELD_COMBAT_ORDER", words, words), ["选择战场", "选择战场", undefined]);
});

test("the rail calls every other choice what its box does", () => {
  assert.deepEqual(titles("INSIGHT", "请选择要处理的卡牌"), ["洞察", "洞察", undefined]);
  assert.deepEqual(titles("EFFECT_PLAY", "请选择要处理的卡牌"), ["选择卡牌", "选择卡牌", undefined]);
  const discard = "请选择 1 张手牌弃置，随后抽 1 张牌。";
  assert.deepEqual(titles("HAND", discard, "HAND_DISCARD"), ["选择卡牌", "选择卡牌", discard], "said nowhere else");
});
