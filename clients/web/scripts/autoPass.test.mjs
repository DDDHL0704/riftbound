// Run from clients/web with node --test scripts/autoPass.test.mjs.
// Passing for a player who has nothing to respond with: the table's own hook, run by React in a component that draws nothing.
import { strict as assert } from "node:assert";
import { afterEach, beforeEach, mock, test } from "node:test";
import { createElement, useState } from "react";
import { flushSync } from "react-dom";
import { createRoot } from "react-dom/client";
import { createServer } from "vite";

const deaf = { addEventListener() {}, removeEventListener() {} };
Object.assign(globalThis, deaf, {
  window: globalThis,
  document: { ...deaf, documentElement: { dataset: {} }, body: {}, querySelector: () => null },
  location: new URL("http://127.0.0.1/"),
  HTMLIFrameElement: class {},
});
const vite = await createServer({ configFile: false, appType: "custom", server: { middlewareMode: true, hmr: false, ws: false }, optimizeDeps: { noDiscovery: true }, logLevel: "error" });
const { useAutoPass } = await vite.ssrLoadModule("/src/ui/table/hooks.ts");
const { client } = await vite.ssrLoadModule("/src/net/client.ts");
await vite.close();

const asked = (promptId) => ({ promptId, actionable: true, view: { type: "STACK_PRIORITY" }, candidates: [{ action: "PASS_PRIORITY", enabled: true }] });
const request = { requestStep: 9, requesterPlayerId: "opp", targetStep: 4 };

let change, sent, root, left;
const Table = () => {
  const [now, set] = useState({ snapshot: {}, prompt: null, pending: false });
  change = (more) => {
    client.state = { ...client.state, ...more };
    flushSync(() => set((was) => ({ ...was, ...more })));
  };
  left = useAutoPass(true, now.snapshot, now.prompt, false, now.pending);
  return null;
};
let answer;
beforeEach(() => {
  sent = [];
  client.state = { ...client.state, snapshot: {}, prompt: null, pending: false };
  answer = { accepted: true };
  client.submit = async (cmd) => (sent.push(cmd.cmdType), answer);
  mock.timers.enable({ apis: ["setTimeout"] });
  root = createRoot({ nodeType: 1, tagName: "DIV", ownerDocument: deaf, ...deaf });
  flushSync(() => root.render(createElement(Table)));
});
afterEach(() => {
  flushSync(() => root.unmount());
  mock.timers.reset();
});

test("with nothing to respond with it passes after a beat", () => {
  change({ prompt: asked("P1") });
  mock.timers.tick(600);
  assert.deepEqual(sent, []);
  mock.timers.tick(200);
  assert.deepEqual(sent, ["PASS_PRIORITY"]);
});

test("it holds while a rewind waits for its answer, and passes once that is given", () => {
  change({ prompt: asked("P1"), snapshot: { rewindRequest: request } });
  mock.timers.tick(5000);
  assert.deepEqual(sent, []);
  // Refused or taken back: the same window is open again, under a new prompt.
  change({ snapshot: { rewindRequest: null } });
  change({ prompt: asked("P2") });
  mock.timers.tick(800);
  assert.deepEqual(sent, ["PASS_PRIORITY"]);
});

test("a request that comes in during the beat stops it", () => {
  change({ prompt: asked("P1") });
  mock.timers.tick(500);
  change({ snapshot: { rewindRequest: request } });
  change({ prompt: asked("P2") });
  mock.timers.tick(5000);
  assert.deepEqual(sent, []);
});

test("a prompt that offers an answer to a rewind holds it as well, though the snapshot does not say so yet", () => {
  const offers = (...actions) => actions.map((action) => ({ action, requestStep: 9 }));
  for (const rewindCandidates of [offers("ACCEPT_REWIND", "REJECT_REWIND"), offers("CANCEL_REWIND")]) {
    change({ prompt: { ...asked("P1"), rewindCandidates } });
    mock.timers.tick(5000);
    assert.deepEqual(sent, []);
  }
  change({ prompt: { ...asked("P2"), rewindCandidates: offers("REQUEST_REWIND") } });
  mock.timers.tick(800);
  assert.deepEqual(sent, ["PASS_PRIORITY"], "the offer to ask for one holds nothing");
});

test("while a command is on its way the beat waits, and starts once that is answered", () => {
  // The answer to a refused rewind comes in after the new prompt it led to.
  change({ pending: true });
  change({ prompt: asked("P1") });
  mock.timers.tick(5000);
  assert.deepEqual(sent, []);
  change({ pending: false });
  mock.timers.tick(600);
  assert.deepEqual(sent, []);
  mock.timers.tick(200);
  assert.deepEqual(sent, ["PASS_PRIORITY"]);
});

test("a prompt is passed once, whatever became of the pass, until it is sent again", () => {
  change({ prompt: asked("P1") });
  mock.timers.tick(800);
  for (let i = 0; i < 3; i++) {
    change({ pending: true });
    change({ pending: false });
    mock.timers.tick(5000);
  }
  assert.deepEqual(sent, ["PASS_PRIORITY"]);
  // Back after a dropped connection the server asks the same again.
  change({ prompt: asked("P1") });
  mock.timers.tick(800);
  assert.deepEqual(sent, ["PASS_PRIORITY", "PASS_PRIORITY"]);
});

test("a pass that does not go through is left to the player, until the next prompt", async () => {
  const settle = async () => {
    for (let i = 0; i < 3; i++) await new Promise((drawn) => setImmediate(drawn));
  };
  // Turned down by the server, or never taken: too many commands in a short time.
  for (const [i, none] of [{ accepted: false }, null].entries()) {
    answer = none;
    change({ prompt: asked(`P${i}`) });
    assert.equal(left, false);
    mock.timers.tick(800);
    await settle();
    assert.equal(left, true);
  }
  answer = { accepted: true };
  change({ prompt: asked("P2") });
  assert.equal(left, false);
  mock.timers.tick(800);
  await settle();
  assert.equal(left, false);
  assert.equal(sent.length, 3);
});

test("a pass cut off before its answer is not taken as turned down: the prompt that comes back is passed anew", async () => {
  answer = undefined;
  change({ prompt: asked("P1") });
  mock.timers.tick(800);
  for (let i = 0; i < 3; i++) await new Promise((drawn) => setImmediate(drawn));
  assert.equal(left, false);
  answer = { accepted: true };
  change({ prompt: asked("P1") });
  mock.timers.tick(800);
  assert.deepEqual(sent, ["PASS_PRIORITY", "PASS_PRIORITY"]);
});

test("a command tells a connection that went from a server that turned it away", async () => {
  const { submit } = Object.getPrototypeOf(client);
  const failing = (message) => {
    client.connection = { invoke: async () => Promise.reject(new Error(message)) };
    return submit.call(client, { cmdType: "PASS_PRIORITY" }, undefined, true);
  };
  assert.equal(await failing("Invocation canceled due to the underlying connection being closed."), undefined);
  assert.equal(await failing("WebSocket closed with status code: 1006 (no reason given)."), undefined);
  assert.equal(await failing("An unexpected error occurred invoking 'SubmitIntent' on the server. HubException: RATE_LIMITED:3"), null);
  client.connection = null;
});
