// Run from clients/web with node --test scripts/direct.test.mjs.
// A conversation with a friend over a dropped connection: what was sent meanwhile is read again before it counts as read.
import { strict as assert } from "node:assert";
import { beforeEach, test } from "node:test";
import * as signalR from "@microsoft/signalr";
import { createElement } from "react";
import { flushSync } from "react-dom";
import { createRoot } from "react-dom/client";
import { runnerImport } from "vite";

const deaf = { addEventListener() {}, removeEventListener() {} };
const store = () => {
  const items = new Map();
  return { getItem: (k) => items.get(k) ?? null, setItem: (k, v) => void items.set(k, String(v)), removeItem: (k) => void items.delete(k) };
};
Object.assign(globalThis, deaf, {
  window: globalThis,
  document: { ...deaf, querySelector: () => null, documentElement: { dataset: {}, style: { setProperty() {} } }, body: { nodeType: 1 } },
  localStorage: store(),
  sessionStorage: store(),
  location: new URL("http://127.0.0.1/"),
  HTMLIFrameElement: class {},
  fetch: () => Promise.reject(new Error("no server")),
});
const both = {
  name: "both",
  resolveId: (id) => (id === "virtual:both" ? "\0both" : null),
  load: (id) => (id === "\0both" ? 'export { DirectChat } from "/src/ui/Social.tsx"; export { client } from "/src/net/client.ts";' : null),
};
const { DirectChat, client } = (await runnerImport("virtual:both", { configFile: false, plugins: [both] })).module;

const settle = async () => {
  for (let turn = 0; turn < 5; turn++) await new Promise((r) => setTimeout(r, 2));
};
const within = (x) => (Array.isArray(x) ? x.flatMap(within) : x?.props ? [x, ...within(x.props.children)] : []);

/** The server: bob's conversation with ann, and how much of it she has not read. */
let said, unread, broken, hub;
/** While `slow`, the pages asked for, each with its answer as of then: they come in when let go, in any order. */
let slow = null;
const say = (text, live = true) => {
  const message = { messageId: said.length + 1, from: "bob", to: "ann", text, sentAtUtc: "2026-12-30T00:00:00Z" };
  said.push(message);
  unread++;
  if (live) hub.heard.get("DirectMessage")(message);
};
const answers = {
  Authenticate: () => ({ authenticated: true }),
  ListFriends: () => ({ friends: [{ handle: "bob", status: "LOBBY", unread }] }),
  ListFriendRequests: () => ({ incoming: [], outgoing: [] }),
  GetDirectMessages: (_handle, before, limit) => {
    if (broken) return Promise.reject(new Error("An unexpected error occurred invoking 'GetDirectMessages' on the server."));
    const older = said.filter((m) => before == null || m.messageId < before);
    const messages = older.slice(-limit);
    const page = { messages, nextBeforeMessageId: older.length > limit ? messages[0].messageId : null };
    return slow ? new Promise((come) => slow.push({ before, come: () => come(page) })) : page;
  },
  MarkDirectMessagesRead: () => (unread = 0),
};
signalR.HubConnectionBuilder.prototype.build = () => hub;

/** The conversation with bob on ann's screen. */
function open() {
  let drawn;
  const root = createRoot({ nodeType: 1, tagName: "DIV", ownerDocument: deaf, ...deaf });
  const Page = ({ state }) => ((drawn = DirectChat({ state, friend: state.friends.find((f) => f.handle === "bob"), sets: [], onOpen() {}, onBack() {} })), null);
  const draw = () => client.state.friends && root.render(createElement(Page, { state: client.state }));
  draw();
  const off = client.subscribe(draw);
  return {
    lines: () => within(drawn).filter((x) => x.type === "li" && x.props.title).map((x) => x.props.children.at(-1)),
    older: () => within(drawn).find((x) => x.props.className === "dm__older")?.props,
    failed: () => within(drawn).find((x) => x.type.name === "LoadFailed")?.props,
    close: () => (off(), flushSync(() => root.unmount())),
  };
}
const drop = () => hub.drop();
const back = async () => {
  await hub.back();
  await settle();
};
const known = () => client.state.friends.find((f) => f.handle === "bob").unread;

beforeEach(async () => {
  said = [];
  unread = 0;
  broken = false;
  slow = null;
  hub = {
    heard: new Map(),
    on: (name, hear) => hub.heard.set(name, hear),
    onreconnecting: (hear) => (hub.drop = hear),
    onreconnected: (hear) => (hub.back = hear),
    onclose() {},
    start: async () => {},
    stop: async () => {},
    invoke: async (method, ...args) => answers[method]?.(...args) ?? null,
  };
  sessionStorage.setItem("riftbound.web.session", JSON.stringify({ server: "http://127.0.0.1:5088", handle: "ann", key: "k" }));
  localStorage.setItem("riftbound.web.keys", JSON.stringify({ ann: "k" }));
  await client.resume();
  client.set({ conversations: {} });
  await settle();
});

test("what a friend sent while the connection was down is there once it is back, in order and once, and only then read", async () => {
  say("一");
  const chat = open();
  await settle();
  assert.deepEqual([chat.lines(), unread], [["一"], 0]);
  drop();
  say("二", false);
  say("三", false);
  broken = true;
  await back();
  // Not read: the lines are not here, so the count stays, and there is a way to ask again.
  assert.deepEqual([chat.lines(), unread, known()], [["一"], 2, 2]);
  broken = false;
  chat.failed().onRetry();
  await settle();
  assert.deepEqual([chat.lines(), unread, known(), chat.failed()], [["一", "二", "三"], 0, 0, undefined]);
  say("四");
  await settle();
  assert.deepEqual([chat.lines(), unread], [["一", "二", "三", "四"], 0]);
  chat.close();
});

test("a conversation closed before the drop is read again when it is opened next", async () => {
  say("一");
  let chat = open();
  await settle();
  chat.close();
  drop();
  say("二", false);
  await back();
  assert.equal(known(), 1);
  // One that comes by itself afterwards does not hide that there is one missing before it.
  say("三");
  chat = open();
  await settle();
  assert.deepEqual([chat.lines(), unread], [["一", "二", "三"], 0]);
  chat.close();
});

test("after more messages than a page holds none is left out in between, and the older ones can still be asked for", async () => {
  for (let i = 1; i <= 3; i++) say(`前 ${i}`, false);
  const chat = open();
  await settle();
  drop();
  for (let i = 1; i <= 60; i++) say(`后 ${i}`, false);
  await back();
  assert.deepEqual([chat.lines().length, chat.lines()[0], chat.lines().at(-1)], [50, "后 11", "后 60"]);
  await client.loadDirect("bob", true);
  await settle();
  assert.deepEqual([chat.lines().length, chat.lines()[0], client.state.conversations.bob.before], [63, "前 1", null]);
  chat.close();
});

test("older messages are not asked for until what a drop missed is here, so none is left out for good", async () => {
  for (let i = 1; i <= 100; i++) say(`${i}`, false);
  const chat = open();
  await settle();
  drop();
  for (let i = 101; i <= 160; i++) say(`${i}`, false);
  slow = [];
  await back();
  assert.equal(chat.older().disabled, true);
  void client.loadDirect("bob", true);
  await settle();
  for (const page of slow.splice(0)) page.come();
  await settle();
  // Asked for twice at once, the same page is read once.
  while (chat.older()) {
    assert.equal(chat.older().disabled, false);
    chat.older().onClick();
    chat.older().onClick();
    assert.equal(slow.length, 1);
    slow.pop().come();
    await settle();
  }
  assert.deepEqual(chat.lines(), Array.from({ length: 160 }, (_, i) => `${i + 1}`));
  chat.close();
});

test("a message that comes in while the conversation is read for the first time is there with the rest, once", async () => {
  say("一", false);
  slow = [];
  const chat = open();
  await settle();
  say("二");
  say("三");
  await settle();
  slow.pop().come();
  await settle();
  assert.deepEqual([chat.lines(), unread], [["一", "二", "三"], 0]);
  chat.close();
  // The page may have it already.
  client.set({ conversations: {} });
  const again = open();
  await settle();
  hub.heard.get("DirectMessage")(said[2]);
  slow.pop().come();
  await settle();
  assert.deepEqual(again.lines(), ["一", "二", "三"]);
  again.close();
});

test("a conversation that could not be read the first time says so, and keeps its count", async () => {
  say("一");
  broken = true;
  const chat = open();
  await settle();
  assert.ok(chat.failed());
  assert.equal(unread, 1);
  broken = false;
  chat.failed().onRetry();
  await settle();
  assert.deepEqual([chat.lines(), unread, chat.failed()], [["一"], 0, undefined]);
  chat.close();
});
