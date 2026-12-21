// Run from clients/web with node --test scripts/logNames.test.mjs. Vite resolves the app's TypeScript imports.
import { strict as assert } from "node:assert";
import { test } from "node:test";
import { runnerImport } from "vite";

const { module: log } = await runnerImport("./src/game/logNames.ts", { configFile: false });
const rename = (text, handle, name, space = false) => log.renameIn(text, log.handleIn(handle, space), name);

test("a one-character Chinese handle is renamed, a card name starting with it is not", () => {
  assert.equal(rename("火 打出了 火焰冲击", "火", "阿狸"), "阿狸 打出了 火焰冲击");
  assert.equal(rename("对手打出了「火焰冲击」", "火", "阿狸"), "对手打出了「火焰冲击」");
  assert.equal(rename("火焰冲击对 火 造成 3 点伤害", "火", "阿狸"), "火焰冲击对 阿狸 造成 3 点伤害");
});

test("a Chinese handle inside a longer word stays", () => {
  assert.equal(rename("小白 已准备", "小白", "白雪"), "白雪 已准备");
  assert.equal(rename("大小白菜", "小白", "白雪"), "大小白菜");
  assert.equal(rename("小白菜 已准备", "小白", "白雪"), "小白菜 已准备");
});

test("this player's handle reads as 你 and takes the space after it", () => {
  assert.equal(rename("风筝 已准备", "风筝", "你", true), "你已准备");
  assert.equal(rename("风筝的战场", "风筝", "你", true), "风筝的战场");
});

test("Latin handles keep their old boundaries; punctuation counts as a boundary", () => {
  assert.equal(rename("nk1x2 抽取起手牌", "nk1x2", "银河"), "银河 抽取起手牌");
  assert.equal(rename("nk1x22 抽取起手牌", "nk1x2", "银河"), "nk1x22 抽取起手牌");
  assert.equal(rename("胜者：小白，用时 3 分钟", "小白", "白雪"), "胜者：白雪，用时 3 分钟");
});

test("characters that mean something in a pattern are taken as they are", () => {
  assert.equal(rename("a.b 已准备", "a.b", "点点"), "点点 已准备");
  assert.equal(rename("axb 已准备", "a.b", "点点"), "axb 已准备");
  assert.equal(rename("x 已准备", "x", "$1$&"), "$1$& 已准备");
});
