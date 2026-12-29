// Run from clients/web with node --test scripts/remake.test.mjs. Vite resolves the app's TypeScript imports.
import { strict as assert } from "node:assert";
import { readFileSync } from "node:fs";
import { test } from "node:test";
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
/** What each click does with the target at `hand` being chosen: one change, or the several it could mean. */
const answers = (part, hand = part.next) => Object.fromEntries([...clicks(part, hand)].map(([id, [way, ...more]]) => [id, more.length ? [way, ...more].map((c) => c.id) : way.id]));
const targets = (part) => part.targets.map((t) => [t.id, t.valid, t.remove?.id]);
const options = (list) => list.map((o) => [o.id, o.answer?.id ?? o.valid]);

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

test("two targets: a click is for the one in hand, first what no longer counts, then a free place, then the old ones in turn", () => {
  const stack = chain("OGN·206/298", { targetObjectIds: ["B1", "B2"] });
  const all = (...ids) => ids.flatMap((id) => [pick(id, 1), pick(id, 2)]);
  const [first] = read([CONFIRM, ...all("A1", "A2"), pick("B2", 1), pick("B1", 2), drop(1), drop(2)], [now(["B1", "B2"])], stack).parts;
  assert.deepEqual([first.slots, first.next], [[0, 1], 0]);
  // The other target could go in for this one too, or be taken back: that is for the player to say.
  assert.deepEqual(answers(first), { B1: "1:-1", B2: ["1:1=B2", "1:-2"], A1: "1:1=A1", A2: "1:1=A2" });
  assert.deepEqual(answers(first, 1), { B1: ["1:2=B1", "1:-1"], B2: "1:-2", A1: "1:2=A1", A2: "1:2=A2" });
  const [second] = read([CONFIRM, ...all("A2", "B1"), pick("B2", 1), pick("A1", 2), drop(1), drop(2)], [now(["A1", "B2"])], stack).parts;
  assert.equal(second.next, 1);
  assert.deepEqual(answers(second), { A1: ["1:2=A1", "1:-1"], B2: "1:-2", A2: "1:2=A2", B1: "1:2=B1" });
  const [free] = read([pick("A2", 1), add("A2", 2), add("B1", 2), drop(1)], [now(["A1"])], stack).parts;
  assert.deepEqual([free.slots, free.next, answers(free)], [[0, 1], 1, { A1: "1:-1", A2: "1:+A2", B1: "1:+B1" }]);
  const [gone] = read([...all("A1"), pick("B1", 2), drop(1), drop(2)], [now(["B1", "B2"], { not: [1] })], stack).parts;
  assert.deepEqual([gone.next, answers(gone).A1], [1, "1:2=A1"]);
});

test("the same unit twice: 星落 with one target gone takes the other once more", () => {
  const stack = chain("OGN·029/298", { targetObjectIds: ["B1", "B2"] });
  const [part] = read([pick("A1", 1), drop(1), pick("B1", 2), pick("A1", 2), drop(2)], [now(["B1", "B2"], { not: [1] })], stack).parts;
  assert.deepEqual(answers(part), { B1: ["1:2=B1", "1:-1"], A1: "1:2=A1" });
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
  assert.deepEqual(answers(part), { A1: "1:2=A1", B1: "1:1=B1", B2: "1:1=B2", A2: "1:2=A2" });
  assert.deepEqual(part.slots, [], "each unit can only be one of the two, whichever is in hand");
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

test("a target that is missing has a place in the box, whether or not it matters which one a click is for", () => {
  const onTable = () => true;
  const alone = read([add("A1"), add("B1")], [now([])], chain("SFD·034/221", { targetObjectIds: ["A1"] })).parts[0];
  assert.deepEqual([alone.more, alone.slots, boxed(alone, false, onTable).targets], [true, [], true]);
  // 新月打击 without its unit: the battlefield counts, and a click on a unit can only mean the one that is missing.
  const crescent = read([pick("甲场", 1), drop(1), add("B1", 2)], [now(["乙场"])], chain("UNL-072/219", { targetObjectIds: ["乙场", "A1"] }));
  assert.deepEqual([crescent.canConfirm, crescent.parts[0].more, crescent.parts[0].slots], [false, true, []]);
  const whole = read([CONFIRM, pick("B1"), drop()], [now(["A1"])], chain("SFD·034/221", { targetObjectIds: ["A1"] })).parts[0];
  assert.deepEqual([whole.more, boxed(whole, false, onTable).targets], [false, false]);
});

test("a target is only said to be missing when nothing that is chosen is wrong", () => {
  const stack = chain("RAD·152/167", { modeExecutions: [{ mode: "DAMAGE", targetObjectIds: ["B1"] }, { mode: "MIGHT", targetObjectIds: ["A1"] }] });
  const second = [pick("B1", 1, 2), add("B1", 2, 2)];
  const but = (current) => ["DAMAGE", "MINIONS", "MIGHT", "LOOK"].filter((m) => m !== current).map((m) => mode(m, "炫音返场"));
  // 查看 has no use for the target 伤害 had; 战力 takes up to two, and lacks none.
  assert.equal(read([...but("LOOK"), ...second], [now(["B1"], { not: [0] }), now(["A1"])], stack).missing, false);
  assert.equal(read([...but("MIGHT"), ...second], [now(["B1"]), now(["A1"])], stack).missing, false, "the same effect twice");
  assert.equal(read([...but("DAMAGE"), add("B1"), ...second], [now([]), now(["A1"])], stack).missing, true);
  assert.equal(read([CONFIRM, ...but("DAMAGE"), ...second], [now(["B1"]), now(["A1"])], stack).missing, false);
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

test("every option the server gives has a place to click, and no click stands for two of them", () => {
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
          const ways = clicks(part, hand);
          for (const [id, all] of ways) {
            assert.ok(all.length > 0 && new Set(all).size === all.length, at);
            if (onTable(id) || apart.includes(id)) all.forEach(click);
          }
          part.targets.forEach((t, slot) => (listed || own(slot)) && (!part.slots.length || slot === hand) && click(t.remove));
        }
        for (const o of [...part.modes, ...part.places.flatMap((row) => row.options)]) click(o.answer);
      }
      assert.deepEqual(q.choices.filter((c) => !reached.has(c.id)).map((c) => c.label), [], at);
    }
  }
});
