// Run from clients/web with node --test scripts/cardSearch.test.mjs. Vite resolves the app's TypeScript imports.
import { strict as assert } from "node:assert";
import { test } from "node:test";
import { runnerImport } from "vite";
import { shareTags } from "./card-tags.mjs";

const { searchCards } = (await runnerImport("./src/game/cardSearch.ts", { configFile: false })).module;

const card = (name, sub, tag, sort) => ({ name, sub, tag, sort, category: "英雄单位", colors: ["red"] });

test("a card is found by a tag that only one of its printings has", () => {
  const cards = {
    "OGN·035/298": card("薇恩", "追猎者", undefined, 1),
    "SFD·223/221": card("薇恩", "追猎者", "哨兵", 2),
    // Another card of that name, and one with two tags.
    "X·001": card("薇恩", "暗夜猎手", undefined, 3),
    "X·002": card("某人", undefined, "仙灵|猫科", 4),
  };
  assert.deepEqual(searchCards(cards, "哨兵", 9).hits, []);
  shareTags(cards);
  assert.deepEqual(searchCards({ ...cards }, "哨兵", 9).hits, ["OGN·035/298"]);
  assert.deepEqual(Object.values(cards).map((c) => c.tag), ["哨兵", "哨兵", undefined, "仙灵|猫科"]);
});

test("printings with different tags get each of them once", () => {
  const cards = { A: card("甲", undefined, "机械", 1), B: card("甲", undefined, "机器人|机械", 2) };
  shareTags(cards);
  assert.deepEqual([cards.A.tag, cards.B.tag], ["机械|机器人", "机械|机器人"]);
});
