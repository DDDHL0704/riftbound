// Run from clients/web with node --test scripts/privacy.test.mjs.
// The settings the page shows, as a read, a save and the word of another tab come in out of order.
import { strict as assert } from "node:assert";
import { createRequire } from "node:module";
import { test } from "node:test";
import { runnerImport } from "vite";

const { module: { askPrivacy, privacyArrived, privacyOf } } = await runnerImport("./src/net/privacy.ts", { configFile: false });
const { renderToStaticMarkup } = createRequire(import.meta.url)("react-dom/server");
const { createElement } = createRequire(import.meta.url)("react");
const { module: { Seg } } = await runnerImport("./src/ui/Pickers.tsx", { configFile: false });

const from = (invitesFrom) => ({ friendsMaySpectate: true, invitesFrom, showInOnlineList: true });
const now = (handle) => privacyOf(handle)?.invitesFrom;

test("a change that came in while the settings were being read stays", () => {
  const read = askPrivacy("甲");
  assert.equal(privacyOf("甲"), null);
  privacyArrived("甲", from("friends"));
  read(from("all"));
  assert.equal(now("甲"), "friends");
  // Read again, after a drop say, they count.
  askPrivacy("甲")(from("all"));
  assert.equal(now("甲"), "all");
});

test("of two answers the one asked for last counts, whichever comes in last", () => {
  const [first, second] = [askPrivacy("甲"), askPrivacy("甲")];
  second(from("friends"));
  first(from("all"));
  assert.equal(now("甲"), "friends");
  const [third, fourth] = [askPrivacy("甲"), askPrivacy("甲")];
  third(from("all"));
  assert.equal(now("甲"), "all");
  fourth(from("friends"));
  assert.equal(now("甲"), "friends");
});

test("a save's own answer does not undo what another tab saved right after it", () => {
  const saved = askPrivacy("甲");
  privacyArrived("甲", from("friends"));
  privacyArrived("甲", from("all"));
  saved(from("friends"));
  assert.equal(now("甲"), "all");
});

test("another account's settings are not this one's", () => {
  privacyArrived("乙", from("friends"));
  assert.equal(privacyOf("甲"), null);
});

test("options that cannot be changed now are off for the keyboard too", () => {
  const drawn = (disabled) => renderToStaticMarkup(createElement(Seg, { label: "谁能邀请我", value: "all", options: [["all", "所有人"], ["friends", "只有好友"]], disabled, onChange() {} }));
  assert.equal(drawn(true).match(/<button[^>]* disabled=""/g).length, 2);
  assert.doesNotMatch(drawn(false), /disabled/);
});
