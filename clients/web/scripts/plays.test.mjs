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

const back = (to) => ({ kind: "MATCH_REWOUND", payload: { targetStep: to } });

test("a rewind told live stays when an older history comes after it", () => {
  const read = [batch(1, played("A")), batch(2, played("B")), batch(3, played("C"))];
  let plays = recordPlays(settlePlays(null, board(3)), [back(3)], board(3), 4);
  plays = playsFromHistory(read, plays, board(3));
  assert.deepEqual(list(plays), [["A", 1], ["B", 2]]);
  assert.deepEqual(list(settlePlays(plays, board(4))), [["A", 1], ["B", 2]]);
  // And back again to before that rewind, on the branch it left.
  plays = settlePlays(recordPlays(settlePlays(plays, board(4)), [back(4)], board(4), 5), board(5));
  assert.deepEqual(list(plays), [["A", 1], ["B", 2], ["C", 3]]);
});

test("the plays are those of the way back through each step's previous one, wherever the history ends and the live steps begin", () => {
  let seed = 1;
  const random = (n) => (seed = (seed * 48271) % 2147483647) % n;
  for (let game = 0; game < 200; game++) {
    // As the server numbers them: a rewind stands where the step before its target stood.
    const steps = [];
    for (let step = 1; step <= 12; step++) {
      const to = step > 1 && random(3) === 0 ? 1 + random(step - 1) : null;
      const { position, events } = batch(step, to ? back(to) : played(`${step}`));
      steps.push({ position: { ...position, previousStep: (to ?? step) - 1 }, events });
    }
    const expected = [];
    for (let b = steps.at(-1); b; b = steps[b.position.previousStep - 1]) if (b.events[0].kind === "CARD_PLAYED") expected.unshift(b.position.step);
    for (let head = 1; head <= steps.length; head++)
      for (let live = 0; live <= head; live++) {
        // Steps up to `head` are read from the history, those after `live` came in by themselves before it.
        let plays = settlePlays(null, board(live));
        for (const b of steps.slice(live)) plays = recordPlays(plays, b.events, board(live), b.position.step);
        plays = playsFromHistory(steps.slice(0, head), plays, board(live));
        assert.deepEqual(plays.records.map((r) => r.step), expected);
      }
  }
});
