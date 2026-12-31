// Run from clients/web with node --test scripts/recover.test.mjs.
// What the page asks the server for after a drop or a reload, and what it holds back until its seat is there again.
import { strict as assert } from "node:assert";
import { beforeEach, test } from "node:test";
import * as signalR from "@microsoft/signalr";
import { runnerImport } from "vite";

const store = () => {
  const items = new Map();
  return { getItem: (k) => items.get(k) ?? null, setItem: (k, v) => void items.set(k, String(v)), removeItem: (k) => void items.delete(k) };
};
Object.assign(globalThis, {
  window: globalThis,
  document: { addEventListener() {}, documentElement: { dataset: {}, style: { setProperty() {} } }, querySelector: () => null },
  localStorage: store(),
  sessionStorage: store(),
  location: new URL("http://127.0.0.1/"),
  addEventListener() {},
  removeEventListener() {},
  fetch: () => Promise.reject(new Error("no server")),
});
const { GameClient } = (await runnerImport("./src/net/client.ts", { configFile: false })).module;

const SERVER = "http://127.0.0.1:5088", ROOM = "RB-1";
const CUT = () => Promise.reject(new Error("Invocation canceled due to the underlying connection being closed."));
/** What a call the server turned down fails with. */
const no = (why) => () => Promise.reject(new Error(`An unexpected error occurred invoking 'Method' on the server. HubException: ${why}`));
const later = () => {
  let done;
  const promise = new Promise((resolve) => (done = resolve));
  return Object.assign(promise, { done });
};
/** What follows from what just happened has happened: a few turns of the event loop, however slow each is. */
const settle = async () => {
  for (let turn = 0; turn < 5; turn++) await new Promise((r) => setTimeout(r, 2));
};

/** A connection whose server answers each call as `answers` says; `calls` is what the page asked it for. */
class Hub {
  heard = new Map();
  calls = [];
  answers = { SignIn: () => ({ authenticated: true }), Authenticate: () => ({ authenticated: true }) };
  on = (name, hear) => this.heard.set(name, hear);
  onreconnecting = (hear) => (this.drop = hear);
  onreconnected = (hear) => (this.back = hear);
  onclose = () => {};
  start = async () => {};
  stop = async () => {};
  invoke = async (method, ...args) => (this.calls.push([method, ...args]), this.answers[method]?.(...args) ?? null);
  tell = (name, payload, roomId = ROOM) => this.heard.get(name)({ roomId, playerId: "ann", payload });
  asked = (...methods) => this.calls.map(([method]) => method).filter((m) => methods.includes(m));
}
let hub;
signalR.HubConnectionBuilder.prototype.build = () => hub;

const PLAYERS = { ann: { id: "ann" }, bob: { id: "bob" } };
const board = (roomStatus, more = {}) => ({ tick: 7, turnNumber: 3, timing: { roomStatus }, players: PLAYERS, stack: [], ...more });
const series = (phase, gameNumber = 1) => ({ bestOf: 3, phase, gameNumber });
const PROMPT = { promptId: "p1", snapshotTick: 7, actionable: true, candidates: [] };

/** The server gives a seat and sends the room's views with it. */
const seat = (views) => (roomId) => {
  hub.tell("Joined", { reconnectToken: "token" }, roomId);
  if (views) hub.tell("Snapshot", views, roomId);
  hub.tell("Prompt", PROMPT, roomId);
};

/** The page as a reload opens it, with what this tab has kept. */
async function page() {
  const client = new GameClient();
  await client.resume();
  await settle();
  return client;
}
/** The page of a player at the table of this game. */
async function atTable(views) {
  sessionStorage.setItem("riftbound.web.session", JSON.stringify({ server: SERVER, handle: "ann", key: "k", roomId: ROOM, reconnectToken: "token" }));
  localStorage.setItem("riftbound.web.keys", JSON.stringify({ ann: "k" }));
  hub.answers.Reconnect = seat(views);
  const client = await page();
  assert.equal(client.state.phase, "room");
  hub.calls = [];
  return client;
}
beforeEach(() => {
  hub = new Hub();
  for (const key of ["riftbound.web.session", "riftbound.web.tournamentRooms"]) sessionStorage.removeItem(key);
  localStorage.removeItem("riftbound.web.seated");
});

const SEAT = ["Reconnect", "JoinRoom", "RequestEventHistory"];

test("a match that is over is not gone back to by itself, neither after a drop nor after a reload", async () => {
  for (const over of [board("FINISHED"), board("FINISHED", { series: series("finished", 3) }), board("FINISHED", { timing: { roomStatus: "FINISHED", winnerPlayerId: null } })]) {
    const client = await atTable(board("IN_PROGRESS"));
    hub.tell("Snapshot", { ...over, tick: 8 });
    hub.drop();
    await hub.back();
    assert.deepEqual(hub.asked(...SEAT), []);
    // The page stays at the result, and nothing says that it waits for something.
    assert.deepEqual([client.state.phase, client.state.roomId, client.state.snapshot.tick, client.state.restoring], ["room", ROOM, 8, false]);
    // Loaded again it opens the lobby, still signed in.
    await page();
    assert.deepEqual(hub.asked(...SEAT), []);
  }
});

test("a game still on, or one of a series that goes on, is gone back to", async () => {
  for (const on of [board("IN_PROGRESS"), board("FINISHED", { series: series("between_games") })]) {
    await atTable(on);
    hub.drop();
    await hub.back();
    assert.deepEqual(hub.asked("Reconnect"), ["Reconnect"]);
    hub.calls = [];
    await page();
    assert.deepEqual(hub.asked("Reconnect"), ["Reconnect"]);
  }
});

test("a tournament's match that is over opens its event's page after a reload, once", async () => {
  sessionStorage.setItem("riftbound.web.tournamentRooms", JSON.stringify({ [ROOM]: "cup" }));
  const saved = async (client) => (hub.tell("Snapshot", { ...board("FINISHED"), tick: 8 }), client);
  await saved(await atTable(board("IN_PROGRESS")));
  assert.equal((await page()).pendingTournamentPage(), "cup");
  assert.equal((await page()).pendingTournamentPage(), null);
  // The player who left for the lobby wants the lobby.
  (await saved(await atTable(board("IN_PROGRESS")))).leaveRoom();
  assert.equal((await page()).pendingTournamentPage(), null);
});

test("another match asked for after a drop at the result sits down first, once", async () => {
  const client = await atTable(board("IN_PROGRESS"));
  hub.tell("Snapshot", { ...board("FINISHED"), tick: 8 });
  hub.answers.InviteRematch = () => ({ accepted: false, errorMessage: "对手已经离开" });
  await client.inviteRematch();
  assert.deepEqual(hub.asked("Reconnect", "InviteRematch"), ["InviteRematch"]);
  hub.calls = [];
  hub.drop();
  await hub.back();
  hub.answers.Reconnect = seat({ ...board("FINISHED"), tick: 8 });
  hub.answers.SendChat = () => ({ accepted: true });
  await client.inviteRematch();
  await client.sendChat("gg");
  assert.deepEqual(hub.asked("Reconnect", "InviteRematch", "SendChat"), ["Reconnect", "InviteRematch", "SendChat"]);
});

test("from the drop until the seat is back with its views nothing is sent", async () => {
  const client = await atTable(board("IN_PROGRESS"));
  hub.answers.SubmitCommand = () => ({ accepted: true });
  const sent = async () => (await client.submit({ cmdType: "PASS_PRIORITY" }), hub.calls.some(([method]) => /Submit|Command/.test(method)));
  hub.drop();
  assert.equal(client.state.restoring, true);
  assert.equal(await sent(), false, "with the connection gone");
  const signedIn = later(), seated = later();
  hub.answers.SignIn = hub.answers.Authenticate = () => signedIn;
  hub.answers.Reconnect = (roomId) => seated.then(() => seat({ ...board("IN_PROGRESS"), tick: 9 })(roomId));
  const back = hub.back();
  assert.equal(client.state.connectionNote, "");
  assert.equal(await sent(), false, "before it has signed in again");
  signedIn.done({ authenticated: true });
  await settle();
  assert.equal(await sent(), false, "before it has its seat");
  seated.done();
  await back;
  assert.deepEqual([client.state.restoring, client.state.snapshot.tick], [false, 9]);
  assert.equal(await sent(), true);
});

test("dropped again before the seat is back, the page stays shut; in the lobby a drop shuts nothing", async () => {
  const client = await atTable(board("IN_PROGRESS"));
  hub.drop();
  hub.answers.Reconnect = CUT;
  await hub.back();
  assert.deepEqual([client.state.phase, client.state.restoring], ["room", true]);
  hub.answers.Reconnect = seat(board("IN_PROGRESS"));
  hub.drop();
  await hub.back();
  assert.equal(client.state.restoring, false);
  hub.drop();
  client.leaveRoom();
  assert.equal(client.state.restoring, false);
  hub.drop();
  assert.equal(client.state.restoring, false);
});

const batch = (step, previousStep = step - 1) => ({ roomId: ROOM, playerId: "ann", eventPosition: { gameNumber: 1, step, previousStep }, payload: [{ kind: "NOTE", description: `第 ${step} 步`, payload: {} }] });
const steps = (client) => client.state.log.map((e) => e.step);

test("a match that ended while the page was away waits for the player to ask for its record", async () => {
  const client = await atTable(board("IN_PROGRESS"));
  hub.drop();
  hub.answers.Reconnect = seat({ ...board("FINISHED"), tick: 8 });
  hub.answers.RequestEventHistory = () => ({ gameNumber: 1, batches: [batch(1), batch(2)], nextAfterStep: null });
  await hub.back();
  assert.deepEqual([client.state.history, hub.asked("RequestEventHistory").length], ["unread", 0]);
  await client.fillHistory();
  assert.deepEqual([client.state.history, steps(client)], [null, [1, 2]]);
});

test("a history that breaks off says so, and reading again goes on from there", async () => {
  const client = await atTable(board("IN_PROGRESS"));
  const from = [];
  let broken = true;
  hub.answers.RequestEventHistory = (_, after) => {
    from.push(after);
    if (after === 0) return { gameNumber: 1, batches: [batch(1), batch(2)], nextAfterStep: 2 };
    return broken ? CUT() : { gameNumber: 1, batches: [batch(3), batch(4)], nextAfterStep: null };
  };
  await client.fillHistory();
  assert.deepEqual([client.state.history, steps(client)], ["failed", []]);
  broken = false;
  await client.fillHistory();
  assert.deepEqual([client.state.history, steps(client), from], [null, [1, 2, 3, 4], [0, 2, 2]]);
});

test("a long history is put in its place in the record, without the branch a rewind left", async () => {
  const client = await atTable(board("IN_PROGRESS"));
  hub.heard.get("Events")(batch(5, 2));
  hub.heard.get("Events")(batch(7, 6));
  hub.answers.RequestEventHistory = () => ({ gameNumber: 1, batches: [batch(1), batch(2), batch(3), batch(4), batch(5, 2), batch(6), batch(7)], nextAfterStep: null });
  await client.fillHistory();
  assert.deepEqual(steps(client), [1, 2, 5, 6, 7]);
  const many = Array.from({ length: 40_000 }, (_, i) => batch(i + 1));
  hub.answers.RequestEventHistory = () => ({ gameNumber: 1, batches: many, nextAfterStep: null });
  const { pathOf, fillIn } = (await runnerImport("./src/game/logHistory.ts", { configFile: false })).module;
  const at = performance.now();
  const log = fillIn([{ game: 1, step: 40_000 }], 1, pathOf(many).map((b) => ({ step: b.eventPosition.step, lines: () => [{ game: 1, step: b.eventPosition.step }] })));
  assert.equal(log.length, 40_000);
  assert.ok(performance.now() - at < 1000, "in one walk through the record");
});

test("going back to an unfinished game can be called off, and its seat does not turn up later", async () => {
  const lobby = async () => {
    const client = new GameClient();
    client.set({ handle: "ann", server: SERVER, phase: "lobby" });
    client.connection = hub;
    hub.on("Joined", (m) => client.sitDown(m));
    return client;
  };
  let client = await lobby();
  const seated = later();
  hub.answers.JoinRoom = (roomId) => seated.then(() => seat()(roomId));
  hub.on("Prompt", () => {});
  const entry = client.enterUnfinished(ROOM, false);
  assert.equal(client.state.entering.roomId, ROOM);
  await settle();
  client.cancelEntry();
  assert.deepEqual([client.state.entering, hub.asked("LeaveRoom")], [null, ["LeaveRoom"]]);
  seated.done();
  await entry;
  assert.deepEqual([client.state.phase, client.state.roomId, client.state.toast], ["lobby", "", null]);
  // Called off while the new room is still being made: its seat is not asked for.
  for (const act of [(c) => c.cancelEntry(), (c) => void c.createRoom()]) {
    client = await lobby();
    hub.calls = [];
    const made = later();
    const { fetch } = globalThis;
    globalThis.fetch = () => made;
    const resumed = client.enterUnfinished(ROOM, true);
    act(client);
    made.done({ ok: true, json: async () => ({ roomId: "RB-2", playerSession: { reconnectToken: "t" } }) });
    await resumed;
    globalThis.fetch = fetch;
    assert.deepEqual([hub.asked("Reconnect"), client.state.phase], [[], "lobby"]);
  }
});

test("a room that could not be opened says so and gives no number", async () => {
  const client = new GameClient();
  client.connection = hub;
  const opens = async (answer, open) => {
    hub.answers.CreatePublicMatch = hub.answers.CreatePublicMatchWithOptions = answer;
    return [await open(), client.state.toast?.text];
  };
  for (const open of [() => client.createRoom(), () => client.createRoom("STANDARD", 3), () => client.createSealedRoom({ format: "sealed" })]) {
    assert.deepEqual(await opens(CUT, open), [null, "连接断了，没等到建房结果。连上后先看看房间列表里有没有你的房间。"]);
    assert.deepEqual(await opens(no("NO"), open), [null, "房间没有建成，请稍后再试。"]);
    assert.match((await opens(no("RATE_LIMITED:3"), open))[1], /3 秒/);
    assert.equal((await opens(() => ({ match: { roomId: ROOM } }), open))[0], ROOM);
  }
});

test("a watch whose sync is turned down starts again; cut off, it waits for the connection", async () => {
  const frame = (seq, reset = false) => ({ roomId: ROOM, watchId: "w1", seq, reset, frame: { snapshot: board("IN_PROGRESS"), events: [] } });
  for (const [answer, again] of [[no("NO"), 1], [CUT, 0]]) {
    const client = new GameClient();
    client.connection = hub;
    hub.answers.SyncSpectator = answer;
    let joined = 0;
    client.rewatch = async () => void joined++;
    client.set({ watching: { roomId: ROOM, watch: { watchId: "w1", seq: 1, frame: null, reset: true, events: [], held: [], syncing: false, over: [] } } });
    client.takeWatch(frame(3));
    await settle();
    assert.equal(joined, again);
  }
});
