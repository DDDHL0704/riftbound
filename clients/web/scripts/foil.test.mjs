// Run from clients/web with node --test scripts/foil.test.mjs.
// The shine of rare cards: which cards have one, and where the light goes as the mouse or a finger moves. The hook is run
// by React in a component that draws nothing, on a page that has no more to it than it asks for.
import { strict as assert } from "node:assert";
import { afterEach, mock, test } from "node:test";
import { createElement } from "react";
import { flushSync } from "react-dom";
import { createRoot } from "react-dom/client";
import { renderToStaticMarkup } from "react-dom/server";
import { runnerImport } from "vite";

const heard = new Map();
const page = { dataset: {} };
let lessMotion = false;
Object.assign(globalThis, {
  window: globalThis,
  document: { body: {}, documentElement: page, querySelector: () => null, addEventListener() {}, removeEventListener() {} },
  location: new URL("http://127.0.0.1/"),
  HTMLIFrameElement: class {},
  matchMedia: (query) => ({ matches: lessMotion && query.includes("reduced-motion") }),
  addEventListener: (type, hear) => heard.set(type, (heard.get(type) ?? new Set()).add(hear)),
  removeEventListener: (type, hear) => heard.get(type)?.delete(hear),
});
const files = ["game/cards", "game/foil", "game/motion", "ui/Card", "ui/Foil"];
const all = {
  name: "all",
  resolveId: (id) => (id === "virtual:all" ? "\0all" : null),
  load: (id) => (id === "\0all" ? files.map((file) => `export * from "/src/${file}";`).join("\n") : null),
};
const { Card, CardZoom, PeekImage, catalogReady, foilOf, handTilt, holdToRead, lightAt, listenCardZoom, loadCards, setBattleFx, useFoil, useShine } = (
  await runnerImport("virtual:all", { configFile: false, plugins: [all] })
).module;

const card = (rarity, more) => ({ name: rarity, category: "单位", colors: ["red"], effect: "", rarity, image: `https://example.test/${rarity}.webp`, ...more });
globalThis.fetch = async () =>
  Response.json({ 普通: card("common"), 不凡: card("uncommon"), 稀有: card("rare"), 史诗: card("epic"), 异画: card("showcase"), 战场: card("epic", { category: "战场" }), 无图: card("epic", { image: null }) });
loadCards();
while (!catalogReady()) await new Promise((r) => setTimeout(r, 5));

/** An element 200 px wide and high at `left`, 0, that keeps what is set on it. */
const element = (left = 0, tile = null) => {
  const vars = new Map();
  const el = {
    dataset: {},
    vars,
    style: { setProperty: (name, value) => vars.set(name, value), removeProperty: (name) => vars.delete(name) },
    getBoundingClientRect: () => ({ left, top: 0, width: 200, height: 200 }),
    contains: (x) => x === el,
    closest: () => tile,
    querySelector: () => null,
  };
  return el;
};
const lit = (el) => (el.vars.size ? [Number(el.vars.get("--fx")), Number(el.vars.get("--fy"))] : null);
const pointer = (type, target, x, y, pointerType = "mouse") => [...(heard.get(type) ?? [])].forEach((hear) => hear({ target, clientX: x, clientY: y, pointerType }));

const deaf = { addEventListener() {} };
let root;
/** What the browser tells of the fingers on the screen: those that are left, at their places. Answers whether the page may scroll. */
function touch(type, ...at) {
  let scrolls = true;
  const e = { touches: at.map(([clientX, clientY]) => ({ clientX, clientY })), cancelable: true, preventDefault: () => (scrolls = false) };
  [...(heard.get(type) ?? [])].forEach((hear) => hear(e));
  return scrolls;
}
/** Puts a large card on the page that follows the pointer so. */
function open(follow, on = true) {
  const el = element();
  const Large = () => {
    useFoil(Boolean(useShine(on ? "epic" : null)), follow).current = el;
    return null;
  };
  root = createRoot({ nodeType: 1, tagName: "DIV", ownerDocument: deaf, ...deaf });
  flushSync(() => root.render(createElement(Large)));
  return el;
}
afterEach(() => {
  flushSync(() => root?.unmount());
  root = undefined;
  lessMotion = false;
  page.dataset.motion = "normal";
  setBattleFx("rich");
});

test("rare, epic and showcase cards shine, commons and uncommons do not", () => {
  assert.deepEqual(["common", "uncommon", "rare", "epic", "showcase", undefined].map((r) => foilOf(r)), [null, null, "rare", "epic", "showcase", null]);
});

test("a foil copy from a pack shines as a rare does, and no less than its rarity", () => {
  assert.deepEqual(["common", "uncommon", "rare", "epic", "showcase", undefined].map((r) => foilOf(r, true)), ["rare", "rare", "rare", "epic", "showcase", "rare"]);
});

test("the light goes from edge to edge of a card, and stops there", () => {
  const box = { left: 100, top: 50, width: 200, height: 300 };
  assert.deepEqual(lightAt(box, 200, 200), { x: 0, y: 0 });
  assert.deepEqual(lightAt(box, 100, 350), { x: -1, y: 1 });
  assert.deepEqual(lightAt(box, 900, -900), { x: 1, y: -1 });
});

test("crossing a thin row does not throw the light from edge to edge", () => {
  assert.equal(lightAt({ left: 0, top: 0, width: 300, height: 24 }, 150, 24).y, 0.2);
});

test("the large picture of a rare card has the light over it, that of a plain card none", () => {
  const shows = (cardNo) => renderToStaticMarkup(createElement(PeekImage, { cardNo, className: "x" }));
  for (const [cardNo, level] of [["稀有", "rare"], ["史诗", "epic"], ["异画", "showcase"], ["战场", "epic"]]) {
    assert.match(shows(cardNo), /class="x peek[^"]* foiled"/);
    assert.match(shows(cardNo), new RegExp(`foil--${level}"`));
    assert.match(renderToStaticMarkup(createElement(CardZoom, { cardNo, onClose: () => {} })), new RegExp(`foil--${level}"`));
  }
  for (const cardNo of ["普通", "不凡"]) assert.doesNotMatch(shows(cardNo), /foil/);
  assert.equal(shows("无图"), "");
});

test("a card in the hand has it, one on the table or face down does not", () => {
  const draw = (props) => renderToStaticMarkup(createElement(Card, { cardNo: "异画", ...props }));
  assert.match(draw({ size: "hand" }), /foil--showcase/);
  assert.doesNotMatch(draw({ size: "board" }), /foil/);
  assert.doesNotMatch(draw({ size: "hand", faceDown: true }), /foil/);
});

test("a card looked at by itself turns with the mouse on it, and lies down when the mouse leaves", () => {
  const el = open("itself");
  pointer("pointermove", el, 150, 50);
  assert.deepEqual(lit(el), [0.5, -0.5]);
  pointer("pointermove", element(), 150, 50);
  assert.equal(lit(el), null);
});

test("the preview beside a small card turns as the mouse crosses the small card", () => {
  const el = open("pointed");
  pointer("pointermove", element(0, element(1000)), 1050, 100);
  assert.deepEqual(lit(el), [-0.5, 0]);
});

test("a card held open turns with the finger wherever that is, and lies down when it lifts", () => {
  const el = open("held");
  pointer("pointermove", element(), 175, 900, "touch");
  assert.deepEqual(lit(el), [0.75, 1]);
  pointer("pointerup", element(), 175, 900, "touch");
  assert.equal(lit(el), null);
});

test("a touch the system takes away leaves no light behind, and one without a finger does nothing", () => {
  const el = open("held");
  touch("touchmove", [150, 100]);
  assert.deepEqual(lit(el), [0.5, 0]);
  touch("touchcancel");
  assert.equal(lit(el), null);
  touch("touchmove");
  assert.equal(lit(el), null);
});

test("the finger that holds a card open does not scroll the page, but once the card is gone the page scrolls again", () => {
  mock.timers.enable({ apis: ["setTimeout"] });
  const show = (more) => flushSync(() => root.render(more));
  const deafen = listenCardZoom(() => show(createElement(Zoomed)));
  // What CardZoom does for as long as it is there, without drawing it.
  const Zoomed = () => (CardZoom({ cardNo: "没有这张", onClose() {} }), null);
  const hold = () => {
    holdToRead("史诗").onPointerDown({ pointerType: "touch", isPrimary: true, pointerId: 1, clientX: 50, clientY: 50, currentTarget: element() });
    mock.timers.tick(450);
  };
  try {
    root = createRoot({ nodeType: 1, tagName: "DIV", ownerDocument: deaf, ...deaf });
    hold();
    assert.equal(touch("touchmove", [60, 50]), false);
    show(null);
    assert.equal(touch("touchmove", [60, 50]), true, "its card left play under the finger");
    hold();
    assert.equal(touch("touchend", [90, 90]), true);
    assert.equal(touch("touchmove", [60, 50]), false, "another finger was lifted");
    touch("touchcancel");
    assert.equal(touch("touchmove", [60, 50]), true, "none is left");
  } finally {
    [...heard.get("pointercancel")].forEach((hear) => hear({ type: "pointercancel", pointerId: 1 }));
    deafen();
    mock.timers.reset();
  }
});

test("while the pointer rests the card lies flat to be read, its light where it was", () => {
  mock.timers.enable({ apis: ["setTimeout"] });
  try {
    const el = open("itself");
    pointer("pointermove", el, 150, 100);
    mock.timers.tick(399);
    assert.ok(!("flat" in el.dataset));
    mock.timers.tick(1);
    assert.ok("flat" in el.dataset);
    assert.deepEqual(lit(el), [0.5, 0]);
    pointer("pointermove", el, 140, 100);
    assert.ok(!("flat" in el.dataset));
  } finally {
    mock.timers.reset();
  }
});

test("nothing turns with 动画速度 off or where the system asks for less motion", () => {
  const el = open("itself");
  pointer("pointermove", el, 150, 100);
  page.dataset.motion = "off";
  pointer("pointermove", el, 160, 100);
  assert.equal(lit(el), null, "switched off with the card open");
  page.dataset.motion = "normal";
  lessMotion = true;
  pointer("pointermove", el, 150, 100);
  assert.equal(lit(el), null);
});

test("with 战斗特效 on 简单 no card shines or turns, from the moment it is chosen", () => {
  const el = open("itself");
  pointer("pointermove", el, 150, 100);
  assert.deepEqual(lit(el), [0.5, 0]);
  flushSync(() => setBattleFx("plain"));
  assert.equal(lit(el), null);
  assert.equal(heard.get("pointermove").size, 0);
  assert.doesNotMatch(renderToStaticMarkup(createElement(PeekImage, { cardNo: "异画", className: "x" })), /foil/);
  assert.doesNotMatch(renderToStaticMarkup(createElement(Card, { cardNo: "异画", size: "hand" })), /foil/);
  flushSync(() => setBattleFx("rich"));
  assert.equal(heard.get("pointermove").size, 1);
});

test("a plain card listens to nothing, and a closed one no longer", () => {
  open("itself", false);
  assert.equal(heard.get("pointermove")?.size ?? 0, 0);
  flushSync(() => root.unmount());
  open("itself");
  assert.equal(heard.get("pointermove").size, 1);
  flushSync(() => root.unmount());
  assert.equal(heard.get("pointermove").size, 0);
});

test("a hand card turns toward the mouse, not toward a finger, which drags it", () => {
  const el = element();
  handTilt.onPointerMove({ currentTarget: el, pointerType: "touch", clientX: 150, clientY: 100 });
  assert.equal(lit(el), null);
  handTilt.onPointerMove({ currentTarget: el, pointerType: "mouse", clientX: 150, clientY: 100 });
  assert.deepEqual(lit(el), [0.5, 0]);
  handTilt.onPointerLeave({ currentTarget: el });
  assert.equal(lit(el), null);
});
