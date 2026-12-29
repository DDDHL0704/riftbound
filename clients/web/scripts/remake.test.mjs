// Run from clients/web with node --test scripts/remake.test.mjs. Vite resolves the app's TypeScript imports.
import { strict as assert } from "node:assert";
import { readFileSync } from "node:fs";
import { test } from "node:test";
import { createElement } from "react";
import { renderToStaticMarkup } from "react-dom/server";
import { runnerImport } from "vite";

const { boxed, clicks, readRemake } = (await runnerImport("./src/game/remake.ts", { configFile: false })).module;

/* Labels are the server's (CoreRuleEngine.SpellChoiceControl.cs); option ids are shortened to say what they do. `is` is what the server says of each: kind, time, place in the list, value. */
const NAMES = { A1: "船坞潜伏者", A2: "军团后卫", B1: "先锋中士", B2: "船坞潜伏者", 甲场: "班德尔树", 乙场: "崔法利兵营" };
const named = (id) => (NAMES[id] ? `${NAMES[id]}（${id}）` : id);
const pick = (id, slot = 1, time = 1) => ({ id: `${time}:${slot}=${id}`, label: `第 ${time} 次：重选目标 ${slot} 为 ${named(id)}`, is: ["TARGET", time - 1, slot - 1, id] });
const add = (id, slot = 1, time = 1) => ({ id: `${time}:+${id}`, label: `第 ${time} 次：添加目标 ${slot} 为 ${named(id)}`, is: ["TARGET", time - 1, slot - 1, id] });
const drop = (slot = 1, time = 1) => ({ id: `${time}:-${slot}`, label: `第 ${time} 次：移除目标 ${slot}`, is: ["REMOVE", time - 1, slot - 1, null] });
const mode = (code, card, time = 1) => ({ id: `${time}:${code}`, label: `第 ${time} 次：模式 ${code}（${card}）`, is: ["MODE", time - 1, null, code] });
const place = (to, target) => ({ id: `1:${target ?? ""}>${to}`, label: `第 1 次：${target ? `目标 ${target} 的` : ""}目的地 ${to}`, is: ["DESTINATION", 0, target ? target - 1 : null, to] });
const KEEP = { id: "KEEP_ALL", label: "不做新的选择：保留所有原选择（包括已不合法的选择）", is: ["KEEP_ALL", null, null, null] }, CONFIRM = { id: "CONFIRM", label: "确认新的选择；所有目标与保留选择均合法", is: ["CONFIRM", null, null, null] };
/** One time the spell takes effect as it stands; `not` are the places in the list of targets that do not count. */
const now = (targets, { not = [], ...more } = {}) => ({ effectKind: "KIND", targetObjectIds: targets, targetLegal: targets.map((_, slot) => !not.includes(slot)), destination: "", destinationLegal: true, movementDestinations: [], movementDestinationLegal: [], ...more });
/** 乙 took over a spell of 甲. */
const chain = (cardNo, spell) => [{ stackItemId: "S1", sourceObjectId: "甲牌", cardNo, effectKind: "KIND", ...spell }, { stackItemId: "S2", cardNo: "OGN·080/298", targetObjectIds: ["S1"] }];
const read = (choices, executions, stack, stackItemId = "S1") =>
  readRemake([KEEP, ...choices], { stackItemId, executions, optionsById: Object.fromEntries([KEEP, ...choices].map(({ id, is: [kind, executionIndex, position, valueId] }) => [id, { kind, executionIndex, position, valueId }])) }, stack);
/** What each click does with the target at `hand` being chosen. */
const answers = (part, hand = part.next) => Object.fromEntries([...clicks(part, hand)].map(([id, way]) => [id, way.id]));
const targets = (part) => part.targets.map((t) => [t.id, t.valid, t.remove?.id]);
const options = (list) => list.map((o) => [o.id, o.answer?.id ?? o.valid]);

/** The box in the page, with what the browser would have told `shortcuts` of the clicks. */
const heard = {}, load = async (file) => (await runnerImport(file, { configFile: false })).module;
Object.assign(globalThis, { addEventListener: (type, on) => (heard[type] ??= []).push(on), document: { documentElement: { dataset: {} }, querySelector: () => null, addEventListener() {} }, location: new URL("http://127.0.0.1/"), Element: class {} });
const { RemakePanel, clickedOn } = await load("./src/ui/table/Remake.tsx"), { pressingAgain } = await load("./src/ui/table/shortcuts.ts"), { GearTag } = await load("./src/ui/GearTag.tsx");
const drawn = (r, objects = {}, onTable = () => true) => {
  const [part] = r.parts, remake = { ...r, part, hand: part.next, ways: clicks(part, part.next), chosen: new Set(), sent: false, show() {}, take() {}, click() {}, answer() {} };
  return renderToStaticMarkup(createElement(RemakePanel, { remake, snapshot: { stack: [] }, objects, meId: "乙", onTable }));
};

test("one target: another unit takes its place, and a click on it takes it back", () => {
  const stack = chain("SFD·034/221", { targetObjectIds: ["A1"] });
  const r = read([CONFIRM, pick("B1"), pick("B2"), drop()], [now(["A1"])], stack);
  assert.equal(r.spell.cardNo, "SFD·034/221");
  assert.equal(r.canConfirm, true);
  const [part] = r.parts;
  assert.equal(part.label, undefined, "nothing counts the times of a spell without an echo");
  assert.deepEqual(targets(part), [["A1", true, "1:-1"]]);
  assert.deepEqual(answers(part), { A1: "1:-1", B1: "1:1=B1", B2: "1:1=B2" });
  assert.deepEqual([part.slots, part.modes, part.places, r.rest], [[], [], [], []]);
  // Taken back, the spell has no target until another is picked.
  const none = read([add("A1"), add("B1")], [now([])], stack);
  assert.deepEqual([none.canConfirm, targets(none.parts[0]), answers(none.parts[0])], [false, [], { A1: "1:+A1", B1: "1:+B1" }]);
});

test("the spell is the one asked about, wherever it is on the chain: an echo of 倒转神通 takes two and asks in turn", () => {
  const stack = [{ stackItemId: "S0", cardNo: "SFD·034/221", targetObjectIds: ["A1"] }, ...chain("OGN·064/298", { targetObjectIds: ["S0"] })];
  assert.equal(read([CONFIRM], [now(["S0"])], stack).spell.cardNo, "OGN·064/298");
  assert.equal(read([CONFIRM, pick("B1")], [now(["A1"])], stack, "S0").spell.cardNo, "SFD·034/221");
});

test("a target that does not count is not marked, and is the one in hand", () => {
  const stack = chain("OGN·029a/298", { targetObjectIds: ["A1"] });
  const [gone] = read([pick("B1"), drop()], [now(["A1"], { not: [0] })], stack).parts;
  assert.deepEqual(targets(gone), [["A1", false, "1:-1"]]);
  assert.deepEqual(answers(gone), { B1: "1:1=B1" });
  // It left and came back, a new object: it may be chosen anew.
  const [back] = read([pick("A1"), pick("B1"), drop()], [now(["A1"], { not: [0] })], stack).parts;
  assert.deepEqual(answers(back), { A1: "1:1=A1", B1: "1:1=B1" });
  // 透体圣光: first a unit at a battlefield, then any other. The one at a base moves up into the first place.
  const light = chain("SFD·023/221", { targetObjectIds: ["A1", "B2"] });
  const up = [pick("A1", 1), pick("B1", 1), drop(1), add("A1", 2), add("B1", 2), add("A2", 2)];
  const [moved] = read(up, [now(["B2"], { not: [0] })], light).parts;
  assert.deepEqual([targets(moved), moved.next, answers(moved).B1], [[["B2", false, "1:-1"]], 0, "1:1=B1"]);
  const [still] = read(up, [now(["B2"])], light).parts;
  assert.deepEqual([still.next, answers(still).B1], [1, "1:+B1"]);
  // 新月打击: with another battlefield, the unit chosen at the first one is no longer there.
  const [crescent] = read([pick("甲场", 1), drop(1), pick("B1", 2), drop(2)], [now(["乙场", "A1"], { not: [1] })], chain("UNL-072/219", { targetObjectIds: ["甲场", "A1"] })).parts;
  assert.deepEqual([crescent.next, targets(crescent)], [1, [["乙场", true, "1:-1"], ["A1", false, "1:-2"]]]);
  // One this player cannot see keeps its place without an id.
  const [hidden] = read([pick("B1", 1), drop(1), drop(2)], [now([null, "B2"], { not: [0] })], stack).parts;
  assert.deepEqual([hidden.next, targets(hidden)], [0, [[undefined, false, "1:-1"], ["B2", true, "1:-2"]]]);
});

test("two targets: a click is for the one in hand and no other, first what no longer counts, then a free place, then the old ones in turn", () => {
  const stack = chain("OGN·206/298", { targetObjectIds: ["B1", "B2"] });
  const all = (...ids) => ids.flatMap((id) => [pick(id, 1), pick(id, 2)]);
  const [first] = read([CONFIRM, ...all("A1", "A2"), pick("B2", 1), pick("B1", 2), drop(1), drop(2)], [now(["B1", "B2"])], stack).parts;
  assert.deepEqual([first.slots, first.next], [[0, 1], 0]);
  // The other target may go in for this one too, but is not taken back before it is in hand itself.
  assert.deepEqual(answers(first), { B1: "1:-1", B2: "1:1=B2", A1: "1:1=A1", A2: "1:1=A2" });
  assert.deepEqual(answers(first, 1), { B1: "1:2=B1", B2: "1:-2", A1: "1:2=A1", A2: "1:2=A2" });
  const [second] = read([CONFIRM, ...all("A2", "B1"), pick("B2", 1), pick("A1", 2), drop(1), drop(2)], [now(["A1", "B2"])], stack).parts;
  assert.equal(second.next, 1);
  assert.deepEqual(answers(second), { A1: "1:2=A1", B2: "1:-2", A2: "1:2=A2", B1: "1:2=B1" });
  const [free] = read([pick("A2", 1), add("A2", 2), add("B1", 2), drop(1)], [now(["A1"])], stack).parts;
  assert.deepEqual([free.slots, free.next, answers(free)], [[0, 1], 1, { A2: "1:+A2", B1: "1:+B1" }]);
  // With the first in hand, the one that fits only the free place goes there at once.
  assert.deepEqual(answers(free, 0), { A1: "1:-1", A2: "1:1=A2", B1: "1:+B1" });
  const [gone] = read([...all("A1"), pick("B1", 2), drop(1), drop(2)], [now(["B1", "B2"], { not: [1] })], stack).parts;
  assert.deepEqual([gone.next, answers(gone).A1], [1, "1:2=A1"]);
});

test("the same unit twice: 星落 with one target gone takes the other once more", () => {
  const stack = chain("OGN·029/298", { targetObjectIds: ["B1", "B2"] });
  const [part] = read([pick("A1", 1), drop(1), pick("B1", 2), pick("A1", 2), drop(2)], [now(["B1", "B2"], { not: [1] })], stack).parts;
  assert.deepEqual([answers(part), answers(part, 0)], [{ B1: "1:2=B1", A1: "1:2=A1" }, { B1: "1:-1", A1: "1:1=A1" }]);
  // Of two alike the server lists one removal: a click on the unit or on either target is that one.
  const [twice] = read([CONFIRM, pick("A1", 1), pick("A1", 2), drop(1)], [now(["B1", "B1"])], stack).parts;
  assert.deepEqual(targets(twice), [["B1", true, "1:-1"], ["B1", true, "1:-1"]]);
  assert.deepEqual([answers(twice, 0).B1, answers(twice, 1).B1], ["1:-1", "1:-1"]);
});

test("the sides changed with the spell: an old target goes where it counts now, each to a place of its own", () => {
  const stack = chain("UNL-202/219", { targetObjectIds: ["A1", "B1"] });
  const places = [place("BASE:乙", 1), place("BATTLEFIELD:甲场", 1), place("BASE:甲", 2), place("BATTLEFIELD:乙场", 2)];
  const stands = now(["A1", "B1"], { not: [0, 1], movementDestinations: ["BATTLEFIELD:乙场", "BATTLEFIELD:甲场"], movementDestinationLegal: [true, false] });
  const r = read([pick("B1", 1), pick("B2", 1), drop(1), pick("A1", 2), pick("A2", 2), drop(2), ...places], [stands], stack);
  assert.equal(r.canConfirm, false);
  const [part] = r.parts;
  assert.deepEqual([part.slots, part.next, answers(part), answers(part, 1)], [[0, 1], 0, { B1: "1:1=B1", B2: "1:1=B2" }, { A1: "1:2=A1", A2: "1:2=A2" }]);
  assert.deepEqual(part.places.map((row) => [row.slot, options(row.options)]), [
    [0, [["BASE:乙", "1:1>BASE:乙"], ["乙场", true], ["甲场", "1:1>BATTLEFIELD:甲场"]]],
    [1, [["BASE:甲", "1:2>BASE:甲"], ["乙场", "1:2>BATTLEFIELD:乙场"], ["甲场", false]]],
  ]);
});

test("one place for the whole spell is clicked on the table as well", () => {
  const stack = chain("OGN·173/298", { targetObjectIds: ["A1"], destination: "BATTLEFIELD:乙场" });
  const places = [place("BASE:甲"), place("BASE:乙"), place("BATTLEFIELD:甲场")];
  const [part] = read([pick("B1"), drop(), ...places], [now(["A1"], { not: [0], destination: "BATTLEFIELD:乙场" })], stack).parts;
  assert.deepEqual(answers(part), { B1: "1:1=B1", "BASE:甲": "1:>BASE:甲", "BASE:乙": "1:>BASE:乙", 甲场: "1:>BATTLEFIELD:甲场" });
  assert.deepEqual(options(part.places[0].options).filter(([, answer]) => typeof answer === "boolean"), [["乙场", true]]);
  // With no place chosen yet there is none in force.
  assert.equal(read([pick("B1"), ...places], [now(["A1"], { destinationLegal: false })], stack).parts[0].places[0].options.length, 3);
});

test("an echo's times are told apart, each with its own answers", () => {
  const stack = chain("SFD·034/221", { targetObjectIds: ["A1"], repeatExecutions: [{ targetObjectIds: ["A1"] }, { targetObjectIds: ["A2"] }] });
  const [one, two] = read([pick("B1"), drop(), pick("B1", 1, 2), drop(1, 2)], [now(["A1"]), now(["A2"], { not: [0] })], stack).parts;
  assert.deepEqual([one.label, two.label], ["第 1 次", "第 2 次"]);
  assert.deepEqual([answers(one), answers(two)], [{ A1: "1:-1", B1: "1:1=B1" }, { B1: "2:1=B1" }]);
});

test("a target that is missing has a place in the box, and is chosen on the table whichever one is in hand", () => {
  const onTable = () => true;
  const alone = read([add("A1"), add("B1")], [now([])], chain("SFD·034/221", { targetObjectIds: ["A1"] })).parts[0];
  assert.deepEqual([alone.more, alone.slots, boxed(alone, false, onTable).targets], [true, [], true]);
  // 新月打击 without its unit: another battlefield is only chosen once the one there is taken in hand.
  const crescent = read([pick("甲场", 1), drop(1), add("B1", 2)], [now(["乙场"])], chain("UNL-072/219", { targetObjectIds: ["乙场", "A1"] }));
  const [part] = crescent.parts;
  assert.deepEqual([crescent.canConfirm, part.more, part.slots, part.next], [false, true, [0, 1], 1]);
  assert.deepEqual([answers(part), answers(part, 0)], [{ B1: "1:+B1" }, { 甲场: "1:1=甲场", 乙场: "1:-1", B1: "1:+B1" }]);
  const whole = read([CONFIRM, pick("B1"), drop()], [now(["A1"])], chain("SFD·034/221", { targetObjectIds: ["A1"] })).parts[0];
  assert.deepEqual([whole.more, boxed(whole, false, onTable).targets], [false, false]);
});

test("a target is said to be missing of the one part that has none, and only when nothing that is chosen is wrong", () => {
  const stack = chain("RAD·152/167", { modeExecutions: [{ mode: "DAMAGE", targetObjectIds: ["B1"] }, { mode: "MIGHT", targetObjectIds: ["A1"] }] });
  const second = [pick("B1", 1, 2), add("B1", 2, 2)];
  const but = (current) => ["DAMAGE", "MINIONS", "MIGHT", "LOOK"].filter((m) => m !== current).map((m) => mode(m, "炫音返场"));
  const missing = (choices, executions) => read(choices, executions, stack).parts.map((p) => p.missing);
  // 战力 takes up to two: with one it lacks none, though another may be added.
  assert.deepEqual(missing([...but("DAMAGE"), add("B1"), ...second], [now([]), now(["A1"])]), [true, false]);
  // 查看 has no use for the target 伤害 had.
  assert.deepEqual(missing([...but("LOOK"), ...second], [now(["B1"], { not: [0] }), now(["A1"])]), [false, false]);
  assert.deepEqual(missing([...but("MIGHT"), ...second], [now(["B1"]), now(["A1"])]), [false, false], "the same effect twice");
  assert.deepEqual(missing([CONFIRM, ...but("DAMAGE"), ...second], [now(["B1"]), now(["A1"])]), [false, false]);
  // 星落 with an echo: the first time has one target of its two, and the second time is in hand.
  const falls = chain("OGN·029/298", { repeatExecutions: [{ targetObjectIds: ["B1", "B2"] }, { targetObjectIds: ["B1", "B1"] }] });
  const once = read([pick("B2"), drop(), add("B1", 2), ...[1, 2].flatMap((place) => [pick("B2", place, 2), drop(place, 2)])], [now(["B1"]), now(["B1", "B1"])], falls);
  assert.deepEqual(once.parts.map((p) => p.missing), [true, false]);
  // One taken from each: it may be either, or both.
  assert.deepEqual(read([drop(), add("B1", 2), drop(1, 2), add("B1", 2, 2)], [now(["B1"]), now(["B1"])], falls).parts.map((p) => p.missing), [false, false]);
  // Both have none, and 战力 may do without: nothing tells whether it is one of them that is missing, or both.
  assert.deepEqual(missing([...but("DAMAGE"), add("B1"), add("B1", 1, 2)], [now([]), now([])]), [false, false]);
});

test("a click never takes the place of a target that is not in hand (透体圣光: first a unit at a battlefield, then any other)", () => {
  const light = chain("SFD·023/221", { targetObjectIds: ["B1", "B2"] });
  const [part] = read([CONFIRM, pick("A1", 1), drop(1), pick("A1", 2), pick("A2", 2), drop(2)], [now(["B1", "B2"])], light).parts;
  // A2 is at a base.
  assert.deepEqual([part.next, answers(part)], [0, { A1: "1:1=A1", B1: "1:-1" }]);
  assert.deepEqual(answers(part, 1), { A1: "1:2=A1", A2: "1:2=A2", B2: "1:-2" });
  assert.ok(boxed(part, false, () => true).targets, "each has its chip, to be taken in hand by");
});

test("a click on a card is for that card alone, not for the battlefield it is at or the unit it is attached to", () => {
  const node = (name, dataset, inside) => ({ dataset, closest(list) { return list.split(", ").includes(`.${name}`) ? this : inside?.closest(list) ?? null; } });
  const at = (part, hand, target) => clicks(part, hand).get(clickedOn(target)?.id)?.id;
  // 新月打击 with both its targets, the battlefield in hand: a click on it takes it back, one on the unit chosen there does nothing.
  const [crescent] = read([CONFIRM, pick("甲场", 1), drop(1), pick("B2", 2), drop(2)], [now(["乙场", "B1"])], chain("UNL-072/219", { targetObjectIds: ["乙场", "B1"] })).parts;
  const field = node("field", { oid: "乙场" }), chosen = node("obj", { oid: "B1" }, field), hidden = node("standby-hidden", { slot: "x" }, field), art = node("field__art", {}, field);
  assert.deepEqual([field, art, chosen, hidden].map((on) => at(crescent, 0, on)), ["1:-1", "1:-1", undefined, undefined]);
  assert.equal(at(crescent, 1, chosen), "1:-2");
  // 取放自如, the unit in hand: the gear B2 wears is of use for the other place only, and is not B2.
  const [hands] = read([CONFIRM, pick("B2", 1), drop(1), pick("甲", 2), drop(2)], [now(["B1", "乙"])], chain("SFD·011/221", { targetObjectIds: ["B1", "乙"] })).parts;
  const base = node("base", { dropOwner: "甲" }), unit = node("obj", { oid: "B2" }, base), gear = node("obj__gear-item", { oid: "甲" }, unit), tag = node("gear-tag", {}, gear);
  assert.deepEqual([unit, tag].map((on) => at(hands, 0, on)), ["1:1=B2", undefined]);
  assert.equal(at(hands, 1, tag), "1:2=甲");
  // Beside the cards it is the base, and off the table nothing.
  assert.deepEqual([clickedOn(base), clickedOn(node("piles", {}))], [{ id: "BASE:甲" }, null]);
});

test("an account that does not fit the choices is not used at all", () => {
  const stack = chain("SFD·023/221", { targetObjectIds: ["A1"] }), executions = [now(["A1"])];
  const fit = [CONFIRM, pick("B1"), drop(), add("B1", 2), mode("X", "透体圣光"), place("BASE:甲"), place("BASE:乙", 1)];
  assert.ok(read(fit, executions, stack));
  const off = { "another time": pick("B1", 1, 2), "a place past the free one": pick("B1", 3), "a target that is not there": drop(2), "a place for one that is not there": place("BASE:甲", 2), "a target without an id": { ...pick("B1"), is: ["TARGET", 0, 0, null] }, "no time": { ...drop(), is: ["REMOVE", null, 0, null] }, "a kind of its own": { ...drop(), is: ["SWAP", 0, 0, "A1"] } };
  for (const [what, choice] of Object.entries(off)) assert.equal(read([CONFIRM, pick("B1"), choice], executions, stack), null, what);
  assert.equal(readRemake([KEEP, drop()], { stackItemId: "S1", executions, optionsById: { KEEP_ALL: { kind: "KEEP_ALL" } } }, stack), null, "a choice without an entry");
});

test("a fixed place is shown, struck out, once it does not count for its target (倒转神通 on 虚空来袭)", () => {
  const stack = chain("UNL-202/219", { targetObjectIds: ["A1", "B1"] }), to = ["BATTLEFIELD:甲场", "BATTLEFIELD:乙场"];
  const both = [pick("B1", 1), pick("B2", 1), drop(1), pick("A1", 2), pick("A2", 2), drop(2)];
  const places = (r) => r.parts[0].places.map((row) => [row.slot, options(row.options)]);
  const old = read(both, [now(["A1", "B1"], { not: [0, 1], movementDestinations: to, movementDestinationLegal: [true, true] })], stack);
  assert.deepEqual(places(old), [], "nothing to say of places that count and cannot be changed");
  // B2 stands at 甲场 already. It is the one to be replaced, although the unit itself may be chosen.
  const stood = read(both, [now(["B2", "A1"], { movementDestinations: to, movementDestinationLegal: [false, true] })], stack);
  assert.deepEqual([places(stood), stood.parts[0].next, stood.parts[0].missing], [[[0, [["甲场", false]]]], 0, false]);
  // It stands below the target it is for, and the targets keep their order.
  const names = [["B2", "OGN·096/298"], ["A1", "UNL-092/219"], ["甲场", "UNL-207/219"]];
  assert.match(drawn(stood, Object.fromEntries(names.map(([id, cardNo]) => [id, { cardNo }]))), /OGN·096.*移到.*UNL-207.*UNL-092/);
  // One place for all: 驭风而行.
  const wind = read([pick("A1"), drop()], [now(["B2"], { destination: "BATTLEFIELD:甲场", destinationLegal: false })], chain("OGN·173/298", { targetObjectIds: ["A1"] }));
  assert.deepEqual([places(wind), wind.parts[0].missing], [[[undefined, [["甲场", false]]]], false]);
  // A place nothing goes to does not count either, but what is missing is the target.
  const none = read([add("B1"), add("B2")], [now([], { movementDestinations: to, movementDestinationLegal: [false, false] })], stack);
  assert.deepEqual([places(none), none.parts[0].missing], [[], true]);
});

test("the target in hand is not among the cards on offer below, where a click would take it back (往日阴影)", () => {
  // The two in the graveyards are chosen. Each is on offer for the other's place too.
  const shade = read([CONFIRM, pick("A2", 1), pick("A3", 1), drop(1), pick("A1", 2), pick("A3", 2), drop(2)], [now(["A1", "A2"])], chain("VEN·103", { targetObjectIds: ["A1", "A2"] }));
  const chips = [...drawn(shade, {}, () => false).matchAll(/data-link-id="(\w+)"[^>]*>(.*?)<\/button>/g)].map(([, id, inside]) => [id, inside.includes("移除")]);
  assert.deepEqual(chips, [["A1", true], ["A2", false], ["A2", false], ["A3", false]]);
});

test("a target this player cannot see has a chip like the others, which a key pressed after the click leaves alone", () => {
  const html = drawn(read([pick("B1", 1), drop(1), add("B1", 2)], [now([null], { not: [0] })], chain("OGN·029/298", { targetObjectIds: ["A1"] })));
  const [hidden, plus] = [...html.matchAll(/<button class="chip[^>]*>/g)].map((m) => m[0]);
  assert.match(html, /背面牌/);
  // Of a selector list, the attributes are enough to tell the two apart.
  const button = (tag) => ({ closest(list) { return list.split(",").some((one) => one.trim().startsWith("[") && tag.includes(one.trim().slice(1, -1))) ? this : null; } });
  const again = (tag) => { const target = button(tag); heard.pointerdown.forEach((on) => on({ target })); return ["Enter", " "].map((key) => pressingAgain({ target, key })); };
  // The tag of a gear on the table keeps the focus too (紧急召回).
  const gear = renderToStaticMarkup(createElement(GearTag, { object: { objectId: "甲", cardNo: "SFD·011/221" }, onClick() {} }));
  assert.deepEqual([again(hidden), again(plus), again(gear)], [[true, true], [false, false], [true, true]]);
});

test("the times stand in the order they take effect, and each keeps its place in the server's list", () => {
  const stack = chain("RAD·152/167", { modeExecutions: [{ mode: "LOOK", targetObjectIds: [] }, { mode: "MIGHT", targetObjectIds: ["A1"] }] });
  const others = ["DAMAGE", "MINIONS"].flatMap((m) => [mode(m, "炫音返场", 1), mode(m, "炫音返场", 2)]);
  const { parts } = read([CONFIRM, ...others, mode("MIGHT", "炫音返场", 1), mode("LOOK", "炫音返场", 2), pick("B1", 1, 2)], [now([], { resolutionOrder: 1 }), now(["A1"], { resolutionOrder: 0 })], stack);
  assert.deepEqual(parts.map((p) => [p.index, p.label]), [[1, "战力"], [0, "查看"]]);
  assert.equal(answers(parts[0]).B1, "2:1=B1");
});

test("the effects of a spell that has several read as its play menu does, the one in force first known by what is not on offer", () => {
  const twist = chain("VEN·052", { targetObjectIds: ["A1"] });
  const [part] = read([mode("REDUCE_ENEMY", "惑心转意"), pick("B1"), drop()], [now(["A1"], { not: [0] })], twist).parts;
  assert.deepEqual(options(part.modes), [["友方单位返回手牌", undefined], ["敌方单位战力 -2", "1:REDUCE_ENEMY"]]);
  // 炫音返场 takes two effects at once: they are told apart by name, not counted.
  const effects = ["DAMAGE", "MINIONS", "MIGHT", "LOOK"];
  const other = (current, time) => effects.filter((m) => m !== current).map((m) => mode(m, "炫音返场", time));
  const stack = chain("RAD·152/167", { modeExecutions: [{ mode: "DAMAGE", targetObjectIds: ["B1"] }, { mode: "MIGHT", targetObjectIds: ["A1"] }] });
  const encore = read([...other("DAMAGE", 1), ...other("MIGHT", 2)], [now(["B1"]), now(["A1"])], stack);
  assert.deepEqual(encore.parts.map((p) => p.label), ["伤害", "战力"]);
  // 倒转神通 does not let the effects be changed: they are the ones it was played with.
  assert.deepEqual(read([pick("B2")], [now(["B1"]), now(["A1"])], stack).parts.map((p) => p.label), ["伤害", "战力"]);
  // An effect this page has no name for is offered in the server's words.
  const unknown = mode("NEW", "风之障壁");
  assert.deepEqual(read([pick("S2"), unknown], [now(["S0"])], chain("OGN·064/298", { targetObjectIds: ["S0"] })).rest, [unknown]);
});

/*
 * Recorded from the server, each question of one spell in turn; the accounts are called 甲 and 乙, and the options' hashes
 * are cut short. The server of that day said in words alone what `spellChoiceRemake` says now, so that is written out from them.
 */
const recorded = JSON.parse(readFileSync(new URL("./remakePrompts.json", import.meta.url), "utf8"));

test("every option the server gives has a place to click", () => {
  for (const [name, questions] of Object.entries(recorded)) {
    for (const [step, q] of questions.entries()) {
      const at = `${name}，第 ${step + 1} 问`;
      const onTable = (id) => id.startsWith("BASE:") || q.onTable.includes(id);
      const r = readRemake(q.choices, q.spellChoiceRemake, q.stack);
      assert.deepEqual(r.rest, [], at);
      const reached = new Set(["KEEP_ALL", ...(r.canConfirm ? ["CONFIRM"] : [])]);
      const click = (choice) => choice && reached.add(choice.id);
      for (const part of r.parts) {
        const { targets: listed, apart } = boxed(part, r.parts.length > 1, onTable);
        const own = (slot) => part.places.some((row) => row.slot === slot);
        // A place is taken in hand by its chip in the box, where all of them are.
        if (part.slots.length) assert.ok(listed, at);
        for (const hand of part.slots.length ? part.slots : [part.next]) {
          for (const [id, way] of clicks(part, hand)) {
            const { kind, executionIndex, position } = q.spellChoiceRemake.optionsById[way.id];
            assert.ok(executionIndex === part.index && (kind === "DESTINATION" || position === hand || position === part.targets.length || part.targets[position].id === part.targets[hand]?.id), `${at}：点 ${id} 动了别的目标`);
            if (onTable(id) || (apart.includes(id) && way !== part.targets[hand]?.remove)) click(way);
          }
          part.targets.forEach((t, slot) => (listed || own(slot)) && (!part.slots.length || slot === hand) && click(t.remove));
        }
        for (const o of [...part.modes, ...part.places.flatMap((row) => row.options)]) click(o.answer);
      }
      assert.deepEqual(q.choices.filter((c) => !reached.has(c.id)).map((c) => c.label), [], at);
    }
  }
});
