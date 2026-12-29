// Run from clients/web with node --test scripts/remake.test.mjs. Vite resolves the app's TypeScript imports.
import { strict as assert } from "node:assert";
import { readFileSync } from "node:fs";
import { test } from "node:test";
import { runnerImport } from "vite";

const { boxed, clicks, readRemake } = (await runnerImport("./src/game/remake.ts", { configFile: false })).module;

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
const read = (choices, reason, state, fits) => readRemake([KEEP, ...choices], reason, state, "乙", fits);
/** What each click does with the target at `hand` being chosen: one change, or the several it could mean. */
const answers = (part, hand = part.next) => Object.fromEntries([...clicks(part, hand)].map(([id, [way, ...more]]) => [id, more.length ? [way, ...more].map((c) => c.id) : way.id]));
const targets = (part) => part.targets.map((t) => [t.id, t.valid, t.remove?.id]);
const options = (list) => list.map((o) => [o.id, o.answer?.id]);

test("one target: another unit takes its place, and a click on it takes it back", () => {
  const state = table("SFD·034/221", { targetObjectIds: ["A1"], targetValidity: [true] });
  const r = read([CONFIRM, pick("B1"), pick("B2"), drop()], said(["KIND", ["A1"]]), state);
  assert.equal(r.spell.cardNo, "SFD·034/221");
  assert.equal(r.canConfirm, true);
  const [part] = r.parts;
  assert.equal(part.label, undefined, "nothing counts the times of a spell without an echo");
  assert.deepEqual(targets(part), [["A1", true, "1:-1"]]);
  assert.deepEqual(answers(part), { A1: "1:-1", B1: "1:1=B1", B2: "1:1=B2" });
  assert.deepEqual([part.slots, part.modes, part.places, r.rest], [[], [], [], []]);
  // Taken back, the spell has no target until another is picked.
  const [none] = read([add("A1"), add("B1")], said(["KIND", []]), state).parts;
  assert.deepEqual([targets(none), answers(none)], [[], { A1: "1:+A1", B1: "1:+B1" }]);
});

test("a target that no longer counts is not marked, and may be chosen anew", () => {
  const state = table("OGN·029a/298", { targetObjectIds: ["A1"], targetValidity: [false] });
  const reason = said(["KIND", ["A1"]]);
  const [gone] = read([pick("B1"), drop()], reason, state).parts;
  assert.deepEqual(targets(gone), [["A1", false, "1:-1"]]);
  assert.deepEqual(answers(gone), { B1: "1:1=B1" });
  const [back] = read([pick("A1"), pick("B1"), drop()], reason, state).parts;
  assert.deepEqual(answers(back), { A1: "1:1=A1", B1: "1:1=B1" });
});

test("two targets: a click is for the one in hand, first what no longer counts, then a free place, then the old ones in turn", () => {
  const state = table("OGN·206/298", { targetObjectIds: ["B1", "B2"], targetValidity: [true, true] });
  const all = (...ids) => ids.flatMap((id) => [pick(id, 1), pick(id, 2)]);
  const [first] = read([CONFIRM, ...all("A1", "A2"), pick("B2", 1), pick("B1", 2), drop(1), drop(2)], said(["KIND", ["B1", "B2"]]), state).parts;
  assert.deepEqual([first.slots, first.next], [[0, 1], 0]);
  // The other target could go in for this one too, or be taken back: that is for the player to say.
  assert.deepEqual(answers(first), { B1: "1:-1", B2: ["1:1=B2", "1:-2"], A1: "1:1=A1", A2: "1:1=A2" });
  assert.deepEqual(answers(first, 1), { B1: ["1:2=B1", "1:-1"], B2: "1:-2", A1: "1:2=A1", A2: "1:2=A2" });
  const [second] = read([CONFIRM, ...all("A2", "B1"), pick("B2", 1), pick("A1", 2), drop(1), drop(2)], said(["KIND", ["A1", "B2"]]), state).parts;
  assert.equal(second.next, 1);
  assert.deepEqual(answers(second), { A1: ["1:2=A1", "1:-1"], B2: "1:-2", A2: "1:2=A2", B1: "1:2=B1" });
  const [free] = read([pick("A2", 1), add("A2", 2), add("B1", 2), drop(1)], said(["KIND", ["A1"]]), state).parts;
  assert.deepEqual([free.slots, free.next, answers(free)], [[0, 1], 1, { A1: "1:-1", A2: "1:+A2", B1: "1:+B1" }]);
  const [gone] = read([...all("A1"), pick("B1", 2), drop(1), drop(2)], said(["KIND", ["B1", "B2"]]), table("OGN·206/298", { targetObjectIds: ["B1", "B2"], targetValidity: [true, false] })).parts;
  assert.deepEqual([gone.next, answers(gone).A1], [1, "1:2=A1"]);
});

test("the same unit twice: 星落 with one target gone takes the other once more", () => {
  const state = table("OGN·029/298", { targetObjectIds: ["B1", "B2"], targetValidity: [true, false] });
  const [part] = read([pick("A1", 1), drop(1), pick("B1", 2), pick("A1", 2), drop(2)], said(["KIND", ["B1", "B2"]]), state).parts;
  assert.deepEqual(answers(part), { B1: ["1:2=B1", "1:-1"], A1: "1:2=A1" });
  // Of two alike the server lists one removal: a click on the unit or on either target is that one.
  const [twice] = read([CONFIRM, pick("A1", 1), pick("A1", 2), drop(1)], said(["KIND", ["B1", "B1"]]), state).parts;
  assert.deepEqual(targets(twice), [["B1", true, "1:-1"], ["B1", true, "1:-1"]]);
  assert.deepEqual([answers(twice, 0).B1, answers(twice, 1).B1], ["1:-1", "1:-1"]);
});

test("a target that moves up into the place of one taken back counts there only if the server let it in", () => {
  // 透体圣光: first a unit at a battlefield (A1, B1), then any other (B2 is at a base).
  const state = table("SFD·023/221", { targetObjectIds: ["A1", "B2"], targetValidity: [true, true] });
  const fits = new Set();
  read([CONFIRM, pick("B1", 1), drop(1), pick("A1", 2), pick("B1", 2), pick("A2", 2), drop(2)], said(["KIND", ["A1", "B2"]]), state, fits);
  const up = [pick("A1", 1), pick("B1", 1), drop(1), add("A1", 2), add("B1", 2), add("B2", 2), add("A2", 2)];
  const [moved] = read(up, said(["KIND", ["B2"]]), state, fits).parts;
  assert.deepEqual([targets(moved), moved.next, answers(moved).B1], [[["B2", false, "1:-1"]], 0, "1:1=B1"]);
  // The same list read again, as the page does when anything else on the table changes, reads the same.
  assert.equal(read(up, said(["KIND", ["B2"]]), state, fits).parts[0].next, 0);
  // Where the first place took it as well, it still counts, and the free place is next.
  const wide = new Set();
  read([CONFIRM, pick("B1", 1), pick("B2", 1), drop(1), pick("A1", 2), pick("B1", 2), drop(2)], said(["KIND", ["A1", "B2"]]), state, wide);
  const [still] = read(up, said(["KIND", ["B2"]]), state, wide).parts;
  assert.deepEqual([still.targets[0].valid, still.next, answers(still).B1], [true, 1, "1:+B1"]);
});

test("the sides changed with the spell: an old target goes where it counts now", () => {
  const state = table("UNL-202/219", { targetObjectIds: ["A1", "B1"], targetValidity: [false, false], movementDestinations: ["BATTLEFIELD:乙场", "BATTLEFIELD:甲场"] });
  const places = [place("P2 的基地", 1), place(named("甲场"), 1), place("P1 的基地", 2), place(named("乙场"), 2)];
  const r = read([pick("B1", 1), pick("B2", 1), drop(1), pick("A1", 2), pick("A2", 2), drop(2), ...places], said(["KIND", ["A1", "B1"]]), state);
  assert.equal(r.canConfirm, false);
  const [part] = r.parts;
  assert.deepEqual(answers(part), { A1: "1:2=A1", B1: "1:1=B1", B2: "1:1=B2", A2: "1:2=A2" });
  assert.deepEqual(part.slots, [], "each unit can only be one of the two, whichever is in hand");
  // Each target's own place is the one that is not on offer.
  assert.deepEqual(part.places.map((row) => [row.slot, options(row.options)]), [
    [0, [["BASE:乙", "1:1>P2 的基地"], ["乙场", undefined], ["甲场", `1:1>${named("甲场")}`]]],
    [1, [["BASE:甲", "1:2>P1 的基地"], ["乙场", `1:2>${named("乙场")}`], ["甲场", undefined]]],
  ]);
});

test("one place for the whole spell is clicked on the table as well", () => {
  const state = table("OGN·173/298", { targetObjectIds: ["A1"], targetValidity: [false], destination: "BATTLEFIELD:乙场" });
  const [part] = read([pick("B1"), drop(), place("P1 的基地"), place("P2 的基地"), place("甲场")], said(["KIND", ["A1"], "BATTLEFIELD:乙场"]), state).parts;
  assert.deepEqual(targets(part), [["A1", false, "1:-1"]]);
  assert.deepEqual(answers(part), { B1: "1:1=B1", "BASE:甲": "1:>P1 的基地", "BASE:乙": "1:>P2 的基地", 甲场: "1:>甲场" });
  assert.deepEqual(part.places[0].options.filter((o) => !o.answer).map((o) => o.id), ["乙场"]);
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
  assert.deepEqual(options(part.modes), [["友方单位返回手牌", undefined], ["敌方单位战力 -2", "1:REDUCE_ENEMY"]]);
  // 炫音返场 takes two effects at once: they are told apart by name, not counted.
  const effects = ["DAMAGE", "MINIONS", "MIGHT", "LOOK"];
  const other = (now, time) => effects.filter((m) => m !== now).map((m) => mode(m, "炫音返场", time));
  const state = table("RAD·152/167", { modeExecutions: [{ effectKind: "ENCORE_DAMAGE", mode: "DAMAGE", targetObjectIds: ["B1"] }, { effectKind: "ENCORE_MIGHT", mode: "MIGHT", targetObjectIds: ["A1"] }] });
  const encore = read([...other("DAMAGE", 1), ...other("MIGHT", 2)], said(["ENCORE_DAMAGE", ["B1"]], ["ENCORE_MIGHT", ["A1"]]), state);
  assert.deepEqual(encore.parts.map((p) => p.label), ["伤害", "战力"]);
  // 倒转神通 does not let the effects be changed: they are the ones it was played with.
  assert.deepEqual(read([pick("B2")], said(["ENCORE_DAMAGE", ["B1"]], ["ENCORE_MIGHT", ["A1"]]), state).parts.map((p) => p.label), ["伤害", "战力"]);
});

test("a spell on the chain is named by its id alone, and what the page has no place for is offered in the server's words", () => {
  const state = table("OGN·064/298", { targetObjectIds: ["S0"], targetValidity: [true] });
  const [part] = read([CONFIRM, pick("S2"), drop()], said(["KIND", ["S0"]]), state).parts;
  assert.deepEqual([part.targets[0].id, answers(part)], ["S0", { S0: "1:-1", S2: "1:1=S2" }]);
  const unknown = [{ id: "X", label: "别的选项" }, mode("NEW", "风之障壁"), place("别处"), pick("S2", 1, 3), { ...pick("S2"), id: "again" }];
  assert.deepEqual(read([pick("S2"), ...unknown], said(["KIND", ["S0"]]), state).rest, unknown);
  assert.equal(read([pick("S2")], "可重新指定目标。", state), null);
});

/* Recorded from the server, each question of one spell in turn; the accounts are called 甲 and 乙, and the options' hashes are cut short. */
const recorded = JSON.parse(readFileSync(new URL("./remakePrompts.json", import.meta.url), "utf8"));

test("every option the server gives has a place to click, and no click stands for two of them", () => {
  for (const [name, questions] of Object.entries(recorded)) {
    const fits = new Set();
    for (const [step, q] of questions.entries()) {
      const at = `${name}，第 ${step + 1} 问`;
      const onTable = (id) => id.startsWith("BASE:") || q.onTable.includes(id);
      const state = { stack: q.stack, players: Object.fromEntries(Object.entries(q.seats).map(([id, seat]) => [id, { id, seat }])), table: { battlefields: q.fields.map((battlefieldObjectId) => ({ battlefieldObjectId })) } };
      const r = readRemake(q.choices, q.reason, state, q.me, fits);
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
