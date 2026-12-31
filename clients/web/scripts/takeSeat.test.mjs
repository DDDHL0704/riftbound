// Run from clients/web with node --test scripts/takeSeat.test.mjs.
// A page that was in a room and comes back to it: with its token, or by account where another page of it has the new one.
import { strict as assert } from "node:assert";
import { test } from "node:test";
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
});
const { GameClient } = (await runnerImport("./src/net/client.ts", { configFile: false })).module;

const ROOM = "RB-1";
const refused = (code) => ({ code, text: `服务端：${code}`, dropped: false });
const DROPPED = { code: "", text: "", dropped: true };
const TABLE = { tournamentId: "cup", round: 2, table: 1, attempt: 1, roomId: ROOM };

const SEATED = "riftbound.web.seated";
const ANN = "ann@http://127.0.0.1:5088";
/** Another tab of the account, or of another account, in the same browser. */
function tab(handle = "ann") {
  const client = new GameClient();
  client.set({ handle, server: "http://127.0.0.1:5088", phase: "lobby" });
  client.connection = { invoke: async () => ({ state: "QUEUED" }) };
  return client;
}

const sits = (client, roomId) => (client.sitDown({ roomId, payload: { reconnectToken: "new" } }), client);

/**
 * Has a page take its seat back while the server answers each way of asking like this; gives what it asked and where it
 * ended. The account sat down there last, but for what its other tabs did `meanwhile`.
 */
async function back(answers, { cup, detail, meanwhile } = {}) {
  sessionStorage.setItem("riftbound.web.tournamentRooms", JSON.stringify(cup ? { [ROOM]: cup } : {}));
  localStorage.removeItem(SEATED);
  const client = sits(tab(), ROOM);
  meanwhile?.();
  const asked = [];
  let filled = 0;
  client.askSeat = async (roomId, method, ...args) => {
    asked.push([method, ...args]);
    const answer = answers[method];
    return typeof answer === "function" ? answer(client) : answer ?? null;
  };
  client.connection = { invoke: async (method, id) => (method !== "GetTournament" ? null : typeof detail === "function" ? detail(client) : id === cup ? detail ?? null : null) };
  client.fillHistory = async () => void filled++;
  await client.takeSeatBack(ROOM, "old");
  return { asked, phase: client.state.phase, toast: client.state.toast?.text ?? null, filled, page: client.pendingTournamentPage() };
}
const RECONNECT = ["Reconnect", ROOM, "ann", "old"];
const JOIN = ["JoinRoom", ROOM, "ann", null];
const STALE = { Reconnect: refused("INVALID_RECONNECT_TOKEN") };
const kept = { phase: "room", toast: null, filled: 1, page: null };

test("a page whose token another page of the account has used up sits down again, once, and stays at the table", async () => {
  assert.deepEqual(await back({}), { asked: [RECONNECT], ...kept });
  assert.deepEqual(await back(STALE), { asked: [RECONNECT, JOIN], ...kept });
});

test("a page that cannot sit down again goes back to the lobby and says why, without a third try", async () => {
  const lost = async (code) => {
    const { asked, phase, toast } = await back({ ...STALE, JoinRoom: refused(code) });
    assert.deepEqual([asked, phase], [[RECONNECT, JOIN], "lobby"]);
    return toast;
  };
  assert.match(await lost("MATCH_NOT_FOUND"), /这局已经不在了/);
  // Turned away for anything else, the seat is still there.
  assert.match(await lost(""), /未完成对局里回去/);
  assert.match(await lost("INVALID_RECONNECT_TOKEN"), /未完成对局里回去/);
});

test("only a token that is no good is answered with another ask", async () => {
  for (const [code, says] of [["PLAYER_NOT_IN_ROOM", /不在这个房间/], ["MATCH_NOT_FOUND", /已经不在了/], ["RECOVERY_INCONSISTENT", /旧版本的存档/], ["RATE_LIMITED", /服务端：RATE_LIMITED/]]) {
    const { asked, phase, toast } = await back({ Reconnect: refused(code) });
    assert.deepEqual([asked, phase], [[RECONNECT], "lobby"], code);
    assert.match(toast, says);
  }
  // With the connection gone again, the page waits at the table for the next one.
  assert.deepEqual(await back({ Reconnect: DROPPED }), { asked: [RECONNECT], ...kept, filled: 0 });
  assert.deepEqual(await back({ ...STALE, JoinRoom: DROPPED }), { asked: [RECONNECT, JOIN], ...kept, filled: 0 });
});

test("a tournament's seat is asked for with its table, while it is still to be played", async () => {
  const at = { ...TABLE, opponent: "bob", arrivalDeadline: null };
  const SIT = ["JoinTournamentMatch", TABLE];
  assert.deepEqual(await back(STALE, { cup: "cup", detail: { myMatch: at } }), { asked: [RECONNECT, SIT], ...kept });
  const out = { phase: "lobby", filled: 0, page: "cup" };
  const no = "没能自动接回这局，点「回到对局」就能回去。";
  assert.deepEqual(await back({ ...STALE, JoinTournamentMatch: refused("PHASE_NOT_ALLOWED") }, { cup: "cup", detail: { myMatch: at } }), { asked: [RECONNECT, SIT], ...out, toast: no });
  assert.deepEqual(await back(STALE, { cup: "cup" }), { asked: [RECONNECT], ...out, toast: no });
  // Settled, or this player is at another table by now.
  for (const myMatch of [null, { ...at, round: 3, roomId: "RB-2" }]) {
    assert.deepEqual(await back(STALE, { cup: "cup", detail: { myMatch } }), { asked: [RECONNECT], ...out, toast: "这一桌已经判完了，结果看比赛页。" });
  }
});

test("a player who left the room meanwhile is not put back into it", async () => {
  const leaves = (answer) => (client) => (client.leaveRoom(), answer);
  assert.deepEqual(await back({ Reconnect: leaves(refused("INVALID_RECONNECT_TOKEN")) }), { asked: [RECONNECT], phase: "lobby", toast: null, filled: 0, page: null });
  assert.deepEqual((await back(STALE, { cup: "cup", detail: leaves({ myMatch: TABLE }) })).asked, [RECONNECT]);
  assert.deepEqual(await back({ ...STALE, JoinRoom: leaves(refused("MATCH_NOT_FOUND")) }), { asked: [RECONNECT, JOIN], phase: "lobby", toast: null, filled: 0, page: null });
});

test("a page does not call the account back from where another tab has gone since", async () => {
  // What the server gives a seat for ends the account's search, and closes the room where it waits alone.
  const lobby = { asked: [RECONNECT], phase: "lobby", toast: "没能自动接回这局，可以在大厅的未完成对局里回去。", filled: 0, page: null };
  const other = () => sits(tab(), ROOM);
  const opens = () => { const client = other(); client.leaveRoom(); sits(client, "RB-NEW"); };
  const seats = () => JSON.parse(localStorage.getItem(SEATED));
  // It left, and waits for someone in a new room.
  assert.deepEqual(await back(STALE, { meanwhile: opens }), lobby);
  assert.deepEqual(seats(), { [ANN]: "RB-NEW" }, "which this page's way out leaves alone");
  // It left, and searches for a match; or it searches from a tab that was in no room.
  assert.deepEqual(await back(STALE, { meanwhile: () => (other().leaveRoom(), void tab().quickMatch({})) }), lobby);
  assert.deepEqual(await back(STALE, { meanwhile: () => void tab().rankedMatch({}) }), lobby);
  assert.deepEqual(seats(), {});
  // It only left.
  assert.deepEqual(await back(STALE, { meanwhile: () => other().leaveRoom() }), lobby);
  // A tournament's seat goes by the same rule.
  assert.deepEqual((await back(STALE, { cup: "cup", detail: { myMatch: TABLE }, meanwhile: opens })).asked, [RECONNECT]);
  // Another account's tab is no matter.
  const bob = () => (sits(tab("bob"), ROOM).leaveRoom(), void tab("bob").quickMatch({}));
  assert.deepEqual(await back(STALE, { meanwhile: bob }), { asked: [RECONNECT, JOIN], ...kept });
});

test("a connection lost while the tournament is read leaves the page at its table for the next one", async () => {
  const lost = (message) => () => Promise.reject(new Error(message));
  const cut = await back(STALE, { cup: "cup", detail: lost("Invocation canceled due to the underlying connection being closed.") });
  assert.deepEqual(cut, { asked: [RECONNECT], ...kept, filled: 0 });
  const refusedIt = await back(STALE, { cup: "cup", detail: lost("An unexpected error occurred invoking 'GetTournament' on the server. HubException: RATE_LIMITED:3") });
  assert.deepEqual(refusedIt, { asked: [RECONNECT], phase: "lobby", toast: "没能自动接回这局，点「回到对局」就能回去。", filled: 0, page: "cup" });
});
