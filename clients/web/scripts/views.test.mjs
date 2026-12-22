// Run from clients/web with node --test scripts/views.test.mjs. Vite resolves the app's TypeScript imports.
import { strict as assert } from "node:assert";
import { test } from "node:test";
import { runnerImport } from "vite";

const { module: views } = await runnerImport("./src/net/views.ts", { configFile: false });
const shown = (roomId, tick, promptTick = tick) => ({ roomId, snapshot: tick === null ? null : { tick }, prompt: promptTick === null ? null : { snapshotTick: promptTick } });

test("a prompt that comes in after a newer board or a newer prompt is dropped", () => {
  // Both players act at once: the second result's board and prompt first, then the first one's prompt.
  assert.equal(views.isCurrent("RB-1", 8, shown("RB-1", 9)), false);
  // The newer board is here, its prompt not yet: the older one in between is dropped, the board's own taken.
  assert.equal(views.isCurrent("RB-1", 8, shown("RB-1", 9, 7)), false);
  assert.equal(views.isCurrent("RB-1", 9, shown("RB-1", 9, 7)), true);
});

test("a prompt sent again at the same tick is taken", () => {
  assert.equal(views.isCurrent("RB-1", 9, shown("RB-1", 9)), true);
});

test("a new room starts from low ticks, and what the old one still sends never counts", () => {
  const entered = shown("RB-2", null);
  assert.equal(views.isCurrent("RB-1", 200, entered), false);
  assert.equal(views.isCurrent("RB-2", 2, entered), true);
  // Back in the lobby there is no room to take views for.
  assert.equal(views.isCurrent("RB-1", 200, shown("", null)), false);
  // A number typed in small letters is the same room.
  assert.equal(views.isCurrent("RB-2", 2, shown("rb-2", null)), true);
});
