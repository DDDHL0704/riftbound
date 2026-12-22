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

test("the height a pack needs never grows as it empties, so its last cards fit a phone on its side", () => {
  const phone = { gap: 7, min: 74, max: 240 };
  let last = Infinity;
  for (let n = 13; n >= 1; n--) {
    const height = draft.packHeight(n, 578, phone);
    assert.ok(height <= last && height <= 250, `${n} cards ask for ${height}`);
    assert.ok(draft.fitPack(n, 578, height, phone).width >= 74, `${n} cards readable in ${height}`);
    last = height;
  }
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

test("the cards left keep their keys when the server numbers the rest of the pack anew", () => {
  const pack = (...cards) => cards.map(([cardNo, foil = false], i) => ({ copyId: `5-${i + 1}`, cardNo, setCode: "OGN", foil }));
  const whole = draft.packCards(pack(["OGN·001"], ["OGN·002"], ["OGN·002", true], ["OGN·003"], ["OGN·003"]));
  assert.equal(new Set(whole.map((c) => c.key)).size, 5);
  // The second card is taken: 5-2 now names another one, whose key is still its own.
  const rest = draft.packCards(pack(["OGN·001"], ["OGN·002", true], ["OGN·003"], ["OGN·003"]));
  assert.deepEqual(rest.map((c) => c.key), whole.filter((c) => c.copyId !== "5-2").map((c) => c.key));
  // Of two alike either may go: one key is left.
  assert.deepEqual(draft.packCards(pack(["OGN·003"])).map((c) => c.key), [whole[3].key]);
});
