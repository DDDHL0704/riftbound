import type { EventBatch } from "../net/client";
import type { GameEvent, GameObject, Prompt, Snapshot, SnapshotPlayer, StackItem } from "../game/types";

/*
 * A made-up board for the effects preview, and what happens on it: a big unit enters, a red spell hits an enemy unit,
 * and that unit is destroyed. The events have the names and fields the server sends.
 */

export const ME = "你";
export const OPP = "对手";
const [FIELD_1, FIELD_2] = ["FIELD-1", "FIELD-2"];
export const BIG = "ME-BIG";
export const SPELL = "ME-SPELL";
export const VICTIM = "OPP-VICTIM";
const BEAR = "OGN·041/298";
const INCINERATE = "OGS·003/024";

type Placed = Partial<GameObject> & { at?: string };

function object(ownerId: string, objectId: string, cardNo: string, type: string, zone: string, { at, ...rest }: Placed = {}): GameObject {
  const power = rest.power ?? 0;
  return {
    objectId, cardNo, damage: 0, power, basePower: power, effectivePower: power, isExhausted: false, isFaceDown: false, isAttacking: false, isDefending: false,
    tags: [`CARD_TYPE:${type}`], manaCost: 0, attachedToObjectId: null, ownerId, controllerId: ownerId,
    location: { playerId: ownerId, zone, zoneKind: zone === "BATTLEFIELD" ? "battlefield-unit" : "base", zoneLabel: zone, battlefieldObjectId: at ?? null },
    ...rest,
  };
}

function player(id: string, seat: string, score: number, cards: GameObject[], counts: { deck: number; handHidden: number; graveyard: number }, mana: number): SnapshotPlayer {
  const inZone = (zone: string, type?: string) => cards.filter((c) => c.location.zone === zone && (!type || c.tags.includes(`CARD_TYPE:${type}`))).map((c) => c.objectId);
  const runes = inZone("BASE", "RUNE");
  const base = inZone("BASE");
  return {
    id, name: id, seat, ready: true, handSize: inZone("HAND").length + counts.handHidden, score, experience: 0, deckSubmitted: true, mulliganCompleted: true,
    runePool: { mana, power: 0, untypedPower: 0, powerByTrait: {} },
    zones: {
      mainDeckCount: counts.deck, runeDeckCount: 5, hand: inZone("HAND"), handHidden: counts.handHidden, base, baseCards: base.filter((c) => !runes.includes(c)), baseRunes: runes,
      battlefields: [], graveyard: Array.from({ length: counts.graveyard }, (_, i) => `${id}-GRAVE-${i}`), banished: [], legendZone: inZone("LEGEND"), championZone: inZone("CHAMPION"),
    },
    objects: Object.fromEntries(cards.map((c) => [c.objectId, c])),
  };
}

const runes = (owner: string, cardNos: string[], spent: number) =>
  cardNos.map((no, i) => object(owner, `${owner}-RUNE-${i}`, no, "RUNE", "BASE", { isExhausted: i < spent }));

type Stage = { big: "hand" | "chain" | "base"; spell: "hand" | "chain" | "gone"; victim: boolean };

function board({ big, spell, victim }: Stage, tick: number): Snapshot {
  const unit = (owner: string, id: string, no: string, power: number, at?: string, rest: Placed = {}) => object(owner, id, no, "UNIT", at ? "BATTLEFIELD" : "BASE", { at, power, ...rest });
  const mine = [
    object(ME, "ME-LEGEND", "OGN·249/298", "LEGEND", "LEGEND"),
    ...runes(ME, ["UNL-R01", "UNL-R01", "UNL-R04", "UNL-R01", "UNL-R04", "UNL-R01", "UNL-R04", "UNL-R04", "UNL-R01", "UNL-R04", "UNL-R01", "UNL-R01"], spell !== "hand" ? 12 : big !== "hand" ? 10 : 0),
    unit(ME, "ME-A", "UNL-098/219", 6, undefined, { isExhausted: true }),
    unit(ME, "ME-B", "UNL-018/219", 6, FIELD_1),
    unit(ME, "ME-C", "SFD·027/221", 7, FIELD_2),
    ...(big === "hand" ? [object(ME, BIG, BEAR, "UNIT", "HAND", { power: 9 })] : big === "base" ? [unit(ME, BIG, BEAR, 9, undefined, { isExhausted: true })] : []),
    ...(spell === "hand" ? [object(ME, SPELL, INCINERATE, "SPELL", "HAND")] : []),
    object(ME, "ME-H1", "OGN·005/298", "SPELL", "HAND"),
    object(ME, "ME-H2", "UNL-008/219", "UNIT", "HAND", { power: 6 }),
    object(ME, "ME-H3", "OGS·002/024", "SPELL", "HAND"),
  ];
  const theirs = [
    object(OPP, "OPP-LEGEND", "OGN·265/298", "LEGEND", "LEGEND"),
    object(OPP, "OPP-CHAMPION", "SFD·085/221", "UNIT", "CHAMPION", { power: 4 }),
    ...runes(OPP, ["UNL-R03", "UNL-R03", "UNL-R06", "UNL-R06", "UNL-R03", "UNL-R03", "UNL-R06"], 7),
    unit(OPP, "OPP-A", "SFD·071/221", 7),
    unit(OPP, "OPP-B", "UNL-157/219", 6, FIELD_1),
    ...(victim ? [unit(OPP, VICTIM, "UNL-162/219", 2, FIELD_1)] : []),
    unit(OPP, "OPP-C", "UNL-084/219", 6, FIELD_2),
  ];
  const at = (field: string, cards: GameObject[]) => cards.filter((c) => c.location.battlefieldObjectId === field).map((c) => c.objectId);
  const field = (index: number, battlefieldObjectId: string, cardNo: string, controllerId: string) => ({
    index, battlefieldObjectId, cardNo, controllerId, zonePlayerId: controllerId, status: "", contested: false,
    occupantObjectIds: [...at(battlefieldObjectId, mine), ...at(battlefieldObjectId, theirs)],
    unitsBySide: { [ME]: at(battlefieldObjectId, mine), [OPP]: at(battlefieldObjectId, theirs) },
    standbyObjectIds: [], standbySlots: [], faceDownStandbyCount: 0, hiddenStandbyCount: 0, scoredThisTurn: false, pendingTaskKinds: [],
  });
  const chain = (sourceObjectId: string, cardNo: string, targetObjectIds: string[]): StackItem => ({ stackItemId: `STACK-${sourceObjectId}`, sourceObjectId, cardNo, controllerId: ME, targetObjectIds });
  return {
    tick, turnNumber: 9, activePlayerId: ME, turnState: "MAIN",
    players: {
      [ME]: player(ME, "P1", 4, mine, { deck: 24, handHidden: 0, graveyard: spell === "gone" ? 7 : 6 }, 0),
      [OPP]: player(OPP, "P2", 5, theirs, { deck: 22, handHidden: 4, graveyard: victim ? 5 : 6 }, 0),
    },
    stack: [...(big === "chain" ? [chain(BIG, BEAR, [])] : []), ...(spell === "chain" ? [chain(SPELL, INCINERATE, [VICTIM])] : [])],
    timing: { phase: "MAIN", timingState: "NEUTRAL_OPEN", turnPlayerId: ME, priorityPlayerId: ME, winningScore: 8, roomStatus: "IN_PROGRESS" },
    table: {
      viewerPlayerId: ME,
      players: [{ playerId: ME, seat: "P1", perspective: "SELF", isViewer: true }, { playerId: OPP, seat: "P2", perspective: "OPPONENT", isViewer: false }],
      battlefields: [field(0, FIELD_1, "OGN·289/298", OPP), field(1, FIELD_2, "OGN·276/298", ME)],
    },
  };
}

const prompt = (tick: number): Prompt => ({
  playerId: ME, actionable: true, reason: "主要阶段", actions: ["END_TURN"], snapshotTick: tick, promptId: `PROMPT-${tick}`,
  candidates: [{ action: "END_TURN", label: "结束回合", enabled: true, reason: "" }],
  view: { type: "MAIN_ACTION", title: "你的回合", message: "打出卡牌、移动单位，或结束回合。" },
});

const event = (kind: string, description: string, payload: Record<string, unknown>): GameEvent => ({ kind, description, payload });
const played = (sourceObjectId: string, cardNo: string, name: string, targetObjectIds: string[]) => [
  event("CARD_PLAYED", `${ME} 打出${name}`, { playerId: ME, sourceObjectId, cardNo }),
  event("STACK_ITEM_ADDED", `${name}加入结算链`, { stackItemId: `STACK-${sourceObjectId}`, controllerId: ME, sourceObjectId, cardNo, targetObjectIds }),
];
const item = (sourceObjectId: string, cardNo: string, targetObjectIds: string[]) => ({ stackItemId: `STACK-${sourceObjectId}`, controllerId: ME, sourceObjectId, cardNo, targetObjectIds });

export type Step = { at: number; events: GameEvent[]; snapshot: Snapshot; prompt: Prompt };

const step = (tick: number, at: number, stage: Stage, events: GameEvent[]): Step => ({ at, events, snapshot: board(stage, tick), prompt: prompt(tick) });

/** What the server would send, and when, in milliseconds: first the table comes to rest. */
export const SCRIPT: Step[] = [
  step(1, 0, { big: "hand", spell: "hand", victim: true }, []),
  step(2, 1300, { big: "chain", spell: "hand", victim: true }, played(BIG, BEAR, "沃利贝尔", [])),
  step(3, 1600, { big: "base", spell: "hand", victim: true }, [
    event("PERMANENT_CONFIRMED", "沃利贝尔确认入场", item(BIG, BEAR, [])),
    event("UNIT_PLAYED_TO_BASE", "沃利贝尔打出单位到基地", { playerId: ME, controllerId: ME, sourceObjectId: BIG, cardNo: BEAR }),
  ]),
  step(4, 4700, { big: "base", spell: "chain", victim: true }, played(SPELL, INCINERATE, "焚烧", [VICTIM])),
  step(5, 5500, { big: "base", spell: "gone", victim: false }, [
    event("STACK_ITEM_RESOLVED", "焚烧结算", item(SPELL, INCINERATE, [VICTIM])),
    event("DAMAGE_APPLIED", "焚烧造成2点伤害", { sourceObjectId: SPELL, targetObjectId: VICTIM, damage: 2 }),
    event("UNIT_DESTROYED", "惊艳守护者被摧毁", { targetObjectId: VICTIM, ownerPlayerId: OPP, controllerId: OPP }),
  ]),
];
/** How long the whole of it takes to be seen. */
export const LENGTH = 10500;

export const batch = (seq: number, events: GameEvent[]): EventBatch => ({ seq, events });
