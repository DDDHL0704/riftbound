// Run from clients/web with node --test scripts/profile.test.mjs. Vite resolves the app's TypeScript imports.
import { strict as assert } from "node:assert";
import { test } from "node:test";
import { runnerImport } from "vite";

const { module: profile } = await runnerImport("./src/game/profile.ts", { configFile: false });

// Newest first, as GET /players/{handle}/matches lists them.
const match = (won, extra = {}) => ({ roomId: `R${Math.random()}`, finishedAtUtc: "2026-12-20T10:00:00Z", mode: "ranked", won, ratingDelta: null, ...extra });

test("the run counts from the newest match and skips voided ones", () => {
  const list = [match(true), match(true, { voided: true }), match(true), match(false), match(true)];
  assert.deepEqual(profile.streak(list), { won: true, count: 2, open: false });
  assert.deepEqual(profile.streak([match(false), match(false)]), { won: false, count: 2, open: true });
  assert.equal(profile.streak([]), null);
});

test("the form reads oldest to newest", () => {
  const list = [match(true, { roomId: "c" }), match(false, { roomId: "b" }), match(true, { roomId: "a" })];
  assert.deepEqual(profile.form(list, 2).map((m) => m.roomId), ["b", "c"]);
});

test("modes add up per mode, most played first", () => {
  const list = [match(true, { mode: "sealed" }), match(false, { mode: "ranked" }), match(true, { mode: "sealed" }), match(false, { mode: null })];
  assert.deepEqual(profile.byMode(list), [
    { mode: "sealed", matches: 2, wins: 2 },
    { mode: "ranked", matches: 1, wins: 0 },
    { mode: "", matches: 1, wins: 0 },
  ]);
});

test("the season follows the Beijing calendar month", () => {
  assert.equal(profile.seasonOf("2026-11-30T16:00:00Z"), "2026-12");
  assert.equal(profile.seasonOf("2026-11-30T15:59:59Z"), "2026-11");
});

test("the rating line works back from the current rating through this season's ranked deltas", () => {
  const list = [
    match(true, { ratingDelta: 16 }),
    match(false, { mode: "sealed" }),
    match(false, { ratingDelta: -14 }),
    match(true, { ratingDelta: 0, voided: true }),
    match(true, { ratingDelta: 20, finishedAtUtc: "2026-11-20T10:00:00Z" }),
  ];
  assert.deepEqual(profile.ratingSeries(list, "2026-12", 1002), [1000, 986, 1002]);
  assert.deepEqual(profile.ratingSeries([], "2026-12", 1000), [1000]);
});
