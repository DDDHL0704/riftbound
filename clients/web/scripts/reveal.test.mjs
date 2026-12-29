// Run from clients/web with node --test scripts/reveal.test.mjs. The events are in the server's own words.
import { strict as assert } from "node:assert";
import { test } from "node:test";
import { runnerImport } from "vite";

const { revealedCards } = (await runnerImport("./src/game/reveal.ts", { configFile: false })).module;
const event = (kind, payload, objectRefs) => ({ kind, description: "", payload: { playerId: "甲", ...payload }, objectRefs });

test("a hand shown is read at the table and, by its bare numbers, when watched", () => {
  const shown = [{ objectId: "H1", role: "展示", cardNo: "OGN·219/298" }, { objectId: "H2", role: "展示", cardNo: "OGN·010/298" }];
  assert.deepEqual(revealedCards(event("HAND_REVEALED", {}, [{ objectId: "S", role: "来源", cardNo: "UNL-139/219" }, ...shown])), ["OGN·219/298", "OGN·010/298"]);
  assert.deepEqual(revealedCards(event("HAND_REVEALED", { sourceObjectId: "S", revealedCardNos: ["OGN·010/298", "OGN·219/298"] }, [{ objectId: "S", role: "来源", cardNo: "UNL-139/219" }])), ["OGN·010/298", "OGN·219/298"]);
});

test("a card shown from the deck counts, also when watched and gone to a hand since; a standby card that turns over does not", () => {
  assert.deepEqual(revealedCards(event("CARD_REVEALED", { sourceObjectId: "S", objectId: "D1", cardNo: "OGN·010/298" })), ["OGN·010/298"]);
  assert.deepEqual(revealedCards(event("CARD_REVEALED", { sourceObjectId: "S", revealedCardNos: ["OGN·010/298"] })), ["OGN·010/298"]);
  assert.deepEqual(revealedCards(event("CARD_REVEALED", { sourceObjectId: "S", battlefieldObjectId: "F", revealedCardNos: ["OGN·213/298"] })), []);
  assert.deepEqual(revealedCards(event("CARD_REVEALED", { sourceObjectId: "S", battlefieldObjectId: "F", cardNo: "OGN·213/298" }, [{ objectId: "S", role: "展示", cardNo: "OGN·213/298" }])), []);
});
