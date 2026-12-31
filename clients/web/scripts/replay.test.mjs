// Run from clients/web with node --test scripts/replay.test.mjs.
import { strict as assert } from "node:assert";
import { test } from "node:test";
import { runnerImport } from "vite";

const { module: { frameLines, FRAMES_HELD, frameStore, passing, playFrom, winnerOf } } = await runnerImport("./src/game/replay.ts", { configFile: false });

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
  assert.deepEqual(store.upTo(52).map((l) => l.text), ["第 50 步", "第 51 步", "第 52 步"]);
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

test("watching a long replay through holds only the boards around the one shown, and makes each line of its record once", async () => {
  const count = 400, made = new Map();
  const s = server(count);
  const store = frameStore(count, async (from, limit) => {
    const page = await s.read(from, limit);
    for (const f of page.frames) {
      const { events } = f.frame;
      Object.defineProperty(f.frame, "events", { get: () => (made.set(f.index, (made.get(f.index) ?? 0) + 1), events) });
    }
    return page;
  });
  const boards = () => Array.from({ length: count }, (_, i) => i).filter((i) => store.frame(i)).length;
  let most = 0;
  for (let i = 0; i < count; i++) {
    store.want(i);
    await settle();
    assert.equal(store.upTo(i).length, i + 1);
    most = Math.max(most, boards());
  }
  assert.ok(most <= 2 * FRAMES_HELD + 1, `${most} boards`);
  assert.equal(made.size, count);
  assert.ok(Math.max(...made.values()) <= 2, `one frame's events were read ${Math.max(...made.values())} times`);
  const record = store.upTo(count - 1);
  assert.equal(store.upTo(count - 1), record, "the same list while nothing is added to it");
  // Back at the start the boards are read again, and the lines are the ones they were.
  store.want(0);
  await settle();
  assert.ok(store.frame(0) && store.frame(3) && !store.frame(count - 1));
  assert.deepEqual(store.upTo(3).map((l) => l.id), record.slice(0, 4).map((l) => l.id));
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

test("with the network out the frame wanted is read once it is back, by itself or on moving elsewhere", async () => {
  let out = false;
  const read = server(80).read;
  // What Replay.tsx makes of a call that got no answer.
  const store = frameStore(80, async (from, limit) => (out ? Promise.reject({ status: 0, code: null, retryAfter: null }) : read(from, limit)));
  store.want(0);
  await settle();
  out = true;
  store.want(40);
  await settle();
  assert.ok(passing(store.failedAt(40)), "waited out, not told");
  // Moving asks at once, and still finds nobody.
  store.want(50);
  await settle();
  assert.equal(store.failedAt(40), null);
  assert.ok(passing(store.failedAt(50)));
  out = false;
  store.retry();
  await settle();
  assert.equal(store.failure(), null);
  assert.equal(store.frame(50).events[0].description, "第 50 步");
  out = true;
  store.want(20);
  await settle();
  out = false;
  store.want(30);
  await settle();
  assert.equal(store.frame(30).events[0].description, "第 30 步");
});

test("a page that failed to come ahead of time is no failure of the frame on screen, and is asked for on reaching it", async () => {
  let broken = true;
  const read = server(20).read;
  const store = frameStore(20, async (from, limit) => (broken && from === 4 ? Promise.reject({ status: 500, code: null, retryAfter: null }) : read(from, limit)));
  store.want(0);
  await settle();
  assert.equal(store.frame(3).events[0].description, "第 3 步");
  assert.equal(store.failedAt(0), null);
  assert.equal(store.failedAt(4).status, 500);
  assert.equal(passing(store.failedAt(4)), false);
  broken = false;
  store.want(4);
  await settle();
  assert.equal(store.failedAt(4), null);
  assert.equal(store.frame(4).events[0].description, "第 4 步");
});

test("a page the viewer has left behind can fail without holding up the one they are at", async () => {
  let fail;
  const read = server(80).read;
  const store = frameStore(80, (from, limit) => (from === 0 ? new Promise((_, reject) => (fail = reject)) : read(from, limit)));
  store.want(0);
  store.want(40);
  await settle();
  fail({ status: 500, code: null, retryAfter: null });
  await settle();
  assert.equal(store.failure(), null);
  store.want(44);
  await settle();
  assert.equal(store.frame(48).events[0].description, "第 48 步");
});

test("the pause a busy server asked for holds for every frame, however far the viewer moves", async () => {
  let answer = null;
  const { reads, read } = server(80);
  const store = frameStore(80, async (from, limit) => {
    const page = await read(from, limit);
    return answer ? Promise.reject(answer) : page;
  });
  store.want(0);
  await settle();
  for (const status of [429, 503]) {
    answer = { status, code: null, retryAfter: 5 };
    reads.length = 0;
    store.want(40);
    // Left behind while it was on its way, the page says so all the same.
    store.want(60);
    await settle();
    const asked = reads.length;
    for (const at of [20, 70, 30]) {
      store.want(at);
      await settle();
    }
    assert.equal(reads.length, asked);
    assert.equal(store.failure().status, status);
    answer = null;
    // The pause is over: the frame wanted last is read.
    store.retry();
    await settle();
    assert.equal(store.failure(), null);
    assert.equal(store.frame(30).events[0].description, "第 30 步");
    store.want(0);
    await settle();
  }
});

test("a page that comes in during the pause does not end it", async () => {
  const waiting = new Map();
  const { reads, read } = server(80);
  const store = frameStore(80, (from, limit) => new Promise((resolve, reject) => waiting.set(from, { come: () => resolve(read(from, limit)), fail: reject })));
  store.want(0);
  store.want(20);
  waiting.get(0).fail({ status: 429, code: null, retryAfter: 5 });
  await settle();
  waiting.get(20).come();
  await settle();
  assert.equal(store.frame(20).events[0].description, "第 20 步");
  assert.deepEqual([reads, [...waiting.keys()]], [["20+4"], [0, 20]]);
  store.retry();
  assert.deepEqual([...waiting.keys()], [0, 20, 24]);
});

test("playing waits for a late frame, and goes to one that cannot be read and stops there", async () => {
  let answer = { status: 429, code: null, retryAfter: 1 };
  const { read } = server(12);
  const store = frameStore(12, async (from, limit) => (answer && from >= 4 ? Promise.reject(answer) : read(from, limit)));
  assert.equal(playFrom(store, 0), "wait");
  store.want(0);
  await settle();
  assert.equal(playFrom(store, 0), "step");
  assert.equal(playFrom(store, 3), "wait");
  for (const status of [0, 401, 409, 500, 410]) {
    answer = { status, code: null, retryAfter: null };
    store.retry();
    await settle();
    // Nobody there is waited out, and an expired replay is looked up again; the others are for good.
    assert.equal(playFrom(store, 3), status === 0 || status === 410 ? "wait" : "step", `${status}`);
    assert.equal(playFrom(store, 4), status === 0 || status === 410 ? "wait" : "stop", `${status}`);
  }
  // The replay itself is gone: what is held still plays.
  assert.equal(playFrom(store, 2, true), "step");
  assert.equal(playFrom(store, 3, true), "step");
  assert.equal(playFrom(store, 4, true), "stop");
  answer = null;
  store.retry();
  await settle();
  assert.equal(playFrom(store, 3), "step");
  store.want(8);
  await settle();
  assert.equal(playFrom(store, 11), "stop");
});

const frameOf = (events, snapshot = null) => ({ gameNumber: 1, phase: "playing", wins: {}, snapshot, events });
const linesOf = (frame, tick = 0) => {
  let id = 0;
  return frameLines(frame, tick, () => ++id);
};

test("record lines are the server's own, in order, with who acted and the cards it refers to", () => {
  const lines = linesOf(frameOf([
    { kind: "CARD_PLAYED", description: "a 打出提莫", payload: { playerId: "a", sourceObjectId: "u1" }, objectRefs: [{ objectId: "u1", role: "来源", cardNo: "OGN-001/298", controllerId: "a" }] },
    { kind: "DAMAGE_APPLIED", description: "战斗伤害同时造成", payload: { damage: 2 } },
  ]), 7);
  assert.deepEqual(lines.map((l) => [l.id, l.tick, l.kind, l.text, l.actor]), [
    [1, 7, "CARD_PLAYED", "a 打出提莫", "a"],
    [2, 7, "DAMAGE_APPLIED", "战斗伤害同时造成", undefined],
  ]);
  assert.deepEqual(lines[0].refs, [{ objectId: "u1", cardNo: "OGN-001/298" }]);
});

test("a stand-in for an event this viewer may not see leaves no line", () => {
  assert.deepEqual(linesOf(frameOf([{ kind: "GAME_UPDATED", description: "局面更新", payload: {} }])), []);
});

test("a new turn is one divider in the colour of the player whose turn it is", () => {
  const events = [
    { kind: "TURN_PLAYER_ADVANCED", description: "回合推进至 b", payload: { turnNumber: 2 } },
    { kind: "TURN_START_BEGAN", description: "开始回合流程", payload: { turnNumber: 2 } },
  ];
  // The other player may be the active one by the end of the frame.
  const lines = linesOf(frameOf(events, { activePlayerId: "a", timing: { turnPlayerId: "b" }, players: {} }));
  assert.deepEqual(lines.map((l) => [l.kind, l.text, l.actor]), [
    ["TURN_PLAYER_ADVANCED", "回合推进至 b", "b"],
    ["TURN_START_BEGAN", "开始回合流程", undefined],
  ]);
});

test("a surrendered game keeps the server's three lines and adds none", () => {
  const events = [
    { kind: "PLAYER_SURRENDERED", description: "b 认输", payload: { playerId: "b" } },
    { kind: "GAME_WON", description: "a 赢得本局", payload: { winnerPlayerId: "a" } },
    { kind: "SERIES_GAME_COMPLETED", description: "单局结果已记入比赛", payload: { winnerPlayerId: "a", gameNumber: 1 } },
  ];
  assert.deepEqual(linesOf(frameOf(events)).map((l) => l.text), ["b 认输", "a 赢得本局", "单局结果已记入比赛"]);
});

test("a loss that was given names who got it", () => {
  const lost = { kind: "MATCH_WON", description: "对手被判整场负", payload: { winnerPlayerId: "a", loserPlayerId: "b" } };
  assert.deepEqual(linesOf(frameOf([lost])).map((l) => l.text), ["b 被判整场负"]);
});

test("a viewer's payment draws its runes from the two lists of card numbers, not from ids", () => {
  const [line] = linesOf(frameOf([
    {
      kind: "COST_PAID",
      description: "a 支付出牌费用（2 点法力）",
      // One of the two reds was exhausted, then recycled: it is in both lists, and only the other still has an id.
      payload: { playerId: "a", totalManaCost: 2, totalPowerCost: 2, experienceCost: 0, powerByTrait: { red: 1 }, tappedRuneCardNos: ["OGN·007/298", "OGN·007/298"], recycledRuneCardNos: ["OGN·007/298"], tappedRuneObjectIds: ["r2"] },
      objectRefs: [{ objectId: "r2", role: "符文", cardNo: "OGN·007/298", controllerId: "a" }],
    },
  ]));
  assert.deepEqual(line.pay, {
    mana: 2,
    power: { red: 1, "": 1 },
    experience: 0,
    tapped: [{ cardNo: "OGN·007/298" }, { cardNo: "OGN·007/298" }],
    recycled: [{ cardNo: "OGN·007/298" }],
  });
});

test("an empty list means no runes; a seat's own event still names them by id", () => {
  const pay = (payload, objectRefs) => linesOf(frameOf([{ kind: "COST_PAID", description: "a 支付出牌费用", payload: { playerId: "a", totalManaCost: 1, ...payload }, objectRefs }]))[0].pay;
  const none = pay({ tappedRuneCardNos: [], recycledRuneCardNos: [], tappedRuneObjectIds: [] });
  assert.deepEqual([none.tapped, none.recycled], [[], []]);
  const seat = pay(
    { tappedRuneObjectIds: ["r1"], recycledRuneObjectIds: ["r2"] },
    [{ objectId: "r1", role: "符文", cardNo: "OGN·007/298" }, { objectId: "r2", role: "回收", cardNo: "OGN·089/298" }],
  );
  assert.deepEqual([seat.tapped, seat.recycled], [[{ objectId: "r1", cardNo: "OGN·007/298" }], [{ objectId: "r2", cardNo: "OGN·089/298" }]]);
});

test("a watched match is won by whom the board says, whatever the score", () => {
  const ended = (winnerPlayerId, wins, phase = "matchEnded") => winnerOf({ gameNumber: 2, phase, wins, snapshot: { timing: { winnerPlayerId } }, events: [] });
  // One game up and withdrawn from the tournament: the score stays, the other player has the match.
  assert.equal(ended("乙", { 甲: 1, 乙: 0 }), "乙");
  assert.equal(ended("甲", { 甲: 2, 乙: 1 }), "甲");
  // Both were given the loss.
  assert.equal(ended(null, { 甲: 1, 乙: 0 }), null);
  assert.equal(ended("乙", { 甲: 1, 乙: 1 }, "gameEnded"), "乙");
  // Without a board only the score of a finished match says it.
  const bare = (phase, wins) => winnerOf({ gameNumber: 2, phase, wins, snapshot: null, events: [] });
  assert.equal(bare("matchEnded", { 甲: 0, 乙: 2 }), "乙");
  assert.deepEqual([bare("matchEnded", { 甲: 1, 乙: 1 }), bare("matchEnded", null), bare("betweenGames", { 甲: 1, 乙: 0 })], [null, null, null]);
});
