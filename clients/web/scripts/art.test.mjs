// Run from clients/web with node --test scripts/art.test.mjs. Vite resolves the app's TypeScript imports.
import { strict as assert } from "node:assert";
import { test } from "node:test";
import { runnerImport } from "vite";

const { module: art } = await runnerImport("./src/game/art.ts", { configFile: false });
const CARD = "https://cdn.playloltcg.com/lol/card/20250731/ad74e65ef9b549baacb0e7411dfd1198.png";

test("a card's small picture is its own address with the CDN's 340 wide version", () => {
  assert.equal(art.smallArt(CARD), `${CARD}?imageMogr2/thumbnail/340x/format/webp/quality/80`);
  assert.equal(art.smallArt(CARD.replace(".png", ".webp")), `${CARD.replace(".png", ".webp")}?imageMogr2/thumbnail/340x/format/webp/quality/80`);
});

test("any other address stays as it is", () => {
  for (const url of [
    `${CARD}?imageMogr2/thumbnail/340x/format/webp/quality/80`, // small already
    `${CARD}?v=2`,
    "preview/lgc/lgc-001.webp", // the gallery's preview cards
    "/play/preview/lgc/lgc-001.webp",
    "https://cdn.playloltcg.com/lol/news/banner.png",
    "https://example.com/lol/card/1.png",
    "https://example.com/?from=https://cdn.playloltcg.com/lol/card/1.png",
    "",
  ])
    assert.equal(art.smallArt(url), url);
});

test("a phone's 3x screen takes 600 wide pictures, every other screen 340", () => {
  assert.deepEqual([1, 1.25, 1.5, 2, 2.5].map(art.smallWidth), [340, 340, 340, 340, 340]);
  assert.deepEqual([2.625, 3, 3.5].map(art.smallWidth), [600, 600, 600]);
});

test("a card of 180 to 220 px needs its original on a 2x screen only", () => {
  assert.deepEqual([1, 1.25, 1.5].map(art.midsizeIsLarge), [false, false, false]);
  assert.deepEqual([1.75, 2, 2.5].map(art.midsizeIsLarge), [true, true, true]);
  // A phone draws these cards at 155 px or less, which 600 pixels cover.
  assert.deepEqual([2.625, 3, 3.5].map(art.midsizeIsLarge), [false, false, false]);
});

test("a picture on the page: the original steps in for a small one, a broken one hides until the element draws another card", () => {
  const on = {};
  globalThis.document = { addEventListener: (kind, listener) => (on[kind] = listener) };
  globalThis.HTMLImageElement = class {
    src = "";
    classes = new Set();
    classList = { add: (c) => this.classes.add(c), remove: (c) => this.classes.delete(c) };
  };
  art.registerArtCache();
  const img = new HTMLImageElement(), card = CARD.replace("ad74", "2222");
  let told = true;
  const fail = () => ((told = true), on.error({ target: img, stopPropagation: () => (told = false) }));
  img.src = art.smallArt(card);
  fail();
  assert.deepEqual([img.src, told, img.classes.size], [card, false, 0]); // whoever draws it hears nothing yet
  fail();
  assert.deepEqual([img.src, told, [...img.classes]], [card, true, ["img--broken"]]);
  img.src = art.smallArt(CARD);
  on.load({ target: img });
  assert.equal(img.classes.size, 0);
});

test("a small picture that fails is asked for once more as the original, and never again as the small one", () => {
  const [gone, other] = [CARD.replace("ad74", "0000"), CARD.replace("ad74", "1111")];
  assert.equal(art.smallFailed(art.smallArt(gone)), gone);
  assert.equal(art.smallArt(gone), gone);
  assert.notEqual(art.smallArt(other), other); // every other card keeps its small picture
  assert.equal(art.smallFailed(`${other}?imageMogr2/thumbnail/600x/format/webp/quality/80`), other);
  // An original that fails has nothing to stand in for it.
  for (const url of [gone, CARD, "preview/lgc/lgc-001.webp", "https://example.com/a.png?b=1", ""]) assert.equal(art.smallFailed(url), null);
  assert.notEqual(art.smallArt(CARD), CARD);
});
