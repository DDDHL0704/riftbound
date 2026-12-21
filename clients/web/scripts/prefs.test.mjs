// Run from clients/web with node --test scripts/prefs.test.mjs.
import { strict as assert } from "node:assert";
import { test } from "node:test";
import { runnerImport } from "vite";

// What this browser already remembers, from before the settings page.
const stored = new Map([
  ["riftbound.web.autoPass", "off"],
  ["riftbound.web.endTurnCheck", "yes"],
  ["riftbound.web.motion", "sideways"],
]);
globalThis.localStorage = {
  getItem: (k) => stored.get(k) ?? null,
  setItem: (k, v) => void stored.set(k, String(v)),
};

const { module: prefs } = await runnerImport("./src/game/prefs.ts", { configFile: false });

test("a switch stays on unless it was turned off, as before", () => {
  assert.equal(prefs.switchPreference("riftbound.web.autoPass").get(), false);
  assert.equal(prefs.switchPreference("riftbound.web.endTurnCheck").get(), true);
  assert.equal(prefs.switchPreference("riftbound.web.never-set").get(), true);
});

test("a choice outside the allowed ones reads as the default", () => {
  const speed = prefs.choicePreference("riftbound.web.motion", "normal", ["normal", "fast", "off"]);
  assert.equal(speed.get(), "normal");
  let told = 0;
  speed.subscribe(() => told++);
  speed.set("fast");
  assert.equal(speed.get(), "fast");
  assert.equal(stored.get("riftbound.web.motion"), "fast");
  assert.equal(told, 1);
});

test("the friends' alert rides on the tab alert", () => {
  assert.equal(prefs.friendOnlineAlertOn(), true);
  prefs.setTabAlert(false);
  assert.equal(prefs.friendOnlineAlertOn(), false);
  prefs.setTabAlert(true);
  prefs.setFriendOnlineAlert(false);
  assert.equal(prefs.friendOnlineAlertOn(), false);
  assert.equal(stored.get("riftbound.web.friendOnlineAlert"), "off");
});
