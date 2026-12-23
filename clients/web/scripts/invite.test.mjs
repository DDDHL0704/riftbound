// Run from clients/web with node --test scripts/invite.test.mjs.
// Invitations to a sealed table and opening the last one again: what is sent, and what each player reads.
import { strict as assert } from "node:assert";
import { createRequire } from "node:module";
import { test } from "node:test";
import { runnerImport } from "vite";

const stored = new Map();
const store = { getItem: (k) => stored.get(k) ?? null, setItem: (k, v) => void stored.set(k, String(v)), removeItem: (k) => void stored.delete(k) };
Object.assign(globalThis, {
  window: globalThis,
  document: { querySelector: () => null, documentElement: { dataset: {} }, addEventListener() {}, removeEventListener() {} },
  location: new URL("http://127.0.0.1/"),
  localStorage: store,
  sessionStorage: store,
  addEventListener() {},
  removeEventListener() {},
});
// Drawing to text asks each shared value for its state on a server; the page's have only the one.
const require = createRequire(import.meta.url);
const React = require("react");
const { useSyncExternalStore } = React;
React.useSyncExternalStore = (subscribe, get) => useSyncExternalStore(subscribe, get, get);
const { renderToStaticMarkup } = require("react-dom/server");

const both = {
  name: "both",
  resolveId: (id) => (id === "virtual:both" ? "\0both" : null),
  load: (id) =>
    id === "\0both"
      ? 'export { SocialPanel, InviteNotice, bothInLobby } from "/src/ui/Social.tsx"; export { client } from "/src/net/client.ts"; export * from "/src/game/invite.ts"; export * from "/src/game/sealed.ts";'
      : null,
};
const page = (await runnerImport("virtual:both", { configFile: false, plugins: [both] })).module;
const { SocialPanel, InviteNotice, bothInLobby, client, lastTable, lastWatch, rememberWatch, sealedForm, sealedSetup, sealedTerms } = page;

const SETS = [
  { setCode: "OGN", name: "起源" },
  { setCode: "SFD", name: "铸魂" },
  { setCode: "UNL", name: "破限" },
];
/** The line without the spaces that keep a count and its 包 together. */
const plain = (text) => text.replaceAll("\u00a0", " ");
const inviteTerms = (options, nameOf) => plain(page.inviteTerms(options, nameOf));
const nameOf = (code) => SETS.find((s) => s.setCode === code)?.name ?? code;

const SETUPS = {
  one: { mixed: false, packs: [{ setCode: "SFD", count: 6 }], bestOf: 3 },
  more: { mixed: false, packs: [{ setCode: "SFD", count: 8 }], bestOf: 1 },
  mix: { mixed: true, packs: [{ setCode: "OGN", count: 4 }, { setCode: "UNL", count: 3 }], bestOf: 1 },
  draft: { mixed: false, packs: [], bestOf: 3, draftSets: ["UNL", "UNL", "UNL", "UNL"] },
  draftMix: { mixed: true, packs: [], bestOf: 3, draftSets: ["OGN", "SFD", "OGN", "UNL"] },
};

test("each kind of sealed setup is sent as the server takes it for a new room", () => {
  assert.deepEqual(sealedTerms(SETUPS.one), { format: "sealed", bestOf: 3, setCode: "SFD" });
  assert.deepEqual(sealedTerms(SETUPS.more), { format: "sealed", bestOf: 1, setCode: null, packs: [{ setCode: "SFD", count: 8 }] });
  assert.deepEqual(sealedTerms(SETUPS.mix), { format: "sealed", bestOf: 1, setCode: null, packs: SETUPS.mix.packs });
  assert.deepEqual(sealedTerms(SETUPS.draft), { format: "sealed", bestOf: 3, twoPlayerDraft: true, setCode: "UNL" });
  assert.deepEqual(sealedTerms(SETUPS.draftMix), { format: "sealed", bestOf: 3, twoPlayerDraft: true, draftSets: SETUPS.draftMix.draftSets });
});

test("the options start from the last setup and add up to the same one", () => {
  for (const [kind, setup] of Object.entries(SETUPS)) assert.deepEqual(sealedSetup(sealedForm(SETS, setup), SETS), setup, kind);
  assert.deepEqual(sealedSetup(sealedForm(SETS, null), SETS), { mixed: false, packs: [{ setCode: "OGN", count: 6 }], bestOf: 1 });
  // What the last setup did not use starts from the defaults: six packs over the first two sets.
  assert.deepEqual(sealedSetup({ ...sealedForm(SETS, SETUPS.one), mixing: true }, SETS).packs, [{ setCode: "OGN", count: 3 }, { setCode: "SFD", count: 3 }]);
});

test("options that cannot open a room add up to nothing", () => {
  const mix = (packs) => sealedSetup({ ...sealedForm(SETS, null), mixing: true, mix: packs }, SETS);
  assert.equal(mix({ OGN: 5 }), null);
  assert.equal(mix({ OGN: 7, SFD: 6 }), null);
  assert.equal(sealedSetup(sealedForm([], null), []), null);
});

test("the terms say all that was proposed", () => {
  assert.equal(inviteTerms({ openingRule: "STANDARD", bestOf: 1, allowSpectators: true, format: "constructed" }, nameOf), "标准开局，单局");
  assert.equal(inviteTerms({ openingRule: "S5_CITY_MODE1", bestOf: 3, allowSpectators: false, format: "constructed" }, nameOf), "城市赛 · 后手多抽，三局两胜，不可观战");
  assert.equal(inviteTerms({ ...sealedTerms(SETUPS.one), allowSpectators: true }, nameOf), "现开，铸魂 6 包，三局两胜，可观战");
  assert.equal(inviteTerms({ ...sealedTerms(SETUPS.mix), allowSpectators: false }, nameOf), "现开，起源 4 包 + 破限 3 包，单局，不可观战");
  assert.equal(inviteTerms({ ...sealedTerms(SETUPS.draft), allowSpectators: true }, nameOf), "两人轮抽，破限 4 包，三局两胜，可观战");
  assert.equal(inviteTerms({ ...sealedTerms(SETUPS.draftMix), allowSpectators: true }, nameOf), "两人轮抽，起源 → 铸魂 → 起源 → 破限，三局两胜，可观战");
});

const row = (mode, more = {}) => ({ mode, opponent: "乙", settings: { openingRule: "STANDARD", bestOf: 1, allowSpectators: true, format: "constructed" }, ...more });

test("the last table is the newest match against a person", () => {
  assert.equal(lastTable([row("practice", { opponent: "电脑" }), row("friend", { opponent: "丙" }), row("friend")], null).handle, "丙");
  assert.equal(lastTable([row("practice")], null), null);
  // A match kept before the settings were: nothing older stands in for it.
  assert.equal(lastTable([row("friend", { settings: undefined }), row("friend")], null), null);
});

test("only a room a player opened says whether it may be watched; elsewhere the player's own last choice counts", () => {
  const watched = (mode, watch) => lastTable([row(mode)], watch).options.allowSpectators;
  for (const mode of ["friend", "sealed", "draft"]) for (const watch of [true, false, null]) assert.equal(watched(mode, watch), true, mode);
  for (const mode of ["quick", "ranked", "tournament"]) assert.deepEqual([true, false, null].map((watch) => watched(mode, watch)), [true, false, false], mode);
  const shut = { bestOf: 3, format: "sealed", setCode: "OGN", allowSpectators: false };
  for (const mode of ["sealed", "draft"]) assert.equal(lastTable([row(mode, { settings: shut })], true).options.allowSpectators, false, mode);
});

test("the last choice about watching is kept per account", () => {
  assert.equal(lastWatch("s", "甲"), null);
  rememberWatch("s", "甲", false);
  assert.equal(lastWatch("s", "甲"), false);
  assert.equal(lastWatch("s", "乙"), null);
});

const player = (handle, status) => ({ handle, status, tier: "青铜", rating: 1000 });
const again = { handle: "乙", options: { ...sealedTerms(SETUPS.one), allowSpectators: true } };
const panel = (state) =>
  plain(renderToStaticMarkup(
    React.createElement(SocialPanel, {
      state: { ...client.state, phase: "lobby", handle: "甲", friends: null, online: [player("甲", "LOBBY"), player("丙", "LOBBY"), player("乙", "LOBBY")], ...state },
      onOpen() {},
      onTalk() {},
      onChat() {},
      talking: null,
      chatOpen: false,
      unread: 0,
      sets: SETS,
      again,
    }),
  ));
const offers = (state) => /再开一桌/.test(panel(state));

test("the last opponent leads the list with the table to open again", () => {
  const html = panel({});
  assert.match(html, /现开，铸魂 6 包，三局两胜，可观战<\/span><button[^>]*>再开一桌/);
  assert.equal(html.indexOf("乙") < html.indexOf("丙"), true);
  assert.equal(html.match(/再开一桌/g).length, 1);
});

test("the table is offered only while both players are in the lobby", () => {
  const me = player("甲", "LOBBY");
  for (const status of ["WAITING", "MATCHMAKING", "BUSY", "IN_MATCH"]) assert.equal(offers({ online: [me, player("乙", status)] }), false, status);
  assert.equal(offers({ online: [me] }), false);
  assert.equal(offers({ online: [player("甲", "IN_MATCH"), player("乙", "LOBBY")] }), false);
  assert.equal(offers({ phase: "matchmaking" }), false);
  // An account hidden from the online list does not find itself there.
  assert.equal(offers({ online: [player("乙", "LOBBY")] }), true);
});

test("a friend's table is offered while neither list has them elsewhere", () => {
  const friends = (status) => [{ ...player("乙", status), unread: 0 }];
  assert.equal(offers({ friends: friends("LOBBY") }), true);
  assert.equal(offers({ friends: friends("IN_MATCH") }), false);
  // Just sat down at a table: the online list has it, the friend list is still to be read again.
  assert.equal(offers({ friends: friends("LOBBY"), online: [player("甲", "LOBBY"), player("乙", "IN_MATCH")] }), false);
  // Hidden from the online list, they are in the friend list alone; gone, in neither.
  const hidden = { phase: "lobby", handle: "甲", online: [player("甲", "LOBBY")] };
  assert.equal(bothInLobby({ ...hidden, friends: friends("LOBBY") }, "乙"), true);
  assert.equal(bothInLobby({ ...hidden, friends: friends("BUSY") }, "乙"), false);
  assert.equal(bothInLobby({ ...hidden, friends: friends("OFFLINE") }, "乙"), false);
  assert.equal(bothInLobby({ ...hidden, friends: [] }, "乙"), false);
});

test("an invited player reads the sealed terms before answering", () => {
  const invite = { inviteId: "1", from: "乙", deadline: Date.now() + 30_000, options: { openingRule: "STANDARD", ...sealedTerms(SETUPS.mix), allowSpectators: false } };
  const html = plain(renderToStaticMarkup(React.createElement(InviteNotice, { state: { ...client.state, invites: [invite] } })));
  // The sets' names are read once the card is up; their codes stand in until then.
  assert.match(html, /现开，OGN 4 包 \+ UNL 3 包，单局，不可观战/);
});
