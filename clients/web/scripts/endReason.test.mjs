// Run from clients/web with node --test scripts/endReason.test.mjs. Vite resolves the app's TypeScript imports.
import { strict as assert } from "node:assert";
import { test } from "node:test";
import { runnerImport } from "vite";

const { endReason, gameOver } = (await runnerImport("./src/game/endReason.ts", { configFile: false })).module;

const ended = (kind, payload, description = "") => [{ events: [{ kind, payload, description }] }];
const why = (events) => endReason(events, "甲", "乙");

test("a loss that was given says who got it, to either player", () => {
  const timeout = (loser) => ended("MATCH_WON", { winnerPlayerId: loser === "甲" ? "乙" : "甲", loserPlayerId: loser, reason: "TIMEOUT" }, "对手被判本局负");
  assert.deepEqual([why(timeout("乙")), why(timeout("甲"))], ["乙用完了时间", "你用完了时间"]);
  assert.equal(why(ended("MATCH_WON", { winnerPlayerId: "乙", loserPlayerId: "甲", reason: "TOURNAMENT_NO_SHOW" }, "对手被判整场负")), "你没有按时准备好");
  assert.equal(why(ended("MATCH_WON", { winnerPlayerId: "甲", reason: "GAME_LOSS" }, "对手被判本局负")), "乙被判本局负");
  assert.equal(why(ended("MATCH_WON", { winnerPlayerId: "甲", surrenderedPlayerId: "乙", reason: "SURRENDER" })), "乙认输了");
});

test("both losing is an end too, without a winner", () => {
  const both = ended("MATCH_DRAWN", { reason: "TOURNAMENT_NO_SHOW" }, "双方被判负");
  assert.equal(why(both), "双方都没有按时准备好");
  assert.equal(why(ended("MATCH_DRAWN", { reason: "SOMETHING_NEW" }, "双方被判负")), "双方被判负");
  const room = (roomStatus) => gameOver({ timing: { roomStatus, winnerPlayerId: null } });
  assert.deepEqual(["SEATING", "IN_PROGRESS", "FINISHED"].map(room), [false, false, true]);
});

test("a game played out says its last point, a special win the server's words", () => {
  const score = { kind: "SCORE_GAINED", payload: { playerId: "甲" }, description: "甲 征服得 1 分" };
  const won = { kind: "MATCH_WON", payload: { winnerPlayerId: "甲" }, description: "甲 获胜" };
  assert.equal(why([{ events: [score, won] }]), "决定分：甲 征服得 1 分");
  assert.equal(why([{ events: [score, { kind: "TURN_START_BEGAN", payload: {} }, won] }]), null);
  assert.equal(why(ended("MATCH_WON", { winnerPlayerId: "甲", reason: "BATTLEFIELD" }, "据守水晶之痕获胜")), "据守水晶之痕获胜");
  assert.equal(why([]), null);
});
