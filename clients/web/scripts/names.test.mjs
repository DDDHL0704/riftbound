// Run from clients/web with node --test scripts/names.test.mjs. Vite resolves the app's TypeScript imports.
import { strict as assert } from "node:assert";
import { test } from "node:test";
import { runnerImport } from "vite";

const { module: names } = await runnerImport("./src/game/names.ts", { configFile: false });

function fakeServer(nicknames = {}) {
  const calls = [];
  const lookup = async (handles) => {
    calls.push(handles);
    return handles.map((h) => ({ handle: h, displayName: nicknames[h] ?? h }));
  };
  return { calls, lookup };
}
const settle = () => new Promise((r) => setTimeout(r, 5));

test("names asked for in one render go in one request, each handle once", async () => {
  const server = fakeServer({ zzy: "小雨" });
  const book = names.nameBook(server.lookup);
  book.want("zzy");
  book.want("ZZY ");
  book.want("dhl");
  assert.equal(book.nameOf("zzy"), "zzy");
  await settle();
  assert.deepEqual(server.calls, [["zzy", "dhl"]]);
  assert.equal(book.nameOf("Zzy"), "小雨");
  assert.equal(book.nameOf("dhl"), "dhl");
});

test("more than 100 handles are asked for in batches of 100", async () => {
  const server = fakeServer();
  const book = names.nameBook(server.lookup);
  for (let i = 0; i < 230; i++) book.want(`p${i}`);
  await settle();
  assert.deepEqual(server.calls.map((c) => c.length), [100, 100, 30]);
});

test("a fresh name is not asked again; after 30 seconds, or a reconnect, it is", async () => {
  let clock = 1000;
  const server = fakeServer({ zzy: "小雨" });
  const book = names.nameBook(server.lookup, () => clock);
  book.want("zzy");
  await settle();
  clock += 29_000;
  book.want("zzy");
  await settle();
  assert.equal(server.calls.length, 1);
  clock += 2_000;
  book.want("zzy");
  await settle();
  assert.equal(server.calls.length, 2);
  book.stale();
  book.want("zzy");
  await settle();
  assert.equal(server.calls.length, 3);
});

test("a name a payload carries needs no request, and a failed read leaves the handle", async () => {
  const book = names.nameBook(async () => {
    throw new Error("offline");
  });
  book.note([{ handle: "dhl", displayName: "符文老丁" }]);
  book.want("dhl");
  book.want("zzy");
  await settle();
  assert.equal(book.nameOf("dhl"), "符文老丁");
  assert.equal(book.nameOf("zzy"), "zzy");
});

test("lengths count visible characters after the outer spaces", () => {
  assert.equal(names.nameLength("  小雨 "), 2);
  assert.equal(names.nameLength("👨‍👩‍👧"), 1);
  assert.equal(names.nameLength("Riftbound"), 9);
  assert.ok(names.sameName("DHL ", "dhl"));
});
