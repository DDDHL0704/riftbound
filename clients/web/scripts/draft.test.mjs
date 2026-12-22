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

// Packs as the server sends them: numbered from 1 for each pick, and anew for the rest once a card is taken.
const pack = (pick, ...cards) => cards.map(([cardNo, foil = false], i) => ({ copyId: `${pick}-${i + 1}`, cardNo, setCode: "OGN", foil }));
const keys = (cards) => cards.map((c) => c.key);
const WHOLE = [["OGN·001"], ["OGN·002"], ["OGN·002", true], ["OGN·003"], ["OGN·003"]];
const without = (i) => WHOLE.filter((_, at) => at !== i);

test("confirming takes one card out of the pack, the one that was picked", () => {
  const whole = draft.packCards(pack(5, ...WHOLE));
  assert.equal(new Set(keys(whole)).size, 5);
  whole.forEach((taken, i) => {
    // The rest is all shown, although a card of it now has the number of the one that is gone.
    const rest = draft.passedOn(draft.packCards(pack(5, ...without(i)), taken), true, taken);
    assert.equal(rest.length, 4);
    assert.deepEqual(keys(rest), keys(whole).filter((k) => k !== taken.key));
  });
});

test("of two cards alike the one that was picked leaves", () => {
  const whole = draft.packCards(pack(5, ...WHOLE));
  assert.deepEqual([whole[3].cardNo, whole[4].cardNo], ["OGN·003", "OGN·003"]);
  for (const [picked, stays] of [[3, 4], [4, 3]]) assert.equal(draft.packCards(pack(5, ...without(picked)), whole[picked]).at(-1).key, whole[stays].key);
  // After a reload nothing says which it was; the rest is all there.
  assert.equal(draft.packCards(pack(5, ...without(3))).length, 4);
});

test("a pack confirmed last leaves without the card taken from it", () => {
  const whole = draft.packCards(pack(5, ...WHOLE));
  assert.deepEqual(keys(draft.passedOn(whole, false, whole[1])), keys(whole).filter((k) => k !== whole[1].key));
  assert.equal(draft.passedOn(whole, false, null).length, 5);
});
