// Run from clients/web with node --test scripts/railTitle.test.mjs. Vite resolves the app's TypeScript imports.
// What a card choice is called and what its box says: the server calls it 选择卡牌 whatever is on offer. And what the damage
// box says of a unit. Read off the rail's own elements, as its boxes need a page.
import { strict as assert } from "node:assert";
import { test } from "node:test";
import { createElement } from "react";
import { createRoot } from "react-dom/client";
import { renderToStaticMarkup } from "react-dom/server";
import { runnerImport } from "vite";

const deaf = { addEventListener() {}, removeEventListener() {} };
/** The units with a card on the table, where the damage box puts its marks. */
const onTable = new Set();
const slot = { getBoundingClientRect: () => ({ left: 0, top: 0, right: 90, width: 90, height: 126 }), parentElement: {} };
Object.assign(globalThis, deaf, {
  window: globalThis,
  document: { ...deaf, querySelector: (find) => ([...onTable].some((id) => find.includes(`"${id}"`)) ? slot : null), documentElement: { dataset: {} }, body: { nodeType: 1 } },
  location: new URL("http://127.0.0.1/"),
  matchMedia: () => ({ ...deaf, matches: false }),
  HTMLIFrameElement: class {},
  CSS: { escape: (x) => x },
  requestAnimationFrame: () => 0,
  cancelAnimationFrame() {},
});
const { Rail } = (await runnerImport("./src/ui/Rail.tsx", { configFile: false })).module;

/** Every element in what was drawn, in the boxes laid over the page as well. */
const within = (x) => (Array.isArray(x) ? x.flatMap(within) : x?.props ? [x, ...within(x.props.children)] : x?.children ? within(x.children) : []);
const player = { zones: {}, objects: {}, runePool: {} };
const table = { snapshot: { turnNumber: 3, activePlayerId: "甲", players: { 甲: player, 乙: player }, timing: {}, stack: [] }, state: { handle: "甲", roomId: "RB-1" }, objects: {} };

/** The rail as drawn with these. */
const drawnRail = (props) => {
  let rail;
  renderToStaticMarkup(createElement(() => ((rail = Rail(props)), null)));
  return within(rail);
};
const heading = (parts) => parts.find((x) => x.props.className === "rail__title").props.children;

/** The title at the top of the rail and that of its box, and the sentence below that. The reason comes with the cards on offer. */
const titles = (choiceWindow, message, reason) => {
  const cand = { action: "CHOOSE_CARDS", enabled: true, metadata: { choiceWindow, reason } };
  const props = {
    ...table,
    prompt: { promptId: "1", actionable: true, view: { type: "CARD_CHOICE", title: "选择卡牌", message }, candidates: [cand] },
    cardChoice: { cand, picked: [] },
  };
  const parts = drawnRail(props);
  const box = parts.find((x) => x.type.name === "DecisionBox").props;
  return [heading(parts), box.title, box.message];
};

test("the match over while a card was being chosen, the rail tells the result", () => {
  const prompt = { promptId: "1", actionable: false, view: { type: "MATCH_RESULT", title: "对局结束" }, candidates: [] };
  const source = { objectId: "S", cardNo: "OGN·001/298" };
  for (const asked of [{ effectPlay: { source, note: "" } }, { remake: { title: "重选目标", source, panel: null } }]) {
    assert.equal(heading(drawnRail({ ...table, prompt, ...asked })), "对局结束");
    const going = { ...prompt, actionable: true, view: { type: "CARD_CHOICE", title: "选择卡牌" } };
    assert.notEqual(heading(drawnRail({ ...table, prompt: going, ...asked })), "选择卡牌", "asked, it names what asks");
  }
});

test("asked which duel or battle comes first, the rail and its box say it is a battlefield, and what for only once", () => {
  for (const words of ["选择先在哪一处战场开始法术对决", "选择先在哪一处战场开始战斗"]) assert.deepEqual(titles("BATTLEFIELD_COMBAT_ORDER", words, words), ["选择战场", "选择战场", undefined]);
});

test("the rail calls every other choice what its box does", () => {
  assert.deepEqual(titles("INSIGHT", "请选择要处理的卡牌"), ["洞察", "洞察", undefined]);
  assert.deepEqual(titles("EFFECT_PLAY", "请选择要处理的卡牌"), ["选择卡牌", "选择卡牌", undefined]);
  const discard = "请选择 1 张手牌弃置，随后抽 1 张牌。";
  assert.deepEqual(titles("HAND", discard, "HAND_DISCARD"), ["选择卡牌", "选择卡牌", discard], "said nowhere else");
});

/** What the damage box says of each unit, on its card or in a row of its own, and its warning, once it has taken up the suggested split. */
const damage = async (lethalDamageThreshold, suggestedDamageByTarget, ...cards) => {
  onTable.clear();
  for (const id of cards) onTable.add(id);
  const total = Object.values(suggestedDamageByTarget).reduce((n, x) => n + x, 0);
  const requiredAssignments = [{ sourceObjectId: "攻", damage: total, legalTargetObjectIds: Object.keys(lethalDamageThreshold) }];
  const cand = { action: "ASSIGN_COMBAT_DAMAGE", enabled: true, metadata: { lethalDamageThreshold, suggestedDamageByTarget, requiredAssignments } };
  const prompt = { promptId: "1", actionable: true, view: { type: "ASSIGN_COMBAT_DAMAGE", title: "分配战斗伤害" }, candidates: [cand] };
  let panel, drawn;
  renderToStaticMarkup(createElement(() => ((panel = within(Rail({ ...table, prompt })).find((x) => x.type.name === "DamagePanel")), null)));
  const root = createRoot({ nodeType: 1, tagName: "DIV", ownerDocument: deaf, ...deaf });
  root.render(createElement(() => ((drawn = panel.type(panel.props)), null)));
  await new Promise((done) => setTimeout(done, 20));
  root.unmount();
  const parts = within(drawn);
  const text = (x) => (Array.isArray(x) ? x.map(text).join("") : x?.props ? (x.props.id ?? text(x.props.children)) : x || x === 0 ? `${x}` : "");
  const said = (className) => parts.filter((x) => x.props.className === className).map((x) => text(x.props.children).replace(/[−+]/g, ""));
  return { cards: said("dmgmark__ctl"), rows: said("dmg__row"), warning: said("small warn")[0] };
};

test("a unit that takes none of the damage is said to ward it off, not given the server's largest number", async () => {
  const lethal = { 甲兵: 2, 乙兵: 2147483647 };
  assert.deepEqual(await damage(lethal, { 甲兵: 2, 乙兵: 3 }, "甲兵", "乙兵"), { cards: ["2/2", "3抵挡"], rows: [], warning: undefined });
  assert.deepEqual(await damage(lethal, { 甲兵: 2, 乙兵: 3 }), { cards: [], rows: ["甲兵（致命 2）2", "乙兵（本次伤害会被抵挡）3"], warning: undefined });
  assert.equal((await damage(lethal, { 甲兵: 5 })).warning, "其余的伤害都要分给 乙兵，它会抵挡这次伤害");
  assert.equal((await damage({ 甲兵: 2, 乙兵: 3 }, { 甲兵: 5 })).warning, "先把 乙兵 分到致命，再分给下一个");
});
