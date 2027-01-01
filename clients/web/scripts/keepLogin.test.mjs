// Run from clients/web with node --test scripts/keepLogin.test.mjs.
// A page opened while the server is away: nothing here speaks for the server, which is either not there or hangs up.
// Another tab of the same browser is what it leaves in localStorage.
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
globalThis.document = { addEventListener() {}, removeEventListener() {}, querySelector: () => null };
// SignalR writes every failed try to the console.
console.error = console.warn = () => undefined;
const { module } = await runnerImport("./src/net/client.ts", { configFile: false });
const { GameClient, forgetPutOut, forgetRefused, heldSeat, keepLogin, saveChanged } = module;

const ACCOUNT = "riftbound.web.account";
const keysOf = (ns = "") => `riftbound.web.${ns && `${ns}.`}keys`;
const put = (key, value, storage = localStorage) => storage.setItem(key, JSON.stringify(value));
const get = (key) => JSON.parse(localStorage.getItem(key));
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
const until = async (test, ms = 8000) => {
  for (const end = Date.now() + ms; Date.now() < end; await sleep(20)) if (test()) return true;
  return false;
};
/** Longer than the page waits between two tries. */
const PAST_A_TRY = 3500;

/** A port with nobody on it; `open` puts someone there who hangs up on every caller after `ms`, and counts them. */
async function away(t, ms = 0) {
  const listen = (server, port) => new Promise((r) => server.listen(port, "127.0.0.1", () => r(server.address().port)));
  const first = createServer();
  const port = await listen(first, 0);
  await new Promise((r) => first.close(r));
  const calls = { n: 0 };
  const server = createServer((socket) => {
    calls.n++;
    setTimeout(() => socket.destroy(), ms);
  });
  t.after(() => server.close());
  return { url: `http://127.0.0.1:${port}`, calls, open: () => listen(server, port) };
}
/** A page that stops trying when its test is over, passed or not. */
function newPage(t, ns) {
  const page = new GameClient(ns);
  t.after(() => page.stopReturning());
  return page;
}
/** A tab of its own namespace that was in a match, so that it can be tested beside the others. */
function matchTab(t, ns, url) {
  put(`riftbound.web.${ns}.session`, { server: url, handle: "ben", key: "his-key", roomId: "RB-1", reconnectToken: "token" }, sessionStorage);
  put(keysOf(ns), { ben: "his-key" });
  return newPage(t, ns);
}

// Side by side, for each has to wait a try or two out.
describe("a page opened while the server is away", { concurrency: true }, () => {
  test("an account stays on this device, and the page tries again until another tab signs out", async (t) => {
    const server = await away(t);
    put(ACCOUNT, { server: server.url, handle: "ann" });
    put(keysOf(), { ann: "her-key" });
    const page = newPage(t);
    void page.resumeAccount();
    assert.ok(await until(() => page.state.connectionNote));
    // The sign-in form can be used meanwhile, and says what is going on.
    assert.equal(page.state.phase, "offline");
    assert.equal(page.state.connectionNote, `无法连接 ${server.url}，正在自动重试…`);
    await server.open();
    assert.ok(await until(() => server.calls.n > 0), "tried again by itself");
    assert.equal(page.state.phase, "offline");
    assert.equal(page.hasAccount(), true);

    await sleep(200);
    localStorage.removeItem(ACCOUNT);
    put(keysOf(), {});
    const calls = server.calls.n;
    await sleep(PAST_A_TRY);
    assert.equal(server.calls.n, calls);
    assert.equal(page.state.connectionNote, "已在别处退出登录，请重新登录。");
    assert.deepEqual(get(keysOf()), {});
  });

  test("a tab that was in a match keeps its seat and tries again too, until the player types", async (t) => {
    const server = await away(t);
    const page = matchTab(t, "match", server.url);
    assert.ok(page.hasResumableRoom());
    void page.resume();
    assert.ok(await until(() => page.state.connectionNote.includes("正在自动重试")));
    await server.open();
    assert.ok(await until(() => server.calls.n > 0), "tried again by itself");

    page.stopReturning();
    assert.equal(page.state.connectionNote, `无法连接 ${server.url}，请确认服务端已启动。`);
    await sleep(200);
    const calls = server.calls.n;
    await sleep(PAST_A_TRY);
    assert.equal(server.calls.n, calls);
    assert.ok(page.hasResumableRoom());
  });

  test("a tab that goes back to the lobby leaves a password changed in another tab as it is", async (t) => {
    const server = await away(t);
    const session = (ns) => JSON.parse(sessionStorage.getItem(`riftbound.web.${ns}.session`));
    // From the table, and from the page that stands in for one that could not be drawn.
    for (const [ns, back] of [["left", (page) => page.leaveRoom()], ["broken", (page) => page.forgetRoom()]]) {
      const page = matchTab(t, ns, server.url);
      void page.resume();
      assert.ok(await until(() => page.state.connectionNote));
      put(keysOf(ns), { ben: "new-key" });
      back(page);
      assert.deepEqual(get(keysOf(ns)), { ben: "new-key" });
      assert.deepEqual(session(ns), { server: server.url, handle: "ben", key: "new-key" });
      assert.equal(page.hasResumableRoom(), false);
    }
  });

  test("the player turns to registering while the first try is on its way: it is also the last", async (t) => {
    const server = await away(t, 300);
    await server.open();
    const page = matchTab(t, "register", server.url);
    void page.resume();
    assert.equal(page.state.phase, "connecting");
    page.stopReturning();
    assert.ok(await until(() => page.state.phase === "offline"));
    assert.equal(page.state.connectionNote, `无法连接 ${server.url}，请确认服务端已启动。`);
    const calls = server.calls.n;
    await sleep(PAST_A_TRY);
    assert.equal(server.calls.n, calls);
  });
});

test("a login the server turned down is forgotten, unless another tab has signed in anew since", () => {
  const refused = { server: "http://here", handle: "ann", key: "old-key", method: "SignIn" };
  const signedIn = (handle, keys) => {
    put(ACCOUNT, { server: "http://here", handle });
    put(keysOf(), keys);
  };
  for (const [handle, keys] of [["ann", { ann: "new-key" }], ["cat", { ann: "old-key", cat: "her-key" }]]) {
    signedIn(handle, keys);
    forgetRefused("", refused);
    assert.equal(get(ACCOUNT)?.handle, handle);
    assert.deepEqual(get(keysOf()), keys);
  }
  // The tab may have the server's address in another spelling than the account.
  for (const server of ["http://here", "http://Here/"]) {
    signedIn("ann", { ann: "old-key", cat: "her-key" });
    forgetRefused("", { ...refused, server });
    assert.equal(get(ACCOUNT), null, server);
    assert.deepEqual(get(keysOf()), { cat: "her-key" });
  }
});

describe("a password changed in one tab, which puts the others out", () => {
  const ann = { server: "http://here", handle: "ann" };
  const old = { ...ann, key: "old-key", method: "SignIn" };
  const seat = { ...ann, key: "old-key", roomId: "RB-1", reconnectToken: "token" };
  const before = () => {
    put(ACCOUNT, ann);
    put(keysOf(), { ann: "old-key", cat: "her-key" });
    put("riftbound.web.session", seat, sessionStorage);
  };
  const changed = () => {
    assert.deepEqual(get(ACCOUNT), ann);
    assert.deepEqual(get(keysOf()), { ann: "new-key", cat: "her-key" });
    // The tab that changed it is in the same room as before, and gets back there with the new key.
    assert.deepEqual(JSON.parse(sessionStorage.getItem("riftbound.web.session")), { ...seat, key: "new-key" });
    assert.deepEqual(heldSeat(""), { ...old, key: "new-key" });
  };

  test("the new key is saved a moment after another tab was put out, or a moment before: it stays", async () => {
    before();
    const other = forgetPutOut("", old);
    await sleep(100);
    // Two tabs see each other's writes a moment late: were it forgotten at once, one would undo what the other did.
    assert.equal(get(keysOf()).ann, "old-key");
    saveChanged("", ann, "new-key");
    await other;
    changed();
    await forgetPutOut("", old);
    changed();
  });

  test("the answer comes only after the other tab took the login off this device: it is put back", async () => {
    before();
    await forgetPutOut("", old);
    assert.equal(get(ACCOUNT), null);
    assert.deepEqual(get(keysOf()), { cat: "her-key" });
    saveChanged("", ann, "new-key");
    changed();
  });

  test("a device signed in to another account since stays with that one", async () => {
    before();
    put(ACCOUNT, { ...ann, handle: "cat" });
    await forgetPutOut("", old);
    saveChanged("", ann, "new-key");
    assert.equal(get(ACCOUNT).handle, "cat");
    assert.deepEqual(get(keysOf()), { ann: "new-key", cat: "her-key" });
  });
});

test("a password typed by hand is kept at once, though the room this tab goes back to turns out to be gone", () => {
  // It was changed on another device, so this one has dropped the old key; the tab still has its room.
  const login = { server: "http://here", handle: "ann", key: "new-key" };
  const room = { roomId: "RB-1", reconnectToken: "token" };
  const old = { ...login, key: "old-key", ...room };
  const page = new GameClient();
  const signedIn = (typed) => {
    localStorage.removeItem(ACCOUNT);
    put(keysOf(), { cat: "her-key" });
    put("riftbound.web.session", old, sessionStorage);
    assert.deepEqual(keepLogin("", login, old, typed), room);
    assert.ok(page.hasResumableRoom());
    page.forgetRoom();
    return heldSeat("");
  };
  assert.deepEqual(signedIn(true), { ...login, method: "Authenticate" });
  assert.deepEqual(get(keysOf()), { cat: "her-key", ann: "new-key" });
  // A page that gets in by itself has the device's key; it never puts one back that another tab has dropped since.
  assert.equal(signedIn(false), null);
  // The same server written another way is no other one.
  for (const server of ["http://here/", "HTTP://Here", "http://here:80"]) assert.deepEqual(keepLogin("", login, { ...old, server }, true), room, server);
  // Another name's room is not this one's, nor is one of another server.
  assert.equal(keepLogin("", login, { ...old, handle: "cat" }, true), null);
  for (const server of ["http://there", "http://here:5088", "https://here", "here"]) assert.equal(keepLogin("", login, { ...old, server }, true), null, server);
  assert.equal(page.hasResumableRoom(), false);
});

test("back to a match, the device's own account signs in; any other name shows its key; signed out, neither", () => {
  const seat = { server: "http://here", handle: "ann", key: "her-key" };
  put("riftbound.web.session", { ...seat, roomId: "RB-1", reconnectToken: "token" }, sessionStorage);
  put(keysOf(), { ann: "her-key", cat: "cats-key" });
  put(ACCOUNT, { server: "http://here", handle: "ann" });
  assert.deepEqual(heldSeat(""), { ...seat, method: "SignIn" });
  put(ACCOUNT, { server: "http://HERE/", handle: "ann" });
  assert.deepEqual(heldSeat(""), { ...seat, method: "SignIn" });
  put(ACCOUNT, { server: "http://there", handle: "ann" });
  assert.deepEqual(heldSeat(""), { ...seat, method: "Authenticate" });
  put(ACCOUNT, { server: "http://here", handle: "cat" });
  assert.deepEqual(heldSeat(""), { ...seat, method: "Authenticate" });
  localStorage.removeItem(ACCOUNT);
  assert.deepEqual(heldSeat(""), { ...seat, method: "Authenticate" });
  put(keysOf(), { cat: "cats-key" });
  assert.equal(heldSeat(""), null);
});
