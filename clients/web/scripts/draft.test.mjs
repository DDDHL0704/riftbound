// Run from clients/web with node --test scripts/draft.test.mjs. Vite resolves the app's TypeScript imports.
import { strict as assert } from "node:assert";
import { test } from "node:test";
import { runnerImport } from "vite";

const { module: draft } = await runnerImport("./src/game/draft.ts", { configFile: false });
const LIMITS = { gap: 12, min: 112, max: 240 };

test("packs 1 and 3 go one way round the table, 2 and 4 the other", () => {
  assert.deepEqual([1, 2, 3, 4].map(draft.passSide), ["right", "left", "right", "left"]);
});

test("a pack of 13 down to 1 always fits its area, and the cards never shrink as it empties", () => {
  let last = 0;
  for (let n = 13; n >= 1; n--) {
    const { cols, width } = draft.fitPack(n, 880, 600, LIMITS);
    const rows = Math.ceil(n / cols);
    assert.ok(cols * width + (cols - 1) * 12 <= 880.01, `${n} across`);
    assert.ok(rows * width * 1.398 + (rows - 1) * 12 <= 600.01, `${n} down`);
    assert.ok(width >= last - 0.01, `${n} cards are smaller than ${n + 1}`);
    last = width;
  }
});

test("a height-bound pack fills its rows evenly, and a few cards share one row", () => {
  assert.equal(draft.fitPack(13, 880, 600, LIMITS).cols, 5);
  assert.equal(draft.fitPack(3, 880, 600, LIMITS).cols, 3);
});

test("a short screen keeps the least card width and asks for the height that takes", () => {
  const phone = { gap: 7, min: 80, max: 240 };
  const { cols, width } = draft.fitPack(13, 366, 200, phone);
  assert.equal(cols, 4);
  assert.ok(width >= 80);
  const height = draft.packHeight(13, 366, phone);
  assert.ok(height >= 4 * width * 1.398);
  // With that height granted the layout stays as it is.
  assert.equal(draft.fitPack(13, 366, height, phone).cols, 4);
});

test("every spot lies inside the area, spread out or gathered", () => {
  for (const n of [1, 2, 7, 12, 13]) {
    const fit = draft.fitPack(n, 880, 600, LIMITS);
    for (const s of [...draft.gridSpots(n, 880, 600, fit, 12), ...draft.fanSpots(n, 880, 600)]) {
      assert.ok(s.x >= -0.01 && s.x + s.width <= 880.01);
      assert.ok(s.y >= -0.01 && s.y + s.width * 1.398 <= 600.01);
    }
  }
});

test("four rounds of one set read as a count, a mix as the order they open in", () => {
  const name = (code) => ({ OGN: "起源", SFD: "铸魂" })[code] ?? code;
  assert.equal(draft.draftSetsText(["OGN", "OGN", "OGN", "OGN"], name), "起源 4 包");
  assert.equal(draft.draftSetsText(["OGN", "SFD", "OGN", "RAD"], name), "起源 → 铸魂 → 起源 → RAD");
  assert.equal(draft.draftSetsText([], name), "");
});
