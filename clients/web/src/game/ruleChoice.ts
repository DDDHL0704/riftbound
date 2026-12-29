import { choiceObjectIds, isRecycle, isTap, traitColor } from "./actions";
import { cardInfo, cardName, nameObjectIds } from "./cards";
import type { Choice, GameObject, StackItem } from "./types";

/**
 * A rule choice asked midway through an effect arrives as one flat list of the server's options: every unit by its
 * name, every amount of power, every amount of each colour, and for each rune "tap it" and "recycle it" under the same
 * words. Sorted by what each option does, the list reads as a question: the cards to pick from, a row of numbers, the
 * runes or units as cards under one line saying what clicking them does, and the rarely needed ways to pay kept out of
 * the way.
 */
export type RuleChoiceParts = {
  /** Every answer is a card (which unit is destroyed, which goes back to hand): those cards, under the title alone. */
  cards: OnObject[];
  /** Units about to be destroyed, each with the answers that save it. Empty for every other question. */
  rescues: Rescue[];
  /** "Pay N power" of any colour, by amount. */
  amounts: { n: number; choice: Choice }[];
  /** Options that do the same thing, each to its own rune or unit on the table (回收符文 ×3): shown as the cards. */
  groups: Row[];
  /** Paying with a chosen colour, splitting by colour, typing a larger amount. */
  more: Choice[];
  /** The rarely wanted things to do to a rune, kept with those: recycling a ready one untapped, tapping when no mana is asked. */
  moreRows: Row[];
  /** Everything else (paying, declining, the effect's own options), as the server words them. */
  rest: Choice[];
  /** Only names to pick from, too many for a column of buttons (every spell name, every attribute): searched instead. */
  long: boolean;
};

type OnObject = {
  choice: Choice;
  object: GameObject;
  /** The answer to the question the server asks after `choice`: recycling the rune just tapped. */
  then?: Choice;
};
/** Cards under one line that says what a click on any of them does; `unit` is the one it saves, for a row away from its card. */
export type Row = { verb: string; options: OnObject[]; unit?: GameObject };

/** One unit about to be destroyed: what can be paid or used up for the same effect as cards, anything else as a button. */
export type Rescue = { unit: GameObject; answers: Choice[]; groups: Row[] };

/** More answers than this, and nothing else to lay out, and the names are searched instead of listed as buttons. */
const LONG_LIST = 16;

const ANY_AMOUNT = /^SPEND_POWER:(\d+)$/;
const BY_COLOUR = /^SPEND_POWER:[^:]+:|^SPEND_POWER:ALLOCATE$/;
/** Options that only add to the pool, after which the server asks the same question again. */
export const onlyGains = (id: string) => /^(TAP_RUNE|RECYCLE_RUNE|RESOURCE|LEGEND_RESOURCE):/.test(id);
/** Refusing what is offered, being unable to pay it, having picked enough, or going back a step: a quieter button after the answers. */
export const wayOut = (id: string) => /DECLINE|^SKIP$|^DONE$|^CANCEL_|^UNABLE_TO_PAY$/.test(id);

const DESTRUCTION = "DESTRUCTION_REPLACEMENT";
/** Saving a unit for power: 腕豪, 来路不明的武器 (PAY asks its controller when that is the other player), 鲜血祭坛. */
const PAID_RESCUE = /^(SETT|PAID_RECALL|ALTAR|PAY)(:|$)/;
/** The weapon was the other player's: the unit's controller only calls on it, and that player is asked to PAY next. */
const theyPay = (c: Choice) => c.id.startsWith("PAID_RECALL:") && c.label.endsWith("是否支付");
/** What replaces a destruction without being asked for: 中娅沙漏, 索拉卡, a banish or a recall already on the unit. */
const APPLIES_ANYWAY = /^(GEAR|ATTACHED_GEAR|LOCAL_RECALL|GRAVEYARD_BANISH|RECALL|BANISH):/;
/** What saves the unit and the runes that pay for it, shorter than the server's words, which name every rune by its id. */
const WEAPON = { rune: "红色符文", trait: "red", by: "来路不明的武器移除伤害并休眠召回" };
const SAVED_BY: Record<string, { rune: string; trait?: string; by: string }> = {
  SETT: { rune: "符文", by: "休眠腕豪并消耗增益召回" },
  PAID_RECALL: WEAPON,
  PAY: WEAPON,
};

/** What recycling a rune pays for at once, by the kind of question, in the words of the options that pay from the pool: the cards say which rune. */
const RUNE_PAYS: Record<string, string> = {
  OPTIONAL_SPELL_CONTROL_PAYMENT: "回收一枚符文：获得控制权",
  FLAME_CHOMPERS_DISCARD_REPLACEMENT: "回收一枚红色符文，改为打出到场上",
  [DESTRUCTION]: `回收一枚${WEAPON.rune}，${WEAPON.by}`,
};
const runePays = (c: Choice, kind: string | null | undefined) => (/^PAY(_RED|:RUNE):/.test(c.id) ? RUNE_PAYS[kind ?? ""] : undefined);

/** The unit an option would save (or refuse to), which it names first; one that pays with a rune may name only the rune. */
const unitOf = (c: Choice) => c.objectIds?.find((id) => c.id !== `PAY:RUNE:${id}`);

/** The one 中娅沙漏 that can save any of several units, when that is all the question holds: which one is it to be? */
function onlyGlass(choices: Choice[], kind: string | null | undefined): string | undefined {
  if (kind !== DESTRUCTION || choices.length < 2 || !choices.every((c) => c.id.startsWith("GEAR:") && !itself(c))) return undefined;
  const glasses = new Set(choices.map((c) => c.objectIds?.[1]));
  return glasses.size === 1 ? [...glasses][0] : undefined;
}

/**
 * The units about to be destroyed, in the server's order, each to stand beside what saves it. None when the units
 * themselves are the answers (one 中娅沙漏 for several of them).
 */
export function rescuedUnits(choices: Choice[], kind: string | null | undefined): string[] {
  if (kind !== DESTRUCTION || onlyGlass(choices, kind)) return [];
  return [...new Set(choices.filter((c) => !onlyGains(c.id)).flatMap((c) => unitOf(c) ?? []))];
}

/**
 * The cards a question is about, to number the ones that look alike: those to pick from, units about to be destroyed
 * and what is used up to save them. Runes that look alike are alike.
 */
export const namedCards = (choices: Choice[], objects: Record<string, GameObject>) =>
  choices.filter((c) => !onlyGains(c.id)).flatMap(choiceObjectIds).filter((id) => objects[id] && !objects[id].tags.includes("CARD_TYPE:RUNE"));

/** What an effect left in force does, as far as it is sure to: a weapon is still the other player's to pay for. */
function stays(c: Choice, objects: Record<string, GameObject>) {
  if (theyPay(c)) return "来路不明的武器仍由对手决定";
  // An effect already on the unit names no card; any other names its card last, which may be the one dying (无尽秘藏).
  const name = c.id.startsWith("BANISH:") ? "放逐" : c.id.startsWith("RECALL:") ? "召回" : cardName(objects[c.objectIds?.at(-1) ?? ""]?.cardNo);
  return `${name}仍会生效`;
}

/**
 * Giving up refuses every optional effect of one's own for all the units at once, paid or not, and leaves the others in
 * force: 中娅沙漏 is still used up, and the other player is still asked to pay for a weapon. The words name what is left
 * when it is one thing. Of several, the one that goes first can leave the others nothing to do, so none is promised.
 */
function giveUp(choices: Choice[], objects: Record<string, GameObject>) {
  const left = choices.filter((c) => APPLIES_ANYWAY.test(c.id) || theyPay(c));
  const refused = choices.filter((c) => !wayOut(c.id) && !left.includes(c));
  const paid = refused.filter((c) => PAID_RESCUE.test(c.id) || onlyGains(c.id));
  const units = new Set(refused.filter((c) => !onlyGains(c.id)).map(unitOf));
  const several = units.size > 1 || (paid.length > 0 && paid.length < refused.length);
  const own = `${several ? "都" : ""}${paid.length === refused.length ? "不支付" : "不使用"}`;
  const words = [...new Set(left.map((c) => stays(c, objects)))];
  return [own, ...(words.length > 1 ? ["其余效果照常处理"] : words)].join("，");
}

/** What saves this unit: all of it is laid out with the unit or folded away under its name. */
const saving = (choices: Choice[], unit: string) => choices.filter((c) => unitOf(c) === unit && !onlyGains(c.id) && !wayOut(c.id));

/**
 * The options without those that repeat an earlier one for the same unit: the same weapon used twice on it, or the same
 * spell that banishes it. Either does the same, and a second weapon is offered again when the first was not paid for.
 */
const withoutRepeats = (choices: Choice[]) =>
  choices.filter((c, i) => !/^(PAID_RECALL|BANISH):/.test(c.id) || choices.findIndex((o) => o.label === c.label && unitOf(o) === unitOf(c)) === i);

/**
 * Whether what is used up is a 中娅沙漏 that 发条魔灵 made a unit. Destroyed in its turn, it can be saved by what the options
 * do not show yet (索拉卡 beside it), so for another unit the words do not say that it goes.
 */
const usesUnitGlass = (c: Choice, objects: Record<string, GameObject>) =>
  c.id.startsWith("GEAR:") && Boolean(objects[c.objectIds?.at(-1) ?? ""]?.tags.includes("CARD_TYPE:UNIT"));

/** The units to save, and the rarely wanted rows for their runes. */
function rescuesOf(choices: Choice[], objects: Record<string, GameObject>, kind: string | null | undefined, taps: OnObject[]) {
  const folded: Row[] = [];
  const rescues = rescuedUnits(choices, kind).flatMap((id): Rescue[] => {
    const unit = objects[id];
    if (!unit?.cardNo) return [];
    const row: Rescue = { unit, answers: [], groups: [] };
    const mine = saving(choices, id);
    const glasses = mine.filter((c) => c.id.startsWith("GEAR:"));
    // A 中娅沙漏 itself, with several ways to save it: which one stays in the end is open whichever goes first.
    const glass = mine.length > 1 && glasses.some(itself);
    const offer = (verb: string, choice: Choice, object: GameObject) => {
      const group = row.groups.find((g) => g.verb === verb);
      if (group) group.options.push({ choice, object });
      else row.groups.push({ verb, options: [{ choice, object }] });
    };
    for (const c of mine) {
      const [by] = c.id.split(":");
      const saved = SAVED_BY[by];
      const rune = objects[/:RUNE:(.+)$/.exec(c.id)?.[1] ?? ""];
      if (saved && rune) {
        offer(`回收一枚${saved.rune}，${saved.by}`, c, rune);
        continue;
      }
      if (itself(c)) {
        const name = cardName(unit.cardNo);
        row.answers.push({ ...c, label: glass ? `先用${name}自己的效果` : `摧毁${name}自己` });
        continue;
      }
      // Used up or destroyed instead of the unit: the card says which one.
      const instead = objects[c.objectIds?.[1] ?? ""];
      const saves = `让${cardName(unit.cardNo)}休眠召回`;
      if (by === "GEAR" && instead?.cardNo) {
        const name = cardName(instead.cardNo), several = glasses.length > 1;
        const does = glass ? `先用另一个${name}的效果` : usesUnitGlass(c, objects) ? `先用${name}的效果，${saves}` : `摧毁${several ? "一个" : ""}${name}，${saves}`;
        if (several) offer(does, c, instead);
        else row.answers.push({ ...c, label: does });
        continue;
      }
      if (by === "SACRIFICE_RECALL" && instead?.cardNo) {
        offer(`摧毁一名友方单位，${saves}`, c, instead);
        continue;
      }
      const trait = /:TRAIT:(.+)$/.exec(c.id)?.[1] ?? saved?.trait;
      const label = theyPay(c)
        ? `若对手支付，${WEAPON.by}`
        : saved && !c.id.includes(":RUNE:")
          ? `支付 1 点${trait ? traitColor(trait) : "通用"}符能，${saved.by}`
          : // The unit's card stands beside the button, so its name in front is left out.
            nameObjectIds(c.label.split(`（${id}）：`).pop()!, objects);
      row.answers.push({ ...c, label });
    }
    const tapped = row.groups.map((g) => tapFirst(g, taps));
    row.groups = tapped.flatMap((t) => t.rows);
    folded.push(...tapped.flatMap((t) => t.folded.map((g) => ({ ...g, unit }))));
    return [row];
  });
  return { rescues, folded };
}

function tableObject(c: Choice, objects: Record<string, GameObject>) {
  return choiceObjectIds(c)
    .map((id) => objects[id])
    .find((o) => o?.cardNo && o.tags.some((t) => t === "CARD_TYPE:RUNE" || t === "CARD_TYPE:UNIT"));
}

/** An option's words without its object's id, and without the brackets that only held the id. */
const wordsWithout = (label: string, id: string) => label.split(id).join("*").replace(/\s*（?\*）?\s*/g, "");

/**
 * What an option says in front of its card's name: nothing in 盖伦, the verb in 复制 盖伦. Undefined when its words are
 * anything else. Some questions name a champion with the subtitle (提莫 - 斥候).
 */
function verbOf(choice: Choice, object: GameObject) {
  const words = wordsWithout(choice.label, object.objectId).replace(/ - [^（）]+$/, "");
  const name = cardName(object.cardNo);
  return words.endsWith(name) ? words.slice(0, -name.length).trim() : undefined;
}

/**
 * The card each answer stands for, when picking a card is all the question asks: an option says its card's name, at most
 * after a verb the title has too (复制 盖伦, but not 恢复 盖伦), or names a unit for the only 中娅沙漏 to save. Empty as
 * soon as one answer is anything else.
 */
function cardAnswers(choices: Choice[], objects: Record<string, GameObject>, kind: string | null | undefined): OnObject[] {
  const glass = onlyGlass(choices, kind);
  const title = (kind && RULE_TITLE[kind]?.title) || "";
  const answers = choices.filter((c) => !wayOut(c.id));
  const cards = answers.flatMap((choice) => {
    const object = glass ? objects[choice.objectIds![0]] : choiceObjectIds(choice).map((id) => objects[id]).find((o) => o?.cardNo);
    if (!object?.cardNo) return [];
    const verb = glass || choice.id === object.objectId ? "" : verbOf(choice, object);
    return verb != null && title.includes(verb) ? [{ choice, object }] : [];
  });
  return new Set(cards.map((o) => o.object.objectId)).size === answers.length ? cards : [];
}

const some = (row: Row) => row.options.length > 0;

/**
 * A row of runes to recycle, in two: a rune recycled while ready takes its mana along, so a ready one is tapped first,
 * and recycling it as it is stays with the rare ways to pay. Runes nobody offers to tap, and other cards, stay one row.
 */
function tapFirst({ verb, options }: Row, taps: OnObject[], both = `横置并${verb}`) {
  const tapOf = (o: OnObject) => taps.find((t) => t.object === o.object);
  const ready = options.filter(tapOf);
  return {
    rows: [{ verb: both, options: ready.map((o) => ({ ...tapOf(o)!, then: o.choice })) }, { verb, options: options.filter((o) => !ready.includes(o)) }].filter(some),
    folded: [{ verb: `仅${verb}`, options: ready }].filter(some),
  };
}

/**
 * The runes that fill the pool, by what a click does, in the order the rune bar on the table has: tapping, tapping and
 * recycling, recycling. Tapping alone stays with the rare ways to pay when the question takes no `mana`.
 */
function runeRows(taps: OnObject[], recycles: OnObject[], mana: number) {
  const { rows, folded } = tapFirst({ verb: "回收符文，每枚 +1 符能", options: recycles }, taps, "横置并回收符文，每枚 +1 法力 +1 符能");
  if (taps.length) (mana ? rows : folded).unshift({ verb: "横置符文，每枚 +1 法力", options: taps });
  return { rows, folded };
}

/** `mana` is how much of it the question takes. */
export function ruleChoiceParts(offered: Choice[], objects: Record<string, GameObject>, kind?: string | null, mana = 0): RuleChoiceParts {
  const choices = withoutRepeats(offered);
  const taps = choices.flatMap((choice): OnObject[] => {
    const object = isTap(choice.id) ? tableObject(choice, objects) : undefined;
    return object ? [{ choice, object }] : [];
  });
  const { rescues, folded: rescueRows } = rescuesOf(choices, objects, kind, taps);
  const parts: RuleChoiceParts = { cards: cardAnswers(choices, objects, kind), rescues, amounts: [], groups: [], more: [], moreRows: [], rest: [], long: false };
  const placed = new Set([...parts.cards.map((o) => o.choice), ...rescues.flatMap((r) => saving(choices, r.unit.objectId))].map((c) => c.id));
  // Options on a table object, keyed by what they do: the id and the words with the object's id taken out. Words that
  // still differ (移除 盖伦, 移除 诺克萨斯) name their objects already and stay buttons.
  const byVerb = new Map<string, OnObject[]>();
  const verbs = new Map<string, string>();
  const recycles: OnObject[] = [];
  for (const c of choices) {
    if (placed.has(c.id)) continue;
    const amount = ANY_AMOUNT.exec(c.id);
    if (amount) {
      parts.amounts.push({ n: Number(amount[1]), choice: c });
      continue;
    }
    if (BY_COLOUR.test(c.id)) {
      parts.more.push(c);
      continue;
    }
    const object = tableObject(c, objects);
    if (!object) {
      parts.rest.push(c);
      continue;
    }
    if (isTap(c.id)) continue;
    if (isRecycle(c.id)) {
      recycles.push({ choice: c, object });
      continue;
    }
    const words = wordsWithout(c.label, object.objectId);
    const key = `${c.id.split(object.objectId).join("*")}|${words}`;
    // The words shown above the cards: shortened for runes, else the options' shared sentence without the id.
    if (!verbs.has(key)) verbs.set(key, runePays(c, kind) ?? nameObjectIds(words, objects));
    byVerb.set(key, [...(byVerb.get(key) ?? []), { choice: c, object }]);
  }
  const payFolded: Row[] = [];
  for (const [key, options] of byVerb) {
    const verb = verbs.get(key)!;
    // Runes are always the cards themselves. Another single option reads fine as a button, and so do two that name the
    // same card.
    if (runePays(options[0].choice, kind)) {
      const paid = tapFirst({ verb, options }, taps);
      parts.groups.push(...paid.rows);
      payFolded.push(...paid.folded);
    } else if (options.length > 1 && new Set(options.map((o) => o.object.objectId)).size === options.length) parts.groups.push({ verb, options });
    else parts.rest.push(...options.map((o) => o.choice));
  }
  const { rows, folded } = runeRows(taps, recycles, mana);
  // Runes recycled first and paid after are for 鲜血祭坛, where one is not enough, or for 来路不明的武器 with 海克斯异常体 and
  // 远古簇碑 to make red of another colour (its own question names the unit it would refuse to save).
  const altar = kind === DESTRUCTION && !choices.some((c) => wayOut(c.id) && unitOf(c)) && Object.values(objects).some((o) => o.cardNo === "UNL-206/219");
  parts.groups.push(...(altar ? rows.map((g) => ({ ...g, verb: `${g.verb}，攒够 3 点可支付鲜血祭坛` })) : rows));
  parts.moreRows = [...folded, ...payFolded, ...rescueRows];
  parts.amounts.sort((a, b) => a.n - b.n);
  parts.long = !parts.cards.length && !parts.rescues.length && !parts.amounts.length && !parts.groups.length && parts.rest.filter((c) => !wayOut(c.id)).length > LONG_LIST;
  return parts;
}

/** 莫德凯撒 and what is destroyed instead of him, which may be himself: the option names him first. */
const sacrifice = (c: Choice) => c.id.startsWith("SACRIFICE_RECALL:");
/** 莫德凯撒, or a 中娅沙漏 that 发条魔灵 made a unit, used for itself. That alone saves nothing: only a quiet button. */
export const itself = (c: Choice) => /^(SACRIFICE_RECALL|GEAR):/.test(c.id) && new Set(c.objectIds).size === 1;

/**
 * The cards and places on the table that answer the question when clicked, each with its answer. One that several
 * options name (a rune to tap or to recycle, one 中娅沙漏 for two dying units) answers nothing there: which of them is
 * meant is chosen in the decision box, where each says what it does. Nor does 莫德凯撒, who looks like the unit to save:
 * a click on him would destroy another unit, or him; nor a 中娅沙漏 that is a unit for another one that is dying, since it
 * may be the one that stays. Nor is giving up ever a click on the unit it gives up. What the box offers once counts once here.
 */
export function answersOnTable(choices: Choice[], objects: Record<string, GameObject>): Map<string, string> {
  const named = new Map<string, Choice[]>();
  for (const c of withoutRepeats(choices)) for (const id of choiceObjectIds(c)) named.set(id, [...(named.get(id) ?? []), c]);
  const dyingGlass = new Set(choices.filter((c) => c.id.startsWith("GEAR:") && itself(c)).map(unitOf));
  const boxOnly = (c: Choice, id: string) => wayOut(c.id) || itself(c) || (sacrifice(c) && unitOf(c) === id) || (usesUnitGlass(c, objects) && dyingGlass.has(unitOf(c)));
  return new Map([...named].flatMap(([id, [c, other]]) => (other || boxOnly(c, id) ? [] : [[id, c.id] as const])));
}

/**
 * Whether the table alone answers the question, so the box can wait at its edge instead of covering the cards to click.
 * `lit` tells whether an answer's card or place is out on the table. Several units beside what saves them need the
 * width of the middle.
 */
export function askedOnTable(choices: Choice[], objects: Record<string, GameObject>, kind: string | null | undefined, lit: (id: string) => boolean): boolean {
  if (rescuedUnits(choices, kind).length > 1) return false;
  const table = answersOnTable(choices, objects);
  const answers = choices.filter((c) => !wayOut(c.id) && !itself(c));
  return answers.length > 0 && answers.every((c) => choiceObjectIds(c).some((id) => table.has(id) && lit(id)));
}

/** Worth laying out: cards, units to save, amounts, repeated per-object options or a long list, which read badly as a column of buttons. */
export const needsLayout = (p: RuleChoiceParts) => p.cards.length > 0 || p.rescues.length > 0 || p.amounts.length > 1 || p.groups.length + p.moreRows.length > 0 || p.long;

/** The server's sentence, shown as it is. */
const REASON = (reason: string) => reason;

type RuleTitle = {
  title: string;
  /** A line under the title: fixed, or made from the server's sentence (which names the card and the stakes). */
  note?: string | ((reason: string, choices: Choice[]) => string | undefined);
  /** Giving up, where the server words it for a rulebook. */
  decline?: (choices: Choice[], objects: Record<string, GameObject>) => string;
  /** Asked while the top of the chain resolves, so the box can name that card. */
  stack?: boolean;
};

/**
 * What each kind of rule choice asks, where the server's title is rules wording ("支付结算指令费用", "指示物急速支付") or
 * the catch-all "选择摧毁替换" for a question that has nothing to do with destruction. Kinds not listed keep the
 * server's own title, which already says what is chosen.
 */
const RULE_TITLE: Record<string, RuleTitle> = {
  INSTRUCTION_POWER_PAYMENT: {
    title: "支付几点符能",
    // Splitting the payment by colour asks step by step, and only the server's sentence says the total and the colour.
    note: (r) => (r.startsWith("结算此指令") ? "付几点，就造成几点伤害" : r),
    stack: true,
  },
  MODE_INSTRUCTION_PAYMENT: { title: "是否支付符能", note: REASON, stack: true },
  IMPOSED_MOVEMENT_POWER_PAYMENT: { title: "支付移动费用", note: REASON },
  TOKEN_HASTE_PAYMENT: { title: "是否支付急速", note: REASON },
  UNIT_HASTE_PAYMENT: { title: "是否支付急速", note: REASON },
  COUNTER_TARGET_MANA_PAYMENT: { title: "是否支付法力", note: REASON },
  OPTIONAL_SPELL_CONTROL_PAYMENT: { title: "是否支付符能", note: REASON },
  SPELL_CHOICE_REMAKE: { title: "为法术重新选择" },
  [DESTRUCTION]: {
    title: "单位即将被摧毁",
    // Beside each unit stands what saves it, which says as much; 鲜血祭坛 names no unit until it can be paid.
    note: (r, choices) => (!r.startsWith("当前可用") ? r : rescuedUnits(choices, DESTRUCTION).length ? undefined : "可以用下面的效果代替摧毁"),
    decline: giveUp,
  },
  DESTRUCTION_REPLACEMENT_POWER_PAYMENT: { title: "选择支付的符能", note: REASON },
  DISTRIBUTED_DAMAGE_AMOUNT: { title: "分配伤害", note: REASON },
  DISTRIBUTED_DAMAGE_TARGETS: { title: "移除一个伤害目标", note: REASON },
  MOVEMENT_SELECTION: { title: "选择移动", note: REASON },
  MOVEMENT_DESTINATION: { title: "选择移动到的战场" },
  EACH_PLAYER_DESTROY_OWN_UNIT: { title: "选择要摧毁的单位", stack: true },
  KINGS_EDICT_CHOOSE_UNIT: { title: "选择要摧毁的单位", stack: true },
  HURRICANE_SWEEP_RETURN_UNIT: { title: "选择返回手牌的单位", stack: true },
  CONSUME_ANY_NUMBER_OF_BOONS: { title: "选择消耗增益的单位", note: "每消耗一个，召出一枚休眠符文", stack: true },
  MASS_DESTRUCTION_SURVIVOR: { title: "选择保留的单位", note: REASON },
  OWNER_MAIN_DECK_POSITION: { title: "放到主牌堆顶部还是底部" },
  FIRST_DEATH_OCCURRENCE: { title: "选择首次死亡", note: REASON },
  TARGETED_ACTION_REPLACEMENT: { title: "选择生效的效果", note: REASON },
  DECK_TOP_TYPE_GUESS: { title: "猜牌堆顶的类型" },
  ATTACHMENT_COPY_SELECTION: { title: "选择复制的单位", note: REASON },
  OWNED_UNIT_REPLAY_SELECTION: { title: "选择放逐的单位" },
  OWNED_UNIT_REPLAY_ORDER: { title: "选择下一张打出的单位", note: REASON },
  HAND_DISCARD_REPLACEMENT_ORDER: { title: "选择先处理的弃牌", note: REASON },
  DECLARE_ATTRIBUTE: { title: "宣告一种属性" },
  DECLARE_SPELL_NAME: { title: "宣告一个法术名称" },
  TARGET_GROUP: { title: "重选合法目标", note: REASON },
  OTHER_PLAYER_DRAW_OR_RUNE: { title: "选择卡牌或符文", note: REASON },
  KEEP_TWO_UNIT: { title: "选择留下的单位", note: REASON },
  KEEP_TWO_EQUIPMENT: { title: "选择留下的装备", note: REASON },
  KEEP_TWO_RUNE: { title: "选择留下的符文", note: REASON },
  KEEP_TWO_HAND: { title: "选择留下的手牌", note: REASON },
  RUNE_RECYCLE_ORDER: { title: "选择符文回收顺序", note: REASON },
  PRIVATE_HAND_DISCARD: { title: "选择弃置的手牌", note: REASON },
  MOVEMENT_TRIGGER_CONFIRMATION: { title: "选择移动技能的效果", note: REASON },
  MOVEMENT_OPTIONAL_BURN: { title: "是否燃烧牌堆", note: REASON },
  HOLD_RETURN: { title: "是否返回手牌" },
  BEFORE_DECK_REVEAL_ORDER: { title: "选择先生效的效果", note: REASON },
  BEFORE_DECK_REVEAL_RECYCLE: { title: "是否回收牌堆顶", note: REASON },
  DAMAGE_REPLACEMENT_ORDER: { title: "选择先生效的伤害替换", note: REASON },
  TOKEN_PLAY_LOCATION: { title: "选择打出位置", note: REASON },
  FRIENDLY_MOVEMENT_FOLLOW: { title: "是否跟随移动", note: REASON },
  EACH_PLAYER_OPTIONAL_EQUIPMENT_TOKEN: { title: "是否打出装备指示物" },
  DETACH_ARMAMENT: { title: "选择卸除的武装" },
  UNIT_ENTRY_STATE: { title: "选择进场状态" },
};

/** The options, giving up and going back in plainer words where this kind of question has them. */
export function plainDecline(choices: Choice[], kind: string | null | undefined, objects: Record<string, GameObject>): Choice[] {
  const label = kind ? RULE_TITLE[kind]?.decline?.(choices, objects) : undefined;
  return choices.map((c) => (label && c.id === "DECLINE" ? { ...c, label } : c.id.startsWith("CANCEL_") ? { ...c, label: "返回" } : c));
}

/** The last step of paying by colour: how much, then of which colours. */
const CONFIRM_PAYMENT = /^(确认支付[^：]+)：(.+?)。?$/;

/**
 * Title and note for a rule choice of this kind; undefined when the server's title already reads well. `source` is the
 * card asking, where the options name it.
 */
export function ruleChoiceTitle(
  kind: string | null | undefined,
  reason: string | undefined,
  objects: Record<string, GameObject>,
  choices: Choice[],
): { title: string; note?: string; stack?: boolean; source?: string } | undefined {
  const t = kind ? RULE_TITLE[kind] : undefined;
  if (!t) return undefined;
  const glass = onlyGlass(choices, kind);
  if (glass) return { title: "选择要救的单位", source: glass };
  const paid = CONFIRM_PAYMENT.exec(reason ?? "");
  if (paid) return { title: paid[1], note: paid[2], stack: t.stack };
  const note = typeof t.note === "function" ? (reason ? t.note(nameObjectIds(reason, objects), choices) : undefined) : t.note;
  return { title: t.title, note, stack: t.stack };
}

/** What the server says of a payment for a trigger. */
type TriggerPayment = { paymentId?: unknown; paymentChoices?: Choice[]; cost?: { mana?: number; power?: number; experience?: number } };

/** The trigger a payment is for: the payment is numbered after it. */
const payingTrigger = ({ paymentId }: TriggerPayment, stack: StackItem[]) =>
  stack.find((s) => paymentId === `TRIGGER-WARD:${s.stackItemId}` || paymentId === `TRIGGER-COST:${s.stackItemId}`);

/** The words for a trigger that has its own card exhausted, with the rest of what it takes: "你可以选择支付{{1}}并让此牌变为休眠状态，以此抽一张牌". */
const EXHAUSTS_ITSELF = /可以选择([^，。]*让(?:我|此牌|此装备)变为休眠状态[^，。]*)，以此/;

/**
 * The card exhausted along with paying for its trigger (沙漠死神, 雾临剑冢). The server's price leaves it out, so the
 * card's text is read. One with a second trigger to pay for (刀锋舞者) is told apart by the mana.
 */
export function exhaustedToPay(md: TriggerPayment, stack: StackItem[]): string | undefined {
  const cardNo = payingTrigger(md, stack)?.cardNo;
  const cost = EXHAUSTS_ITSELF.exec(cardInfo(cardNo)?.effect ?? "")?.[1];
  return cost && Number(/\{\{(\d+)\}\}/.exec(cost)?.[1] ?? 0) === Number(md.cost?.mana ?? 0) ? cardNo : undefined;
}

/**
 * Title and note for what a trigger costs, with the card it comes from. One that plays its own card out of the trash
 * takes nothing yet: only the server's words for that answer say what the play will cost. 皮城向导机器人 takes nothing at all.
 */
export function triggerCostTitle(md: TriggerPayment, stack: StackItem[]): { title: string; note?: string; stack?: boolean; source?: string } {
  const source = payingTrigger(md, stack)?.sourceObjectId;
  const price = md.paymentChoices?.map((c) => /结算打出时以 (.+)为基础费用/.exec(c.reason ?? "")?.[1]).find(Boolean);
  if (price) return { title: "是否从废牌堆打出", note: `结算时以 ${price.replace("0 法力和 ", "")}为基础费用。`, source };
  const { mana, power, experience } = md.cost ?? { power: 1 };
  return { title: mana || power || experience || exhaustedToPay(md, stack) ? "支付费用" : "是否发动", source };
}
