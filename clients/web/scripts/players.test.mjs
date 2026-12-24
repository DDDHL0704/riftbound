import test from "node:test";
import assert from "node:assert/strict";
import { runnerImport } from "vite";

const { module: g } = await runnerImport("./src/game/players.ts", { configFile: false });
const table = (handle) => ({ handle, snapshot: { players: { 甲: {}, 乙: {} } } });
const shown = (choices, handle) => g.namePlayers(choices, table(handle)).map((c) => `${c.id}:${c.label}`);

test("where both players can be chosen, the opponent comes first and each reads as who it is", () => {
  // 魅惑之灵 as the server words it for 甲, then 旋风剑客 and 发光石 (the seats alone).
  assert.deepEqual(shown([{ id: "甲", label: "自己（P1）" }, { id: "乙", label: "对手（P2）" }], "甲"), ["乙:对手", "甲:自己"]);
  const seats = [{ id: "甲", label: "P1" }, { id: "乙", label: "P2" }];
  assert.deepEqual(shown(seats, "甲"), ["乙:对手", "甲:自己"]);
  assert.deepEqual(shown(seats, "乙"), ["甲:对手", "乙:自己"]);
});

test("where only the opponent can be chosen, it reads 对手", () => {
  assert.deepEqual(shown([{ id: "乙", label: "乙" }], "甲"), ["乙:对手"]);
  assert.deepEqual(shown([{ id: "乙", label: "对手 乙 获得 1 分" }], "甲"), ["乙:对手"]);
});

test("options that are no players stay as they are, and so does everything before the table is there", () => {
  const modes = [{ id: "DISCARD", label: "每名玩家各弃置一张手牌" }, { id: "DRAW", label: "每名玩家各抽一张牌" }];
  assert.equal(g.namePlayers(modes, table("甲")), modes);
  assert.equal(g.namePlayers(modes, { handle: "甲", snapshot: null }), modes);
});
