// Run from clients/web with node --test scripts/hover.test.mjs.
// The large preview of the card under the pointer, or held by a finger: the table's own hooks, run by React in a component
// that draws nothing, on a page that has no more to it than they ask for.
import { strict as assert } from "node:assert";
import { mock, test } from "node:test";
import { createElement, useState } from "react";
import { flushSync } from "react-dom";
import { createRoot } from "react-dom/client";
import { renderToStaticMarkup } from "react-dom/server";
import { runnerImport } from "vite";

const heard = new Map();
const watching = new Set();
Object.assign(globalThis, {
  window: globalThis,
  document: { documentElement: { dataset: {} }, body: {}, querySelector: () => null, addEventListener() {} },
  location: new URL("http://127.0.0.1/"),
  HTMLIFrameElement: class {},
  addEventListener: (type, hear) => heard.set(type, (heard.get(type) ?? new Set()).add(hear)),
  removeEventListener: (type, hear) => heard.get(type)?.delete(hear),
  MutationObserver: class {
    constructor(tell) {
      this.observe = () => watching.add(tell);
      this.disconnect = () => watching.delete(tell);
    }
  },
});
// One run for both: a card tells the zoom that listens in its own copy of the module.
const both = {
  name: "both",
  resolveId: (id) => (id === "virtual:both" ? "\0both" : null),
  load: (id) => (id === "\0both" ? ["game/cards", "ui/Card", "ui/Zones", "ui/table/hooks"].map((file) => `export * from "/src/${file}";`).join("\n") : null),
};
const { Battlefield, CardZoom, catalogReady, holdToRead, hoverNow, loadCards, useCardZoom, useHoverAutoClear } = (await runnerImport("virtual:both", { configFile: false, plugins: [both] })).module;

let hover, setHover, held, setObjects;
const Preview = () => {
  [hover, setHover] = useState(null);
  useHoverAutoClear(hover, setHover);
  const [objects, set] = useState({});
  setObjects = set;
  [held] = useCardZoom(objects, () => {});
  return null;
};
const deaf = { addEventListener() {} };
flushSync(() => createRoot({ nodeType: 1, tagName: "DIV", ownerDocument: deaf, ...deaf }).render(createElement(Preview)));

const element = (...inside) => {
  const el = { isConnected: true, contains: (x) => x === el || inside.includes(x), matches: () => false };
  return el;
};
/** Something was put on the page or taken off it; the pointer has not moved. */
const pageChanged = () => flushSync(() => [...watching].forEach((tell) => tell()));
/** The pointer is over another element: it went there, or the page moved under it, which only a pointerover tells. */
const pointerOver = (target) => [...heard.get("pointerover")].forEach((hear) => hear({ target }));

test("a card that is taken off the page takes its preview along, though the pointer never moves", () => {
  const card = element();
  flushSync(() => setHover({ from: card }));
  pageChanged();
  assert.equal(hover?.from, card, "something else on the table changed");
  card.isConnected = false;
  pageChanged();
  assert.ok(!hover);
});

test("the preview stays while the pointer is on its card, and closes when it is over something else", () => {
  const art = element();
  const card = element(art);
  flushSync(() => setHover({ from: card }));
  flushSync(() => pointerOver(art));
  assert.equal(hover?.from, card);
  flushSync(() => pointerOver(element()));
  assert.ok(!hover);
});

test("a card closes no preview but its own: the next one under the pointer keeps the one it opened", () => {
  const [last, next] = [element(), element()];
  flushSync(() => setHover({ from: last }));
  flushSync(() => {
    setHover({ from: next });
    pointerOver(next);
  });
  assert.equal(hover?.from, next);
});

test("a card that becomes a copy of another under the pointer shows as what it is now; a name still shows the card it names", () => {
  const token = { objectId: "甲-1", cardNo: "映像", damage: 0 };
  const copy = { ...token, cardNo: "赐面守侍", damage: 2 };
  const seen = (from, objects) => hoverNow({ cardNo: token.cardNo, object: token, from }, objects);
  assert.deepEqual([seen(element(), { "甲-1": copy })].map((h) => [h.cardNo, h.object]), [["赐面守侍", copy]]);
  assert.equal(seen({ ...element(), matches: (s) => s === "[data-card-no]" }, { "甲-1": copy }).cardNo, "映像");
  assert.equal(seen(element(), {}).cardNo, "映像", "its element is about to go, and the preview with it");
});

/** A finger rests on the card until it opens. */
const hold = (cardNo, object, currentTarget) => {
  mock.timers.enable({ apis: ["setTimeout"] });
  holdToRead(cardNo, object).onPointerDown({ pointerType: "touch", isPrimary: true, clientX: 0, clientY: 0, currentTarget });
  flushSync(() => mock.timers.tick(450));
  mock.timers.reset();
};

test("a card held open is shown as it is now, and closes when it is taken off the page", () => {
  const unit = { objectId: "甲-1", cardNo: "映像", damage: 0 };
  const card = element();
  hold(unit.cardNo, unit, card);
  assert.deepEqual([held?.cardNo, held?.object], ["映像", unit]);
  const copy = { ...unit, cardNo: "赐面守侍", damage: 2 };
  flushSync(() => setObjects({ "甲-1": copy }));
  assert.deepEqual([held?.cardNo, held?.object], ["赐面守侍", copy]);
  card.isConnected = false;
  pageChanged();
  assert.ok(!held);
});

test("a battlefield that 草丛 takes the place of, and that comes back, is read as what lies there", () => {
  const site = { objectId: "战场-1", cardNo: "哨兵之塔", damage: 0, tags: [] };
  const seen = [];
  const drawn = (cardNo) =>
    Battlefield({
      bf: { battlefieldObjectId: site.objectId, cardNo, unitsBySide: {} },
      meId: "甲",
      oppId: "乙",
      objects: { [site.objectId]: { ...site, cardNo } },
      legal: new Map(),
      onZone: () => () => {},
      hover: (no, object, from) => seen.push({ cardNo: no, object, from }),
    });
  const art = (el) => (el?.props?.className === "field__card" ? el : [el?.props?.children].flat(Infinity).map((x) => x && art(x)).find(Boolean));
  const currentTarget = element();
  art(drawn("哨兵之塔")).props.onMouseEnter({ currentTarget });
  const now = (cardNo) => ({ [site.objectId]: { ...site, cardNo } });
  assert.equal(hoverNow(seen[0], now("草丛")).cardNo, "草丛");
  assert.equal(hoverNow(seen[0], now("哨兵之塔")).cardNo, "哨兵之塔");
});

test("草丛 is read lying down, like the battlefields printed so", async () => {
  const card = (category) => ({ name: category, category, colors: [], effect: "" });
  globalThis.fetch = async () => Response.json({ 哨兵之塔: card("战场"), 草丛: card("指示物战场"), 赐面守侍: card("单位") });
  loadCards();
  while (!catalogReady()) await new Promise((r) => setTimeout(r, 5));
  const lies = (cardNo) => /cardzoom--landscape.*hoverpreview__face--landscape/.test(renderToStaticMarkup(createElement(CardZoom, { cardNo, onClose() {} })));
  assert.deepEqual(["哨兵之塔", "草丛", "赐面守侍"].map(lies), [true, true, false]);
});

test("a unit's state says it wards off the next damage, and how many times when more than once", () => {
  const read = (...untilEndOfTurnEffects) => {
    const object = { objectId: "兵", tags: ["CARD_TYPE:UNIT"], damage: 0, basePower: 3, effectivePower: 3, untilEndOfTurnEffects };
    return renderToStaticMarkup(createElement(CardZoom, { cardNo: "赐面守侍", object, onClose() {} })).match(/抵挡[^<]*/)?.[0];
  };
  const NEXT = "PREVENT_NEXT_DAMAGE_THIS_TURN";
  assert.deepEqual([read(), read(NEXT), read(NEXT, `${NEXT}:2`, `${NEXT}:3`)], [undefined, "抵挡下一次伤害", "抵挡接下来 3 次伤害"]);
});
