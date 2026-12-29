import type { Choice, Snapshot, StackItem } from "./types";

/**
 * A spell taken over while it waits on the chain may be chosen for again (倒转神通, 灵魂折镜). The server asks with one flat
 * list of single changes ("第 2 次：重选目标 1 为 盖伦（id）") and asks again after each, until the new choices are confirmed or
 * the old ones kept. Sorted by what each changes, the list is a pick like any other: a click on a card makes it a target,
 * a second one takes it back.
 */
export type Remake = {
  /** The spell taken over. */
  spell?: StackItem;
  /** One for each time the spell takes effect: twice with an echo. A spell of two effects has one for each of them. */
  parts: RemakePart[];
  /** The choices as they stand are all legal. */
  canConfirm: boolean;
};

export type RemakePart = {
  /** Which part it is, when there are several. */
  label?: string;
  targets: RemakeTarget[];
  /** What a click on the table does, by card, battlefield or base: the id of the server's option. */
  answers: Map<string, string>;
  /** What may become a target. A target that no longer counts where it stands may be among them. */
  open: string[];
  /** The effects of a card that has several, when another one may be taken. */
  modes: RemakeOption[];
  /** Where it moves what it moves: one row, or one for each target (by its place in the list) that goes its own way. */
  places: { slot?: number; options: RemakeOption[] }[];
};

/** A target as it stands: `id` is missing for one this player cannot see, `valid` false for one that no longer counts, `remove` takes it back. */
export type RemakeTarget = { id?: string; valid: boolean; remove?: string };

/** One of several that exclude each other: an effect by name, or a place by id. The one in force has nothing to answer. */
export type RemakeOption = { id: string; answer?: string };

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
/** 星落 and 艾卡西亚暴雨 may take the same unit more than once. The server lists a unit taken already for any spell. */
const SAME_AGAIN = new Set(["STARFALL_DAMAGE_3_TWICE", "ICATHIAN_RAIN_DAMAGE_2_SIX_TIMES"]);

const OPTION = /^第 (\d+) 次：(?:(模式) (\S+?)（.*）|(?:添加|重选)目标 (\d+) 为 (.+)|(移除)目标 (\d+)|(?:目标 (\d+) 的)?目的地 (.+))$/;
/** "第 1 次 效果代号：目标、目标 目的地", one for each time, at the end of the server's sentence. */
const CURRENT = /第 \d+ 次 ([A-Z0-9_]+)：(.*?)(?: ((?:BASE|BATTLEFIELD):\S+))?\s*(?:；(?=第 \d+ 次 [A-Z0-9_]+：)|$)/g;
/** Everything is named with its id after it, a spell on the chain by the id alone. */
const idIn = (label: string) => /（([^（）]+)）$/.exec(label)?.[1] ?? label;

type Execution = { effectKind?: string; targetObjectIds?: string[]; targetValidity?: (boolean | null)[] };

/** The question sorted, or null when it holds anything this page does not know: it is then listed as it comes. */
export function readRemake(choices: Choice[], reason: string | null | undefined, { stack, players, table }: Pick<Snapshot, "stack" | "players" | "table">, me: string): Remake | null {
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
  const base = (seat: string) => `BASE:${Object.values(players).find((p) => p.seat === seat)?.id ?? seat}`;
  const fields = (table?.battlefields ?? []).map((f) => f.battlefieldObjectId);

  const offers = now.map(() => ({ targets: [] as { id: string; slot: number; answer: string }[], removals: new Map<number, string>(), modes: new Map<string, string>(), places: new Map<number, Map<string, string>>() }));
  for (const { id: answer, label } of choices) {
    if (answer === "KEEP_ALL" || answer === "CONFIRM") continue;
    const m = OPTION.exec(label);
    const offer = m && offers[Number(m[1]) - 1];
    if (!offer) return null;
    const [, , mode, code, slot, target, removal, removed, moved, place] = m;
    if (mode) offer.modes.set(code, answer);
    else if (target) offer.targets.push({ id: idIn(target), slot: Number(slot) - 1, answer });
    else if (removal) offer.removals.set(Number(removed) - 1, answer);
    else {
      const row = moved ? Number(moved) - 1 : -1;
      const seat = /^(\S+) 的基地$/.exec(place)?.[1];
      offer.places.set(row, (offer.places.get(row) ?? new Map<string, string>()).set(seat ? base(seat) : idIn(place), answer));
    }
  }

  const canConfirm = choices.some((c) => c.id === "CONFIRM");
  const parts = now.map(({ effectKind, targets, place }, i): RemakePart => {
    const offer = offers[i];
    const old = before[i] ?? {};
    const were = old.targetObjectIds ?? [];
    // Which of the targets the spell was played with this one is, or -1 for a new one. Those after one taken back move up.
    const origin = (slot: number) => (slot >= targets.length ? -1 : targets[slot] === were[slot] ? slot : targets.length < were.length ? were.indexOf(targets[slot], slot) : -1);
    const untouched = (slot: number) => origin(slot) >= 0;
    // The server says which of them count for the effect it was played with. For another effect it is known once all of it is legal.
    const valid = (slot: number) => canConfirm || !untouched(slot) || (effectKind === old.effectKind && old.targetValidity?.[origin(slot)] !== false);
    const answers = new Map<string, string>();
    const open: string[] = [];
    for (const id of new Set([...targets, ...offer.targets.map((t) => t.id)])) {
      const slots = targets.flatMap((t, slot) => (t === id ? [slot] : []));
      const ways = offer.targets.filter((t) => t.id === id);
      // It left and came back: a new object, chosen anew in its own place.
      const anew = ways.find((w) => slots.includes(w.slot));
      const elsewhere = ways.filter((w) => !slots.includes(w.slot));
      const counts = slots.some(valid);
      const again = SAME_AGAIN.has(effectKind) && !slots.some(untouched) ? elsewhere.find((w) => untouched(w.slot) || w.slot === targets.length) : undefined;
      const way = anew ?? (counts ? again : firstOf(elsewhere, targets.length, untouched, valid));
      const answer = way?.answer ?? (counts ? offer.removals.get(slots.at(-1)!) : undefined);
      if (answer) answers.set(id, answer);
      if (way && way !== again) open.push(id);
    }
    const rows = [...offer.places].map(([row, options]) => {
      const possible = row < 0 ? [] : [...Object.keys(players).filter((id) => (id === me) === (row === 0)).map((id) => `BASE:${id}`), ...fields];
      // Which place each of several targets goes to is not said: it is the one not on offer.
      const missing = possible.filter((id) => !options.has(id));
      const current = row < 0 ? place?.replace("BATTLEFIELD:", "") : missing.length === 1 ? missing[0] : undefined;
      const ids = [...new Set([...options.keys(), ...(current ? [current] : [])])].sort((a, b) => Number(fields.includes(a)) - Number(fields.includes(b)) || a.localeCompare(b));
      return { slot: row < 0 ? undefined : row, options: ids.map((id) => ({ id, answer: options.get(id) })) };
    });
    // One place for the whole spell is clicked on the table too, unless battlefields are among its targets.
    if (rows.length === 1 && rows[0].slot === undefined && !open.some((id) => fields.includes(id))) for (const { id, answer } of rows[0].options) if (answer) answers.set(id, answer);
    const modes = Object.entries(modeNames).map(([code, name]) => ({ id: name, answer: offer.modes.get(code) }));
    return {
      label: label(i, now.length, modal?.length ? modes.find((m) => !m.answer)?.id : undefined),
      targets: targets.map((id, slot) => ({ id: id === "隐藏卡牌" ? undefined : id, valid: valid(slot), remove: offer.removals.get(slot) })),
      answers,
      open,
      modes: !offer.modes.size ? [] : modes.length ? modes : [...offer.modes].map(([id, answer]) => ({ id, answer })),
      places: rows,
    };
  });
  return { spell, parts, canConfirm };
}

/** A new target goes into a free place, else in for the first that no longer counts, the first not yet changed, or the first. */
function firstOf(ways: { slot: number; answer: string }[], free: number, untouched: (slot: number) => boolean, valid: (slot: number) => boolean) {
  return ways.find((w) => !valid(w.slot)) ?? ways.find((w) => w.slot === free) ?? ways.find((w) => untouched(w.slot)) ?? ways[0];
}

/** An echo's times are counted; the two effects of 炫音返场 are told apart by name. */
function label(i: number, count: number, effect?: string) {
  if (count === 1) return undefined;
  if (!effect) return `第 ${i + 1} 次`;
  return count > EFFECTS_AT_ONCE ? `第 ${Math.floor(i / EFFECTS_AT_ONCE) + 1} 次 · ${effect}` : effect;
}
