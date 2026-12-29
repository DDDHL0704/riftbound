// Run from clients/web with node --test scripts/cardChoice.test.mjs. Vite resolves the app's TypeScript imports.
// Several cards picked off one list, of which some do not go together. The hook is run without a browser: a render makes one click.
import { strict as assert } from "node:assert";
import { test } from "node:test";
import { createElement } from "react";
import { flushSync } from "react-dom";
import { createRoot } from "react-dom/client";
import { renderToStaticMarkup } from "react-dom/server";
import { runnerImport } from "vite";

const deaf = { addEventListener() {}, removeEventListener() {} };
Object.assign(globalThis, deaf, {
  window: globalThis,
  document: { ...deaf, querySelector: () => null, querySelectorAll: () => [], documentElement: { dataset: {} }, body: { nodeType: 1 } },
  location: new URL("http://127.0.0.1/"),
  matchMedia: () => ({ ...deaf, matches: false }),
  requestAnimationFrame: () => 0,
  cancelAnimationFrame() {},
  HTMLIFrameElement: class {},
});
const { useCardChoice } = (await runnerImport("./src/ui/table/cardChoice.ts", { configFile: false })).module;
const { Rail } = (await runnerImport("./src/ui/Rail.tsx", { configFile: false })).module;
const { Table } = (await runnerImport("./src/ui/Table.tsx", { configFile: false })).module;

/* 远古巨龙 is played: A and B stand at one battlefield, C at the other, D and E in the base. */
const IDS = ["A", "B", "C", "D", "E"];
const GROUPS = [["A", "B"], ["D", "E"]];
const objects = Object.fromEntries(IDS.map((objectId) => [objectId, { objectId, cardNo: "OGN·136/298", controllerId: "乙", tags: ["CARD_TYPE:UNIT"] }]));
const asks = (max, exclusiveChoiceGroups) => {
  const step = { role: "target", label: "选择目标", required: false, choices: IDS.map((id) => ({ id, label: id })) };
  const metadata = { choiceId: "C", choiceWindow: "TRIGGER_CONFIRMATION", requiredCount: 0, maxCount: max, exclusiveChoiceGroups };
  const cand = { action: "CHOOSE_CARDS", enabled: true, metadata, selectionSteps: Array.from({ length: max }, () => step) };
  return { promptId: "1", actionable: true, view: { type: "CARD_CHOICE" }, candidates: [cand] };
};

/** The choice once these cards have been clicked, one after the other. */
const clicked = (prompt, ...ids) => {
  let choice;
  renderToStaticMarkup(
    createElement(() => {
      choice = useCardChoice(prompt, objects);
      if (ids.length) choice.toggle(ids.shift());
      return null;
    }),
  );
  return choice;
};
const after = (prompt, ...ids) => {
  const { picked, closed } = clicked(prompt, ...ids);
  return [picked.join(""), [...closed].join("")];
};

/** The cards of the decision box that can be clicked. */
const open = (prompt, cardChoice) => {
  const player = { zones: {}, objects: {}, runePool: {} };
  const props = { state: { handle: "甲", roomId: "RB-1" }, snapshot: { turnNumber: 3, activePlayerId: "甲", players: { 甲: player, 乙: player }, timing: {}, stack: [] }, prompt, objects, cardChoice };
  let rail;
  renderToStaticMarkup(createElement(() => ((rail = Rail(props)), null)));
  const parts = [];
  const walk = (x) => (Array.isArray(x) ? x.forEach(walk) : x?.props && (parts.push(x), walk(x.props.children)));
  walk(rail);
  const panel = parts.find((x) => x.type.name === "ChoicePanel");
  walk(panel.type(panel.props));
  return parts.filter((x) => x.props.object && x.props.onClick).map((x) => x.props.object.objectId).join("");
};

test("of the cards that do not go together only one can be picked, until it is put back", () => {
  const dragon = asks(3, GROUPS);
  assert.deepEqual(after(dragon), ["", ""]);
  assert.deepEqual(after(dragon, "A"), ["A", "B"]);
  assert.deepEqual(after(dragon, "A", "B"), ["A", "B"]);
  // What was picked first still counts, not only the last one.
  assert.deepEqual(after(dragon, "A", "E", "B", "D", "C"), ["AEC", "BD"]);
  assert.deepEqual(after(dragon, "A", "E", "A"), ["E", "D"]);
  assert.deepEqual(after(dragon, "A", "E", "A", "B"), ["EB", "AD"]);
});

test("in the decision box the card that does not go with those picked cannot be clicked", () => {
  const dragon = asks(3, GROUPS);
  assert.equal(open(dragon, clicked(dragon)), "ABCDE");
  assert.equal(open(dragon, clicked(dragon, "A", "E")), "ACE");
  assert.equal(open(dragon, clicked(dragon, "A", "E", "A")), "ABCE");
});

test("where the server names none that exclude each other, any may be picked up to the most it takes", () => {
  assert.deepEqual(after(asks(3), "A", "B", "D", "E"), ["ABD", ""]);
  assert.deepEqual(after(asks(1), "A", "B"), ["B", ""]);
});

const within = (x) => (Array.isArray(x) ? x.flatMap(within) : x?.props ? [x, ...within(x.props.children)] : []);
/** The same units on the table. A click there: which can be clicked next, which are lit and which picked, how those that look alike are numbered, and whether the box stands aside. */
const onTable = (max, exclusiveChoiceGroups) => {
  const at = (id) => (id < "C" ? { zone: "BATTLEFIELD", battlefieldObjectId: "F" } : id === "C" ? { zone: "BATTLEFIELD", battlefieldObjectId: "G" } : { zone: "BASE" });
  const units = Object.fromEntries(IDS.map((id) => [id, { ...objects[id], ownerId: "乙", damage: 0, power: 3, basePower: 3, effectivePower: 3, location: at(id) }]));
  const zones = Object.fromEntries(["hand", "base", "baseCards", "baseRunes", "battlefields", "graveyard", "banished", "legendZone", "championZone"].map((zone) => [zone, []]));
  const player = (id, more) => ({ id, name: id, score: 0, runePool: {}, zones, objects: {}, ...more });
  const field = (battlefieldObjectId, ...theirs) => ({ battlefieldObjectId, unitsBySide: { 乙: theirs }, standbySlots: [] });
  const snapshot = {
    turnNumber: 3, activePlayerId: "甲", stack: [], timing: { roomStatus: "IN_PROGRESS" },
    players: { 甲: player("甲"), 乙: player("乙", { objects: units, zones: { ...zones, base: ["D", "E"], baseCards: ["D", "E"] } }) },
    table: { battlefields: [field("F", "A", "B"), field("G", "C")] },
  };
  const props = { state: { handle: "甲", roomId: "RB-1", log: [], eventBatches: [], plays: null }, snapshot, prompt: asks(max, exclusiveChoiceGroups) };
  let drawn;
  flushSync(() => createRoot({ nodeType: 1, tagName: "DIV", ownerDocument: deaf, ...deaf }).render(createElement(() => ((drawn = Table(props)), null))));
  const part = (name) => within(drawn).find((x) => x.type.name === name).props;
  const cards = () => IDS.map((id) => [id, within(part("Battlefield").render(id)).find((x) => x.type.name === "Card").props]);
  return (id) => {
    if (id) flushSync(() => Object.fromEntries(cards())[id].onClick?.({ stopPropagation() {} }));
    const now = cards(), of = (test) => now.filter(([, card]) => test(card)).map(([id]) => id).join("");
    return {
      open: of((card) => card.onClick),
      lit: of((card) => card.marks.includes("legal")),
      picked: of((card) => card.marks.includes("selected")),
      numbers: now.map(([, card]) => card.badge).join(""),
      aside: part("Rail").choiceOnTable,
    };
  };
};

test("on the table the card that does not go with those picked cannot be clicked either", () => {
  const click = onTable(3, GROUPS), same = { numbers: "12345", aside: true };
  assert.deepEqual(click(), { open: "ABCDE", lit: "ABCDE", picked: "", ...same });
  assert.deepEqual(click("A"), { open: "ACDE", lit: "CDE", picked: "A", ...same });
  assert.deepEqual(click("B"), { open: "ACDE", lit: "CDE", picked: "A", ...same });
  assert.deepEqual(click("A"), { open: "ABCDE", lit: "ABCDE", picked: "", ...same });
});

test("where one is asked for another takes its place, on the table as in the box", () => {
  const single = asks(1, GROUPS);
  assert.equal(open(single, clicked(single, "A")), "ABCDE");
  assert.deepEqual(after(single, "A", "B"), ["B", ""]);
  const click = onTable(1, GROUPS);
  click("A");
  assert.deepEqual(click("B"), { open: "ABCDE", lit: "ACDE", picked: "B", numbers: "12345", aside: true });
});
