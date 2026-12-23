// Run from clients/web with node --test scripts/pointCue.test.mjs. Vite resolves the app's TypeScript imports.
// The match-point call sounds in two steps, half a second after the point: what a rewind or the end still keeps silent.
import { strict as assert } from "node:assert";
import { test } from "node:test";
import { runnerImport } from "vite";

/** Every node and every parameter in one: only the notes' own times are kept. */
const node = () => new Proxy({}, { get: (of, key) => (key in of ? of[key] : key === "connect" ? (next) => next : /(At|To)[A-Z]\w*$/.test(key) ? () => {} : (of[key] = node())), set: (of, key, value) => ((of[key] = value), true) });
const notes = [];
let now = 0;
globalThis.AudioContext = class {
  state = "running";
  sampleRate = 8000;
  destination = node();
  get currentTime() {
    return now;
  }
  createBuffer = (_channels, length) => ({ getChannelData: () => new Float32Array(length) });
  createGain = node;
  createConvolver = node;
  createDynamicsCompressor = node;
  createOscillator = () => {
    const note = {};
    notes.push(note);
    return Object.assign(node(), { start: (at) => (note.start = at), stop: (at = now) => (note.stop = at) });
  };
};
Object.assign(globalThis, { document: { hidden: false } });
const { cue, dropPointCue } = (await runnerImport("./src/game/sound.ts", { configFile: false })).module;

/** The moments after the point at which a note of the call begins, once the game goes back `at` seconds after it. */
const heard = (at) => {
  notes.length = 0;
  const point = (now += 10);
  cue("point");
  now = point + at;
  dropPointCue();
  return [...new Set(notes.filter((n) => n.stop > n.start).map((n) => Math.round((n.start - point) * 1000)))].sort((a, b) => a - b);
};

test("before the call it stays silent, between its two notes the second one does", () => {
  assert.deepEqual(heard(0.3), []);
  assert.deepEqual(heard(0.58), [500]);
  assert.deepEqual(heard(0.7), [500, 660]);
});
