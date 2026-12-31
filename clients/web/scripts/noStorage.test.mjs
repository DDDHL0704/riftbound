// Run from clients/web with node --test scripts/noStorage.test.mjs.
// The lobby in a browser that refuses to touch its storage at all, not only to write to it.
import { strict as assert } from "node:assert";
import { test } from "node:test";
import { createElement } from "react";
import { flushSync } from "react-dom";
import { createRoot } from "react-dom/client";
import { runnerImport } from "vite";

const deaf = { addEventListener() {}, removeEventListener() {} };
const refused = {
  configurable: true,
  get() {
    throw new Error("SecurityError");
  },
};
Object.assign(globalThis, deaf, {
  window: globalThis,
  document: { ...deaf, querySelector: () => null, documentElement: { dataset: {}, style: { setProperty() {} } }, body: { nodeType: 1 } },
  location: new URL("http://127.0.0.1/"),
  matchMedia: () => ({ ...deaf, matches: false }),
  HTMLIFrameElement: class {},
  fetch: () => Promise.reject(new Error("no server")),
});
Object.defineProperties(globalThis, { localStorage: refused, sessionStorage: refused });
const both = {
  name: "both",
  resolveId: (id) => (id === "virtual:both" ? "\0both" : null),
  load: (id) => (id === "\0both" ? 'export { LobbyScreen } from "/src/ui/Lobby.tsx"; export { client } from "/src/net/client.ts";' : null),
};
const { LobbyScreen, client } = (await runnerImport("virtual:both", { configFile: false, plugins: [both] })).module;
const within = (x) => (Array.isArray(x) ? x.flatMap(within) : x?.props ? [x, ...within(x.props.children)] : []);

test("the lobby opens on quick play, and a way to play picked there is kept while the page is open", (t) => {
  let drawn, close;
  t.after(() => close());
  const draw = () => {
    const root = createRoot({ nodeType: 1, tagName: "DIV", ownerDocument: deaf, ...deaf });
    const Page = () => ((drawn = LobbyScreen({ state: { ...client.state, handle: "ann", phase: "lobby" } })), null);
    flushSync(() => root.render(createElement(Page)));
    return () => flushSync(() => root.unmount());
  };
  const tab = (id) => within(drawn).find((x) => x.props.role === "tab" && x.props.id === `mode-${id}`).props;
  close = draw();
  assert.equal(tab("quick")["aria-selected"], true);
  flushSync(() => tab("friend").onClick());
  assert.equal(tab("friend")["aria-selected"], true);
  close();
  close = draw();
  assert.equal(tab("friend")["aria-selected"], true);
});
