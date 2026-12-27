// Run from clients/web with node --test scripts/matchDeck.test.mjs.
import { strict as assert } from "node:assert";
import { test } from "node:test";
import { runnerImport } from "vite";

const items = new Map();
globalThis.localStorage = { getItem: (k) => items.get(k) ?? null, setItem: (k, v) => void items.set(k, String(v)) };
const { module: { deckSignature, sameAsSubmitted, sameCards, saveMatchDeck, saveRegisteredDeck } } = await runnerImport("./src/game/matchDeck.ts", { configFile: false });

const DECK = { legendCardNo: "L", championCardNo: "A", mainDeck: ["A", "妮蔻", "U"], runeDeck: ["R"], battlefields: ["F"] };
const [one, other] = [["UNL·183/219"], ["UNL·185/219"]].map((additionalLegendCardNos) => ({ ...DECK, additionalLegendCardNos }));

test("a deck with other additional legends is not the one that was submitted", () => {
  saveMatchDeck("RB-1", "甲", { cmdType: "SUBMIT_DECK", ...one });
  assert.equal(sameAsSubmitted("RB-1", "甲", one), true);
  assert.equal(sameAsSubmitted("RB-1", "甲", other), false);
  assert.equal(sameAsSubmitted("RB-1", "甲", DECK), false);
  // The order they were chosen in changes nothing.
  const [ab, ba] = [["B", "C"], ["C", "B"]].map((additionalLegendCardNos) => ({ ...DECK, additionalLegendCardNos }));
  saveMatchDeck("RB-1", "甲", ab);
  assert.equal(sameAsSubmitted("RB-1", "甲", ba), true);
});

test("the server's copy of the deck brings its additional legends along", () => {
  saveRegisteredDeck("RB-2", "甲", other);
  assert.equal(sameAsSubmitted("RB-2", "甲", other), true);
  assert.equal(sameAsSubmitted("RB-2", "甲", one), false);
  // A deck without any may leave the list out or say there is none.
  saveRegisteredDeck("RB-2", "甲", { ...DECK, additionalLegendCardNos: null });
  assert.equal(sameAsSubmitted("RB-2", "甲", { ...DECK, additionalLegendCardNos: [] }), true);
  assert.equal(sameCards(DECK, { ...DECK, additionalLegendCardNos: null }), true);
});

test("a deck kept from before the additional legends were does not count as changed for them", () => {
  items.set("riftbound.web.matchDeck.RB-3.甲", JSON.stringify(DECK));
  assert.equal(sameAsSubmitted("RB-3", "甲", one), true);
  assert.equal(sameAsSubmitted("RB-3", "甲", { ...one, mainDeck: ["A", "妮蔻"] }), false);
  assert.equal(sameAsSubmitted("RB-3", "甲", { ...one, legendCardNo: "M" }), false);
  // An empty list says there were none.
  items.set("riftbound.web.matchDeck.RB-3.甲", JSON.stringify({ ...DECK, additionalLegendCardNos: [] }));
  assert.equal(sameAsSubmitted("RB-3", "甲", one), false);
  assert.equal(sameAsSubmitted("RB-3", "甲", DECK), true);
});

test("a note about a deck is over once its additional legends change", () => {
  assert.notEqual(deckSignature({ id: "d", ...one }), deckSignature({ id: "d", ...other }));
});
