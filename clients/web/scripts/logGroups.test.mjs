// Run from clients/web with node --test scripts/logGroups.test.mjs. Vite resolves the app's TypeScript imports.
import { strict as assert } from "node:assert";
import { test } from "node:test";
import { runnerImport } from "vite";

const { module: g } = await runnerImport("./src/game/logGroups.ts", { configFile: false });
const { module: f } = await runnerImport("./src/game/logFacts.ts", { configFile: false });

/** Events as the server sends them: kind, words, the card they come from, whatever else. */
const ev = (kind, description = kind, sourceObjectId, rest = {}) => ({ kind, description, payload: { playerId: "a", ...(sourceObjectId ? { sourceObjectId } : {}), ...rest } });
/** One message each, numbered on, as the record's entries; the first message is step 1. */
const record = (...messages) => {
  let id = 0;
  return messages.flatMap((events, tick) => {
    const facts = f.logFacts(events);
    return events.map((e, i) => ({ id: ++id, tick, kind: e.kind, text: e.description, tone: e.tone ?? "event", ...facts[i], game: 1, step: tick + 1 }));
  });
};
/** A row reads as its indent, a mark when countered, the lines in view, and the folded ones in brackets. */
const read = (groups) => groups.map((x) => "  ".repeat(x.depth) + (x.countered ? "✗" : "") + x.lines.map((l) => (l.folded ? `(${l.entry.text})` : l.entry.text) + (l.count > 1 ? `×${l.count}` : "")).join(" "));
const rows = (...messages) => read(g.logGroups(record(...messages)));

const paid = (card) => ev("COST_PAID", "支付", card, { mana: 2 });
const play = (name, card, ...more) => [ev("CARD_PLAYED", `打出${name}`, card), ev("RUNE_TAPPED", "横置", "rune"), paid(card), ...more];
const cast = (name, card) => play(name, card, ev("STACK_ITEM_ADDED", `${name}入链`, card));
const pass = [ev("PRIORITY_PASSED", "让过")];
const resolve = (name, card, ...effects) => [...pass, ev("STACK_ITEM_RESOLVED", `${name}结算`, card), ...effects];

test("a spell is one row: played, paid for, on the chain, resolved, and what it did", () => {
  assert.deepEqual(rows(cast("火球", "s1"), pass, resolve("火球", "s1", ev("DAMAGE_APPLIED", "伤害", "s1"), ev("UNIT_DESTROYED", "摧毁", "s1"), ev("CARD_DRAWN", "抽牌"))), [
    "打出火球 (支付) (火球入链) (火球结算) (伤害) (摧毁) (抽牌)",
  ]);
});

test("points and battlefields a card brings stay in view after it", () => {
  assert.deepEqual(rows(cast("火球", "s1"), resolve("火球", "s1", ev("UNIT_DESTROYED", "摧毁", "s1"), ev("BATTLEFIELD_CONQUERED", "征服"), ev("SCORE_GAINED", "得分"), ev("MATCH_WON", "获胜"))), [
    "打出火球 (支付) (火球入链) (火球结算) (摧毁)",
    "征服 得分 获胜",
  ]);
});

test("a countered spell says so, and its answer sits under it", () => {
  assert.deepEqual(rows(cast("火球", "s1"), pass, cast("蔑视", "s2"), pass, resolve("蔑视", "s2", ev("STACK_ITEM_COUNTERED", "蔑视使火球失效", "s1")), play("士兵", "u1", ev("UNIT_PLAYED_TO_BASE", "入场", "u1"))), [
    "✗打出火球 (支付) (火球入链) (蔑视使火球失效)",
    "  打出蔑视 (支付) (蔑视入链) (蔑视结算) (蔑视使火球失效)",
    "打出士兵 (支付) (入场)",
  ]);
});

test("an answered spell keeps its own resolution, however much came in between", () => {
  assert.deepEqual(
    rows(cast("星落", "s1"), cast("敲诈", "s2"), cast("闪现", "s3"), resolve("闪现", "s3", ev("UNIT_MOVED_TO_BASE", "移动", "s3")), resolve("学生的技能", "u9", ev("POWER_MODIFIED", "加战力", "u9")), resolve("敲诈", "s2"), resolve("星落", "s1", ev("DAMAGE_APPLIED", "伤害", "s1"), ev("DAMAGE_APPLIED", "伤害", "s1"))),
    [
      "打出星落 (支付) (星落入链) (星落结算) (伤害)×2",
      "  打出敲诈 (支付) (敲诈入链) (敲诈结算)",
      "    打出闪现 (支付) (闪现入链) (闪现结算) (移动)",
      "    学生的技能结算 加战力",
    ],
  );
});

test("the skill a unit sets off as it is played is its own; one it sets off later is not", () => {
  const enter = play("魄罗", "u1", ev("PERMANENT_CONFIRMED", "确认", "u1"), ev("UNIT_PLAYED_TO_BASE", "入场", "u1"), ev("TRIGGER_QUEUED", "排队", "u1"), ev("TRIGGERS_MOVED_TO_STACK", "入链"));
  const skill = (draw) => resolve("魄罗的技能", "u1", ev("TRIGGER_RESOLVED", "技能完成", "u1"), ev("CARD_DRAWN", draw));
  assert.deepEqual(rows(enter, pass, skill("抽一"), [ev("UNIT_MOVED_TO_BATTLEFIELD", "移动", "u1"), ev("BATTLEFIELD_CONTESTED", "争夺"), ev("TRIGGER_QUEUED", "排队", "u1")], skill("抽二")), [
    "打出魄罗 (支付) (入场) (魄罗的技能结算) (技能完成) (抽一)",
    "移动 (争夺)",
    "魄罗的技能结算 (技能完成) 抽二",
  ]);
});

test("a countered skill does not mark the unit it came from", () => {
  const [unit] = rows(play("魄罗", "u1", ev("TRIGGER_QUEUED", "排队", "u1")), cast("反制", "s2"), resolve("反制", "s2", ev("STACK_ITEM_COUNTERED", "反制使魄罗的技能失效", "u1")));
  assert.equal(unit, "打出魄罗 (支付) (反制使魄罗的技能失效)");
});

test("the runes and the draw of every turn fold under the turn, also when held battlefields' skills come first", () => {
  const begin = [ev("RUNES_CALLED", "召符文"), ev("CARD_DRAWN", "回合抽牌"), ev("RUNE_POOL_CLEARED"), ev("MAIN_PHASE_BEGAN")];
  assert.deepEqual(rows([ev("TURN_END_DECLARED"), ev("TURN_PLAYER_ADVANCED", "甲的回合"), ev("TURN_START_BEGAN"), ...begin]), ["甲的回合 (召符文) (回合抽牌)"]);
  assert.deepEqual(rows([ev("BOON_CONSUMED", "消耗增益"), ev("TURN_PLAYER_ADVANCED", "乙的回合"), ev("BATTLEFIELD_HELD", "据守"), ev("SCORE_GAINED", "得分")], resolve("圣坛的技能", "f1", ev("CARD_DRAWN", "技能抽牌"), ...begin)), [
    "消耗增益",
    "乙的回合 (召符文) (回合抽牌)",
    "据守 得分",
    "圣坛的技能结算 技能抽牌",
  ]);
  assert.deepEqual(rows([ev("TURN_END_DECLARED"), ev("DAMAGE_REMOVED", "回合结束清理"), ev("TURN_PLAYER_ADVANCED", "甲的回合"), ...begin]), ["甲的回合 (回合结束清理) (召符文) (回合抽牌)"]);
  // The first turn has no line of its own: they fold under what came before them.
  assert.deepEqual(rows([ev("MULLIGAN_COMPLETED", "完成调度"), ...begin]), ["完成调度 (召符文) (回合抽牌)"]);
});

test("a watcher's events tie together too, also when the card is out of sight by the time it resolves", () => {
  const seen = (kind, words, source) => ({ kind, description: words, payload: { playerId: "a", ...(source ? { sourceObjectId: source } : {}) } });
  assert.deepEqual(rows([seen("CARD_PLAYED", "打出回声", "s1"), seen("STACK_ITEM_ADDED", "回声入链", "s1")], [seen("STACK_ITEM_RESOLVED", "哨兵的技能结算"), seen("CARD_DRAWN", "抽牌")], [seen("STACK_ITEM_RESOLVED", "回声结算"), seen("CARD_RETURNED_TO_HAND", "回手")]), [
    "打出回声 (回声入链) (回声结算) (回手)",
    "  哨兵的技能结算 抽牌",
  ]);
});

test("a used skill is one row as well, and one used to pay for a card is part of paying", () => {
  assert.deepEqual(rows([ev("LEGEND_ABILITY_ACTIVATED", "使用技能", "l1"), paid("l1"), ev("LEGEND_EXHAUSTED", "横置传奇", "l1"), ev("STACK_ITEM_ADDED", "技能入链", "l1")], resolve("传奇的技能", "l1", ev("CARD_DRAWN", "抽牌"))), [
    "使用技能 (支付) (横置传奇) (技能入链) (传奇的技能结算) (抽牌)",
  ]);
  assert.deepEqual(rows([ev("CARD_PLAYED", "打出士兵", "u1"), ev("ABILITY_ACTIVATED", "激活资源技能", "u2"), paid("u1"), ev("UNIT_PLAYED_TO_BASE", "入场", "u1")]), ["打出士兵 (激活资源技能) (支付) (入场)"]);
});

/** Who sees no hand but their own gets no number for a spell that went back to one. */
const returned = (words) => ev("STACK_ITEM_COUNTERED", words);
const began = [ev("TURN_PLAYER_ADVANCED", "甲的回合")];

test("a spell that returns another to a hand and then looks at the deck never reads as countered itself", () => {
  const look = [...pass, returned("遗弃使一张牌失效"), ev("INSIGHT_REQUESTED", "等待洞察", "s2")];
  const done = [ev("INSIGHT_COMPLETED", "完成洞察"), ev("STACK_ITEM_RESOLVED", "遗弃结算", "s2")];
  const next = play("士兵", "u1");
  // While it still looks, nothing says yet which card went back; the only one left when it is done did.
  assert.deepEqual(rows(began, cast("火球", "s1"), cast("遗弃", "s2"), look), [
    "甲的回合",
    "打出火球 (支付) (火球入链)",
    "  打出遗弃 (支付) (遗弃入链) (遗弃使一张牌失效) (等待洞察)",
  ]);
  const whole = ["甲的回合", "✗打出火球 (支付) (火球入链) (遗弃使一张牌失效)"];
  assert.deepEqual(rows(began, cast("火球", "s1"), cast("遗弃", "s2"), look, done, next), [
    ...whole,
    "  打出遗弃 (支付) (遗弃入链) (遗弃使一张牌失效) (等待洞察) (完成洞察) (遗弃结算)",
    "打出士兵 (支付)",
  ]);
  // A watcher is not told that a player looks.
  assert.deepEqual(rows(began, cast("火球", "s1"), cast("遗弃", "s2"), look.slice(0, -1), done, next), [
    ...whole,
    "  打出遗弃 (支付) (遗弃入链) (遗弃使一张牌失效) (完成洞察) (遗弃结算)",
    "打出士兵 (支付)",
  ]);
});

test("which of several waiting spells went back to a hand shows once the others resolved, and not at all in a record that began later", () => {
  const start = [cast("星落", "s1"), cast("火球", "s2"), cast("遗弃", "s3"), resolve("遗弃", "s3", returned("遗弃使一张牌失效"))];
  const marks = (...messages) => rows(...messages).filter((x) => x.includes("✗")).map((x) => x.trim().split(" ")[0]);
  assert.deepEqual(marks(began, ...start), []);
  assert.deepEqual(marks(began, ...start, resolve("星落", "s1")), ["✗打出火球"]);
  assert.deepEqual(marks(began, ...start, resolve("火球", "s2")), ["✗打出星落"]);
  // A used skill that waits is not a spell; a skill that was countered marks no card.
  const used = [ev("LEGEND_ABILITY_ACTIVATED", "使用技能", "l1"), ev("STACK_ITEM_ADDED", "技能入链", "l1")];
  assert.deepEqual(marks(began, used, ...start.slice(1)), ["✗打出火球"]);
  assert.deepEqual(marks(began, cast("火球", "s2"), cast("遗弃", "s3"), resolve("遗弃", "s3", returned("遗弃使一张牌的技能失效"))), []);
  // The spell that went back may have been played before this record begins.
  assert.deepEqual(marks(...start.slice(1)), []);
});

test("going back takes back the mark of a counter, and the spell's resolution is its own again", () => {
  const counter = resolve("蔑视", "s2", ev("STACK_ITEM_COUNTERED", "蔑视使火球失效", "s1"));
  const back = (targetStep) => [ev("MATCH_REWOUND", "双方同意回退", undefined, { targetStep })];
  const undone = [cast("火球", "s1"), cast("蔑视", "s2"), counter, play("士兵", "u1")];
  assert.deepEqual(rows(...undone, back(2), pass, resolve("火球", "s1", ev("DAMAGE_APPLIED", "伤害", "s1"))), [
    "打出火球 (支付) (火球入链) (蔑视使火球失效) (火球结算) (伤害)",
    "  打出蔑视 (支付) (蔑视入链) (蔑视结算) (蔑视使火球失效)",
    "打出士兵 (支付)",
    "双方同意回退",
  ]);
  // Asking for it while a card waits is no answer to the card.
  assert.deepEqual(rows(cast("火球", "s1"), [ev("REWIND_REQUESTED", "发起回退请求")]).at(-1), "发起回退请求");
  // Before the answer resolved: it still waits, and may counter again.
  assert.deepEqual(rows(...undone, back(3), counter).map((x) => x.trim().split(" ")[0]), ["✗打出火球", "打出蔑视", "打出士兵", "双方同意回退"]);
  // Taking the going back itself back (step 5) brings the counter back with it.
  assert.deepEqual(rows(...undone, back(2), back(5), play("魄罗", "u2")).map((x) => x.trim().split(" ")[0]), ["✗打出火球", "打出蔑视", "打出士兵", "双方同意回退×2", "打出魄罗"]);
});

test("a battle that goes on after a card resolved is not the card's", () => {
  assert.deepEqual(rows(cast("火球", "s1"), resolve("火球", "s1", ev("DAMAGE_APPLIED", "火球伤害", "s1"), ev("BATTLE_DECLARED", "声明战斗"), ev("DAMAGE_APPLIED", "战斗伤害", "u1"), ev("BATTLE_CLOSED", "战斗结束"))), [
    "打出火球 (支付) (火球入链) (火球结算) (火球伤害)",
    "声明战斗 战斗伤害 (战斗结束)",
  ]);
});

test("a card another skill plays from the graveyard is followed by its own number, not the skill's", () => {
  assert.deepEqual(rows([ev("CARD_PLAYED_FROM_GRAVEYARD", "从废牌堆打出火球", "u1", { playedObjectId: "s1", targetObjectId: "s1" }), ev("STACK_ITEM_ADDED", "火球入链", "s1")], resolve("火球", "s1", ev("DAMAGE_APPLIED", "伤害", "s1"))), [
    "从废牌堆打出火球 (火球入链) (火球结算) (伤害)",
  ]);
});

test("a card a skill plays from the graveyard, told as played and as coming from there, is one row", () => {
  const enter = play("菲兹", "u1", ev("TRIGGER_QUEUED", "排队", "u1"));
  const again = [
    ...cast("火球", "s1"),
    ev("SOURCE_UNIT_PLAYED_EFFECT_ACTIVATED", "已选择再次打出的法术", "u1"),
    ev("CARD_PLAYED_FROM_GRAVEYARD", "从废牌堆打出火球", "u1", { playedObjectId: "s1", targetObjectId: "s1" }),
    ev("STACK_ITEM_RESOLVED", "菲兹的技能结算", "u1"),
  ];
  assert.deepEqual(rows(enter, again, resolve("火球", "s1", ev("DAMAGE_APPLIED", "伤害", "s1"))), [
    "打出菲兹 (支付) (菲兹的技能结算)",
    "从废牌堆打出火球 (支付) (火球入链) (已选择再次打出的法术) (火球结算) (伤害)",
  ]);
});

test("a face-down card keeps no number, and its cost folds under it", () => {
  const entries = record([ev("CARD_HIDDEN", "布置一张背面待命牌", "HIDDEN"), paid("HIDDEN")]);
  assert.ok(entries.every((e) => e.source === undefined));
  assert.deepEqual(read(g.logGroups(entries)), ["布置一张背面待命牌 (支付)"]);
});

test("a refusal stands by itself and only counts up; going back to before all of them empties the chain", () => {
  const no = { ...ev("ILLEGAL", "现在不能打出"), tone: "error" };
  assert.deepEqual(rows(cast("火球", "s1"), [no], [no], [ev("MATCH_REWOUND", "已撤回", undefined, { targetStep: 1 })], play("士兵", "u1")), ["打出火球 (支付) (火球入链)", "现在不能打出×2", "已撤回", "打出士兵 (支付)"]);
});

test("the full record hides and folds nothing but the mana a tapped rune names already", () => {
  const all = record([ev("CARD_PLAYED", "打出火球", "s1"), ev("RUNE_TAPPED", "横置", "r1"), ev("MANA_GAINED", "获得法力", "r1"), paid("s1"), ev("STACK_ITEM_ADDED", "火球入链", "s1")], pass, resolve("火球", "s1"));
  assert.deepEqual(read(g.fullGroups(all)), ["打出火球 横置 支付 火球入链", "让过", "让过 火球结算"]);
});
