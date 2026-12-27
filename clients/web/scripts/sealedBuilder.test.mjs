// Run from clients/web with node --test scripts/sealedBuilder.test.mjs.
// Taking a whole trait, or everything, out of the deck being built from a sealed or drafted pool: the builder itself,
// drawn to text, with the clicks made between its draws.
import { strict as assert } from "node:assert";
import { createRequire } from "node:module";
import { test } from "node:test";
import { runnerImport } from "vite";

const store = () => {
  const items = new Map();
  return { getItem: (k) => items.get(k) ?? null, setItem: (k, v) => void items.set(k, String(v)), removeItem: (k) => void items.delete(k) };
};
Object.assign(globalThis, {
  window: globalThis,
  document: { querySelector: () => null, documentElement: { dataset: {} }, addEventListener() {}, removeEventListener() {} },
  location: new URL("http://127.0.0.1/"),
  localStorage: store(),
  sessionStorage: store(),
  addEventListener() {},
  removeEventListener() {},
});
// Drawing to text asks each shared value for its state on a server; the page's have only the one.
const require = createRequire(import.meta.url);
const React = require("react");
const { useSyncExternalStore, useEffect, useRef } = React;
React.useSyncExternalStore = (subscribe, get) => useSyncExternalStore(subscribe, get, get);
// Drawing to text runs no effects either; while this is on they run as the page is drawn, once for each change of
// what they depend on.
let effects = false;
React.useEffect = (run, deps) => {
  const last = useRef(null);
  if (!effects) return useEffect(run, deps);
  if (last.current && deps?.every((d, i) => Object.is(d, last.current[i]))) return;
  last.current = deps;
  run();
};
const { renderToStaticMarkup } = require("react-dom/server");

const both = {
  name: "both",
  resolveId: (id) => (id === "virtual:both" ? "\0both" : null),
  load: (id) =>
    id === "\0both"
      ? 'export { SealedBuilder } from "/src/ui/sealed/SealedBuilder.tsx"; export { SealedScreen } from "/src/ui/Sealed.tsx"; export { deckTraits, emptySealedDeck, fitExtraLegends, readDraft, sealedProblems, withoutTrait } from "/src/game/sealed.ts"; export { BLANK_BATTLEFIELD, catalogReady, loadCards } from "/src/game/cards.ts"; export { client } from "/src/net/client.ts";'
      : null,
};
const { client, SealedBuilder, SealedScreen, deckTraits, emptySealedDeck, fitExtraLegends, readDraft, sealedProblems, withoutTrait, BLANK_BATTLEFIELD, catalogReady, loadCards } = (await runnerImport("virtual:both", { configFile: false, plugins: [both] })).module;

const card = (category, ...colors) => ({ category, colors });
const CARDS = {
  红蓝传奇: card("传奇", "red", "blue"),
  红英雄: card("英雄单位", "red"),
  蓝英雄: card("英雄单位", "blue"),
  红单位: card("单位", "red"),
  蓝单位: card("单位", "blue"),
  绿单位: card("单位", "green"),
  红蓝法术: card("专属法术", "red", "blue"),
  无色装备: card("装备", "colorless"),
  妮蔻: { ...card("英雄单位", "colorless"), effect: "如果你的卡组中包含妮蔻，则在起始传奇之外，选择最多三名不同的传奇。" },
  ...Object.fromEntries(["绿传奇", "黄传奇", "紫传奇", "橙传奇"].map((name, i) => [name, card("传奇", ["green", "yellow", "purple", "orange"][i])])),
  战场甲: card("战场", "colorless"),
  战场乙: card("战场", "colorless"),
  // Another printing of it.
  战场乙异画: { ...card("战场", "colorless"), name: "战场乙" },
  炽烈符文: card("符文", "red"),
  灵光符文: card("符文", "blue"),
  翠意符文: card("符文", "green"),
};
globalThis.fetch = async () => Response.json(Object.fromEntries(Object.entries(CARDS).map(([name, c]) => [name, { name, ...c }])));
// While the cards are still being read nothing is known of 妮蔻.
const early = fitExtraLegends({ ...emptySealedDeck(), mainDeck: ["妮蔻", "红单位"], additionalLegendCardNos: ["绿传奇", "黄传奇"] });
loadCards();
while (!catalogReady()) await new Promise((r) => setTimeout(r, 5));

const DECK = {
  legendCardNo: "红蓝传奇",
  championCardNo: "红英雄",
  mainDeck: ["红英雄", "红单位", "蓝单位", "红蓝法术", "蓝单位", "绿单位", "无色装备"],
  runeDeck: ["炽烈符文", "灵光符文", "翠意符文", "炽烈符文"],
  battlefields: ["战场甲", BLANK_BATTLEFIELD],
};
const POOL = { setCode: null, packs: [], pool: Object.keys(CARDS).map((cardNo) => ({ cardNo, count: 3 })) };
const props = (more) => ({ pool: POOL, bestOf: 1, deck: DECK, lock: "none", onChange() {}, prompt: null, pending: false, submitted: false, gameNumber: 1, ...more });

test("a trait goes from every part of the deck, with each card that also has another one", () => {
  assert.deepEqual(withoutTrait(DECK, "red"), {
    legendCardNo: "",
    championCardNo: "",
    mainDeck: ["蓝单位", "蓝单位", "绿单位", "无色装备"],
    runeDeck: ["灵光符文", "翠意符文"],
    battlefields: ["战场甲", BLANK_BATTLEFIELD],
  });
  // The traits left are the ones there were, less the one taken out.
  assert.deepEqual(deckTraits(DECK).sort(), ["blue", "green", "red"]);
  assert.deepEqual(deckTraits(withoutTrait(DECK, "red")).sort(), ["blue", "green"]);
});

test("a legend and a champion without the trait stay chosen", () => {
  const next = withoutTrait(DECK, "green");
  assert.deepEqual([next.legendCardNo, next.championCardNo], ["红蓝传奇", "红英雄"]);
  assert.deepEqual(next.mainDeck, ["红英雄", "红单位", "蓝单位", "红蓝法术", "蓝单位", "无色装备"]);
  assert.deepEqual(next.runeDeck, ["炽烈符文", "灵光符文", "炽烈符文"]);
});

/** The builder's deck after each of the steps, each taking the workspace's own controls as that draw hands them over. */
function play(steps, more = {}) {
  const decks = [];
  function Play() {
    const [deck, onChange] = React.useState(DECK);
    const [at, setAt] = React.useState(0);
    const panel = SealedBuilder(props({ ...more, deck, onChange })).props.children.find((x) => x?.props?.ops).props;
    if (decks.length === at) decks.push(deck);
    if (at < steps.length) {
      steps[at](panel);
      setAt(at + 1);
    }
    return null;
  }
  renderToStaticMarkup(React.createElement(Play));
  return decks;
}
/** A card of the pool as drawn, by the name it is read out under. */
function tile(props, label) {
  const all = (x) => (Array.isArray(x) ? x.flatMap(all) : x?.props ? [x, ...all(x.props.children)] : []);
  return all(SealedBuilder(props)).find((x) => x.type === "button" && String(x.props["aria-label"]).startsWith(label))?.props;
}

test("a battlefield used in an earlier game gives its other printing, which is the one that is left", () => {
  const pool = { ...POOL, pool: [...POOL.pool.filter((p) => !p.cardNo.startsWith("战场")), { cardNo: "战场乙", count: 1 }, { cardNo: "战场乙异画", count: 1 }] };
  /** What a click on the battlefield brings into an empty deck, or null where it cannot be clicked. */
  const click = (usedBefore, more) => {
    let next = null;
    let drawn;
    function Draw() {
      drawn = tile(props({ pool, bestOf: 3, gameNumber: 2, deck: emptySealedDeck(), usedBefore, onChange: (deck) => (next = deck.battlefields), ...more }), "战场乙");
      return null;
    }
    renderToStaticMarkup(React.createElement(Draw));
    drawn.onClick();
    return [drawn["aria-label"], drawn["aria-disabled"] ? null : next];
  };
  assert.deepEqual(click([]), ["战场乙 ×2", ["战场乙"]]);
  assert.deepEqual(click(["战场乙"]), ["战场乙 ×1", ["战场乙异画"]]);
  assert.deepEqual(click(["战场乙异画"]), ["战场乙 ×1", ["战场乙"]]);
  assert.deepEqual(click(["战场乙", "战场乙异画"]), ["战场乙 已用过", null]);
  // A single game takes three different ones, each off the pool it came from.
  assert.deepEqual(click(undefined, { bestOf: 1, gameNumber: 1, deck: { ...emptySealedDeck(), battlefields: ["战场乙"] } }), ["战场乙 已选 1 ×1", ["战场乙", "战场乙异画"]]);
});

const undo = ({ history }) => history.undo();
const redo = ({ history }) => history.redo();

test("taking a trait out is one step: undo brings all of it back, redo takes it out again", () => {
  const red = withoutTrait(DECK, "red");
  assert.deepEqual(play([({ ops }) => ops.removeTrait("red"), undo, redo]), [DECK, red, DECK, red]);
});

test("clearing leaves an empty deck, battlefields included, and is one step too", () => {
  assert.deepEqual(play([({ ops }) => ops.clear(), undo]), [DECK, emptySealedDeck(), DECK]);
});

const WITH_NEEKO = { ...DECK, mainDeck: [...DECK.mainDeck, "妮蔻"] };

/** The deck after a player's clicks, each named by the button's label: the pool's legend page is open. */
function choose(clicks, { deck: from = WITH_NEEKO, ...more } = {}) {
  let deck;
  let labels;
  const all = (x) => (Array.isArray(x) ? x.flatMap(all) : x?.props ? [x, ...all(x.props.children)] : []);
  const text = (x) => (Array.isArray(x) ? x.map(text).join("") : typeof x === "string" ? x : "");
  function Choose() {
    const [now, onChange] = React.useState(from);
    const [at, setAt] = React.useState(0);
    const tree = all(SealedBuilder(props({ ...more, deck: now, onChange })));
    const buttons = tree.filter((x) => x.type === "button");
    const extra = buttons.filter((x) => "aria-pressed" in x.props && x.props["aria-label"]);
    deck = now;
    labels = extra.map((x) => `${x.props["aria-label"]}${x.props["aria-pressed"] ? " 已选" : x.props["aria-disabled"] ? " 不可选" : ""}`);
    if (at <= clicks.length) {
      const step = clicks[at - 1];
      if (at === 0) buttons.find((x) => text(x.props.children) === "传奇")?.props.onClick();
      else if (typeof step === "function") step(tree.find((x) => x.props.ops).props);
      else (extra.find((x) => x.props["aria-label"] === step) ?? buttons.find((x) => text(x.props.children) === step)).props.onClick();
      setAt(at + 1);
    }
    return null;
  }
  renderToStaticMarkup(React.createElement(Choose));
  return { named: deck.additionalLegendCardNos ?? [], labels, deck };
}

test("with 妮蔻 in the deck, up to three legends of the pool can be named besides the one it starts with", () => {
  assert.deepEqual(choose([], { deck: DECK }).labels, []);
  assert.deepEqual(choose([]).labels.sort(), ["橙传奇", "紫传奇", "绿传奇", "黄传奇"]);
  const three = choose(["绿传奇", "黄传奇", "紫传奇"]);
  assert.deepEqual(three.named, ["绿传奇", "黄传奇", "紫传奇"]);
  assert.deepEqual(three.labels.sort(), ["橙传奇 不可选", "紫传奇 已选", "绿传奇 已选", "黄传奇 已选"]);
  assert.deepEqual(choose(["绿传奇", "黄传奇", "紫传奇", "橙传奇"]).named, ["绿传奇", "黄传奇", "紫传奇"]);
  assert.deepEqual(choose(["绿传奇", "黄传奇", "绿传奇"]).named, ["黄传奇"]);
  // A pool with fewer legends offers what it has, and nothing at all when its only one starts the deck.
  const pool = (...legends) => ({ ...POOL, pool: POOL.pool.filter((p) => CARDS[p.cardNo].category !== "传奇" || legends.includes(p.cardNo)) });
  let allowed;
  const read = ({ ops }) => (allowed = ops.extraAllowance);
  assert.deepEqual(choose(["绿传奇", read], { pool: pool("红蓝传奇", "绿传奇") }).labels, ["绿传奇 已选"]);
  assert.equal(allowed, 1);
  assert.deepEqual(choose([read], { pool: pool("红蓝传奇") }).labels, []);
  assert.equal(allowed, 0);
  // Nothing of it counts towards the deck's traits.
  assert.deepEqual(deckTraits(three.deck), deckTraits(WITH_NEEKO));
});

test("a legend named for 妮蔻 comes out of the pool, off the sideboard's number", () => {
  const pool = { ...POOL, pool: ["红英雄", "妮蔻", "绿传奇", "黄传奇", "红单位"].map((cardNo) => ({ cardNo, count: 1 })) };
  const deck = { ...emptySealedDeck(), championCardNo: "红英雄", mainDeck: ["红英雄", "妮蔻"] };
  const drawn = (additionalLegendCardNos) => renderToStaticMarkup(React.createElement(SealedBuilder, props({ pool, deck: { ...deck, additionalLegendCardNos } })));
  assert.match(drawn([]), /备牌 3 张/);
  assert.match(drawn(["绿传奇", "黄传奇"]), /备牌 1 张/);
  // The server counts each printing against the pool, a named legend's included, and so do the problems listed here.
  assert.doesNotMatch(sealedProblems({ ...deck, additionalLegendCardNos: ["绿传奇"] }, pool, 1).join(), /绿传奇/);
  assert.match(sealedProblems({ ...deck, additionalLegendCardNos: ["紫传奇"] }, pool, 1).join(), /《紫传奇》用了 1 张，卡池只有 0 张/);
});

test("the only copy of a legend named for 妮蔻 can still be the one the deck starts with", () => {
  const pool = { ...POOL, pool: POOL.pool.map((p) => ({ ...p, count: 1 })) };
  const deck = { ...WITH_NEEKO, additionalLegendCardNos: ["绿传奇", "黄传奇"] };
  let next;
  let drawn;
  function Draw() {
    drawn = tile(props({ pool, deck, onChange: (d) => (next = d) }), "绿传奇");
    return null;
  }
  renderToStaticMarkup(React.createElement(Draw));
  assert.deepEqual([drawn["aria-label"], drawn["aria-disabled"]], ["绿传奇 ×0", undefined]);
  drawn.onClick();
  assert.deepEqual([next.legendCardNo, next.additionalLegendCardNos], ["绿传奇", ["黄传奇"]]);
});

test("they go with the last 妮蔻, and one undo brings both back", () => {
  const out = ({ ops }) => ops.removeMain(["妮蔻"]);
  assert.deepEqual(choose(["绿传奇", out]).named, []);
  assert.deepEqual(choose(["绿传奇", out, ({ history }) => history.undo()]).named, ["绿传奇"]);
  const two = { ...WITH_NEEKO, mainDeck: [...WITH_NEEKO.mainDeck, "妮蔻"] };
  assert.deepEqual(choose(["绿传奇", out], { deck: two }).named, ["绿传奇"]);
});

test("a change made before the cards are read leaves them alone, and clearing still takes them out", () => {
  assert.deepEqual(early.additionalLegendCardNos, ["绿传奇", "黄传奇"]);
  assert.equal(fitExtraLegends(early), early);
  assert.deepEqual({ ...early, ...emptySealedDeck() }.additionalLegendCardNos, []);
});

test("the list shows them before the deck has a legend, a champion or a battlefield", (t) => {
  t.after(() => localStorage.removeItem("riftbound.web.sealed.view"));
  localStorage.setItem("riftbound.web.sealed.view", "list");
  const rows = (deck) => renderToStaticMarkup(React.createElement(SealedBuilder, props({ deck: { ...emptySealedDeck(), ...deck } }))).split('class="sb__list"')[1] ?? "";
  const list = rows({ mainDeck: ["妮蔻"], additionalLegendCardNos: ["绿传奇"] });
  assert.match(list, /绿传奇/);
  assert.match(list, /额外传奇/);
  assert.doesNotMatch(rows({ mainDeck: ["妮蔻"] }), /额外传奇/);
});

test("the legend a deck starts with is not named twice", () => {
  const started = fitExtraLegends({ ...WITH_NEEKO, legendCardNo: "绿传奇", additionalLegendCardNos: ["绿传奇", "黄传奇"] });
  assert.deepEqual(started.additionalLegendCardNos, ["黄传奇"]);
  assert.equal(fitExtraLegends(started), started);
});

test("the named legends go out with the deck, a deck locked after a skipped opening included", (t) => {
  const { submit } = client;
  t.after(() => (client.submit = submit));
  const sent = [];
  client.submit = (command) => sent.push(command);
  const ready = {
    ...WITH_NEEKO,
    mainDeck: [...Array(25).fill("无色装备"), "红英雄", "妮蔻"],
    runeDeck: Array(12).fill("炽烈符文"),
    battlefields: ["战场甲"],
  };
  const prompt = { actions: ["SUBMIT_DECK"], candidates: [{ action: "SUBMIT_DECK", enabled: true }] };
  choose(["绿传奇", "用这副牌打第 2 局"], { deck: ready, bestOf: 3, gameNumber: 2, prompt });
  choose(["用这副牌打第 2 局"], { deck: { ...ready, additionalLegendCardNos: ["黄传奇", "绿传奇"] }, bestOf: 3, gameNumber: 2, prompt, lock: "deck" });
  choose(["用这副牌打第 2 局"], { deck: ready, bestOf: 3, gameNumber: 2, prompt });
  assert.deepEqual(sent.map((c) => c.additionalLegendCardNos), [["绿传奇"], ["黄传奇", "绿传奇"], undefined]);
});

/** The trait buttons and 清空 as drawn: what each is called, and whether it can be used. */
function buttons(more) {
  const html = renderToStaticMarkup(React.createElement(SealedBuilder, props(more)));
  const drawn = (cls) => (html.match(new RegExp(`<button[^>]*class="${cls}"[^>]*>`, "g")) ?? []).map((tag) => `${tag.match(/aria-label="([^"]*)"/)[1]}${tag.includes(' disabled=""') ? " (off)" : ""}`);
  return [...drawn("sealed__trait"), ...drawn("sb__clear")];
}

test("both follow the rule for taking a card out, and an empty deck has nothing to clear", () => {
  const usable = ["移出所有含炽烈的牌", "移出所有含灵光的牌", "移出所有含翠意的牌", "清空卡组"];
  const frozen = ["炽烈 (off)", "灵光 (off)", "翠意 (off)", "清空卡组 (off)"];
  assert.deepEqual(buttons({}), usable);
  // Between the games of a best-of-three cards may be swapped, so they may be taken out.
  assert.deepEqual(buttons({ bestOf: 3, gameNumber: 2 }), usable);
  // A submitted deck, while the server still takes another one and once it does not.
  const prompt = { candidates: [{ action: "SUBMIT_DECK", enabled: true }] };
  assert.deepEqual(buttons({ submitted: true, prompt }), usable);
  assert.deepEqual(buttons({ submitted: true }), frozen);
  // After a skipped opening only the battlefield may change, after a draw nothing.
  for (const lock of ["deck", "all"]) {
    assert.deepEqual(buttons({ lock }), frozen);
    assert.deepEqual(play([({ ops }) => ops.removeTrait("red"), ({ ops }) => ops.clear()], { lock }), [DECK, DECK, DECK]);
  }
  assert.deepEqual(buttons({ deck: emptySealedDeck() }), ["清空卡组 (off)"]);
  // Battlefields alone are something to clear.
  assert.deepEqual(buttons({ deck: { ...emptySealedDeck(), battlefields: ["战场甲"] } }), ["清空卡组"]);
});

/** Opens a sealed room's page as a browser does, with whatever it kept, and makes the changes one after another. */
function visit(room, { submitted = null, game = 1 } = {}, ...changes) {
  const seat = { id: "ann", deckSubmitted: Boolean(submitted) };
  const snapshot = {
    format: "sealed",
    sealedPool: POOL,
    bestOf: 3,
    players: { ann: seat },
    timing: { roomStatus: "WAITING" },
    series: { bestOf: 3, gameNumber: game, phase: "submitting_decks", wins: {}, usedBattlefields: {} },
    openingSetup: { ownDeck: submitted },
  };
  function Visit() {
    const [at, setAt] = React.useState(0);
    const page = SealedScreen({ state: { roomId: room, handle: "ann", server: "", pending: false }, snapshot, prompt: null });
    const builder = page.props.children.find((x) => x?.type === SealedBuilder);
    // The first draw only settles what the draft starts from; a player's clicks come after it.
    if (at > 0 && at <= changes.length) builder.props.onChange(changes[at - 1](builder.props.deck));
    if (at <= changes.length) setAt(at + 1);
    return null;
  }
  effects = true;
  try {
    renderToStaticMarkup(React.createElement(Visit));
  } finally {
    effects = false;
  }
  return readDraft(room, "ann").deck;
}
const clear = () => emptySealedDeck();

test("a deck emptied after it was submitted stays empty when the page is opened again", () => {
  assert.deepEqual(visit("CLEARED", {}, () => DECK), DECK);
  assert.deepEqual(visit("CLEARED", { submitted: DECK }, clear), emptySealedDeck());
  assert.deepEqual(visit("CLEARED", { submitted: DECK }), emptySealedDeck());
  // The next game starts from the deck that was played, and may be emptied again.
  assert.deepEqual(visit("CLEARED", { submitted: DECK, game: 2 }), DECK);
  assert.deepEqual(visit("CLEARED", { submitted: DECK, game: 2 }, clear), emptySealedDeck());
  assert.deepEqual(visit("CLEARED", { submitted: DECK, game: 2 }), emptySealedDeck());
});

test("a trait that held the whole main deck leaves the rest of the deck as it is", () => {
  const red = { ...DECK, legendCardNo: "", championCardNo: "", mainDeck: ["红单位", "红英雄"] };
  const left = withoutTrait(red, "red");
  assert.deepEqual([left.mainDeck, left.runeDeck], [[], ["灵光符文", "翠意符文"]]);
  visit("TRAIT", {}, () => red);
  visit("TRAIT", { submitted: red }, () => left);
  assert.deepEqual(visit("TRAIT", { submitted: red }), left);
});

test("a deck submitted on another device still fills a page nothing was chosen on", () => {
  assert.deepEqual(visit("OTHER", {}), emptySealedDeck());
  assert.deepEqual(visit("OTHER", { submitted: DECK }), DECK);
  // And a browser that opens the room for the first time.
  assert.deepEqual(visit("FRESH", { submitted: DECK }), DECK);
});
