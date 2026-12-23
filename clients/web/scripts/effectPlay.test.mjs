// Run from clients/web with node --test scripts/effectPlay.test.mjs. Vite resolves the app's TypeScript imports.
import { strict as assert } from "node:assert";
import { test } from "node:test";
import { runnerImport } from "vite";

const { module: policy } = await runnerImport("./src/ai/policy.ts", { configFile: false });
const { module: actions } = await runnerImport("./src/game/actions.ts", { configFile: false });

const ME = "ai_1";
const YOU = "dhl";

/** A card an effect asks for, on the other player's turn: it is on the stack, not among the table's objects. */
const asked = (more = {}) => ({ sourceObjectId: "C1", cardNo: "OGN·096/298", manaCost: 2, minimumManaCost: 0, printedPowerCost: 0, minimumPrintedPowerShortfall: 0, destinationChoices: [{ id: "BASE", label: "基地" }], ...more });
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
    const short = asked({ cardNo: "UNL-137/219", printedPowerCost: 1, minimumPrintedPowerShortfall: 1 });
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

test("a card an effect asks for is offered from either player's piles, and from nowhere else on the table", () => {
  const offered = (where, waiting = ME) => {
    const snapshot = board({ waiting });
    const objects = where ? { C1: { objectId: "C1", cardNo: "OGN·096/298" } } : {};
    if (where) snapshot.players[where[0]].zones[where[1]].push("C1");
    return actions.effectPlays(actions.objectActions(prompt(asked()), objects), snapshot, ME, objects).map(([id]) => id);
  };
  // 卡洛克斯 plays a unit of the other player's graveyard; 艾克 taken from the other player is banished to them and played again.
  for (const player of [ME, YOU]) for (const zone of ["graveyard", "banished"]) assert.deepEqual(offered([player, zone]), ["C1"]);
  // 增援 banishes it from the deck top: there is no object to click. One in hand is clicked there.
  assert.deepEqual([offered(null), offered([ME, "hand"])], [["C1"], []]);
  // A card played from a pile without being asked (流转) is played from the pile itself.
  assert.deepEqual([offered([ME, "graveyard"], null), offered([YOU, "graveyard"], YOU)], [[], []]);
});

test("a play for nothing comes without a refusal, one that costs something with it", () => {
  const offered = (more) => actions.onOffer(actions.objectActions(prompt(asked(more)), {}).get("C1")).map((a) => a.cmdType);
  assert.deepEqual(offered({ manaCost: 0, minimumManaCost: 0 }), ["PLAY_CARD"]);
  assert.deepEqual(offered({ manaCost: 2, minimumManaCost: 2 }), ["PLAY_CARD", "REFUSE_PLAY_PAYMENT"]);
});
