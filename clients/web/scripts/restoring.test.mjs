// Run from clients/web with node --test scripts/restoring.test.mjs.
// What the pages show and let the player do while the seat is on its way back, and after an answer that did not come. The
// components are run by React without a browser; their element trees are read.
import { strict as assert } from "node:assert";
import { beforeEach, test } from "node:test";
import * as signalR from "@microsoft/signalr";
import { createElement } from "react";
import { flushSync } from "react-dom";
import { createRoot } from "react-dom/client";
import { renderToStaticMarkup } from "react-dom/server";
import { runnerImport } from "vite";

const deaf = { addEventListener() {}, removeEventListener() {} };
const store = () => {
  const items = new Map();
  return { getItem: (k) => items.get(k) ?? null, setItem: (k, v) => void items.set(k, String(v)), removeItem: (k) => void items.delete(k) };
};
Object.assign(globalThis, deaf, {
  window: globalThis,
  document: { ...deaf, activeElement: null, querySelector: () => null, querySelectorAll: () => [], documentElement: { dataset: {}, style: { setProperty() {} } }, body: { nodeType: 1 } },
  localStorage: store(),
  sessionStorage: store(),
  location: new URL("http://127.0.0.1/"),
  matchMedia: () => ({ ...deaf, matches: false }),
  requestAnimationFrame: () => 0,
  cancelAnimationFrame() {},
  HTMLElement: class {},
  HTMLIFrameElement: class {},
  fetch: () => Promise.reject(new Error("no server")),
});
const all = {
  name: "all",
  resolveId: (id) => (id === "virtual:all" ? "\0all" : null),
  load: (id) =>
    id === "\0all"
      ? [
          'export { App } from "/src/App.tsx"; export { client } from "/src/net/client.ts"; export { Table } from "/src/ui/Table.tsx"; export { Rail } from "/src/ui/Rail.tsx";',
          'export { SetupScreen, LobbyScreen, Unfinished } from "/src/ui/Lobby.tsx"; export { ReportPanel } from "/src/ui/Account.tsx"; export { usePractice } from "/src/ai/practice.ts";',
          'export { tapThenRecycle } from "/src/ui/table/runes.ts"; export { saveDeck, deleteDeck } from "/src/game/decks.ts"; export { rememberDeck } from "/src/ui/DeckShelf.tsx"; export { MatchTime } from "/src/ui/table/Clock.tsx";',
        ].join("\n")
      : null,
};
const ui = (await runnerImport("virtual:all", { configFile: false, plugins: [all] })).module;
const { client } = ui;

const within = (x) => (Array.isArray(x) ? x.flatMap(within) : x?.props ? [x, ...within(x.props.children)] : []);
const words = (x) => (Array.isArray(x) ? x.map(words).join("") : typeof x === "string" || typeof x === "number" ? String(x) : x?.props ? words(x.props.children) : "");
/** What follows from what just happened has happened: a few turns of the event loop, however slow each is. */
const settle = async () => {
  for (let turn = 0; turn < 5; turn++) await new Promise((r) => setTimeout(r, 2));
};
/** A component kept running by React: what it draws, its buttons by their words, and new props for it. */
function run(component, props) {
  let drawn;
  const root = createRoot({ nodeType: 1, tagName: "DIV", ownerDocument: deaf, ...deaf });
  const Page = (now) => ((drawn = component(now)), null);
  const draw = (more) => flushSync(() => root.render(createElement(Page, (props = { ...props, ...more }))));
  draw();
  return {
    draw,
    parts: () => within(drawn),
    text: () => words(drawn),
    button: (label) => within(drawn).find((x) => x.type === "button" && words(x) === label)?.props,
    press: (label) => flushSync(() => void within(drawn).find((x) => x.type === "button" && words(x) === label).props.onClick()),
    close: () => flushSync(() => root.unmount()),
  };
}

const ROOM = "RB-1";
const FRESH = { ...client.state, handle: "ann", phase: "lobby", server: "http://127.0.0.1:5088" };
const zones = Object.fromEntries(["hand", "base", "baseCards", "baseRunes", "battlefields", "graveyard", "banished", "legendZone", "championZone"].map((zone) => [zone, []]));
const player = (id, more) => ({ id, name: id, score: 0, runePool: {}, zones, objects: {}, ...more });
const UNIT = { objectId: "U", cardNo: "OGN·136/298", controllerId: "ann", ownerId: "ann", tags: ["CARD_TYPE:UNIT"], damage: 0, power: 3, basePower: 3, effectivePower: 3, location: { zone: "BASE" } };
const game = (more = {}) => ({
  tick: 7, turnNumber: 3, activePlayerId: "ann", stack: [], timing: { roomStatus: "IN_PROGRESS" }, table: { battlefields: ["F", "G"].map((battlefieldObjectId) => ({ battlefieldObjectId, unitsBySide: {}, standbySlots: [] })) },
  players: { ann: player("ann", { objects: { U: UNIT }, zones: { ...zones, base: ["U"], baseCards: ["U"] } }), bob: player("bob") }, ...more,
});
const PASS = { promptId: "p1", snapshotTick: 7, actionable: true, candidates: [{ action: "PASS_PRIORITY", enabled: true }] };
beforeEach(() => client.set({ ...FRESH }));

test("while the seat is away the page stands as if a command were on its way, says so, and has a way out", () => {
  client.set({ phase: "room", roomId: ROOM, snapshot: game(), prompt: PASS });
  const app = run(ui.App, {});
  const table = () => app.parts().find((x) => x.type === ui.Table).props.state;
  assert.deepEqual([table().pending, app.text()], [false, ""]);
  flushSync(() => client.set({ connectionNote: "连接中断，正在重连…", restoring: true }));
  assert.deepEqual([table().pending, app.text()], [true, "连接中断，正在重连…返回大厅"]);
  // The connection is there again, the seat is not.
  flushSync(() => client.set({ connectionNote: "" }));
  assert.deepEqual([table().pending, app.text()], [true, "正在恢复对局…返回大厅"]);
  app.press("返回大厅");
  assert.deepEqual([client.state.phase, client.state.restoring, app.text()], ["lobby", false, ""]);
  app.close();
});

test("the clocks stand still while the seat is away, and go on from what comes back with it", (t) => {
  let now = 1000;
  t.mock.method(performance, "now", () => now);
  const clock = { matchElapsedMs: 60_000, matchRunning: true, runningPlayerIds: [], playerElapsedMs: {}, revision: 1 };
  client.set({ phase: "room", roomId: ROOM, snapshot: game({ clock }) });
  const read = (shown) => renderToStaticMarkup(createElement(ui.MatchTime, { clock: shown, className: "t" })).replace(/<[^>]+>/g, "").match(/\d+:\d\d/)[0];
  assert.equal(read(clock), "1:00");
  now += 5000;
  assert.equal(read(clock), "1:05");
  client.set({ restoring: true });
  now += 30_000;
  assert.equal(read(clock), "1:05");
  const back = { ...clock, matchElapsedMs: 80_000 };
  client.set({ snapshot: game({ clock: back }), restoring: false });
  assert.equal(read(back), "1:20");
});

test("loaded again in the middle of a game, the room says that the game is on its way instead of asking for a deck", () => {
  const draw = (state) => {
    const page = run(ui.SetupScreen, { state: { ...FRESH, phase: "room", roomId: ROOM, ...state }, snapshot: null, prompt: null });
    page.close();
    return page.parts().some((x) => x.props.code === ROOM) ? page.text() + page.parts().map((x) => x.type.name ?? "").join() : "";
  };
  const waiting = draw({});
  assert.match(waiting, /正在恢复对局…/);
  assert.match(waiting, /返回大厅/);
  assert.doesNotMatch(waiting, /选择卡组|Seat/);
  // A room just opened has its seat before its first board.
  const opened = draw({ session: { reconnectToken: "t" } });
  assert.match(opened, /Seat/);
  assert.doesNotMatch(opened, /正在恢复对局/);
});

test("the way back into an unfinished game shows in its row and can be called off, also by turning to another page", async (t) => {
  t.mock.method(client, "listUnfinished", async () => [{ roomId: ROOM, players: ["ann", "bob"], updatedAt: 0, canRecoverDirectly: true }]);
  const asked = [];
  t.mock.method(client, "askSeat", (roomId) => (asked.push(roomId), new Promise(() => {})));
  const list = run(ui.Unfinished, { handle: "ann", disabled: false });
  await settle();
  list.press("回到对局");
  list.draw({ entering: client.state.entering?.roomId });
  assert.deepEqual(asked, [ROOM]);
  assert.match(list.text(), /正在恢复对局…取消/);
  assert.equal(list.button("移除"), undefined);
  list.press("取消");
  assert.equal(client.state.entering, null);
  list.draw({ entering: undefined });
  list.press("回到对局");
  assert.equal(client.state.entering.roomId, ROOM);
  list.close();
  assert.equal(client.state.entering, null);
});

test("runes are only recycled after a tap that went through, at the same table, and only those still allowed", async (t) => {
  const sent = [];
  const prompt = (...ids) => ({ ...PASS, candidates: [{ action: "RECYCLE_RUNE", enabled: true, sources: ids.map((id) => ({ id })) }] });
  const go = async (tapped, then = () => {}) => {
    sent.length = 0;
    client.set({ ...FRESH, phase: "room", roomId: ROOM, snapshot: game(), prompt: prompt("R1", "R2"), toast: null });
    t.mock.method(client, "submit", async ({ cmdType, sourceObjectIds }) => {
      sent.push([cmdType, ...sourceObjectIds]);
      if (cmdType === "RECYCLE_RUNE") return { accepted: true };
      then();
      return tapped;
    });
    await ui.tapThenRecycle(["R1", "R2"], ["R1", "R2"]);
    return sent.map((c) => c.join(" "));
  };
  const TAP = "TAP_RUNE R1 R2", DONE = { accepted: true };
  assert.deepEqual(await go(DONE), [TAP, "RECYCLE_RUNE R1 R2"]);
  assert.deepEqual(await go(DONE, () => client.set({ prompt: prompt("R2") })), [TAP, "RECYCLE_RUNE R2"]);
  assert.deepEqual(await go({ accepted: false }), [TAP], "refused");
  assert.deepEqual(await go(null), [TAP], "cut off");
  assert.deepEqual(await go(DONE, () => client.set({ roomId: "RB-2" })), [TAP], "at another table");
  assert.deepEqual(await go(DONE, () => client.set({ snapshot: game({ series: { gameNumber: 2 } }) })), [TAP], "in the next game");
  assert.equal(client.state.toast, null);
  assert.deepEqual(await go(DONE, () => client.set({ prompt: prompt() })), [TAP]);
  assert.match(client.state.toast.text, /不能回收/);
});

/** A move of U to one of two battlefields: the last thing to choose sends it. */
const moving = (promptId) => {
  const bindings = [{ field: "sourceObjectId", metadataKey: "sourceObjectId" }, { field: "destination", metadataKey: "destination" }];
  const destinationChoices = ["F", "G"].map((id) => ({ id, label: id }));
  const sourceRequirements = [{ sourceObjectId: "U", origin: "BASE", destinationChoices }];
  return { ...PASS, promptId, candidates: [{ action: "MOVE_UNIT", label: "移动单位", enabled: true, sources: [{ id: "U" }], metadata: { sourceRequirements }, commandTemplate: { cmdType: "MOVE_UNIT", bindings } }] };
};

test("what was chosen while nothing could be sent stays to be confirmed, and is told of when the game moves on", async (t) => {
  const sent = [];
  t.mock.method(client, "submit", async (cmd) => (sent.push(cmd.cmdType), null));
  const chosen = () => {
    client.set({ ...FRESH, phase: "room", roomId: ROOM, snapshot: game(), prompt: moving("p1"), toast: null });
    const table = run(ui.Table, { state: client.state, snapshot: client.state.snapshot, prompt: client.state.prompt });
    const bar = () => table.parts().find((x) => x.type.name === "PickBar")?.props;
    flushSync(() => table.parts().find((x) => x.type.name === "Battlefield").props.render("U"));
    return { table, bar };
  };
  const { table, bar } = chosen();
  const update = async (more) => {
    client.set(more);
    table.draw({ state: client.state, prompt: client.state.prompt, snapshot: client.state.snapshot });
    await settle();
  };
  const unit = () => within(table.parts().find((x) => x.type.name === "Battlefield").props.render("U")).find((x) => x.type.name === "Card").props;
  // The unit is taken up while a command is still on its way.
  flushSync(() => unit().onClick({ stopPropagation() {} }));
  assert.equal(bar().pick.action.cmdType, "MOVE_UNIT");
  await update({ pending: true });
  flushSync(() => bar().onChoose("F"));
  assert.deepEqual([sent, bar().pick.sel.destination, bar().busy], [[], "F", true]);
  await update({ pending: false });
  assert.equal(bar().busy, false);
  flushSync(() => bar().onConfirm());
  assert.deepEqual([sent, bar()], [["MOVE_UNIT"], undefined]);
  // Once more, and the answer brings another prompt.
  flushSync(() => unit().onClick({ stopPropagation() {} }));
  await update({ pending: true });
  flushSync(() => bar().onChoose("F"));
  await update({ pending: false, prompt: moving("p2") });
  assert.deepEqual([sent.length, bar()], [1, undefined]);
  assert.match(client.state.toast.text, /请按最新提示重新操作/);
  table.close();
});

test("giving up is asked about anew after a drop, in another room and in the next game, and waits for a command under way", async () => {
  const rail = run(ui.Rail, { state: { ...FRESH, phase: "room", roomId: ROOM }, snapshot: game({ series: { bestOf: 3, gameNumber: 1, wins: {} } }), prompt: null, objects: {} });
  const asks = () => /确定认输？/.test(rail.text());
  const state = (more) => ({ state: { ...FRESH, phase: "room", roomId: ROOM, ...more } });
  for (const change of [state({ restoring: true, pending: true }), state({ roomId: "RB-2" }), { snapshot: game({ series: { bestOf: 3, gameNumber: 2, wins: {} } }) }]) {
    rail.press("认输");
    assert.equal(asks(), true);
    rail.draw(change);
    await settle();
    assert.equal(asks(), false);
  }
  rail.press("认输");
  rail.draw(state({ pending: true }));
  assert.equal(rail.parts().find((x) => x.type === "button" && /btn--danger/.test(x.props.className)).props.disabled, true);
  rail.close();
});

test("the computer is not called to a practice match that is over, which still counts as one", async (t) => {
  let built = 0;
  t.mock.method(signalR.HubConnectionBuilder.prototype, "build", () => (built++, { on() {}, onreconnecting() {}, onreconnected() {}, onclose() {}, start: async () => {}, stop: async () => {}, invoke: async () => null }));
  t.mock.method(client, "toast", () => {});
  localStorage.setItem("riftbound.web.practice.keys", JSON.stringify({ bob: "k" }));
  let practice;
  const page = run(() => ((practice = ui.usePractice()), null), {});
  for (const timing of [{ roomStatus: "FINISHED", winnerPlayerId: "ann" }, { roomStatus: "FINISHED" }]) {
    flushSync(() => client.set({ phase: "room", roomId: ROOM, snapshot: game({ mode: "practice", timing }) }));
    await settle();
    assert.deepEqual([practice?.roomId, practice?.handle, built], [ROOM, "bob", 0]);
    flushSync(() => client.set({ phase: "lobby", roomId: "", snapshot: null }));
    assert.equal(practice, null);
  }
  flushSync(() => client.set({ phase: "room", roomId: ROOM, snapshot: game({ mode: "practice" }) }));
  await settle();
  assert.equal(practice.handle, "bob");
  flushSync(() => client.set({ ...FRESH }));
  page.close();
});

test("a report closed before it was sent closes nothing later, and says it if it did not go out", async (t) => {
  let answer;
  t.mock.method(client, "reportIssue", () => new Promise((resolve) => (answer = resolve)));
  const report = () => {
    let closed = 0;
    const panel = run(ui.ReportPanel, { onClose: () => void closed++ });
    flushSync(() => panel.parts().find((x) => x.type === "textarea").props.onChange({ target: { value: "有问题" } }));
    panel.press("发送");
    return { panel, closed: () => closed };
  };
  let { panel, closed } = report();
  answer({ accepted: true });
  await settle();
  assert.equal(closed(), 1);
  panel.close();
  ({ panel, closed } = report());
  assert.ok(panel.button("关闭"), "it goes out all the same");
  panel.close();
  answer({ accepted: true });
  await settle();
  assert.equal(closed(), 0);
  ({ panel, closed } = report());
  panel.close();
  answer(null);
  await settle();
  assert.deepEqual([closed(), client.state.toast.text], [0, "反馈没有发出去，请稍后再试。"]);
});

test("a room is opened once at a time, and not while the server is out of reach", async (t) => {
  let answer, opened = 0;
  t.mock.method(client, "createRoom", () => (opened++, new Promise((resolve) => (answer = resolve))));
  const DECK = { id: "d", name: "预组", legendCardNo: "", championCardNo: "", mainDeck: [], runeDeck: [], battlefields: [] };
  t.mock.method(globalThis, "fetch", async (url) => ({ ok: /preconstructed/.test(url), status: 0, json: async () => [DECK] }));
  const state = { ...FRESH, server: "http://127.0.0.1:5099", friends: [], online: [] };
  const lobby = run(ui.LobbyScreen, { state });
  await settle();
  const create = () => lobby.button("创建房间");
  assert.equal(create().disabled, false);
  flushSync(() => void create().onClick());
  assert.deepEqual([opened, create().disabled], [1, true]);
  answer(null);
  await settle();
  assert.equal(create().disabled, false);
  lobby.draw({ state: { ...state, connectionNote: "连接中断，正在重连…" } });
  assert.equal(create().disabled, true);
  assert.equal(lobby.parts().find((x) => x.type.name === "PracticeTray").props.disabled, true);
  lobby.close();
});

/** What the page offers with its word: the button is a part of its own. */
const offers = () => {
  const app = run(ui.App, {});
  const part = app.parts().find((x) => x.type.name === "SearchAgain");
  return { app, offer: part ? run(part.type, part.props) : app };
};
const OWN = { id: "own", name: "", custom: true, legendCardNo: "L", championCardNo: "C", mainDeck: Array(40).fill("C"), runeDeck: Array(12).fill("R"), battlefields: ["F", "G", "H"], sideboard: [] };
const holds = (deck) => (ui.saveDeck(deck), ui.rememberDeck(deck.id));

test("a search to make again waits in the lobby with its button, and any other word goes by itself", (t) => {
  t.mock.timers.enable({ apis: ["setTimeout"] });
  const passes = (ms) => flushSync(() => t.mock.timers.tick(ms));
  holds(OWN);
  client.toast("这局已经结束了。", "info");
  const plain = offers().app;
  assert.equal(plain.text(), "这局已经结束了。");
  passes(5000);
  assert.equal(plain.text(), "");
  plain.close();
  client.toast("房间已关闭。", "info", { queue: "ranked", deckId: "own" });
  const { app, offer } = offers();
  passes(60_000);
  assert.equal(app.text(), "房间已关闭。");
  assert.ok(offer.button("重新匹配"));
  // Searching already, the button is gone and the words follow.
  flushSync(() => client.set({ phase: "matchmaking" }));
  assert.equal(app.parts().some((x) => x.type === "button" || x.type.name === "SearchAgain"), false);
  passes(5000);
  assert.equal(app.text(), "");
  for (const page of [app, offer]) page.close();
});

test("the search made again takes the deck as it is now, and is not offered without it", (t) => {
  t.mock.timers.enable({ apis: ["setTimeout"] });
  const sent = [];
  for (const queue of ["quick", "ranked"]) t.mock.method(client, `${queue}Match`, async (deck) => void sent.push([queue, deck.mainDeck]));
  holds(OWN);
  const turned = { ...OWN, mainDeck: Array(40).fill("N") };
  for (const queue of ["quick", "ranked"]) {
    holds(OWN);
    client.toast("房间已关闭。", "info", { queue, deckId: "own" });
    const { app, offer } = offers();
    flushSync(() => ui.saveDeck(turned));
    offer.press("重新匹配");
    assert.deepEqual(sent.splice(0), [[queue, turned.mainDeck]]);
    // Another deck is picked in the lobby, and this one again.
    flushSync(() => ui.rememberDeck("other"));
    assert.equal(offer.button("重新匹配"), undefined);
    flushSync(() => ui.rememberDeck("own"));
    assert.ok(offer.button("重新匹配"));
    flushSync(() => ui.saveDeck({ ...turned, mainDeck: ["N"] }));
    assert.equal(offer.button("重新匹配"), undefined);
    flushSync(() => ui.saveDeck(turned));
    assert.ok(offer.button("重新匹配"));
    flushSync(() => ui.deleteDeck("own"));
    assert.equal(offer.button("重新匹配"), undefined);
    // Without it, the words go by themselves.
    flushSync(() => t.mock.timers.tick(5000));
    assert.equal(app.text(), "");
    for (const page of new Set([app, offer])) page.close();
  }
});

test("the unfinished games are read again when the server closes one of them", async (t) => {
  let games = [{ roomId: ROOM, players: ["ann", "bob"], updatedAt: 0, canRecoverDirectly: true }];
  t.mock.method(client, "listUnfinished", async () => games);
  const list = run(ui.Unfinished, { handle: "ann", closed: null, disabled: false });
  await settle();
  assert.ok(list.button("回到对局"));
  games = [];
  list.draw({ closed: ROOM });
  await settle();
  assert.equal(list.button("回到对局"), undefined);
  list.close();
});
