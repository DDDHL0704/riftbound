// Run from clients/web with node --test scripts/profile.test.mjs. Vite resolves the app's TypeScript imports.
import { strict as assert } from "node:assert";
import { createRequire } from "node:module";
import { test } from "node:test";
import { runnerImport } from "vite";

const { module: profile } = await runnerImport("./src/game/profile.ts", { configFile: false });

// What the match rows need of a browser, and of React to be drawn to text.
const store = { getItem: () => null, setItem() {}, removeItem() {} };
Object.assign(globalThis, {
  window: globalThis,
  document: { querySelector: () => null, documentElement: { dataset: {} }, addEventListener() {}, removeEventListener() {} },
  location: new URL("http://game.example/"),
  localStorage: store,
  sessionStorage: store,
  addEventListener() {},
  removeEventListener() {},
});
const require = createRequire(import.meta.url);
const React = require("react");
const { useSyncExternalStore } = React;
React.useSyncExternalStore = (subscribe, get) => useSyncExternalStore(subscribe, get, get);
const { renderToStaticMarkup } = require("react-dom/server");
const { module: { MatchRow } } = await runnerImport("./src/ui/Profile.tsx", { configFile: false });

// Newest first, as GET /players/{handle}/matches lists them.
const match = (won, extra = {}) => ({ roomId: `R${Math.random()}`, finishedAtUtc: "2026-12-20T10:00:00Z", mode: "ranked", won, ratingDelta: null, ...extra });

test("the form reads oldest to newest and leaves out voided matches", () => {
  const list = [match(true, { roomId: "c" }), match(false, { roomId: "v", voided: true }), match(false, { roomId: "b" }), match(true, { roomId: "a" })];
  assert.deepEqual(profile.form(list, 2).map((m) => m.roomId), ["b", "c"]);
});

test("a voided match says so in place of its result and shows no rating", () => {
  const row = (extra) => renderToStaticMarkup(React.createElement(MatchRow, { m: match(true, { ratingDelta: 18, opponent: "对手", ...extra }) }));
  assert.match(row({}), /<span class="records__win">胜<\/span>.*\+18/);
  assert.match(row({ voided: true }), /<span class="muted">作废<\/span>/);
  assert.doesNotMatch(row({ voided: true }), /胜|18|records__(win|loss)/);
});

test("the picker opens on each legend once, by name", () => {
  const cards = {
    "OGN·247/298": { name: "卡莎", category: "传奇", image: "a.png" },
    "OGN·247a/298": { name: "卡莎", category: "传奇", image: "b.png" },
    "OGN·001/298": { name: "阿狸", category: "传奇", image: "c.png" },
    "OGN·002/298": { name: "无图传奇", category: "传奇" },
    "OGN·010/298": { name: "火球", category: "法术", image: "d.png" },
  };
  assert.deepEqual(profile.avatarChoices(cards, ""), [
    ["OGN·247/298", "卡莎"],
    ["OGN·001/298", "阿狸"],
  ].sort(([, a], [, b]) => a.localeCompare(b, "zh-Hans-CN")));
});

test("typing searches every card with art, by name or number", () => {
  const cards = {
    "OGN·010/298": { name: "火球术", category: "法术", image: "d.png" },
    "UNL-020/219": { name: "火焰巨兽", category: "单位", image: "e.png" },
    "UNL-021/219": { name: "冰霜巨兽", category: "单位", image: "f.png" },
    "UNL-022/219": { name: "火把", category: "装备" },
  };
  assert.deepEqual(profile.avatarChoices(cards, " 火 ").map(([no]) => no).sort(), ["OGN·010/298", "UNL-020/219"]);
  assert.deepEqual(profile.avatarChoices(cards, "unl-021").map(([no]) => no), ["UNL-021/219"]);
  assert.deepEqual(profile.avatarChoices(cards, "没有这张"), []);
});

test("the ladder has its room in the lobby once a ranked match was played, this season or before", () => {
  const season = { id: "2026-12", wins: 0, losses: 0, winRate: 0 };
  const sealed = { mode: "sealed", matches: 27, wins: 14 };
  assert.equal(profile.hasRanked({ season, modes: [sealed] }), false);
  assert.equal(profile.hasRanked({ season: { ...season, losses: 1 }, modes: [sealed] }), true);
  assert.equal(profile.hasRanked({ season, modes: [sealed, { mode: "ranked", matches: 3, wins: 1 }] }), true);
});
