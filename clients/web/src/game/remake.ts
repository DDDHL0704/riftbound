import type { Choice, SpellChoiceRemake, StackItem } from "./types";

/**
 * A spell taken over while it waits on the chain may be chosen for again (倒转神通, 灵魂折镜). The server asks with one flat
 * list of single changes and says what each of them changes, and asks again after each, until the new choices are confirmed
 * or the old ones kept. Sorted by that, the list is a pick like any other: a click on a card makes it the target in hand, a
 * second one takes it back, and the other targets stay as they are until one of them is taken in hand. Every change on the
 * list has a place to be clicked.
 */
export type Remake = {
  /** The spell taken over. */
  spell?: StackItem;
  /** One for each time the spell takes effect, in that order: twice with an echo. A spell of two effects has one for each of them. */
  parts: RemakePart[];
  /** The choices as they stand are all legal, and none is missing. */
  canConfirm: boolean;
  /** Effects this page has no name for: offered in the server's words. */
  rest: Choice[];
};

export type RemakePart = {
  /** Its place in the server's list, which stays the same when an effect is changed. */
  index: number;
  /** Which part it is, when there are several. */
  label?: string;
  targets: RemakeTarget[];
  /** What may become which target, by its place in the list. The place after the last one is a further target. */
  offers: { id: string; slot: number; choice: Choice }[];
  /** The places to take in hand, when a click is not the same for all of them. */
  slots: number[];
  /** The place in hand until the player takes another. */
  next: number;
  /** A further target may be added, or is still missing. */
  more: boolean;
  /** A target it lacks is all that keeps the choices from being confirmed. */
  missing: boolean;
  /** The effects of a card that has several, when another one may be taken. */
  modes: RemakeOption[];
  /**
   * Where it moves what it moves: one row, or one for each target (by its place in the list) that goes its own way. A place
   * that cannot be changed (倒转神通) is only here when it does not count for the target as it is now.
   */
  places: { slot?: number; options: RemakeOption[] }[];
};

/** A target as it stands: `id` is missing for one this player cannot see, `valid` false for one that no longer counts. */
export type RemakeTarget = { id?: string; valid: boolean; remove?: Choice };

/** One of several that exclude each other: an effect by name, or a place by id. The one in force has nothing to answer; `valid` is false for a place that does not count. */
export type RemakeOption = { id: string; answer?: Choice; valid?: boolean };

/** The effects of each spell of several that can be taken over and changed (灵魂折镜 takes one of cost 4 at most), in its play menu's words. */
const MODES: Record<string, Record<string, string>> = {
  "VEN·052": { RETURN_FRIENDLY: "友方单位返回手牌", REDUCE_ENEMY: "敌方单位战力 -2" },
  "VEN·035": { EMPOWER_THEN_REMOVE: "强化一名单位，回合结束时解除", REMOVE_THEN_EMPOWER: "解除一名单位的强化，回合结束时再强化" },
  "UNL-182": { DRAW_1: "抽 1 张", BATTLEFIELD_UNIT_DAMAGE_2: "战场单位 2 点伤害", BASE_UNIT_DAMAGE_3: "基地单位 3 点伤害", BATTLEFIELD_UNIT_POWER_MINUS_4: "战场单位战力 -4" },
  "UNL-103": { DRAW_1: "抽 1 张", RECYCLE_OPPONENT_GRAVEYARD_UP_TO_3: "回收对手废牌堆最多 3 张" },
  "UNL-044": { CREATE_WARHAWKS: "打出四名战鹰", COUNTER_SPELL: "无效化一个法术" },
  "SFD·077": { BASE_UNIT_DAMAGE_4: "对基地单位造成 4 点伤害", DESTROY_EQUIPMENT: "摧毁一件装备" },
  "RAD·013": { BATTLEFIELD_UNIT_DAMAGE_4: "对战场单位造成 4 点伤害", DESTROY_EQUIPMENT: "摧毁一件装备" },
  "RAD·033": { MOVE_DEPLOYED_EQUIPMENT: "移动一件拥有部署的装备", LOOK_EQUIPMENT: "看牌堆顶五张，可抽其中一件装备" },
  "RAD·102": { MOVE_TO_OPEN_BATTLEFIELD: "移动到一处开放战场", GRANT_ROAM: "本回合获得游走" },
  "RAD·152": { DAMAGE: "伤害", MINIONS: "随从", MIGHT: "战力", LOOK: "查看" },
};
/** 炫音返场 takes two of its effects each time. */
const EFFECTS_AT_ONCE = 2;

type Execution = { mode?: string; targetObjectIds?: string[] };

/** A base by "BASE:<player>", a battlefield by its id. */
const placeId = (destination?: string | null) => destination?.replace("BATTLEFIELD:", "") ?? "";
const isBase = (place: string) => place.startsWith("BASE:");

/** Whether the server says of every choice what it changes, and that is something there is. */
const accounted = (choices: Choice[], { executions, optionsById }: SpellChoiceRemake) =>
  choices.every(({ id }) => {
    const { kind, executionIndex, position, valueId } = optionsById[id] ?? {};
    if (kind === "KEEP_ALL" || kind === "CONFIRM") return id === kind;
    const count = executions[executionIndex ?? -1]?.targetObjectIds.length;
    if (count === undefined) return false;
    const upTo = (last: number) => position != null && position >= 0 && position <= last;
    if (kind === "REMOVE") return upTo(count - 1);
    // A target may also take the place after the last one; a place without a position is for all of them.
    return Boolean(valueId) && (kind === "MODE" || (kind === "TARGET" && upTo(count)) || (kind === "DESTINATION" && (position == null || upTo(count - 1))));
  });

/** The question sorted by what the server says each choice changes; null, to be asked in the server's words, where that does not fit the choices. */
export function readRemake(choices: Choice[], account: SpellChoiceRemake, stack: StackItem[]): Remake | null {
  if (!accounted(choices, account)) return null;
  const { stackItemId, executions, optionsById } = account;
  const spell = stack.find((s) => s.stackItemId === stackItemId);
  const modal = spell?.modeExecutions as Execution[] | undefined;
  const before = modal ?? (spell?.repeatExecutions as Execution[] | undefined) ?? [(spell ?? {}) as Execution];
  const modeNames = MODES[spell?.cardNo?.replace(/[a-z]?(\/.*)?$/, "") ?? ""] ?? {};
  const changes = choices.flatMap((choice) => {
    const { kind, executionIndex, position, valueId } = optionsById[choice.id];
    return executionIndex == null ? [] : [{ choice, kind, at: executionIndex, slot: position ?? undefined, value: valueId ?? "" }];
  });

  const orderOf = (i: number) => executions[i].resolutionOrder ?? i;
  const parts = executions.map((now, i): RemakePart => {
    const mine = (kind: string) => changes.filter((c) => c.at === i && c.kind === kind);
    const ids = now.targetObjectIds;
    const were = before[i]?.targetObjectIds ?? [];
    const untouched = (slot: number) => slot < ids.length && ids[slot] === were[slot];
    const offered = mine("TARGET").map(({ value, slot, choice }) => ({ id: value, slot: slot!, choice }));
    const removals = new Map(mine("REMOVE").map((c) => [c.slot!, c.choice]));
    const targets = ids.map((id, slot): RemakeTarget => {
      // Of several alike next to each other the server lists only the first one's removal: the outcome is the same.
      let removal = slot;
      while (!removals.has(removal) && removal > 0 && ids[removal - 1] === id) removal--;
      return { id: id ?? undefined, valid: now.targetLegal[slot], remove: removals.get(removal) };
    });

    // The place all go to, then those of single targets. One nothing goes to does not count either, but that is for want of a target.
    const moves = mine("DESTINATION");
    const goals = [{ slot: undefined, to: now.destination, valid: now.destinationLegal || !ids.length }, ...ids.map((_, slot) => ({ slot, to: now.movementDestinations[slot], valid: now.movementDestinationLegal[slot] }))];
    const rows = goals.flatMap(({ slot, to, valid }) => {
      const options: RemakeOption[] = moves.filter((m) => m.slot === slot).map((m) => ({ id: placeId(m.value), answer: m.choice }));
      if (to && (options.length || valid === false)) options.push({ id: placeId(to), valid });
      return options.length ? [{ slot, options: options.sort((a, b) => Number(isBase(b.id)) - Number(isBase(a.id)) || a.id.localeCompare(b.id)) }] : [];
    });

    // First what no longer counts is made good, then a free place is filled, then the old targets are replaced in turn.
    const open = [...new Set(offered.map((o) => o.slot))].sort((a, b) => a - b);
    const stuck = (slot: number) => rows.some((row) => row.slot === slot && !row.options.some((o) => o.answer));
    const next = open.find((slot) => targets[slot]?.valid === false || stuck(slot)) ?? open.find((slot) => slot === ids.length) ?? open.find(untouched) ?? 0;
    const effects = new Map(mine("MODE").map((m) => [m.value, m.choice]));
    const modes = effects.size ? Object.entries(modeNames).map(([code, name]) => ({ id: name, answer: effects.get(code) })) : [];
    // Where the effect may be changed, the one in force is the one not on offer; else it is the one the spell was played with.
    const effect = modal?.length ? modes.find((m) => !m.answer)?.id ?? modeNames[before[i]?.mode ?? ""] : undefined;
    const part = { index: i, label: label(orderOf(i), executions.length, effect), targets, offers: offered, next, more: open.includes(ids.length), missing: false, modes, places: rows, slots: [] };
    const slots = [...new Set([...ids.keys(), ...open])];
    const meant = slots.map((slot) => JSON.stringify([...clicks(part, slot)]));
    return { ...part, slots: new Set(meant).size > 1 ? slots : [] };
  });
  const canConfirm = choices.some((c) => optionsById[c.id].kind === "CONFIRM");
  // Two effects at once have to be different ones, which their labels tell.
  const wrong = new Set(parts.map((p) => p.label)).size < parts.length || parts.some((p) => p.targets.some((t) => !t.valid) || p.places.some((row) => row.options.some((o) => o.valid === false)));
  // Which part lacks a target can only be told where a single one that could have another has none, or fewer than it was played with.
  const short = parts.filter((p) => p.more && p.targets.length < Math.max(1, before[p.index]?.targetObjectIds?.length ?? 0));
  const lacking = !canConfirm && !wrong && short.length === 1 ? short[0] : undefined;
  return {
    spell,
    parts: parts.map((p) => ({ ...p, missing: p === lacking })).sort((a, b) => orderOf(a.index) - orderOf(b.index)),
    canConfirm,
    rest: changes.filter((c) => c.kind === "MODE" && !modeNames[c.value]).map((c) => c.choice),
  };
}

/**
 * What a click on each card, battlefield or base changes while the target at place `hand` is being chosen: that one and no
 * other. A card that is of no use there may still fill the free place, but never takes the place of another target.
 */
export function clicks({ targets, offers, places }: RemakePart, hand: number): Map<string, Choice> {
  const at = (place: number) => offers.filter((o) => o.slot === place).map((o) => [o.id, o.choice] as const);
  const { id, valid, remove } = targets[hand] ?? {};
  const ways = new Map([...at(targets.length), ...(id && valid && remove ? [[id, remove] as const] : []), ...at(hand)]);
  // One place for the whole spell is clicked on the table too, unless places are among its targets.
  const [row, other] = places;
  const aimed = new Set([...targets, ...offers].map((t) => t.id));
  if (row && !other && row.slot === undefined && !row.options.some((o) => aimed.has(o.id))) for (const { id, answer } of row.options) if (answer) ways.set(id, answer);
  return ways;
}

/** What the box shows of the targets, given what can be clicked on the table: the targets as they stand, and what else may become one. */
export function boxed(part: RemakePart, several: boolean, onTable: (id: string) => boolean): { targets: boolean; apart: string[] } {
  // A single target that counts is marked on the table, which says enough.
  const { targets, slots, offers, more } = part;
  return {
    targets: several || more || targets.length > 1 || slots.length > 1 || targets.some((t) => !t.valid || !t.id || !onTable(t.id)),
    apart: [...new Set(offers.map((o) => o.id))].filter((id) => !onTable(id)),
  };
}

/** An echo's times are counted; the two effects of 炫音返场 are told apart by name. */
function label(i: number, count: number, effect?: string) {
  if (count === 1) return undefined;
  if (!effect) return `第 ${i + 1} 次`;
  return count > EFFECTS_AT_ONCE ? `第 ${Math.floor(i / EFFECTS_AT_ONCE) + 1} 次 · ${effect}` : effect;
}
