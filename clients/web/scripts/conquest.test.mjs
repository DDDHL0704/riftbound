// Run from clients/web with node --test scripts/conquest.test.mjs. Vite resolves the app's TypeScript imports.
import { strict as assert } from "node:assert";
import { test } from "node:test";
import { runnerImport } from "vite";

const { conquestOutcome, conquestText } = (await runnerImport("./src/game/conquest.ts", { configFile: false })).module;

/** A battlefield where only 甲 has units left, and what the server says conquering it brings them. */
const about = (kind, ...sourceObjectIds) => {
  const bf = { battlefieldObjectId: "F1", contested: true, unitsBySide: { 甲: ["U1"], 乙: [] }, scoredThisTurn: false, conquestOutcomeByPlayer: { 甲: { kind, sourceObjectIds } } };
  return conquestOutcome(bf, [bf], "甲", "乙", 3, 8);
};

test("a battlefield that cannot be scored yet is only taken; a card that keeps the point back leaves it a conquest", () => {
  // 遗忘丰碑 before the player's third turn: no conquest, so nothing that waits for one triggers (CN 470.3, 471.1).
  const taken = conquestText(about("PREVENTED", "F1"), "遗忘丰碑");
  const kept = conquestText(about("PREVENTED", "U9"), "缇亚娜·冕卫");
  assert.deepEqual([taken, kept], ["取得控制权，因「遗忘丰碑」不算征服", "征服，因「缇亚娜·冕卫」不能得分"]);
  assert.deepEqual(about("PREVENTED", "U9"), { kind: "prevented", sourceIds: ["U9"] });
});

test("what a conquest brings is told as the server says it", () => {
  const said = (kind, ...ids) => conquestText(about(kind, ...ids), ids.length ? "章獭" : null);
  assert.deepEqual(
    [said("SCORE"), said("WIN"), said("SCORED"), said("DRAW_CARD"), said("DRAW_CARD", "U9"), said("PREVENTED")],
    ["征服 +1 分", "征服 +1 分，获胜", "取得控制权，本回合已在此得分", "征服，最后一分改为抽一张牌", "征服，因「章獭」改为抽一张牌", "征服，不能得分"],
  );
});
