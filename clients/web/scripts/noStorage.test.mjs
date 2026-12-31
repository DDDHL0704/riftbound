// Run from clients/web with node --test scripts/noStorage.test.mjs.
// The lobby, and the room it leads to, in a browser that refuses to touch its storage at all, not only to write to it.
import { strict as assert } from "node:assert";
import { test } from "node:test";
import { createElement } from "react";
import { flushSync } from "react-dom";
import { createRoot } from "react-dom/client";
import { runnerImport } from "vite";

const DECKS = ["A", "B"].map((id) => ({
  id, name: id, description: "", legendCardNo: `${id}-L`, championCardNo: `${id}-C`, mainDeck: Array(40).fill(`${id}-C`), runeDeck: Array(12).fill(`${id}-R`), battlefields: [`${id}-F`], sideboard: [],
}));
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
  fetch: async (url) => (String(url).endsWith("/decks/preconstructed") ? Response.json(DECKS) : Promise.reject(new Error("no server"))),
});
Object.defineProperties(globalThis, { localStorage: refused, sessionStorage: refused });
const both = {
  name: "both",
  resolveId: (id) => (id === "virtual:both" ? "\0both" : null),
  load: (id) => (id === "\0both" ? 'export { LobbyScreen, SetupScreen } from "/src/ui/Lobby.tsx"; export { client } from "/src/net/client.ts";' : null),
};
const { LobbyScreen, SetupScreen, client } = (await runnerImport("virtual:both", { configFile: false, plugins: [both] })).module;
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

test("a best-of-three between friends takes the deck picked in the lobby, not the first of the list", async (t) => {
  const settle = async () => {
    for (let turn = 0; turn < 5; turn++) await new Promise((r) => setTimeout(r, 2));
  };
  let drawn;
  const show = (screen, props) => {
    const root = createRoot({ nodeType: 1, tagName: "DIV", ownerDocument: deaf, ...deaf });
    flushSync(() => root.render(createElement(() => ((drawn = screen(props)), null))));
    return () => flushSync(() => root.unmount());
  };
  const state = { ...client.state, handle: "ann", phase: "lobby" };
  let close = show(LobbyScreen, { state });
  t.after(() => close());
  await settle();
  flushSync(() => within(drawn).find((x) => x.props.role === "tab" && x.props.id === "mode-friend").props.onClick());
  const list = () => within(drawn).find((x) => x.type.name === "DeckGrid");
  if (!list()) flushSync(() => within(drawn).find((x) => x.type === "button" && x.props.children === "换一套").props.onClick());
  flushSync(() => list().props.onPick("B"));
  close();
  const sent = [];
  t.mock.method(client, "submit", async (command) => (sent.push(command), { accepted: true }));
  const snapshot = { tick: 1, bestOf: 3, openingRule: "STANDARD", players: { ann: { id: "ann" } }, timing: { roomStatus: "SEATING" } };
  const prompt = { promptId: "p", candidates: [{ action: "SUBMIT_DECK", enabled: true }] };
  close = show(SetupScreen, { state: { ...state, phase: "room", roomId: "RB-1" }, snapshot, prompt });
  await settle();
  assert.deepEqual(sent.map((c) => [c.cmdType, c.legendCardNo]), [["SUBMIT_DECK", "B-L"]]);
});
