// Run from clients/web with node --test scripts/recover.test.mjs.
// What the page asks the server for after a drop or a reload, and what it holds back until its seat is there again.
import { strict as assert } from "node:assert";
import { setMaxListeners } from "node:events";
import { beforeEach, test } from "node:test";
import * as signalR from "@microsoft/signalr";
import { runnerImport } from "vite";

const store = () => {
  const items = new Map();
  return { getItem: (k) => items.get(k) ?? null, setItem: (k, v) => void items.set(k, String(v)), removeItem: (k) => void items.delete(k) };
};
Object.assign(globalThis, {
  window: globalThis,
  document: Object.assign(new EventTarget(), { hidden: false, documentElement: { dataset: {}, style: { setProperty() {} } }, querySelector: () => null }),
  localStorage: store(),
  sessionStorage: store(),
  location: new URL("http://127.0.0.1/"),
  addEventListener() {},
  removeEventListener() {},
  fetch: () => Promise.reject(new Error("no server")),
});
setMaxListeners(0, document);
const { GameClient, isQuickRoom } = (await runnerImport("./src/net/client.ts", { configFile: false })).module;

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
  answers = {
    SignIn: () => ({ authenticated: true }),
    Authenticate: () => ({ authenticated: true }),
    RequestEventHistory: () => ({ gameNumber: 1, batches: [], nextAfterStep: null }),
  };
  on = (name, hear) => this.heard.set(name, hear);
  onreconnecting = (hear) => (this.drop = hear);
  onreconnected = (hear) => (this.back = hear);
  onclose = () => {};
  start = async () => {};
  stop = async () => {};
  state = signalR.HubConnectionState.Connected;
  given = 0;
  /** SignalR's own way to give up a line it has heard nothing from. */
  serverTimeout = () => void this.given++;
  /** A heartbeat reaches the page. */
  beat = () => this.protocol.parseMessages(new Uint8Array([2, 0x91, 6]).buffer, signalR.NullLogger.instance);
  invoke = async (method, ...args) => (this.calls.push([method, ...args]), this.answers[method]?.(...args) ?? null);
  tell = (name, payload, roomId = ROOM) => this.heard.get(name)({ roomId, playerId: this.who ?? "ann", payload });
  asked = (...methods) => this.calls.map(([method]) => method).filter((m) => methods.includes(m));
}
let hub;
signalR.HubConnectionBuilder.prototype.build = function () {
  hub.retry = this.reconnectPolicy;
  hub.protocol = this.protocol;
  return hub;
};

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

/** The match ends while the page looks on. */
const ends = () => hub.tell("Snapshot", { ...board("FINISHED"), tick: 8 });
const cutAndBack = async () => (hub.drop(), await hub.back(), await settle());

test("at the result of a match a drop brings the seat back without a word, and a reload opens the lobby", async () => {
  for (const over of [board("FINISHED"), board("FINISHED", { series: series("finished", 3) }), board("FINISHED", { timing: { roomStatus: "FINISHED", winnerPlayerId: null } })]) {
    const client = await atTable(board("IN_PROGRESS"));
    hub.tell("Snapshot", { ...over, tick: 8 });
    hub.answers.Reconnect = seat({ ...over, tick: 8 });
    hub.drop();
    assert.equal(client.state.restoring, false, "nothing is shut for it");
    await hub.back();
    assert.deepEqual(hub.asked(...SEAT), ["Reconnect"]);
    assert.deepEqual([client.state.phase, client.state.roomId, client.state.history, client.state.toast], ["room", ROOM, null, null]);
    // Dropped again, the same; loaded again, the page opens the lobby, still signed in.
    await cutAndBack();
    assert.deepEqual(hub.asked(...SEAT), ["Reconnect", "Reconnect"]);
    hub.calls = [];
    await page();
    assert.deepEqual(hub.asked(...SEAT), []);
  }
});

test("at the result a seat that is not to be had leaves the page as it is", async () => {
  const refuse = (code) => (roomId) => hub.tell("Error", { code, message: "" }, roomId);
  const drops = async (answers) => {
    const client = await atTable(board("IN_PROGRESS"));
    ends();
    Object.assign(hub.answers, answers);
    await cutAndBack();
    assert.deepEqual([client.state.phase, client.state.roomId, client.state.snapshot.tick, client.state.restoring, client.state.toast], ["room", ROOM, 8, false, null]);
    return hub.asked(...SEAT);
  };
  assert.deepEqual(await drops({ Reconnect: refuse("MATCH_NOT_FOUND") }), ["Reconnect"]);
  assert.deepEqual(await drops({ Reconnect: CUT }), ["Reconnect"]);
  // Another page of the account was back first: this one sits down by name.
  const over = seat({ ...board("FINISHED"), tick: 8 });
  assert.deepEqual(await drops({ Reconnect: refuse("INVALID_RECONNECT_TOKEN"), JoinRoom: over }), ["Reconnect", "JoinRoom"]);
  assert.deepEqual(await drops({ Reconnect: refuse("INVALID_RECONNECT_TOKEN"), JoinRoom: refuse("MATCH_NOT_FOUND") }), ["Reconnect", "JoinRoom"]);
  // Somebody else's wrong passwords have locked the account's sign-in meanwhile.
  await drops({ SignIn: () => ({ authenticated: false, status: "RATE_LIMITED" }), Reconnect: over });
  assert.deepEqual(hub.asked("Authenticate", "Reconnect"), ["Authenticate", "Reconnect"]);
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

test("a seat that the next drop overtakes opens nothing, however much of its views had come", async () => {
  const views = [["Joined", { reconnectToken: "new" }], ["Snapshot", { ...board("IN_PROGRESS"), tick: 9 }], ["Prompt", { ...PROMPT, snapshotTick: 9 }]];
  for (const come of [1, 2]) {
    const client = await atTable(board("IN_PROGRESS"));
    hub.drop();
    hub.answers.Reconnect = () => {
      for (const view of views.slice(0, come)) hub.tell(...view);
      hub.drop();
      return CUT();
    };
    await hub.back();
    assert.deepEqual([client.state.restoring, client.state.history, hub.asked("RequestEventHistory")], [true, null, []]);
    // What came over the connection that is gone does not count towards the next one.
    hub.answers.Reconnect = () => {
      for (const view of [views[0], views[2]]) hub.tell(...view);
      assert.equal(client.state.restoring, true);
      hub.tell(...views[1]);
    };
    await hub.back();
    assert.deepEqual([client.state.restoring, client.state.snapshot.tick, hub.asked("RequestEventHistory").length], [false, 9, 1]);
  }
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

test("the pages of a history that broke off are not another player's", async (t) => {
  globalThis.requestAnimationFrame = (then) => setTimeout(then);
  t.after(() => delete globalThis.requestAnimationFrame);
  const told = (who, step) => ({ ...batch(step), playerId: who, payload: [{ kind: "NOTE", description: `${who} 的手牌 ${step}`, payload: {} }] });
  const client = await atTable(board("IN_PROGRESS"));
  hub.answers.RequestEventHistory = (_, after) => (after ? CUT() : { gameNumber: 1, batches: [told("ann", 1)], nextAfterStep: 1 });
  await client.fillHistory();
  assert.equal(client.state.history, "failed");
  await client.signOut();
  hub.who = "bob";
  hub.answers.AccountKeySaltHandle = (name) => name;
  assert.equal(await client.signIn(SERVER, "bob", "password", false), true);
  hub.answers.JoinRoom = seat(board("IN_PROGRESS"));
  const from = [];
  hub.answers.RequestEventHistory = (_, after) => (from.push(after), { gameNumber: 1, batches: [told("bob", after + 1)], nextAfterStep: after ? null : 1 });
  await client.joinRoom(ROOM);
  await settle();
  assert.deepEqual([from, client.state.log.map((e) => e.text)], [[0, 1], ["bob 的手牌 1", "bob 的手牌 2"]]);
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

/** The page of a player in the lobby. */
async function inLobby() {
  sessionStorage.removeItem("riftbound.web.session");
  localStorage.setItem("riftbound.web.keys", JSON.stringify({ ann: "k" }));
  localStorage.setItem("riftbound.web.account", JSON.stringify({ server: SERVER, handle: "ann" }));
  const client = new GameClient();
  await client.resumeAccount();
  await settle();
  assert.equal(client.state.phase, "lobby");
  hub.calls = [];
  return client;
}

test("going back to an unfinished game can be called off, and its seat does not turn up later", async () => {
  const client = await inLobby();
  const seated = later();
  hub.answers.JoinRoom = (roomId) => seated.then(() => seat(board("IN_PROGRESS"))(roomId));
  hub.answers.JoinSpectator = () => seated.then(() => ({ data: { roomId: "RB-9", watchId: "w1", seq: 1, reset: true, frame: { snapshot: board("IN_PROGRESS"), events: [] } } }));
  const entry = client.enterUnfinished(ROOM, false);
  assert.equal(client.state.entering.roomId, ROOM);
  await settle();
  client.cancelEntry();
  assert.equal(client.state.entering, null);
  // LeaveRoom would close a room where the player waits alone, under another page of the account too. The connection is
  // out of the room before anything asked for next, so a match can be watched at once.
  void client.watchRoom("RB-9");
  await settle();
  assert.deepEqual(hub.asked("JoinRoom", "LeaveRoom", "LeaveRoomConnection", "JoinSpectator"), ["JoinRoom", "LeaveRoomConnection", "JoinSpectator"]);
  seated.done();
  await entry;
  await settle();
  assert.deepEqual([client.state.phase, client.state.roomId, client.state.toast, client.state.watching?.watch.watchId], ["lobby", "", null, "w1"]);
  // Called off while the new room is still being made: its seat is not asked for.
  for (const act of [(c) => c.cancelEntry(), (c) => void c.createRoom()]) {
    const client = await inLobby();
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

test("a seat asked for while a watch is on its way waits for it, unless it is called off", async () => {
  for (const off of [false, true]) {
    const client = await inLobby();
    const watch = later();
    hub.answers.JoinSpectator = () => watch;
    hub.answers.JoinRoom = seat(board("IN_PROGRESS"));
    void client.watchRoom("RB-9");
    const entry = client.enterUnfinished(ROOM, false);
    await settle();
    if (off) client.cancelEntry();
    const frames = [];
    client.subscribe(() => frames.push(client.state.watching?.watch.frame ?? null));
    watch.done({ data: { roomId: "RB-9", watchId: "w1", seq: 1, reset: true, frame: { snapshot: board("IN_PROGRESS"), events: [] } } });
    await entry;
    await settle();
    assert.deepEqual(hub.asked("LeaveSpectator", "JoinRoom", "LeaveRoom"), off ? ["LeaveSpectator"] : ["LeaveSpectator", "JoinRoom"]);
    assert.deepEqual([client.state.phase, client.state.watching, frames.filter(Boolean)], [off ? "lobby" : "room", null, []]);
  }
});

test("a game gone back to from the lobby has its record, one that is over when the player asks for it", async () => {
  const { fetch } = globalThis;
  const ways = {
    JoinRoom: (client) => client.enterUnfinished(ROOM, false),
    JoinTournamentMatch: (client) => client.joinTournamentMatch({ tournamentId: "cup", round: 1, table: 1, attempt: 1, roomId: ROOM }),
    Reconnect: (client) => {
      globalThis.fetch = async () => ({ ok: true, json: async () => ({ roomId: ROOM, playerSession: { reconnectToken: "t" } }) });
      return client.enterUnfinished("RB-0", true).finally(() => (globalThis.fetch = fetch));
    },
  };
  hub.answers.RequestEventHistory = () => ({ gameNumber: 1, batches: [batch(1), batch(2)], nextAfterStep: null });
  for (const [method, go] of Object.entries(ways)) {
    for (const [status, history, record] of [["IN_PROGRESS", null, [1, 2]], ["FINISHED", "unread", []], ["SEATING", null, []]]) {
      const client = await inLobby();
      hub.answers[method] = (...args) => seat(board(status))(typeof args[0] === "string" ? args[0] : args[0].roomId);
      await go(client);
      await settle();
      assert.deepEqual([client.state.roomId, client.state.history, steps(client)], [ROOM, history, record], `${method} ${status}`);
    }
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

test("a tournament's table says whether this player has been there, and the time to get ready goes once the game is on", async () => {
  localStorage.setItem("riftbound.web.tournament", JSON.stringify({ [`ann@${SERVER}`]: "cup" }));
  let first = "ann", entered = [false, true], ready = null;
  const cup = { id: "cup", status: "Running" };
  hub.answers.GetTournament = () => ({
    tournament: cup, isRegistered: true, standings: [],
    myMatch: { tournamentId: "cup", round: 2, table: 1, attempt: 1, roomId: ROOM, opponent: "bob", arrivalDeadline: "A", preparationDeadline: ready },
    pairings: [
      { round: 1, table: 1, firstPlayer: "ann", secondPlayer: "cat", firstEntered: true, secondEntered: true },
      { round: 2, table: 1, firstPlayer: first, secondPlayer: first === "ann" ? "bob" : "ann", firstEntered: entered[0], secondEntered: entered[1] },
    ],
  });
  const heard = async () => (hub.heard.get("TournamentUpdated")({ tournament: cup }), await settle());
  const client = await atTable(board("SEATING"));
  const table = () => [client.state.tournamentMatch.entered, client.state.tournamentMatch.preparationDeadline];
  assert.deepEqual(table(), [false, null], "the opponent alone, and last round's table does not count");
  first = "bob";
  await heard();
  assert.deepEqual(table(), [true, null]);
  [entered, ready] = [[true, true], "game 1"];
  await heard();
  assert.deepEqual(table(), [true, "game 1"]);
  hub.tell("Snapshot", { ...board("IN_PROGRESS"), tick: 8 });
  assert.deepEqual(table(), [true, null]);
  // Every other table's news has the tournament read again, with the old time still in it.
  await heard();
  assert.deepEqual(table(), [true, null]);
  hub.tell("Snapshot", { ...board("SEATING", { series: series("submitting_decks", 2) }), tick: 9 });
  assert.deepEqual(table(), [true, null], "nothing of the last game's");
  ready = "game 2";
  await heard();
  assert.deepEqual(table(), [true, "game 2"]);
});

test("gone from a tournament's table, the lobby knows at once by when to be back", async () => {
  localStorage.setItem("riftbound.web.tournament", JSON.stringify({ [`ann@${SERVER}`]: "cup" }));
  let backBy = null;
  hub.answers.GetTournament = () => ({ tournament: { id: "cup", status: "Running" }, isRegistered: true, standings: [], pairings: [], myMatch: { tournamentId: "cup", round: 1, table: 1, attempt: 1, roomId: ROOM, ...(backBy ? { disconnectDeadline: backBy } : {}) } });
  hub.answers.LeaveRoom = () => void (backBy = "first");
  const client = await atTable(board("IN_PROGRESS"));
  const time = () => client.state.tournamentMatch.disconnectDeadline;
  client.leaveRoom();
  await settle();
  assert.deepEqual([hub.asked("LeaveRoom", "GetTournament"), time()], [["LeaveRoom", "GetTournament"], "first"]);
  // Back and gone again: the time of the first absence is not shown for the second.
  hub.answers.JoinTournamentMatch = () => seat(board("IN_PROGRESS"))(ROOM);
  await client.joinTournamentMatch(client.state.tournamentMatch);
  const left = later();
  hub.answers.LeaveRoom = () => left;
  client.leaveRoom();
  assert.equal(time(), null);
  backBy = "second";
  left.done();
  await settle();
  assert.equal(time(), "second");
  // Another room than the table's leaves it as it stands.
  await client.joinRoom("RB-9");
  const away = later();
  hub.answers.LeaveRoom = () => away;
  client.leaveRoom();
  assert.equal(time(), "second");
  away.done();
  await settle();
});

test("a drop is told to the server once, when the seat is back, and the way in for the first time is not one", async (t) => {
  t.after(() => (Object.assign(document, { hidden: false }), delete navigator.onLine));
  const told = () => hub.calls.filter(([method]) => method === "ReportDisconnect").map(([, ...said]) => said);
  /** Dropped for this reason, and back with this many tries. */
  const drops = async (error, tries = 1) => {
    hub.calls = [];
    hub.drop(error);
    for (let before = 0; before < tries; before++) hub.retry.nextRetryDelayInMilliseconds({ previousRetryCount: before });
    await new Promise((r) => setTimeout(r, 20));
    Object.assign(document, { hidden: false });
    await hub.back();
    await settle();
  };
  hub.answers.ReportDisconnect = no("RATE_LIMITED:3");
  await atTable(board("IN_PROGRESS"));
  assert.deepEqual(told(), []);
  const client = await page();
  assert.deepEqual(told(), [], "nor is a reload");

  document.hidden = true;
  Object.defineProperty(navigator, "onLine", { value: false, configurable: true });
  await drops(new Error("WebSocket closed with status code: 1006 (no reason given)."), 3);
  const [[reason, ms, ...rest], ...again] = told();
  assert.deepEqual([reason, rest, again], ["WebSocket closed with status code: 1006 (no reason given).", [true, true, 3], []], "as it was when it was lost");
  assert.ok(ms >= 20 && ms < 5000 && Number.isInteger(ms), `${ms}`);
  assert.deepEqual(hub.asked("Reconnect", "ReportDisconnect"), ["Reconnect", "ReportDisconnect"]);
  assert.deepEqual([client.state.phase, client.state.roomId, client.state.toast, client.state.restoring], ["room", ROOM, null, false], "turned down, it is no matter");

  delete navigator.onLine;
  await drops(undefined);
  assert.deepEqual(told().map(([why, , ...how]) => [why, ...how]), [[null, false, false, 1]]);
  await drops(new Error("x".repeat(300)));
  assert.equal(told()[0][0].length, 256);

  // The seat does not come back, or there was none.
  hub.answers.Reconnect = CUT;
  await drops(new Error("cut"));
  assert.deepEqual(told(), []);
  hub.answers.Reconnect = (roomId) => hub.tell("Error", { code: "MATCH_NOT_FOUND", message: "" }, roomId);
  await drops(new Error("cut"));
  assert.deepEqual([told(), client.state.phase], [[], "lobby"]);
  await drops(new Error("cut"));
  assert.deepEqual(told(), []);
});

test("the first try to be back waits a second where the server may be stopping, and one more goes before it where the phone cut the line", async (t) => {
  t.after(() => Object.assign(document, { hidden: false }));
  await atTable(board("IN_PROGRESS"));
  t.mock.timers.enable({ apis: ["Date"], now: Date.now() });
  const waits = () => [0, 1, 2, 7].map((previousRetryCount) => hub.retry.nextRetryDelayInMilliseconds({ previousRetryCount }));
  const [USUAL, AT_ONCE] = [[1000, 3000, 3000, 3000], [0, 1000, 3000, 3000]];
  hub.beat();
  assert.deepEqual(waits(), USUAL);
  document.hidden = true;
  assert.deepEqual(waits(), AT_ONCE, "nobody saw the page");
  // Seen again just before the browser tells of the line that went while the page slept, or silent until SignalR gave it up.
  document.hidden = false;
  t.mock.timers.tick(16_000);
  assert.deepEqual(waits(), USUAL, "a heartbeat may still be on its way");
  t.mock.timers.tick(1_000);
  assert.deepEqual(waits(), AT_ONCE);
  hub.beat();
  assert.deepEqual(waits(), USUAL);
});

/** A page at the table that goes out of sight and comes back; `seen` tells how often it has given its line up by then. */
async function sleeper(t) {
  const client = await atTable(board("IN_PROGRESS"));
  // Left open, it would go on looking out in the next case.
  t.after(() => (Object.assign(document, { hidden: false }), client.close()));
  t.mock.timers.enable({ apis: ["Date", "setTimeout"], now: Date.now() });
  const turn = (hidden) => (ms) => ((document.hidden = hidden), document.dispatchEvent(new Event("visibilitychange")), t.mock.timers.tick(ms), hub.given);
  hub.beat();
  return { client, away: turn(true), seen: turn(false), wait: (ms) => (t.mock.timers.tick(ms), hub.given) };
}

test("seen again, a page asks its server something, and gives up a line on which nothing comes back", async (t) => {
  assert.equal(typeof signalR.HubConnection.prototype.serverTimeout, "function", "SignalR still has it");
  const { away, seen, wait } = await sleeper(t);
  for (const ms of [6_000, 60_000]) {
    Object.assign(hub, { given: 0, calls: [] });
    hub.beat();
    away(ms);
    assert.deepEqual([seen(1_999), wait(1)], [0, 1], `away for ${ms}`);
    assert.equal(hub.retry.nextRetryDelayInMilliseconds({ previousRetryCount: 0 }), 0, "the first try to be back is at once");
    assert.deepEqual([wait(20_000), hub.calls], [1, [["AmIAdmin"]]], "once");
  }
});

test("seen again, a page keeps a line that is slow to wake up, and one that brings no heartbeats", async (t) => {
  const { away, seen, wait } = await sleeper(t);
  // Long polling: silent for as long as nothing happens, and it answers.
  hub.answers.AmIAdmin = () => void setTimeout(hub.beat, 1_900);
  away(60_000);
  assert.deepEqual([seen(2_000), wait(60_000)], [0, 0]);
  // What was sent while it slept comes in before the answer does.
  hub.answers.AmIAdmin = () => void setTimeout(hub.beat, 5_000);
  away(60_000);
  setTimeout(hub.beat, 1_000);
  assert.deepEqual([seen(2_000), wait(60_000)], [0, 0]);
});

test("a page that goes out of sight again, is on its way back or has left gives no line up", async (t) => {
  const { client, away, seen, wait } = await sleeper(t);
  away(60_000);
  assert.deepEqual([seen(1_000), away(60_000)], [0, 0]);
  assert.deepEqual([seen(1_999), wait(1)], [0, 1], "asked anew");
  hub.given = 0;
  // Dropped and back while it waited for the answer.
  away(60_000);
  seen(1_000);
  void hub.back();
  assert.equal(wait(20_000), 0);
  hub.calls = [];
  hub.state = signalR.HubConnectionState.Reconnecting;
  away(60_000);
  assert.equal(seen(20_000), 0);
  hub.state = signalR.HubConnectionState.Connected;
  await client.close();
  away(60_000);
  assert.equal(seen(20_000), 0);
  assert.deepEqual(hub.asked("AmIAdmin"), []);
});

/** The server calls a pairing off, or closes a room for another `reasonCode`. */
const WHY = "准备时间已到，仍有玩家未准备。";
const closes = (more = {}) => hub.heard.get("RoomClosed")({ roomId: ROOM, reason: WHY, reasonCode: "MATCHMAKING_READY_TIMEOUT", ...more });
const said = ({ state }) => [state.phase, state.toast?.text, state.toast?.again];
const DECK = { id: "d", name: "", description: "", legendCardNo: "L", championCardNo: "C", mainDeck: ["M"], runeDeck: ["R"], battlefields: ["B"], sideboard: ["S"] };
/** The lobby of a server whose queues take this player, and which seats them where they are paired. */
async function byQueues() {
  // A server gives no room number twice.
  sessionStorage.removeItem("riftbound.web.paired");
  const client = await atTable(board("FINISHED"));
  client.leaveRoom();
  hub.answers.JoinRoom = hub.answers.Reconnect = seat(board("WAITING"));
  hub.answers.EnqueueMatchmaking = hub.answers.EnqueueRankedMatchmaking = () => ({ state: "QUEUED" });
  hub.answers.CancelMatchmaking = hub.answers.CancelRankedMatchmaking = () => ({ state: "CANCELLED" });
  return client;
}
const pairs = async (client, roomId = ROOM) => {
  hub.tell("Matchmaking", { state: "MATCHED", roomId });
  await settle();
  assert.equal(client.state.roomId, roomId);
};
/** Paired by this search, the player sits in the new room. */
const pairedBy = async (queue) => {
  const client = await byQueues();
  await client[`${queue}Match`](DECK);
  await pairs(client);
  return client;
};

test("a pairing called off for not getting ready is said once, at its table or in the lobby, with the same search to make again", async () => {
  for (const queue of ["quick", "ranked"]) {
    const offer = ["lobby", WHY, { queue, deckId: "d" }];
    const client = await pairedBy(queue);
    closes();
    assert.deepEqual(said(client), offer);
    // Searching again, the old pairing is no longer news.
    const { id } = client.state.toast;
    await client.quickMatch(DECK);
    closes();
    assert.deepEqual([client.state.phase, client.state.toast.id], ["matchmaking", id]);

    // Back in the lobby before that, and at the table again after a reload, whose sign-in may bring the pairing once more.
    const gone = await pairedBy(queue);
    gone.leaveRoom();
    closes();
    assert.deepEqual([...said(gone), gone.state.closed], [...offer, ROOM]);
    await pairedBy(queue);
    const loaded = await page();
    await pairs(loaded);
    closes();
    assert.deepEqual(said(loaded), offer);
  }

  // A room closed for another reason says so only at its table, and offers nothing.
  const other = await pairedBy("quick");
  other.leaveRoom();
  closes({ reasonCode: "OPPONENT_UNAVAILABLE" });
  assert.deepEqual([other.state.toast, other.state.closed], [null, ROOM]);
  const table = await pairedBy("quick");
  closes({ reasonCode: "OPPONENT_UNAVAILABLE" });
  assert.deepEqual(said(table), ["lobby", WHY, undefined]);
});

test("a pairing that no search of this page found offers none", async () => {
  // Called off here, the account's other page was paired and lost its connection before it sat down.
  for (const meanwhile of [
    async (client) => (await client.cancelMatch(), client),
    async (client) => (await client.cancelMatch(), page()),
    async () => page(),
    async (client) => (await cutAndBack(), client),
  ]) {
    const client = await byQueues();
    await client.rankedMatch(DECK);
    const now = await meanwhile(client);
    assert.equal(now.state.phase, "lobby");
    await pairs(now, "RB-2");
    // Its setup still readies by itself.
    assert.equal(isQuickRoom("RB-2"), true);
    closes({ roomId: "RB-2" });
    assert.deepEqual(said(now), ["lobby", WHY, undefined]);
  }
});

test("a search that is turned down leaves the pairing before it as it was", async () => {
  const client = await pairedBy("quick");
  client.leaveRoom();
  hub.answers.EnqueueRankedMatchmaking = () => ({ state: "REJECTED" });
  await client.rankedMatch({ ...DECK, id: "e" });
  assert.deepEqual([client.state.phase, isQuickRoom(ROOM)], ["lobby", true]);
  closes();
  assert.deepEqual(said(client), ["lobby", WHY, { queue: "quick", deckId: "d" }]);
  // The next pairing takes its place.
  await client.quickMatch({ ...DECK, id: "e" });
  await pairs(client, "RB-2");
  assert.deepEqual([isQuickRoom(ROOM), isQuickRoom("RB-2")], [false, true]);
});

test("the search to make again is gone at any table", async () => {
  const client = await pairedBy("quick");
  closes();
  assert.ok(client.state.toast.again);
  await client.joinRoom("RB-3");
  assert.deepEqual([client.state.roomId, client.state.toast], ["RB-3", null]);
});

test("dropped again as the seat came back, it is the next return that is told, with its own reason", async () => {
  await atTable(board("IN_PROGRESS"));
  const told = () => hub.calls.filter(([method]) => method === "ReportDisconnect").map(([, why]) => why);
  hub.answers.Reconnect = (roomId) => (seat(board("IN_PROGRESS"))(roomId), hub.drop(new Error("second")));
  hub.drop(new Error("first"));
  await hub.back();
  await settle();
  assert.deepEqual(told(), []);
  hub.answers.Reconnect = seat(board("IN_PROGRESS"));
  await hub.back();
  await settle();
  assert.deepEqual(told(), ["second"]);
});
