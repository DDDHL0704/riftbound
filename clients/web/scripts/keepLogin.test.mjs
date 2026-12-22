// Run from clients/web with node --test scripts/keepLogin.test.mjs.
// A page opened while the server is away: nothing here speaks for the server, which is either not there or hangs up.
import { strict as assert } from "node:assert";
import { createServer } from "node:net";
import { describe, test } from "node:test";
import { runnerImport } from "vite";

const store = () => {
  const items = new Map();
  return { getItem: (k) => items.get(k) ?? null, setItem: (k, v) => void items.set(k, String(v)), removeItem: (k) => void items.delete(k) };
};
globalThis.localStorage = store();
globalThis.sessionStorage = store();
globalThis.location = { search: "" };
globalThis.document = { querySelector: () => null };
// SignalR writes every failed try to the console.
console.error = console.warn = () => undefined;
const { module } = await runnerImport("./src/net/client.ts", { configFile: false });
const { GameClient } = module;

const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
const until = async (test, ms = 8000) => {
  for (const end = Date.now() + ms; Date.now() < end; await sleep(20)) if (test()) return true;
  return false;
};
/** A port with nobody on it; `open` puts someone there who hangs up on every caller, and counts them. */
async function away() {
  const listen = (server, port) => new Promise((r) => server.listen(port, "127.0.0.1", () => r(server.address().port)));
  const first = createServer();
  const port = await listen(first, 0);
  await new Promise((r) => first.close(r));
  const calls = { n: 0 };
  const server = createServer((socket) => {
    calls.n++;
    socket.destroy();
  });
  return { url: `http://127.0.0.1:${port}`, calls, open: () => listen(server, port), close: () => server.close() };
}

// Side by side, for each has to wait a try or two out.
describe("a page opened while the server is away", { concurrency: true }, () => {
  test("an account stays on this device while the server is away, and the page keeps trying until the player types", async () => {
    const server = await away();
    localStorage.setItem("riftbound.web.account", JSON.stringify({ server: server.url, handle: "ann" }));
    localStorage.setItem("riftbound.web.keys", JSON.stringify({ ann: "her-key" }));
    const page = new GameClient();
    void page.resumeAccount();
    assert.ok(await until(() => page.state.connectionNote));
    assert.equal(page.hasAccount(), true);
    // The sign-in form can be used meanwhile, and says what is going on.
    assert.equal(page.state.phase, "offline");
    assert.equal(page.state.connectionNote, `无法连接 ${server.url}，正在自动重试…`);

    await server.open();
    assert.ok(await until(() => server.calls.n > 0), "tried again by itself");
    assert.equal(page.state.phase, "offline");

    page.stopReturning();
    assert.equal(page.state.connectionNote, `无法连接 ${server.url}，请确认服务端已启动。`);
    await sleep(200);
    const calls = server.calls.n;
    await sleep(3500);
    assert.equal(server.calls.n, calls);
    assert.equal(page.hasAccount(), true);
    server.close();
  });

  test("a tab that was in a match keeps its seat and tries again too", async () => {
    const server = await away();
    const seat = { server: server.url, handle: "ben", key: "his-key", roomId: "RB-1", reconnectToken: "token" };
    sessionStorage.setItem("riftbound.web.tab.session", JSON.stringify(seat));
    localStorage.setItem("riftbound.web.tab.keys", JSON.stringify({ ben: "his-key" }));
    const page = new GameClient("tab");
    assert.ok(page.hasResumableRoom());
    void page.resume();
    assert.ok(await until(() => page.state.connectionNote.includes("正在自动重试")));
    await server.open();
    assert.ok(await until(() => server.calls.n > 0), "tried again by itself");
    assert.ok(page.hasResumableRoom());
    page.stopReturning();
    server.close();
  });
});
