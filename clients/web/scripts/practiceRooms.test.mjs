// Run from clients/web with node --test scripts/practiceRooms.test.mjs.
import { strict as assert } from "node:assert";
import { beforeEach, test } from "node:test";
import { runnerImport } from "vite";

const stored = new Map();
globalThis.localStorage = {
  getItem: (k) => stored.get(k) ?? null,
  setItem: (k, v) => void stored.set(k, String(v)),
};
const { module: rooms } = await runnerImport("./src/game/practiceRooms.ts", { configFile: false });
beforeEach(() => stored.clear());

test("each practice room keeps the level and deck it was opened with", () => {
  rooms.savePracticeSetup("RB-1", { level: "easy", deckId: "a" });
  rooms.savePracticeSetup("RB-2", { level: "normal", deckId: "b" });
  assert.deepEqual(rooms.practiceSetup("RB-1"), { level: "easy", deckId: "a" });
  assert.deepEqual(rooms.practiceSetup("RB-2"), { level: "normal", deckId: "b" });
  assert.equal(rooms.practiceSetup("RB-3"), undefined);
});

test("a match continued in a new room keeps its computer", () => {
  rooms.savePracticeSetup("RB-1", { level: "easy", deckId: "a" });
  rooms.movePracticeSetup("RB-1", "RB-9");
  assert.deepEqual(rooms.practiceSetup("RB-9"), { level: "easy", deckId: "a" });
  // A match between two people has nothing to move.
  rooms.movePracticeSetup("RB-5", "RB-6");
  assert.equal(rooms.practiceSetup("RB-6"), undefined);
});

test("the newest twenty stay", () => {
  for (let i = 1; i <= 20; i++) rooms.savePracticeSetup(`RB-${i}`, { level: "easy", deckId: `${i}` });
  rooms.movePracticeSetup("RB-1", "RB-21");
  assert.equal(rooms.practiceSetup("RB-1"), undefined);
  assert.equal(rooms.practiceSetup("RB-2").deckId, "2");
  assert.equal(rooms.practiceSetup("RB-21").deckId, "1");
});
