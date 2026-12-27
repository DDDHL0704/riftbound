// Run from clients/web with node --test scripts/watch.test.mjs. Vite resolves the app's TypeScript imports.
import { strict as assert } from "node:assert";
import { test } from "node:test";
import { runnerImport } from "vite";

const { module: watch } = await runnerImport("./src/game/watch.ts", { configFile: false });

const frame = (seq, events = [`e${seq}`]) => ({ seq, events });
const msg = (seq, { reset = false, watchId = "w1", events } = {}) => ({ roomId: "RB-1", watchId, seq, reset, frame: frame(seq, events ?? (reset ? [] : [`e${seq}`])) });
const take = (w, m, answer = false) => watch.takeFrame(w, m, (f) => f.events, answer);

test("the join's answer starts the watch; following frames add their events", () => {
  let { watch: w } = take(watch.startWatch(), msg(0, { reset: true }), true);
  ({ watch: w } = take(w, msg(1)));
  ({ watch: w } = take(w, msg(2)));
  assert.equal(w.seq, 2);
  assert.equal(w.frame.seq, 2);
  assert.deepEqual(w.events, ["e1", "e2"]);
});

test("frames pushed before the answer wait for it, then only the newer ones are taken", () => {
  let w = watch.startWatch();
  ({ watch: w } = take(w, msg(4)));
  ({ watch: w } = take(w, msg(3)));
  ({ watch: w } = take(w, msg(2, { watchId: "old" })));
  assert.equal(w.frame, null);
  const step = take(w, msg(3, { reset: true }), true);
  assert.equal(step.sync, false);
  assert.equal(step.watch.seq, 4);
  assert.deepEqual(step.watch.events, ["e4"]);
});

test("an old or repeated seq changes nothing", () => {
  let { watch: w } = take(watch.startWatch(), msg(5, { reset: true }), true);
  ({ watch: w } = take(w, msg(6)));
  const again = take(w, msg(6, { events: ["other"] }));
  assert.equal(again.watch, w);
  assert.equal(take(w, msg(2)).watch, w);
});

test("a reset replaces the board and starts the record again, even past a gap", () => {
  let { watch: w } = take(watch.startWatch(), msg(0, { reset: true }), true);
  ({ watch: w } = take(w, msg(1)));
  const step = take(w, msg(9, { reset: true }));
  assert.equal(step.sync, false);
  assert.equal(step.watch.seq, 9);
  assert.deepEqual(step.watch.events, []);
});

test("a gap asks for a sync, holds what follows and takes it after the answer", () => {
  let { watch: w } = take(watch.startWatch(), msg(0, { reset: true }), true);
  const gap = take(w, msg(3));
  assert.equal(gap.sync, true);
  w = gap.watch;
  assert.equal(w.seq, 0);
  ({ watch: w } = take(w, msg(4)));
  ({ watch: w } = take(w, msg(5)));
  const answered = take(w, msg(4, { reset: true }), true);
  assert.equal(answered.sync, false);
  assert.equal(answered.watch.seq, 5);
  assert.deepEqual(answered.watch.events, ["e5"]);
});

test("a sync answer older than the board shown is dropped, and the held frames still go on", () => {
  let { watch: w } = take(watch.startWatch(), msg(0, { reset: true }), true);
  ({ watch: w } = take(w, msg(1)));
  w = take(w, msg(4)).watch;
  const answered = take(w, msg(1, { reset: true }), true);
  assert.equal(answered.watch.seq, 1);
  assert.equal(answered.sync, true, "frame 4 still leaves a gap after 1, so another sync is asked");
  assert.equal(answered.watch.syncing, true);
  assert.deepEqual(answered.watch.held.map((m) => m.seq), [4]);
});

test("the record keeps the latest lines only", () => {
  let { watch: w } = take(watch.startWatch(), msg(0, { reset: true }), true);
  for (let s = 1; s <= watch.WATCH_EVENTS + 5; s++) w = take(w, msg(s)).watch;
  assert.equal(w.events.length, watch.WATCH_EVENTS);
  assert.equal(w.events.at(-1), `e${watch.WATCH_EVENTS + 5}`);
});

test("word that the watch has ended waits for the join's answer to say which watch is ours", () => {
  let w = watch.endedEarly(watch.startWatch(), "old", "replaced");
  ({ watch: w } = take(w, msg(1)));
  assert.equal(watch.endOf(w, "w1"), undefined);
  w = watch.endedEarly(w, "w1", "revoked");
  assert.equal(watch.endOf(w, "w1"), "revoked");
  // A finished match still shows its last board, the frames held until now included.
  assert.equal(take(w, msg(0, { reset: true }), true).watch.frame.seq, 1);
  // Joining again starts anew.
  assert.equal(watch.endOf(watch.startWatch(), "w1"), undefined);
});
