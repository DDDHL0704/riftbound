import type { Choice, Snapshot, StackItem } from "./types";

/**
 * A spell taken over while it waits on the chain may be chosen for again (倒转神通, 灵魂折镜). The server asks with one flat
 * list of single changes ("第 2 次：重选目标 1 为 盖伦（id）") and asks again after each, until the new choices are confirmed or
 * the old ones kept. Sorted by what each changes, the list is a pick like any other: a click on a card makes it the target
 * in hand, a second one takes it back. Every change on the list has a place to be clicked, and no click stands for two of them.
 */
export type Remake = {
  /** The spell taken over. */
  spell?: StackItem;
  /** One for each time the spell takes effect: twice with an echo. A spell of two effects has one for each of them. */
  parts: RemakePart[];
  /** The choices as they stand are all legal. */
  canConfirm: boolean;
  /** Changes this page has no place for: offered in the server's words. */
  rest: Choice[];
};

export type RemakePart = {
  /** Which part it is, when there are several. */
  label?: string;
  targets: RemakeTarget[];
  /** What may become which target, by its place in the list. The place after the last one is a further target. */
  offers: { id: string; slot: number; choice: Choice }[];
  /** The places to take in hand, when it makes a difference which one a click is for. */
  slots: number[];
  /** The place in hand until the player takes another. */
  next: number;
  /** The effects of a card that has several, when another one may be taken. */
  modes: RemakeOption[];
  /** Where it moves what it moves: one row, or one for each target (by its place in the list) that goes its own way. */
  places: { slot?: number; options: RemakeOption[] }[];
};

/** A target as it stands: `id` is missing for one this player cannot see, `valid` false for one that no longer counts. */
export type RemakeTarget = { id?: string; valid: boolean; remove?: Choice };

/** One of several that exclude each other: an effect by name, or a place by id. The one in force has nothing to answer. */
export type RemakeOption = { id: string; answer?: Choice };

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

const OPTION = /^第 (\d+) 次：(?:(模式) (\S+?)（.*）|(?:添加|重选)目标 (\d+) 为 (.+)|(移除)目标 (\d+)|(?:目标 (\d+) 的)?目的地 (.+))$/;
/** "第 1 次 效果代号：目标、目标 目的地", one for each time, at the end of the server's sentence. */
const CURRENT = /第 \d+ 次 ([A-Z0-9_]+)：(.*?)(?: ((?:BASE|BATTLEFIELD):\S+))?\s*(?:；(?=第 \d+ 次 [A-Z0-9_]+：)|$)/g;
/** Everything is named with its id after it, a spell on the chain by the id alone. */
const idIn = (label: string) => /（([^（）]+)）$/.exec(label)?.[1] ?? label;

type Execution = { mode?: string; effectKind?: string; targetObjectIds?: string[]; targetValidity?: (boolean | null)[] };
type Offer = { targets: Map<string, { id: string; slot: number; choice: Choice }>; removals: Map<number, Choice>; modes: Map<string, Choice>; places: Map<number, Map<string, Choice>> };

/** Puts it there unless something is there already. */
function fill<K, V>(map: Map<K, V>, key: K, value: V) {
  if (map.has(key)) return false;
  map.set(key, value);
  return true;
}

/**
 * The question sorted, or null when the choices as they stand cannot be read: the list is then shown as it comes.
 * `fits` remembers from one asking to the next what the server let into which place: a target that moves up into the place
 * of one taken back may not count there, and the server does not say so.
 */
export function readRemake(choices: Choice[], reason: string | null | undefined, { stack, players, table }: Pick<Snapshot, "stack" | "players" | "table">, me: string, fits = new Set<string>()): Remake | null {
  const now = [...(reason?.split("当前选择：")[1] ?? "").matchAll(CURRENT)].map(([, effectKind, targets, place]) => ({
    effectKind,
    targets: targets ? targets.split("、").map(idIn) : [],
    place,
  }));
  if (!now.length) return null;
  const taken = stack.at(-1)?.targetObjectIds as string[] | undefined;
  const spell = stack.find((s) => s.stackItemId && taken?.includes(s.stackItemId));
  const modal = spell?.modeExecutions as Execution[] | undefined;
  const before = modal ?? (spell?.repeatExecutions as Execution[] | undefined) ?? [(spell ?? {}) as Execution];
  const modeNames = MODES[spell?.cardNo?.replace(/[a-z]?(\/.*)?$/, "") ?? ""] ?? {};
  const fields = (table?.battlefields ?? []).map((f) => f.battlefieldObjectId);
  /** A base by its owner's seat, a battlefield by its id; nothing for any other place. */
  const placeIn = (label: string) => {
    const seat = /^(\S+) 的基地$/.exec(label)?.[1];
    const owner = seat && Object.values(players).find((p) => p.seat === seat)?.id;
    return owner ? `BASE:${owner}` : fields.find((id) => id === idIn(label));
  };

  const offers = now.map((): Offer => ({ targets: new Map(), removals: new Map(), modes: new Map(), places: new Map() }));
  const sorted = (choice: Choice) => {
    const m = OPTION.exec(choice.label);
    const offer = m && offers[Number(m[1]) - 1];
    if (!offer) return false;
    const [, , mode, code, slot, target, removal, removed, moved, place] = m;
    if (mode) return Boolean(modeNames[code]) && fill(offer.modes, code, choice);
    if (target) return fill(offer.targets, `${slot}:${idIn(target)}`, { id: idIn(target), slot: Number(slot) - 1, choice });
    if (removal) return fill(offer.removals, Number(removed) - 1, choice);
    const to = placeIn(place);
    const row = moved ? Number(moved) - 1 : -1;
    if (!to) return false;
    fill(offer.places, row, new Map());
    return fill(offer.places.get(row)!, to, choice);
  };
  const rest = choices.filter((c) => c.id !== "KEEP_ALL" && c.id !== "CONFIRM" && !sorted(c));

  const canConfirm = choices.some((c) => c.id === "CONFIRM");
  const asked = fits.size > 0;
  const parts = now.map(({ effectKind, targets: ids, place }, i): RemakePart => {
    const offer = offers[i];
    const old = before[i] ?? {};
    const were = old.targetObjectIds ?? [];
    const offered = [...offer.targets.values()];
    const key = (slot: number, id: string) => `${i}:${effectKind}:${slot}:${id}`;
    const untouched = (slot: number) => slot < ids.length && ids[slot] === were[slot];
    const valid = (id: string, slot: number) => {
      if (canConfirm) return true;
      // On offer for the place it is in: it left and came back, a new object.
      if (offer.targets.has(`${slot + 1}:${id}`)) return false;
      if (asked) return fits.has(key(slot, id));
      return !untouched(slot) || (effectKind === old.effectKind && old.targetValidity?.[slot] !== false);
    };
    const targets = ids.map((id, slot): RemakeTarget => {
      // Of several alike next to each other the server lists only the first one's removal: the outcome is the same.
      let removal = slot;
      while (!offer.removals.has(removal) && removal > 0 && ids[removal - 1] === id) removal--;
      return { id: id === "隐藏卡牌" ? undefined : id, valid: valid(id, slot), remove: offer.removals.get(removal) };
    });
    for (const { id, slot } of offered) fits.add(key(slot, id));
    targets.forEach((t, slot) => t.valid && fits.add(key(slot, ids[slot])));

    // First what no longer counts is made good, then a free place is filled, then the old targets are replaced in turn.
    const open = [...new Set(offered.map((o) => o.slot))].sort((a, b) => a - b);
    const next = open.find((slot) => targets[slot]?.valid === false) ?? open.find((slot) => slot === ids.length) ?? open.find(untouched) ?? 0;

    const rows = [...offer.places].map(([row, options]) => {
      const possible = row < 0 ? [] : [...Object.keys(players).filter((id) => (id === me) === (row === 0)).map((id) => `BASE:${id}`), ...fields];
      // Which place each of several targets goes to is not said: it is the one not on offer.
      const missing = possible.filter((id) => !options.has(id));
      const current = row < 0 ? place?.replace("BATTLEFIELD:", "") : missing.length === 1 ? missing[0] : undefined;
      const all = [...new Set([...options.keys(), ...(current ? [current] : [])])].sort((a, b) => Number(fields.includes(a)) - Number(fields.includes(b)) || a.localeCompare(b));
      return { slot: row < 0 ? undefined : row, options: all.map((id) => ({ id, answer: options.get(id) })) };
    });
    const modes = offer.modes.size ? Object.entries(modeNames).map(([code, name]) => ({ id: name, answer: offer.modes.get(code) })) : [];
    // Where the effect may be changed, the one in force is the one not on offer; else it is the one the spell was played with.
    const effect = modal?.length ? modes.find((m) => !m.answer)?.id ?? modeNames[old.mode ?? ""] : undefined;
    const part = { label: label(i, now.length, effect), targets, offers: offered, next, modes, places: rows, slots: [] };
    const slots = [...new Set([...ids.keys(), ...open])];
    const meant = slots.map((slot) => JSON.stringify([...clicks(part, slot)]));
    return { ...part, slots: new Set(meant).size > 1 ? slots : [] };
  });
  return { spell, parts, canConfirm, rest };
}

/**
 * What a click on each card, battlefield or base changes while the target at place `hand` is being chosen. Where it could
 * mean more than one thing (the same unit once more, or no longer), all of them are given, to choose from.
 */
export function clicks({ targets, offers, places }: RemakePart, hand: number): Map<string, Choice[]> {
  const ways = new Map<string, Choice[]>();
  for (const id of new Set([...targets.flatMap((t) => (t.id && t.valid ? [t.id] : [])), ...offers.map((o) => o.id)])) {
    const anywhere = offers.filter((o) => o.id === id);
    const here = anywhere.filter((o) => o.slot === hand);
    const held = targets[hand]?.id === id && targets[hand].valid ? targets[hand].remove : undefined;
    const back = targets.flatMap((t) => (t.id === id && t.valid && t.remove ? [t.remove] : []));
    const all = held && !here.length ? [held] : [...(here.length ? here : anywhere).map((o) => o.choice), ...new Set(back)];
    if (all.length) ways.set(id, all);
  }
  // One place for the whole spell is clicked on the table too, unless places are among its targets.
  const [row, other] = places;
  if (row && !other && row.slot === undefined && !row.options.some((o) => ways.has(o.id))) for (const { id, answer } of row.options) if (answer) ways.set(id, [answer]);
  return ways;
}

/** What the box shows of the targets, given what can be clicked on the table: the targets as they stand, and what else may become one. */
export function boxed(part: RemakePart, several: boolean, onTable: (id: string) => boolean): { targets: boolean; apart: string[] } {
  // A single target that counts is marked on the table, which says enough.
  const { targets, slots, offers } = part;
  return {
    targets: several || targets.length > 1 || slots.length > 1 || targets.some((t) => !t.valid || !t.id || !onTable(t.id)),
    apart: [...new Set(offers.map((o) => o.id))].filter((id) => !onTable(id)),
  };
}

/** An echo's times are counted; the two effects of 炫音返场 are told apart by name. */
function label(i: number, count: number, effect?: string) {
  if (count === 1) return undefined;
  if (!effect) return `第 ${i + 1} 次`;
  return count > EFFECTS_AT_ONCE ? `第 ${Math.floor(i / EFFECTS_AT_ONCE) + 1} 次 · ${effect}` : effect;
}
