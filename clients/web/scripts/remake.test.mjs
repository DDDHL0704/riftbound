// Run from clients/web with node --test scripts/remake.test.mjs. Vite resolves the app's TypeScript imports.
import { strict as assert } from "node:assert";
import { test } from "node:test";
import { runnerImport } from "vite";

const { readRemake } = (await runnerImport("./src/game/remake.ts", { configFile: false })).module;

/* The sentences and options are the server's (CoreRuleEngine.SpellChoiceControl.cs); option ids are shortened to say what they do. */
const NAMES = { A1: "船坞潜伏者", A2: "军团后卫", B1: "先锋中士", B2: "船坞潜伏者", 甲场: "班德尔树", 乙场: "崔法利兵营" };
const named = (id) => (NAMES[id] ? `${NAMES[id]}（${id}）` : id);
const pick = (id, slot = 1, time = 1) => ({ id: `${time}:${slot}=${id}`, label: `第 ${time} 次：重选目标 ${slot} 为 ${named(id)}`, objectIds: [id] });
const add = (id, slot = 1, time = 1) => ({ id: `${time}:+${id}`, label: `第 ${time} 次：添加目标 ${slot} 为 ${named(id)}`, objectIds: [id] });
const drop = (slot = 1, time = 1) => ({ id: `${time}:-${slot}`, label: `第 ${time} 次：移除目标 ${slot}` });
const mode = (code, card, time = 1) => ({ id: `${time}:${code}`, label: `第 ${time} 次：模式 ${code}（${card}）` });
const place = (words, target) => ({ id: `1:${target ?? ""}>${words}`, label: `第 1 次：${target ? `目标 ${target} 的` : ""}目的地 ${words}` });
const KEEP = { id: "KEEP_ALL", label: "不做新的选择：保留所有原选择（包括已不合法的选择）" }, CONFIRM = { id: "CONFIRM", label: "确认新的选择；所有目标与保留选择均合法" };
const said = (...times) => `可重新指定目标，原模式、终点和已支付的额外费用保持不变。也可保留全部原选择。当前选择：${times.map(([kind, targets, to = ""], i) => `第 ${i + 1} 次 ${kind}：${targets.map(named).join("、")} ${to}`).join("；")}`;
/** 乙 took over a spell of 甲. */
const table = (cardNo, spell) => ({
  stack: [{ stackItemId: "S1", sourceObjectId: "甲牌", cardNo, effectKind: "KIND", ...spell }, { stackItemId: "S2", cardNo: "OGN·080/298", targetObjectIds: ["S1"] }],
  players: { 甲: { id: "甲", seat: "P1" }, 乙: { id: "乙", seat: "P2" } },
  table: { battlefields: [{ battlefieldObjectId: "甲场" }, { battlefieldObjectId: "乙场" }] },
});
const read = (choices, reason, state) => readRemake([KEEP, ...choices], reason, state, "乙");
const answers = (part) => Object.fromEntries([...part.answers].map(([id, answer]) => [id, answer]));

test("one target: another unit takes its place, and a click on it takes it back", () => {
  const state = table("SFD·034/221", { targetObjectIds: ["A1"], targetValidity: [true] });
  const r = read([CONFIRM, pick("B1"), pick("B2"), drop()], said(["KIND", ["A1"]]), state);
  assert.equal(r.spell.cardNo, "SFD·034/221");
  assert.equal(r.canConfirm, true);
  const [part] = r.parts;
  assert.equal(part.label, undefined, "nothing counts the times of a spell without an echo");
  assert.deepEqual(part.targets, [{ id: "A1", valid: true, remove: "1:-1" }]);
  assert.deepEqual(answers(part), { A1: "1:-1", B1: "1:1=B1", B2: "1:1=B2" });
  assert.deepEqual(part.open, ["B1", "B2"]);
  assert.deepEqual([part.modes, part.places], [[], []]);
  // Taken back, the spell has no target until another is picked.
  const [none] = read([add("A1"), add("B1")], said(["KIND", []]), state).parts;
  assert.deepEqual([none.targets, answers(none)], [[], { A1: "1:+A1", B1: "1:+B1" }]);
});

test("a target that no longer counts is not marked, and may be chosen anew", () => {
  const state = table("OGN·029a/298", { targetObjectIds: ["A1"], targetValidity: [false] });
  const reason = said(["KIND", ["A1"]]);
  const [gone] = read([pick("B1"), drop()], reason, state).parts;
  assert.deepEqual(gone.targets, [{ id: "A1", valid: false, remove: "1:-1" }]);
  assert.deepEqual(answers(gone), { B1: "1:1=B1" });
  const [back] = read([pick("A1"), pick("B1"), drop()], reason, state).parts;
  assert.deepEqual([answers(back), back.open], [{ A1: "1:1=A1", B1: "1:1=B1" }, ["A1", "B1"]]);
});

test("two targets: each new one goes in for the first that is still the old one", () => {
  const state = table("OGN·206/298", { targetObjectIds: ["B1", "B2"], targetValidity: [true, true] });
  const all = (...ids) => ids.flatMap((id) => [pick(id, 1), pick(id, 2)]);
  const [first] = read([CONFIRM, ...all("A1", "A2"), pick("B2", 1), pick("B1", 2), drop(1), drop(2)], said(["KIND", ["B1", "B2"]]), state).parts;
  assert.deepEqual(answers(first), { B1: "1:-1", B2: "1:-2", A1: "1:1=A1", A2: "1:1=A2" });
  const [second] = read([CONFIRM, ...all("A2", "B1"), pick("B2", 1), pick("A1", 2), drop(1), drop(2)], said(["KIND", ["A1", "B2"]]), state).parts;
  assert.deepEqual(answers(second), { A1: "1:-1", B2: "1:-2", A2: "1:2=A2", B1: "1:2=B1" });
  // One taken back, the other moves up and is still the old one.
  const [up] = read([pick("A1", 1), add("A1", 2), drop(1)], said(["KIND", ["B2"]]), table("OGN·206/298", { targetObjectIds: ["B1", "B2"], targetValidity: [true, false] })).parts;
  assert.deepEqual([up.targets[0].valid, answers(up)], [false, { A1: "1:1=A1" }]);
  // With a place free, it is filled before anything is replaced.
  const [free] = read([pick("A2", 1), add("A2", 2), add("B1", 2), drop(1)], said(["KIND", ["A1"]]), state).parts;
  assert.deepEqual(answers(free), { A1: "1:-1", A2: "1:+A2", B1: "1:+B1" });
});

test("星落 may take the same unit twice", () => {
  const state = table("OGN·029/298", { effectKind: "STARFALL_DAMAGE_3_TWICE", targetObjectIds: ["B1", "B2"], targetValidity: [true, true] });
  const at = (ids, choices) => read(choices, said(["STARFALL_DAMAGE_3_TWICE", ids]), state).parts[0];
  assert.equal(at(["B1", "B2"], [pick("B2", 1), pick("B1", 2), pick("A1", 1), pick("A1", 2), drop(1), drop(2)]).answers.get("B1"), "1:-1", "the old target is taken back");
  assert.equal(at(["A1", "B2"], [pick("B2", 1), pick("A1", 2), drop(1), drop(2)]).answers.get("A1"), "1:2=A1", "the new one goes in for the other as well");
  assert.equal(at(["A1", "A1"], [pick("B2", 1), pick("B2", 2), drop(1), drop(2)]).answers.get("A1"), "1:-2");
  assert.equal(at(["A1"], [add("A1", 2), add("B2", 2), drop(1)]).answers.get("A1"), "1:+A1");
});

test("the sides changed with the spell: an old target goes where it counts now", () => {
  const state = table("UNL-202/219", { targetObjectIds: ["A1", "B1"], targetValidity: [false, false], movementDestinations: ["BATTLEFIELD:乙场", "BATTLEFIELD:甲场"] });
  const places = [place("P2 的基地", 1), place(named("甲场"), 1), place("P1 的基地", 2), place(named("乙场"), 2)];
  const r = read([pick("B1", 1), pick("B2", 1), drop(1), pick("A1", 2), pick("A2", 2), drop(2), ...places], said(["KIND", ["A1", "B1"]]), state);
  assert.equal(r.canConfirm, false);
  const [part] = r.parts;
  assert.deepEqual(answers(part), { A1: "1:2=A1", B1: "1:1=B1", B2: "1:1=B2", A2: "1:2=A2" });
  assert.deepEqual(part.open.toSorted(), ["A1", "A2", "B1", "B2"]);
  // Each target's own place is the one that is not on offer.
  assert.deepEqual(part.places, [
    { slot: 0, options: [{ id: "BASE:乙", answer: "1:1>P2 的基地" }, { id: "乙场", answer: undefined }, { id: "甲场", answer: `1:1>${named("甲场")}` }] },
    { slot: 1, options: [{ id: "BASE:甲", answer: "1:2>P1 的基地" }, { id: "乙场", answer: `1:2>${named("乙场")}` }, { id: "甲场", answer: undefined }] },
  ]);
});

test("one place for the whole spell is clicked on the table as well", () => {
  const state = table("OGN·173/298", { targetObjectIds: ["A1"], targetValidity: [false], destination: "BATTLEFIELD:乙场" });
  const [part] = read([pick("B1"), drop(), place("P1 的基地"), place("P2 的基地"), place("甲场")], said(["KIND", ["A1"], "BATTLEFIELD:乙场"]), state).parts;
  assert.deepEqual(part.targets, [{ id: "A1", valid: false, remove: "1:-1" }]);
  assert.deepEqual(answers(part), { B1: "1:1=B1", "BASE:甲": "1:>P1 的基地", "BASE:乙": "1:>P2 的基地", 甲场: "1:>甲场" });
  assert.deepEqual(part.places[0].options.filter((o) => !o.answer), [{ id: "乙场", answer: undefined }]);
});

test("an echo's times are told apart, each with its own answers", () => {
  const state = table("SFD·034/221", { targetObjectIds: ["A1"], repeatExecutions: [{ effectKind: "KIND", targetObjectIds: ["A1"], targetValidity: [true] }, { effectKind: "KIND", targetObjectIds: ["A2"], targetValidity: [false] }] });
  const [one, two] = read([pick("B1"), drop(), pick("B1", 1, 2), drop(1, 2)], said(["KIND", ["A1"]], ["KIND", ["A2"]]), state).parts;
  assert.deepEqual([one.label, two.label], ["第 1 次", "第 2 次"]);
  assert.deepEqual([answers(one), answers(two)], [{ A1: "1:-1", B1: "1:1=B1" }, { B1: "2:1=B1" }]);
  assert.equal(two.targets[0].valid, false);
});

test("the effects of a spell that has several read as its play menu does, the one in force first known by what is not on offer", () => {
  const twist = table("VEN·052", { effectKind: "MIND_TWIST_RETURN_FRIENDLY", targetObjectIds: ["A1"], targetValidity: [false] });
  const [part] = read([mode("REDUCE_ENEMY", "惑心转意"), pick("B1"), drop()], said(["MIND_TWIST_RETURN_FRIENDLY", ["A1"]]), twist).parts;
  // Under the other effect the old target counts, which the server says by letting it be confirmed.
  const [switched] = read([CONFIRM, mode("RETURN_FRIENDLY", "惑心转意"), pick("A2"), drop()], said(["MIND_TWIST_REDUCE_ENEMY", ["A1"]]), twist).parts;
  assert.deepEqual([part.targets[0].valid, switched.targets[0].valid], [false, true]);
  assert.deepEqual(part.modes, [{ id: "友方单位返回手牌", answer: undefined }, { id: "敌方单位战力 -2", answer: "1:REDUCE_ENEMY" }]);
  // 炫音返场 takes two effects at once: they are told apart by name, not counted.
  const effects = ["DAMAGE", "MINIONS", "MIGHT", "LOOK"];
  const other = (now, time) => effects.filter((m) => m !== now).map((m) => mode(m, "炫音返场", time));
  const state = table("RAD·152/167", { modeExecutions: [{ effectKind: "ENCORE_DAMAGE", mode: "DAMAGE", targetObjectIds: ["B1"] }, { effectKind: "ENCORE_MIGHT", mode: "MIGHT", targetObjectIds: ["A1"] }] });
  const encore = read([...other("DAMAGE", 1), ...other("MIGHT", 2)], said(["ENCORE_DAMAGE", ["B1"]], ["ENCORE_MIGHT", ["A1"]]), state);
  assert.deepEqual(encore.parts.map((p) => p.label), ["伤害", "战力"]);
});

test("a spell on the chain is named by its id alone, and a list with anything unknown is left as it comes", () => {
  const state = table("OGN·064/298", { targetObjectIds: ["S0"], targetValidity: [true] });
  const [part] = read([CONFIRM, pick("S2"), drop()], said(["KIND", ["S0"]]), state).parts;
  assert.deepEqual([part.targets[0].id, answers(part)], ["S0", { S0: "1:-1", S2: "1:1=S2" }]);
  assert.equal(read([{ id: "X", label: "别的选项" }], said(["KIND", ["S0"]]), state), null);
  assert.equal(read([pick("S2")], "可重新指定目标。", state), null);
});
