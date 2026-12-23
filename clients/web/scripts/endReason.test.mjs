// Run from clients/web with node --test scripts/endReason.test.mjs. Vite resolves the app's TypeScript imports.
import { strict as assert } from "node:assert";
import { test } from "node:test";
import { runnerImport } from "vite";

const { endReason, gameOver, recordLine } = (await runnerImport("./src/game/endReason.ts", { configFile: false })).module;

const ended = (kind, payload, description = "") => [{ events: [{ kind, payload, description }] }];
const why = (events) => endReason(events, "甲", "乙");

test("a loss that was given says who got it, to either player", () => {
  const timeout = (loser) => ended("MATCH_WON", { winnerPlayerId: loser === "甲" ? "乙" : "甲", loserPlayerId: loser, reason: "TIMEOUT" }, "对手被判本局负");
  assert.deepEqual([why(timeout("乙")), why(timeout("甲"))], ["乙用完了时间", "你用完了时间"]);
  assert.equal(why(ended("MATCH_WON", { winnerPlayerId: "乙", loserPlayerId: "甲", reason: "TOURNAMENT_NO_SHOW" }, "对手被判整场负")), "你没有按时准备好");
  assert.equal(why(ended("MATCH_WON", { winnerPlayerId: "甲", reason: "GAME_LOSS" }, "对手被判本局负")), "乙被判本局负");
  assert.equal(why(ended("MATCH_WON", { winnerPlayerId: "甲", surrenderedPlayerId: "乙", reason: "SURRENDER" })), "乙认输了");
});

test("the record names who got the loss, where the server speaks to the winner", () => {
  const line = (payload, description, kind = "MATCH_WON") => recordLine({ kind, payload, description });
  assert.equal(line({ winnerPlayerId: "乙", loserPlayerId: "甲", reason: "IDLE" }, "对手被判本局负"), "甲 太久没有操作");
  assert.equal(line({ winnerPlayerId: "乙", loserPlayerId: "甲", reason: "GAME_LOSS" }, "对手被判本局负"), "甲 被判本局负");
  // A replay's event does not say why, nor does this page know every reason the server may add.
  assert.equal(line({ winnerPlayerId: "乙", loserPlayerId: "甲" }, "对手被判整场负"), "甲 被判整场负");
  assert.equal(line({ winnerPlayerId: "甲", loserPlayerId: "乙", reason: "SOMETHING_NEW" }, "对手被判本局负"), "乙 被判本局负");
  // A handle may hold any character, those a replacement reads as its own too.
  assert.equal(line({ winnerPlayerId: "乙", loserPlayerId: "a$&b" }, "对手被判本局负"), "a$&b 被判本局负");
  // The server's words stay where they name the players themselves, or the loser is not known.
  assert.equal(line({ winnerPlayerId: "甲", surrenderedPlayerId: "乙", reason: "SURRENDER" }, "甲 因 乙 投降获胜"), "甲 因 乙 投降获胜");
  assert.equal(line({ winnerPlayerId: "甲", reason: "GAME_LOSS" }, "对手被判本局负"), "对手被判本局负");
  assert.equal(line({ reason: "TOURNAMENT_NO_SHOW" }, "双方被判负", "MATCH_DRAWN"), "双方被判负");
  assert.equal(recordLine({ kind: "CARD_DRAWN", description: "甲 抽 1 张牌" }), "甲 抽 1 张牌");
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
  // 宏伟广场 is held for a point in the very turn that its seven units win the game.
  const plaza = { kind: "MATCH_WON", payload: { winnerPlayerId: "甲", reason: "BATTLEFIELD_HELD_SEVEN_UNITS_WIN" }, description: "宏伟广场据守条件达成" };
  assert.equal(why([{ events: [{ ...score, description: "甲 据守得 1 分" }] }, { events: [plaza] }]), "宏伟广场据守条件达成");
  // A point the other player's burnout gave is not told as one gained earlier in the turn, nor one it gave the loser.
  const burnout = (burned, scored) => ({ kind: "BURNOUT_APPLIED", payload: { playerId: burned, scoredPlayerId: scored }, description: `${burned} 执行燃尽` });
  assert.equal(why([{ events: [score, burnout("乙", "甲"), won] }]), "决定分：乙燃尽，你得 1 分");
  assert.equal(why([{ events: [burnout("甲", "乙"), { kind: "MATCH_WON", payload: { winnerPlayerId: "乙" } }] }]), "决定分：你燃尽，乙得 1 分");
  assert.equal(why([{ events: [score, burnout("甲", "乙"), won] }]), "决定分：甲 征服得 1 分");
  assert.equal(why([]), null);
});
