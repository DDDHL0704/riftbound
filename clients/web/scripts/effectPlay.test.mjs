// Run from clients/web with node --test scripts/effectPlay.test.mjs. Vite resolves the app's TypeScript imports.
import { strict as assert } from "node:assert";
import { test } from "node:test";
import { runnerImport } from "vite";

const { module: policy } = await runnerImport("./src/ai/policy.ts", { configFile: false });
/* 踏苔蜥 is known by its text, so the catalog comes in along with the actions. */
const TEXTS = {
  "UNL-047/219": { name: "踏苔蜥", category: "单位", colors: [], cost: 3, effect: "{{等级3>}} 我获得{{S}}+1和{{法盾}}。" },
  "OGN·142/298": { name: "山脉亚龙", category: "单位", colors: ["orange"], cost: 9 },
  "SFD·024/221": { name: "芮尔", category: "英雄单位", colors: ["red"], cost: 4 },
  "SFD·009/221": { name: "锯齿短匕", category: "装备", colors: ["red"], cost: 1 },
  "UNL-083/219": { name: "镜中幻影", category: "法术", colors: ["blue"], cost: 2 },
};
const both = { name: "both", resolveId: (id) => (id === "virtual:both" ? id : null), load: (id) => (id === "virtual:both" ? 'export * from "/src/game/actions.ts"; export * from "/src/game/effectPlay.ts"; export { chainOrder } from "/src/game/chainOrder.ts"; export { recordLine } from "/src/game/endReason.ts"; export { catalogReady, loadCards } from "/src/game/cards.ts";' : null) };
globalThis.fetch = async () => Response.json(TEXTS);
const { module: actions } = await runnerImport("virtual:both", { configFile: false, plugins: [both] });
actions.loadCards();
while (!actions.catalogReady()) await new Promise((r) => setTimeout(r, 5));
const { module: { ZoneViewer } } = await runnerImport("./src/ui/table/ZoneViewer.tsx", { configFile: false });

const ME = "ai_1";
const YOU = "dhl";

/** A card an effect asks for, on the other player's turn: it is on the stack, not among the table's objects. */
const asked = (more = {}) => ({ sourceObjectId: "C1", cardNo: "OGN·096/298", manaCost: 2, minimumManaCost: 0, minimumPowerCost: 0, minimumPrintedPowerShortfall: 0, destinationChoices: [{ id: "BASE", label: "基地" }], ...more });
const bindings = [
  { field: "sourceObjectId", source: "selectedSource", required: true },
  { field: "targetObjectIds", source: "selectedTargets", asArray: true, omitEmpty: false },
  { field: "destination", source: "selectedDestination", omitEmpty: true },
];
const candidate = (action, metadata = {}, more = {}) => ({ action, label: action, enabled: true, sources: [], metadata, commandTemplate: { cmdType: action, bindings }, ...more });

/** The prompt while the effect waits: the play, its refusal, and 继续结算 when the server lets the player do without it. */
function prompt(requirement, { without = false } = {}) {
  const candidates = [
    candidate("PLAY_CARD", { sourceRequirements: [requirement] }),
    candidate("SURRENDER"),
    candidate("REFUSE_PLAY_PAYMENT", { sourceRequirements: [requirement] }),
    ...(without ? [candidate("CHOOSE_CARDS", { choiceId: "CHOICE", choiceWindow: "EFFECT_PLAY", requiredCount: 0, maxCount: 0 }, { selectionSteps: [] })] : []),
  ];
  return { playerId: ME, actionable: true, reason: "", promptId: "P1", snapshotTick: 9, view: { type: "STACK_PRIORITY" }, actions: candidates.map((c) => c.action), candidates };
}
function board({ waiting = ME, turn = YOU } = {}) {
  const seat = (id) => ({ id, zones: { hand: [], base: [], graveyard: [], banished: [] }, objects: {}, runePool: { mana: 0, power: 0, untypedPower: 0, powerByTrait: {} } });
  return { tick: 9, activePlayerId: turn, players: { [ME]: seat(ME), [YOU]: seat(YOU) }, stack: [], timing: { turnPlayerId: turn, pendingEffectPlay: waiting ? { playerId: waiting, optional: false, step: "PLAY_CARD", reason: "" } : null } };
}
const kinds = (options) => options.map((o) => o.cmd.cmdType);

for (const level of ["easy", "normal"]) {
  test(`${level}: a card an effect makes the computer play is played on the other player's turn`, () => {
    const options = policy.decide(prompt(asked()), board(), ME, level);
    assert.equal(options[0].cmd.cmdType, "PLAY_CARD");
    assert.equal(options[0].cmd.sourceObjectId, "C1");
    assert.equal(options[0].cmd.destination, "BASE");
  });

  test(`${level}: one whose power it cannot pay is done without`, () => {
    const short = asked({ cardNo: "UNL-137/219", minimumPowerCost: 1, minimumPrintedPowerShortfall: 1 });
    assert.deepEqual(kinds(policy.decide(prompt(short, { without: true }), board(), ME, level)), ["CHOOSE_CARDS", "REFUSE_PLAY_PAYMENT"]);
    // Nothing chosen: that is how 继续结算 is answered.
    assert.deepEqual(policy.decide(prompt(short, { without: true }), board(), ME, level)[0].cmd.chosenObjectIds, []);
    // One of several linked plays: the server offers only to refuse the payment.
    assert.deepEqual(kinds(policy.decide(prompt(short), board(), ME, level)), ["REFUSE_PLAY_PAYMENT"]);
  });

  test(`${level}: a unit out of the other player's graveyard is played as its own`, () => {
    // 卡洛克斯, once the computer has chosen the unit; it lies among the other player's cards and still belongs to them.
    const snapshot = board();
    snapshot.players[YOU].zones.graveyard.push("C1");
    snapshot.players[YOU].objects.C1 = { objectId: "C1", cardNo: "OGN·096/298", ownerId: YOU, controllerId: YOU, tags: ["CARD_TYPE:UNIT"], location: { playerId: YOU, zone: "GRAVEYARD" } };
    const { cmd } = policy.decide(prompt(asked()), snapshot, ME, level)[0];
    assert.deepEqual([cmd.cmdType, cmd.sourceObjectId, cmd.destination], ["PLAY_CARD", "C1", "BASE"]);
  });

  test(`${level}: the other player's own play is left to them`, () => {
    assert.deepEqual(policy.decide(prompt(asked()), board({ waiting: YOU }), ME, level), []);
  });
}

test("a card an effect asks for is offered wherever it is, and only while the effect waits for this player", () => {
  const offered = (where, waiting = ME) => {
    const snapshot = board({ waiting });
    const objects = where ? { C1: { objectId: "C1", cardNo: "OGN·096/298" } } : {};
    if (where) snapshot.players[where[0]].zones[where[1]].push("C1");
    return actions.effectPlays(actions.objectActions(prompt(asked()), objects), snapshot, ME, objects).map(([id]) => id);
  };
  // 卡洛克斯 plays a unit of the other player's graveyard; 艾克 taken from the other player is banished to them and played again.
  for (const player of [ME, YOU]) for (const zone of ["graveyard", "banished"]) assert.deepEqual(offered([player, zone]), ["C1"]);
  // 增援 banishes it from the deck top: there is no object to click. 峡谷先锋 plays one from the hand.
  assert.deepEqual([offered(null), offered([ME, "hand"])], [["C1"], ["C1"]]);
  // Without being asked, a card is played from the hand or the pile (流转) itself.
  for (const zone of ["hand", "graveyard"]) assert.deepEqual([offered([ME, zone], null), offered([ME, zone], YOU)], [[], []]);
});

test("going on without the play is told apart from a choice of cards, and sends an empty one", () => {
  const skip = actions.playSkip(prompt(asked(), { without: true }));
  assert.deepEqual(actions.withoutPlay(skip), { cmdType: "CHOOSE_CARDS", choiceId: "CHOICE", choiceWindow: "EFFECT_PLAY", chosenObjectIds: [] });
  // The server does not always allow it (every unit in the hand is free), and other cards are chosen in other windows.
  assert.equal(actions.playSkip(prompt(asked())), undefined);
  assert.equal(actions.playSkip({ candidates: [candidate("CHOOSE_CARDS", { choiceId: "CHOICE", choiceWindow: "REVEALED_HAND_PLAY" })] }), undefined);
  // 前来相助 with its echo has a card of the hand chosen, or none, and Z型驱动 one of its units: that is what is asked, not whether to go on.
  const steps = { selectionSteps: [{ role: "target", required: false, choices: [{ id: "H1", label: "H1" }] }] };
  for (const requiredCount of [0, 1]) assert.equal(actions.playSkip({ candidates: [candidate("CHOOSE_CARDS", { choiceId: "CHOICE", choiceWindow: "EFFECT_PLAY", requiredCount, maxCount: 1 }, steps)] }), undefined);
  assert.equal(actions.playSkip(null), undefined);
});

test("the cards an effect plays one after the other stand on the chain in that order, on top of the rest", () => {
  const item = (id, parentStackItemId) => ({ stackItemId: id, sourceObjectId: id, ...(parentStackItemId ? { deckPlayPendingCard: { parentStackItemId } } : {}) });
  const read = (...stack) => actions.chainOrder(stack).map((x) => x.stackItemId).join(" ");
  assert.equal(read(item("A"), item("B")), "B A");
  assert.equal(read(item("A"), item("B"), item("P0", "S"), item("P1", "S"), item("P2", "S")), "P0 P1 P2 B A");
  // What is put on them since waits until they are all played.
  assert.equal(read(item("A"), item("P1", "S"), item("C")), "P1 C A");
  // 狂野钩爪 with its echo: a card, the skill that empowers it, and the same again. Both are played before the second is empowered.
  assert.equal(read(item("P0", "S"), item("E0"), item("P1", "S"), item("E1")), "P0 P1 E1 E0");
});

test("the record names a card an effect plays, and where it goes back to when it is not played", () => {
  const line = (kind, payload) => actions.recordLine({ kind, payload, description: "服务端原话" });
  assert.equal(line("STACK_ITEM_PENDING", { controllerId: "甲", cardNo: "SFD·024/221", orderIndex: 0 }), "甲 将打出「芮尔」");
  // The skill 狂野钩爪 makes is on the chain with the number of 狂野钩爪, which is not played again.
  assert.equal(line("STACK_ITEM_PENDING", { controllerId: "甲", cardNo: "VEN·089", executionIndex: 0 }), "服务端原话");
  const back = (destinationZone, cardNo = "SFD·024/221") => line("EFFECT_PLAY_RETURNED", { playerId: "甲", cardNo, destinationZone });
  assert.deepEqual(["HAND", "GRAVEYARD", "BANISHED"].map((zone) => back(zone)), ["「芮尔」没有打出，回到手牌", "「芮尔」没有打出，回到废牌堆", "「芮尔」没有打出，回到放逐区"]);
  // The other player's hand is hidden again.
  assert.equal(back("HAND", null), "一张牌没有打出，回到手牌");
});

test("where the play can be left out, its refusal is not offered as well", () => {
  const list = (skippable) => actions.onOffer(actions.objectActions(prompt(asked({ minimumPowerCost: 1 }), { without: true }), {}), skippable).get("C1").map((a) => a.cmdType);
  assert.deepEqual([list(true), list(false)], [["PLAY_CARD"], ["PLAY_CARD", "REFUSE_PLAY_PAYMENT"]]);
});

test("the effect that waits is this player's own, once it asks for the play itself", () => {
  const waiting = (id, step = "PLAY_CARD") => { const s = board({ waiting: id }); s.timing.pendingEffectPlay.step = step; return actions.effectPlayFor(s, ME); };
  assert.equal(waiting(ME).playerId, ME);
  // 透骨尖钉 first has a unit chosen of the opponent's hand.
  assert.deepEqual([waiting(YOU), waiting(ME, "REVEALED_HAND_CHOICE"), waiting(ME, "CHOOSE_CARDS"), actions.effectPlayFor(board({ waiting: null }), ME)], [null, null, null, null]);
  const choosing = board();
  choosing.timing.pendingEffectPlay.step = "CHOOSE_CARDS";
  assert.deepEqual([ME, YOU].map((id) => actions.effectPlayFor(choosing, id, "CHOOSE_CARDS")?.playerId), [ME, undefined]);
});

test("the box says in a sentence what to play, where it goes and what it costs", () => {
  const AT = [{ id: "BATTLEFIELD:B1", label: "战场" }];
  const note = (reason, cards, more = {}) => actions.effectPlayNote(reason, cards.map((cardNo) => ({ requirement: asked({ cardNo, sourceZone: "HAND", ...more }) })));
  const [UNIT, HERO, ARMAMENT, SPELL] = ["OGN·142/298", "SFD·024/221", "SFD·009/221", "UNL-083/219"];
  // The reasons are the server's own: 峡谷先锋, 前来相助, 芮尔, 斥候标兵 艾娃.
  const HERALD = "《从手牌打出单位并无视基础法力费用》要求再次打出 · 忽略基础法力，仍需支付符能与额外费用";
  assert.equal(note(HERALD, [UNIT, HERO]), "从手牌打出一名单位到基地，不用付牌面法力，符能照付。");
  assert.equal(note("《前来相助》要求再次打出 · 费用减少 3，仍需支付符能", [UNIT], { destinationChoices: AT }), "从手牌打出一名单位到战场，法力费用减少 3，符能照付。");
  assert.equal(note("《从手牌打出武装，随后触发贴附》要求再次打出 · 忽略基础法力与符能，额外费用仍需支付", [ARMAMENT]), "从手牌打出一件武装，不用付牌面费用。");
  const AVA = "《进攻后从手牌打出待命牌》要求再次打出 · 从手牌正面朝上打出待命牌，忽略基础法力与符能，额外费用仍需支付；单位须打到技能来源当前所在的位置";
  assert.equal(note(AVA, [SPELL, UNIT], { destinationChoices: AT }), "从手牌打出一张待命牌，不用付牌面费用。");
  // Its cards chosen first: they are played, and paid for, once it is done.
  assert.equal(actions.effectChoiceNote("《前来相助》要求再次打出 · 费用减少 3，仍需支付符能", false), "选下一张要打出的牌，结算完再依次打出，法力费用减少 3，符能照付。");
  assert.equal(actions.effectChoiceNote("《Z型驱动》要求再次打出 · 忽略一切费用，按正常步骤选择并打出", false), "选下一张要打出的牌，结算完再依次打出，不用付费用。");
  assert.equal(actions.effectChoiceNote("《前来相助》要求再次打出 · 费用减少 3，仍需支付符能", true), "没有能打出的牌。", "the echo finds none left");
  // Nothing in the hand fits: it says so, rather than nothing.
  assert.equal(note(HERALD, []), "现在没有能打出的牌。");
  // A card from elsewhere is there to be seen: only its price is said (蚀魂夜, 传送门大营救, 曼舞手雷, 增援). 法盾 or a dearer
  // battlefield may still add to it, so it is the printed cost that is waived, unless every cost is.
  const other = (terms) => note(`《效果》要求再次打出 · ${terms}`, [UNIT], { sourceZone: "GRAVEYARD" });
  assert.equal(other("忽略基础法力，仍需支付符能与额外费用"), "不用付牌面法力，符能照付。");
  assert.equal(other("忽略基础法力与符能，额外费用仍需支付"), "不用付牌面费用。");
  assert.equal(other("忽略一切费用；不能支付额外费用；必须打到指定战场"), "不用付费用。");
  assert.equal(other("以 1 通用符能替换基础费用，额外费用仍需支付"), "牌面费用换成 1 点任意符能。");
  assert.equal(other("费用减少 5，仍需支付符能"), "法力费用减少 5，符能照付。");
  assert.equal(other("正常支付法力、符能及额外费用"), "照常付费。");
});

/** What the page offers of a card an effect asks for. */
const offered = (more) => (actions.onOffer(actions.objectActions(prompt(asked({ manaCost: 0, ...more })), {})).get("C1") ?? []).map((a) => a.cmdType);
const WITH_REFUSAL = ["PLAY_CARD", "REFUSE_PLAY_PAYMENT"];
const cost = (id, label) => ({ id, label });

test("a play nothing has to be paid for in any way comes without a refusal", () => {
  assert.deepEqual(offered(), ["PLAY_CARD"]);
  // 追猎雪狼 out of the other player's graveyard: a unit is destroyed for it, and that is no fee to refuse.
  const wolf = cost("DESTROY_FRIENDLY_TRAIT_UNIT:U1", "摧毁符合属性的友方单位：呸呸魄罗");
  assert.deepEqual(offered({ additionalCostChoices: [wolf], optionalCostChoices: [wolf], requiredAdditionalCostChoiceCount: 1 }), ["PLAY_CARD"]);
  // Nor is a card shown, or the legend exhausted.
  assert.deepEqual(offered({ optionalCostChoices: [cost("SHOWCASE:H1", "亮出：先见机甲"), cost("EXHAUST_LEGEND:L1", "休眠你的传奇")] }), ["PLAY_CARD"]);
  // 祖安混混, 冥想 and 盘踞野猪: these add an effect, and take nothing off the price.
  for (const id of ["DESTROY_FRIENDLY_PERMANENT:E1", "EXHAUST_FRIENDLY_UNIT:U1", "ENTER_READY_CANNOT_MOVE"]) assert.deepEqual(offered({ optionalCostChoices: [cost(id, id)] }), ["PLAY_CARD"], id);
});

test("one that may cost mana or power, however it is played, comes with a refusal", () => {
  assert.deepEqual(offered({ manaCost: 2, minimumManaCost: 2 }), WITH_REFUSAL);
  // 蚀魂夜 waives the mana alone, and only one of these places is free (猎风广场).
  assert.deepEqual(offered({ minimumPowerCost: 1 }), WITH_REFUSAL);
  assert.deepEqual(offered({ manaCostByDestination: { BASE: 0, "BATTLEFIELD:B1": 1 } }), WITH_REFUSAL);
  // 军团后卫 is free as it is, and 急速 costs 1 mana and 1 red.
  assert.deepEqual(offered({ manaCost: 2, optionalCostChoices: [cost("HASTE_READY", "急速活跃：额外支付 1 法力 / 1 红色符能")] }), WITH_REFUSAL);
  // Free only with a card discarded for it, which the player need not do.
  assert.deepEqual(offered({ manaCost: 2, optionalCostChoices: [cost("DISCARD_HAND_CARD:H1", "弃置 先见机甲：费用减少 2")] }), WITH_REFUSAL);
  // 鹰翼中队 played by 前来相助: free only with a piece of equipment taken back for it.
  assert.deepEqual(offered({ manaCost: 5, optionalCostChoices: [cost("RETURN_FRIENDLY_EQUIPMENT:E1", "返回友方装备：多兰之戒")] }), WITH_REFUSAL);
  // 时空断裂 played by 暴怒冲动: free itself, and then any amount of power on top.
  assert.deepEqual(offered({ manaCost: 6, variableAdditionalPowerCost: { choicePrefix: "ADDITIONAL_POWER:", minimum: 0, defaultAmount: 0, step: 1 } }), WITH_REFUSAL);
});

test("a free spell may be refused where 法盾 can make it cost something", () => {
  const aim = (targetPayment) => offered({ cardNo: "OGS·011/024", minTargetCount: 1, maxTargetCount: 1, targetChoicesByIndex: { 0: [{ id: "V", label: "V" }] }, targetPayment });
  assert.deepEqual(aim(undefined), ["PLAY_CARD"]);
  assert.deepEqual(aim({ spellshieldTaxPowerByTargetObjectId: { V: 1 }, ignoresSpellshieldTargetObjectIds: [] }), WITH_REFUSAL);
  // Only units at 亥宿 to aim at, where 法盾 counts for nothing.
  assert.deepEqual(aim({ spellshieldTaxPowerByTargetObjectId: {}, ignoresSpellshieldTargetObjectIds: ["V"] }), ["PLAY_CARD"]);
  // 暴怒冲动 turns up 风箱炎息 with no power for the 法盾 of the only unit there: it is priced, and is no target.
  const bellows = (choices) => offered({ cardNo: "SFD·080/221", minTargetCount: 0, maxTargetCount: 3, targetChoicesByIndex: { 0: choices, 1: [], 2: [] }, targetPayment: { spellshieldTaxPowerByTargetObjectId: { V: 2, W: 1 }, ignoresSpellshieldTargetObjectIds: [] } });
  assert.deepEqual([bellows([]), bellows([{ id: "U", label: "U" }]), bellows([{ id: "W", label: "W" }])], [["PLAY_CARD"], ["PLAY_CARD"], WITH_REFUSAL]);
});

test("a price an effect sets in place of the card's own is the one shown, and nothing to refuse where it is nothing", () => {
  // 细心的修复师 and 禁忌秘术 out of the graveyard at 2 mana and 1 red, whatever is printed on them.
  const set = (more) => asked({ manaCost: 7, minimumManaCost: 2, printedPowerCost: 2, minimumPowerCost: 1, minimumPowerCostByTrait: { red: 1 }, ...more });
  const [play] = actions.objectActions(prompt(set()), {}).get("C1");
  assert.equal(play.detail, "2 法力 + 1 符能");
  assert.deepEqual(offered(set()), WITH_REFUSAL);
  assert.deepEqual(offered(set({ minimumManaCost: 0, minimumPowerCost: 0, minimumPowerCostByTrait: {} })), ["PLAY_CARD"]);
});

test("a card in the graveyard with two ways to be played has a button for each, and each plays it that way", () => {
  // 不死军团 with 无尽秘藏 on the table: at its normal cost, or at its own.
  const source = { sourceObjectId: "C1", cardNo: "UNL-025/219", destinationChoices: [{ id: "BASE", label: "基地" }] };
  const normal = cost("NORMAL_GRAVEYARD_PLAY", "从废牌堆支付普通费用打出");
  const ways = [
    { ...source, manaCost: 3, minimumManaCost: 3, minimumPowerCost: 0, normalGraveyardPlayChoiceId: normal.id, optionalCostChoices: [normal] },
    { ...source, manaCost: 3, minimumManaCost: 3, minimumPowerCost: 1, graveyardPlayCost: { mana: 3, power: 1, traits: ["red"] } },
  ];
  const play = { ...candidate("PLAY_CARD", { sourceRequirements: ways }) };
  play.commandTemplate = { cmdType: "PLAY_CARD", bindings: [...bindings, { field: "optionalCosts", source: "selectedOptionalCosts", asArray: true, omitEmpty: false }] };
  const objects = { C1: { objectId: "C1", cardNo: "UNL-025/219" } };
  const list = actions.objectActions({ candidates: [play] }, objects).get("C1");
  assert.deepEqual(list.map((a) => a.detail), ["3 法力", "3 法力 + 1 红色符能"]);
  const pressed = [], calls = [];
  const view = ZoneViewer({ zoneView: { playerId: ME, zone: "graveyard", title: "废牌堆" }, zoneIds: ["C1"], objects, heroActions: () => list, onClose: () => calls.push("closed"), onAction: (a) => (calls.push("played"), pressed.push(a)) });
  const buttons = (node) => (Array.isArray(node) ? node.flatMap(buttons) : node?.props ? [...(node.type === "button" ? [node] : []), ...buttons(node.props.children)] : []);
  const shown = buttons(view).filter((b) => b.props.className.includes("btn--primary"));
  assert.equal(shown.length, 2);
  shown.forEach((b) => b.props.onClick());
  // The list goes away first: the play may ask for a place on the table under it.
  assert.deepEqual(calls, ["closed", "played", "closed", "played"]);
  const sent = pressed.map((a) => actions.buildCommand(a, { targets: [], optionalCosts: [] }).optionalCosts);
  assert.deepEqual(sent, [["NORMAL_GRAVEYARD_PLAY"], []]);
});

test("a card played for 1 power of any colour in place of its cost says so, and is not free", () => {
  // 曼舞手雷 played again, 魔腾 out of banishment. With that power in the pool nothing is short.
  const again = { cardNo: "UNL-020/219", manaCost: 2, minimumManaCost: 0, minimumPowerCost: 1 };
  const [play] = actions.objectActions(prompt(asked(again)), {}).get("C1");
  assert.equal(play.detail, "1 符能");
  assert.deepEqual(offered(again), WITH_REFUSAL);
  // Where a place adds mana, both are said.
  const dearer = actions.objectActions(prompt(asked({ ...again, manaCostByDestination: { BASE: 0, "BATTLEFIELD:B1": 1 } })), {}).get("C1")[0];
  assert.deepEqual(["BASE", "BATTLEFIELD:B1"].map((at) => actions.detailAt(dearer, at)), ["1 符能", "1 法力 + 1 符能"]);
});

test("流转 is offered at its own power, not at the printed one", () => {
  // 禁奥义！瞬狱影杀阵: 2 mana and 1 power by hand, 流转 at 1 mana and 2 of any.
  const requirement = asked({ manaCost: 2, minimumManaCost: 1, printedPowerCost: 1, minimumPowerCost: 2, flowCostChoiceId: "FLOW_COST:1:2", flowCostChoices: [{ id: "FLOW_COST:1:2", mana: 1, power: 2, traits: [] }] });
  assert.equal(actions.objectActions(prompt(requirement), {}).get("C1")[0].detail, "1 法力 + 2 符能");
});
