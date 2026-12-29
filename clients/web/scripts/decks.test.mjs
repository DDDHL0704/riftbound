// Run from clients/web with node --test scripts/decks.test.mjs. Vite resolves the app's TypeScript imports.
import { strict as assert } from "node:assert";
import { test } from "node:test";
import { runnerImport } from "vite";

const { module: rules } = await runnerImport("./src/game/decks.ts", { configFile: false });
const cards = {
  L: { name: "传奇甲", category: "传奇" },
  A: { name: "英雄甲", category: "英雄单位", sub: "一" },
  Aa: { name: "英雄甲", category: "英雄单位", sub: "一" },
  B: { name: "英雄甲", category: "英雄单位", sub: "二" },
  R: { name: "符文甲", category: "符文" },
  F: { name: "战场甲", category: "战场" },
  X: { name: "专属甲", category: "专属法术" },
  Y: { name: "专属乙", category: "专属装备" },
  Z: { name: "唯一甲", category: "法术", limit: 1 },
  N: { name: "妮蔻", category: "英雄单位", effect: "如果你的卡组中包含妮蔻，则在起始传奇之外，选择最多三名不同的传奇。" },
  U: { name: "单位甲", category: "单位" },
  S: { name: "小蜘蛛", category: "单位", limit: 49, effect: "你的卡组中可以包含任意数量名为“小蜘蛛”的卡牌。" },
  "VEN·T02": { name: "金币", category: "装备" },
};
const lookup = (id) => cards[id];
const parse = (text) => rules.parseDeck(text, lookup);

test("reselecting either printing keeps all 40 cards and does not trigger a save", () => {
  const deck = { championCardNo: "A", mainDeck: ["A", "A", "A", ...Array(37).fill("U")] };
  for (const no of ["A", "Aa"]) assert.equal(rules.withChampion(deck, no, lookup), deck);
  assert.equal(deck.mainDeck.length, 40);
});

test("replace just the designated copy, or designate an existing printing in place", () => {
  const deck = { championCardNo: "A", mainDeck: ["U", "A", "Aa", "A"] };
  const changed = rules.withChampion(deck, "B", lookup);
  assert.deepEqual(changed.mainDeck, ["U", "B", "Aa", "A"]);
  const back = rules.withChampion(changed, "A", lookup);
  assert.equal(back.championCardNo, "Aa");
  assert.equal(back.mainDeck, changed.mainDeck);
  assert.deepEqual(deck.mainDeck, ["U", "A", "Aa", "A"]);
});

test("every misplaced entry is reported on its original line, including ordinary-looking tokens", () => {
  const { errors } = parse("# 名称\n\n传奇 A\n英雄 L\n额外传奇 R\n战场 U\n符文 12 A\n主牌 F\n备牌 R\n主牌 VEN·T02");
  assert.deepEqual(errors.map((s) => Number(s.match(/第 (\d+) 行/)[1])), [3, 4, 5, 6, 7, 8, 9, 10]);
});

test("validate counts before expanding lines, also across printings and sideboard", () => {
  for (const input of [
    "传奇 2 L", "英雄 A\n英雄 B", "符文 0 R", "符文 7 R\n符文 6 R", "战场 2 F", "主牌 9999999999 U",
    "主牌 2 A\n备牌 2 Aa", "主牌 101 S", "主牌 2 X\n备牌 2 Y", "主牌 2 Z", "备牌 3 A\n备牌 3 N\n备牌 3 U\n备牌 2 X",
  ]) {
    assert.equal(parse(input).errors.length, 1, input);
  }
  assert.deepEqual(parse("符文 61 R").deck.runeDeck, []);
  const { deck, errors } = parse("传奇 L\n英雄 A\n符文 12 R\n主牌 2 A\n备牌 Aa\n战场 F");
  assert.deepEqual(errors, []);
  assert.deepEqual(parse(rules.exportDeck(deck)).errors, []);
});

test("each version of a name has copies of its own, and so does a card that any number go of", () => {
  assert.deepEqual(parse("主牌 3 A\n备牌 3 B\n主牌 50 S").errors, []);
  assert.match(parse("主牌 3 A\n主牌 3 B\n备牌 Aa").errors[0], /第 3 行.*《英雄甲 · 一》/);
});

test("an invalid designation and a misplaced card in each pile can be removed independently", () => {
  let deck = { ...rules.newDeckFrom(), legendCardNo: "R", championCardNo: "L", additionalLegendCardNos: ["R"],
    battlefields: ["A"], mainDeck: ["R", "U"], sideboard: ["F"], runeDeck: ["A"] };
  const issues = rules.misplacedCards(deck, lookup);
  assert.equal(issues.length, 7);
  for (const issue of issues) deck = rules.removeMisplaced(deck, issue);
  assert.deepEqual(deck.mainDeck, ["U"]);
  assert.equal(deck.championCardNo, "");
  assert.equal(deck.legendCardNo, "");
  assert.deepEqual(rules.misplacedCards(deck, lookup), []);
});

test("extra legends can precede the granting card, but cannot repeat", () => {
  const allowed = "额外传奇 L\n主牌 N";
  assert.deepEqual(parse(allowed).errors, []);
  assert.match(parse(allowed + "\n额外传奇 L").errors[0], /第 3 行/);
  assert.match(parse("额外传奇 L").errors[0], /第 1 行/);
});

test("a saved bad rune slot can be emptied one card at a time without touching the main deck", () => {
  const deck = { ...rules.newDeckFrom(), mainDeck: ["A"], runeDeck: ["A", "R", "A"] };
  const [issue] = rules.misplacedCards(deck, lookup);
  const first = rules.removeMisplaced(deck, issue);
  assert.deepEqual(first.runeDeck, ["R", "A"]);
  const second = rules.removeMisplaced(first, issue);
  assert.deepEqual(second.mainDeck, ["A"]);
  assert.deepEqual(rules.misplacedCards(second, lookup), []);
});
