// Run from clients/web with node --test scripts/replay.test.mjs.
import { strict as assert } from "node:assert";
import { test } from "node:test";
import { runnerImport } from "vite";

const { module: { frameStore, replayText } } = await runnerImport("./src/game/replay.ts", { configFile: false });

const settle = () => new Promise((r) => setTimeout(r, 0));
const frame = (i) => ({ gameNumber: 1, phase: "playing", wins: null, snapshot: null, events: [{ kind: "STEP", description: `第 ${i} 步`, payload: {} }] });

/** A server whose pages hold up to `cut` frames (the server may cut a page short); every read is recorded. */
function server(count, { cut = 8, fail = null } = {}) {
  const reads = [];
  const read = async (from, limit) => {
    reads.push(`${from}+${limit}`);
    if (fail?.(from)) throw { status: 429, code: "RATE_LIMITED", retryAfter: 1 };
    const n = Math.min(limit, cut, count - from);
    return { frames: Array.from({ length: n }, (_, k) => ({ index: from + k, frame: frame(from + k) })), nextFrom: from + n < count ? from + n : null };
  };
  return { reads, read };
}

test("the frame on screen comes with its page, then the next page ahead, never the whole game", async () => {
  const s = server(40);
  const store = frameStore(40, s.read);
  store.want(0);
  await settle();
  assert.deepEqual(s.reads, ["0+4", "4+4"]);
  assert.equal(store.frame(3).events[0].description, "第 3 步");
  // Stepping within what is held reads nothing more until the next page is the one ahead.
  store.want(1);
  store.want(3);
  await settle();
  assert.deepEqual(s.reads, ["0+4", "4+4"]);
  store.want(4);
  await settle();
  assert.deepEqual(s.reads, ["0+4", "4+4", "8+4"]);
});

test("seeking far ahead reads from there; stepping back reads the page that ends at the frame", async () => {
  const s = server(80);
  const store = frameStore(80, s.read);
  store.want(50);
  await settle();
  assert.deepEqual(s.reads, ["50+4", "54+4"]);
  // The record after the jump starts at the jump.
  assert.deepEqual(store.upTo(52).map((f) => f.index), [50, 51, 52]);
  store.want(49);
  await settle();
  assert.deepEqual(s.reads.slice(2), ["46+4"]);
});

test("a page cut short leaves its missing frames to be read again", async () => {
  const s = server(10, { cut: 2 });
  const store = frameStore(10, s.read);
  store.want(0);
  await settle();
  // Each read brings two; the next one starts where the last stopped, until a page ahead of frame 0 is held.
  assert.deepEqual(s.reads, ["0+4", "2+4", "4+4"]);
  assert.equal(store.frame(4).events[0].description, "第 4 步");
  assert.equal(store.frame(6), undefined);
});

test("the last page asks only for the frames left", async () => {
  const s = server(6);
  const store = frameStore(6, s.read);
  store.want(0);
  await settle();
  assert.deepEqual(s.reads, ["0+4", "4+2"]);
  assert.equal(store.upTo(5).length, 6);
});

test("a failed read is kept until retried, and nothing is read meanwhile", async () => {
  let busy = true;
  const s = server(20, { fail: () => busy });
  const store = frameStore(20, s.read);
  store.want(0);
  await settle();
  assert.equal(store.failure().status, 429);
  store.want(0);
  await settle();
  assert.deepEqual(s.reads, ["0+4"]);
  busy = false;
  store.retry();
  await settle();
  assert.equal(store.failure(), null);
  assert.deepEqual(s.reads, ["0+4", "0+4", "4+4"]);
});

const names = { "a-UNIT-1": "「提莫」", "b-UNIT-2": "「盖伦」", "a-BF-1": "「团结圣坛」" };
const card = (id) => names[id] ?? "一张牌";
const ev = (kind, payload, description = "标签") => ({ kind, description, payload });

test("record lines say who did what to which card, from the payload", () => {
  assert.equal(replayText(ev("CARD_PLAYED", { playerId: "a", sourceObjectId: "a-UNIT-1" }), card), "a 打出 「提莫」");
  assert.equal(replayText(ev("DAMAGE_APPLIED", { damage: 3, sourceObjectId: "a-UNIT-1", targetObjectId: "b-UNIT-2" }), card), "「提莫」 对 「盖伦」 造成 3 点伤害");
  assert.equal(replayText(ev("UNIT_MOVED_TO_BATTLEFIELD", { targetObjectId: "a-UNIT-1", battlefieldObjectId: "a-BF-1" }), card), "「提莫」 进入战场 「团结圣坛」");
  assert.equal(replayText(ev("SCORE_GAINED", { playerId: "b", amount: 1 }), card), "b 获得 1 分");
  assert.equal(replayText(ev("CARD_DRAWN", { playerId: "a", count: 2 }), card), "a 抽 2 张牌");
});

test("a card this player could not see stays unnamed; refreshes drop out; a new turn names its player", () => {
  assert.equal(replayText(ev("CARD_PLAYED", { playerId: "b", sourceObjectId: "b-HAND-9" }), card), "b 打出 一张牌");
  assert.equal(replayText(ev("GAME_UPDATED", {}), card), null);
  assert.equal(replayText(ev("TURN_PLAYER_ADVANCED", { turnNumber: 2 }), card, "b"), "回合推进至 b");
  // A kind without its own wording keeps the server's label, with its player and card.
  assert.equal(replayText(ev("BATTLE_DECLARED", { playerId: "a" }, "战斗开始"), card), "a 战斗开始");
});
