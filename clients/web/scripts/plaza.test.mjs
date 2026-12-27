// Run from clients/web with node --test scripts/plaza.test.mjs.
import { strict as assert } from "node:assert";
import { test } from "node:test";
import { runnerImport } from "vite";

const { module: { openDeck, plazaList, withoutDeck, withPage } } = await runnerImport("./src/game/plaza.ts", { configFile: false });

const page = (ids, nextCursor = null) => ({ items: [...ids].map((id) => ({ id })), nextCursor });
const ids = (list) => list.decks.map((d) => d.id).join("");

test("pages add up in order, and one asked for twice counts once", () => {
  let list = withPage(plazaList("new", 1), 1, null, page("abc", "c1"));
  assert.deepEqual([ids(list), list.cursor, list.state], ["abc", "c1", "ready"]);
  list = withPage(list, 1, "c1", page("cde", "c2"));
  assert.deepEqual([ids(list), list.cursor], ["abcde", "c2"]);
  assert.equal(withPage(list, 1, "c1", page("cde", "c2")), list);
});

test("another choice starts from nothing, with no deck of the last one to open, and its pages stay out of it", () => {
  const before = withPage(plazaList("new", 1), 1, null, page("abc", "c1"));
  let list = plazaList("提莫", 2);
  assert.equal(openDeck(before, "b"), "b");
  assert.deepEqual([ids(list), openDeck(list, "b"), list.state], ["", null, "loading"]);
  // The next page of the last choice, asked for just before, comes in before the first page of this one, and after it.
  list = withPage(list, 1, "c1", page("def", "c2"));
  list = withPage(list, 2, null, page("xy", "t1"));
  list = withPage(list, 1, "c1", page("def", "c2"));
  assert.deepEqual([ids(list), list.cursor, openDeck(list, "b")], ["xy", "t1", "x"]);
});

test("back at a choice made before, its first answer of then does not count", () => {
  // 甲, then 乙, then 甲 again: the first read of 甲 is the slowest.
  let list = plazaList("甲", 3);
  list = withPage(list, 1, null, page("old", "o1"));
  assert.deepEqual([ids(list), list.state], ["", "loading"]);
  list = withPage(list, 3, null, page("ab", "a1"));
  assert.deepEqual([ids(list), list.cursor], ["ab", "a1"]);
});

test("a deck taken down leaves the list, and the first one left opens", () => {
  const list = withoutDeck(withPage(plazaList("new", 1), 1, null, page("abc")), "b");
  assert.deepEqual([ids(list), openDeck(list, "b"), openDeck(list, "c")], ["ac", "a", "c"]);
  assert.equal(openDeck(withoutDeck(withoutDeck(list, "a"), "c"), "a"), null);
});
