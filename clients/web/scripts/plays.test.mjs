// Run from clients/web with node --test scripts/plays.test.mjs. Vite resolves the app's TypeScript imports.
// The game's plays, as they come in live and as the history brings them back after a dropped connection.
import { strict as assert } from "node:assert";
import { test } from "node:test";
import { runnerImport } from "vite";

const { playsFromHistory, recordPlays, settlePlays } = (await runnerImport("./src/game/plays.ts", { configFile: false })).module;

const board = (step, turnNumber = 3) => ({ turnNumber, timing: { roomStatus: "IN_PROGRESS", phase: "MAIN", turnPlayerId: "甲" }, rewindTargets: Array.from({ length: step }, (_, i) => ({ step: i + 1 })) });
const played = (cardNo) => ({ kind: "CARD_PLAYED", payload: { playerId: "甲", cardNo } });
const batch = (step, ...events) => ({ position: { gameNumber: 1, step, previousStep: step - 1, turnNumber: 3, turnPlayerId: "甲", nextTurnNumber: 3, nextTurnPlayerId: "甲" }, events });
const list = (plays) => plays.records.map((r) => [r.cards[0], r.step]);

test("a play told live, then brought by the history, then settled by the snapshot is one play", () => {
  // The connection is back: the new step's own message comes first, the history after it, the board last.
  let plays = recordPlays(settlePlays(null, board(1)), [played("B")], board(1), 2);
  plays = playsFromHistory([batch(1, played("A")), batch(2, played("B"))], plays, board(1));
  assert.deepEqual(list(plays), [["A", 1], ["B", 2]]);
  assert.deepEqual(list(settlePlays(plays, board(2))), [["A", 1], ["B", 2]]);
});

test("a play newer than the history stays", () => {
  let plays = recordPlays(settlePlays(null, board(1)), [played("C")], board(1), 3);
  plays = playsFromHistory([batch(1, played("A")), batch(2, played("B"))], plays, board(1));
  assert.deepEqual(list(settlePlays(plays, board(3))), [["A", 1], ["B", 2], ["C", 3]]);
});

test("two steps told before one snapshot each keep their own", () => {
  let plays = recordPlays(settlePlays(null, board(1)), [played("B")], board(1), 2);
  plays = recordPlays(plays, [played("C")], board(1), 3);
  plays = settlePlays(plays, board(3));
  assert.deepEqual(list(plays), [["B", 2], ["C", 3]]);
  // Back to before the second.
  plays = settlePlays(recordPlays(plays, [{ kind: "MATCH_REWOUND", payload: { targetStep: 3 } }], board(3), 4), board(4));
  assert.deepEqual(list(plays), [["B", 2]]);
});
