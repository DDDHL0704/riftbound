// Run from clients/web with node --test scripts/tournaments.test.mjs.
// The lobby's list of tournaments, read page by page as the server hands them out.
import { strict as assert } from "node:assert";
import { test } from "node:test";
import { runnerImport } from "vite";

const store = { getItem: () => null, setItem() {}, removeItem() {} };
Object.assign(globalThis, { window: globalThis, addEventListener() {}, removeEventListener() {}, document: { addEventListener() {}, documentElement: { dataset: {}, style: { setProperty() {} } }, querySelector: () => null }, localStorage: store, sessionStorage: store, location: new URL("http://127.0.0.1/") });
const { GameClient } = (await runnerImport("./src/net/client.ts", { configFile: false })).module;

const cup = (status, n) => ({ id: `${status}-${n}`, status, createdAt: `2026-12-29T00:00:${String(n).padStart(2, "0")}Z` });
/** A client on a server that holds these, 20 to a page, newest first. */
const on = (held) => {
  const client = new GameClient();
  const asked = [];
  client.tournamentCall = async (_method, status, cursor) => {
    asked.push([status, cursor]);
    if (!held[status]) return null;
    const from = cursor ? held[status].findIndex((t) => t.id === cursor) + 1 : 0;
    const tournaments = held[status].slice(from, from + 20);
    const hasMore = from + 20 < held[status].length;
    return { tournaments, nextCursor: hasMore ? tournaments.at(-1).id : null, hasMore };
  };
  return { client, asked };
};
const many = (status, count) => Array.from({ length: count }, (_, i) => cup(status, count - i));

test("every open and running tournament is listed, however many pages, then the latest three that are over", async () => {
  const { client, asked } = on({ Registration: many("Registration", 45), Running: many("Running", 2), Finished: many("Finished", 30) });
  const list = await client.lobbyTournaments(3);
  assert.equal(list.length, 50);
  assert.deepEqual(list.slice(-3).map((t) => t.id), ["Finished-30", "Finished-29", "Finished-28"]);
  const live = list.slice(0, -3).map((t) => t.createdAt);
  assert.deepEqual(live, [...live].sort().reverse());
  assert.equal(asked.filter(([status]) => status === "Finished").length, 1);
});

test("a page that cannot be read calls the whole reading off", async () => {
  const { client } = on({ Registration: many("Registration", 24), Running: [], Finished: [] });
  const call = client.tournamentCall;
  // The 20th is called off meanwhile: the server no longer knows the cursor.
  client.tournamentCall = (method, status, cursor) => (cursor ? Promise.resolve(null) : call(method, status, cursor));
  assert.equal(await client.lobbyTournaments(3), null);
  assert.equal(await on({ Registration: [], Running: [] }).client.lobbyTournaments(3), null);
});

test("a tournament that starts or ends between two reads is listed once, and nothing is shown for a list that could not be read", async () => {
  const started = cup("Registration", 9);
  const { client } = on({ Registration: [started], Running: [{ ...started, status: "Running" }], Finished: [] });
  assert.deepEqual((await client.lobbyTournaments(3)).map((t) => t.status), ["Running"]);
  const over = { ...started, status: "Finished" };
  assert.deepEqual((await on({ Registration: [], Running: [{ ...started, status: "Running" }], Finished: [over] }).client.lobbyTournaments(3)).map((t) => t.status), ["Finished"], "one that ends between them as well");
  assert.equal(await on({ Running: [], Finished: [] }).client.lobbyTournaments(3), null);
});
