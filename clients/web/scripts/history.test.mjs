// Run from clients/web with node --test scripts/history.test.mjs.
import { strict as assert } from "node:assert";
import { test } from "node:test";
import { runnerImport } from "vite";

const { module: { pickMatches } } = await runnerImport("./src/game/history.ts", { configFile: false });

const match = (roomId, mode, won, voided = false) => ({ roomId, mode, won, voided });
const latest = [
  match("a", "ranked", true),
  match("b", "ranked", false),
  match("c", "quick", true),
  match("d", "ranked", false, true),
  match("e", null, true),
];
const ids = (items) => items.map((m) => m.roomId).join("");

test("no filter keeps every match in order", () => {
  assert.equal(ids(pickMatches(latest, "", "")), "abcde");
});

test("a mode keeps only that mode; early matches have none", () => {
  assert.equal(ids(pickMatches(latest, "ranked", "")), "abd");
  assert.equal(ids(pickMatches(latest, "practice", "")), "");
});

test("a voided match is neither a win nor a loss", () => {
  assert.equal(ids(pickMatches(latest, "", "win")), "ace");
  assert.equal(ids(pickMatches(latest, "", "loss")), "b");
  assert.equal(ids(pickMatches(latest, "ranked", "loss")), "b");
});
