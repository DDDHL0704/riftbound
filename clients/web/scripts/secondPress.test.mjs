// Run from clients/web with node --test scripts/secondPress.test.mjs.
// The second press asked for before something is given up (ending the turn with cards left, going on without a free play):
// the table's own hook, run by React in a component that draws nothing.
import { strict as assert } from "node:assert";
import { beforeEach, mock, test } from "node:test";
import { createElement, useState } from "react";
import { flushSync } from "react-dom";
import { createRoot } from "react-dom/client";
import { runnerImport } from "vite";

const deaf = { addEventListener() {}, removeEventListener() {} };
Object.assign(globalThis, deaf, {
  window: globalThis,
  document: { ...deaf, documentElement: { dataset: {} }, body: {}, querySelector: () => null },
  location: new URL("http://127.0.0.1/"),
  HTMLIFrameElement: class {},
});
const { useSecondPress } = (await runnerImport("./src/ui/table/hooks.ts", { configFile: false })).module;

let button, change, runs;
const Table = () => {
  const [{ guard, moment }, set] = useState({ guard: true, moment: "P1|false|false" });
  // What the hook puts back after a change is drawn a moment later.
  change = async (more) => {
    flushSync(() => set((now) => ({ ...now, ...more })));
    await new Promise((r) => setTimeout(r, 5));
  };
  button = useSecondPress(guard, moment, () => runs.push(moment));
  return null;
};
const press = () => flushSync(() => button.press());
beforeEach(() => {
  runs = [];
  flushSync(() => createRoot({ nodeType: 1, tagName: "DIV", ownerDocument: deaf, ...deaf }).render(createElement(Table)));
});

test("the first press asks, the second one does it", () => {
  press();
  assert.deepEqual([button.armed, runs.length], [true, 0]);
  press();
  assert.deepEqual([button.armed, runs.length], [false, 1]);
});

test("with nothing to lose the first press does it", async () => {
  await change({ guard: false });
  press();
  assert.deepEqual([button.armed, runs.length], [false, 1]);
});

test("a card taken up and put back in between makes the next press ask again", async () => {
  press();
  await change({ moment: "P1|false|true" });
  assert.equal(button.armed, false);
  await change({ moment: "P1|false|false" });
  press();
  assert.deepEqual([button.armed, runs.length], [true, 0]);
});

test("after a second press that did not go through, the next one asks again", async () => {
  press();
  press();
  // Refused, or never sent as the connection is down: the prompt is the same one.
  press();
  assert.deepEqual([button.armed, runs.length], [true, 1]);
  // So it is after any other command that was refused in between.
  await change({ moment: "P1|true|false" });
  await change({ moment: "P1|false|false" });
  press();
  assert.deepEqual([button.armed, runs.length], [true, 1]);
});

test("a new prompt, Esc and a few seconds put it back", async () => {
  press();
  await change({ moment: "P2|false|false" });
  assert.equal(button.armed, false);
  press();
  flushSync(() => button.disarm());
  assert.equal(button.armed, false);
  mock.timers.enable({ apis: ["setTimeout"] });
  press();
  mock.timers.tick(3900);
  assert.equal(button.armed, true);
  flushSync(() => mock.timers.tick(200));
  assert.equal(button.armed, false);
  mock.timers.reset();
  assert.equal(runs.length, 0);
});
