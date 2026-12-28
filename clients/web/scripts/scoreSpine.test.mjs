// Run from clients/web with node --test scripts/scoreSpine.test.mjs. Vite resolves the app's TypeScript imports.
import { strict as assert } from "node:assert";
import { test } from "node:test";
import { createElement } from "react";
import { renderToStaticMarkup } from "react-dom/server";
import { runnerImport } from "vite";

// The score column is drawn without a browser: loading it only asks for the page's address, script tag and pointer.
Object.assign(globalThis, { window: globalThis, addEventListener() {}, document: { documentElement: { dataset: {} }, querySelector: () => null, addEventListener() {} }, location: new URL("http://127.0.0.1/") });
const { ScoreSpine } = (await runnerImport("./src/ui/Zones.tsx", { configFile: false })).module;

/** What a screen reader says of it. */
const said = (me, opp, point, goal = 8) =>
  renderToStaticMarkup(createElement(ScoreSpine, { me: { id: "me", score: me }, opp: { id: "opp", score: opp }, goal, point })).match(/aria-label="([^"]*)"/)[1];

test("the score column says what wins: the goal, and once a player is there only the next point", () => {
  assert.equal(said(3, 5, []), "比分：你 3，对手 5，先到 8 分获胜");
  assert.equal(said(7, 5, ["me"]), "比分：你 7，对手 5，先到 8 分获胜；你再得 1 分就赢");
  assert.equal(said(8, 8, ["me", "opp"]), "比分：你 8，对手 8；谁再得 1 分谁赢");
  assert.equal(said(8, 8, ["me", "opp"], 9), "比分：你 8，对手 8，先到 9 分获胜；谁再得 1 分谁赢");
  assert.equal(said(6, 8, []), "比分：你 6，对手 8", "it was won");
});
