// Run from clients/web with node --test scripts/computerDeck.test.mjs.
import { strict as assert } from "node:assert";
import { test } from "node:test";
import { runnerImport } from "vite";

const { module: { computerDeck } } = await runnerImport("./src/ai/computerDeck.ts", { configFile: false });

const DECKS = [{ id: "a" }, { id: "b" }];

test("a computer that sat down while the decks could not be read gets its deck the next time it is asked for one", async () => {
  let reads = 0;
  const deck = computerDeck("b", async () => {
    if (++reads < 3) throw new Error("away");
    return DECKS;
  });
  assert.equal(await deck.take(), null);
  assert.equal(await deck.take(), null);
  assert.equal((await deck.take()).id, "b");
  // In hand, it is not read again.
  await deck.take();
  assert.equal(reads, 3);
});

test("without the deck its room was opened with it plays another", async () => {
  const deck = computerDeck("gone", async () => DECKS);
  assert.ok(DECKS.includes(await deck.take()));
});

test("a deck the server turned down is neither handed in nor read again", async () => {
  let reads = 0;
  const deck = computerDeck("a", async () => (reads++, DECKS));
  await deck.take();
  deck.refuse();
  assert.equal(deck.refused(), true);
  assert.equal(await deck.take(), null);
  assert.equal(reads, 1);
});
