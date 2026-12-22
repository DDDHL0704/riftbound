import { choiceObjectIds, traitColor } from "./actions";
import { cardName, nameObjectIds } from "./cards";
import type { Choice, GameObject } from "./types";

/**
 * A rule choice asked midway through an effect arrives as one flat list of the server's options: every amount of
 * power, every amount of each colour, and for each rune "tap it" and "recycle it" under the same words. Sorted by what
 * each option does, the list reads as a question: a row of numbers, the runes or units as cards under one line saying
 * what clicking them does, and the rarely needed ways to pay kept out of the way.
 */
export type RuleChoiceParts = {
  /** Units about to be destroyed, each with the answers that save it. Empty for every other question. */
  rescues: Rescue[];
  /** "Pay N power" of any colour, by amount. */
  amounts: { n: number; choice: Choice }[];
  /** Options that do the same thing, each to its own rune or unit on the table (回收符文 ×3): shown as the cards. */
  groups: { verb: string; options: OnObject[] }[];
  /** Paying with a chosen colour, splitting by colour, typing a larger amount; and tapping when no mana is asked. */
  more: Choice[];
  /** Everything else (paying, declining, the effect's own options), as the server words them. */
  rest: Choice[];
  /** Only names to pick from, too many for a column of buttons (every spell name, every attribute): searched instead. */
  long: boolean;
};

type OnObject = { choice: Choice; object: GameObject };

/** One unit about to be destroyed: the runes that can pay for the same effect as cards, anything else as a button. */
export type Rescue = { unit: GameObject; answers: Choice[]; groups: { verb: string; options: OnObject[] }[] };

/** More answers than this, and nothing else to lay out, and the names are searched instead of listed as buttons. */
const LONG_LIST = 16;

const ANY_AMOUNT = /^SPEND_POWER:(\d+)$/;
const BY_COLOUR = /^SPEND_POWER:[^:]+:|^SPEND_POWER:ALLOCATE$/;
/** The same words for each rune, shortened: the cards below say which rune. */
const VERB: [RegExp, string][] = [
  [/^RECYCLE_RUNE:/, "回收符文，每枚 +1 符能"],
  [/^TAP_RUNE:/, "横置符文，每枚 +1 法力"],
  // 灵魂折镜, in the words of its options that pay from the pool.
  [/^PAY:RUNE:/, "回收一枚符文：获得控制权"],
];

/** Options that only add to the pool, after which the server asks the same question again. */
export const onlyGains = (id: string) => /^(TAP_RUNE|RECYCLE_RUNE|RESOURCE|LEGEND_RESOURCE):/.test(id);

const DESTRUCTION = "DESTRUCTION_REPLACEMENT";
/** Saving a unit for power: 腕豪, 来路不明的武器 (PAY asks its controller when that is the other player), 鲜血祭坛. */
const PAID_RESCUE = /^(SETT|PAID_RECALL|ALTAR):|^PAY$/;
/** What replaces a destruction without being asked for: 中娅沙漏, 索拉卡, a banish or a recall already on the unit. */
const APPLIES_ANYWAY = /^(GEAR|ATTACHED_GEAR|LOCAL_RECALL|GRAVEYARD_BANISH|RECALL|BANISH):/;
/** What saves the unit and the runes that pay for it, shorter than the server's words, which name every rune by its id. */
const SAVED_BY: Record<string, { rune: string; by: string }> = {
  SETT: { rune: "符文", by: "休眠腕豪并消耗增益召回" },
  PAID_RECALL: { rune: "红色符文", by: "来路不明的武器将其召回，保留伤害" },
};

/** The units about to be destroyed, in the server's order, when power can save one. An option names its unit first. */
export function rescuedUnits(choices: Choice[], kind: string | null | undefined): string[] {
  if (kind !== DESTRUCTION || !choices.some((c) => PAID_RESCUE.test(c.id))) return [];
  return [...new Set(choices.filter((c) => c.id !== "DECLINE" && !onlyGains(c.id)).flatMap((c) => c.objectIds?.slice(0, 1) ?? []))];
}

/**
 * Giving up refuses every optional effect for all the units at once, paid or not, and leaves the others in force:
 * 中娅沙漏 is still used up. The words say as much of that as the question holds.
 */
function giveUp(choices: Choice[], objects: Record<string, GameObject>) {
  const anyway = choices.filter((c) => APPLIES_ANYWAY.test(c.id));
  const refused = choices.filter((c) => c.id !== "DECLINE" && !anyway.includes(c));
  const paid = refused.filter((c) => PAID_RESCUE.test(c.id) || onlyGains(c.id));
  const units = new Set(refused.filter((c) => !onlyGains(c.id)).map((c) => c.objectIds?.[0]));
  const several = units.size > 1 || (paid.length > 0 && paid.length < refused.length);
  // An option names its unit, then the card that saves it; an effect already on the unit names the unit twice or once.
  const names = anyway.map((c) => {
    const source = c.objectIds?.find((id) => id !== c.objectIds![0]);
    return source ? cardName(objects[source]?.cardNo) : c.id.startsWith("BANISH:") ? "放逐" : "召回";
  });
  return `${several ? "都" : ""}${paid.length === refused.length ? "不支付" : "不使用"}${names.length ? `，${[...new Set(names)].join("、")}仍会生效` : ""}`;
}

function rescuesOf(choices: Choice[], objects: Record<string, GameObject>, kind: string | null | undefined): Rescue[] {
  return rescuedUnits(choices, kind).flatMap((id) => {
    const unit = objects[id];
    if (!unit?.cardNo) return [];
    const row: Rescue = { unit, answers: [], groups: [] };
    for (const c of choices) {
      if (c.objectIds?.[0] !== id || onlyGains(c.id)) continue;
      const saved = SAVED_BY[c.id.split(":")[0]];
      const rune = objects[/:RUNE:(.+)$/.exec(c.id)?.[1] ?? ""];
      if (saved && rune) {
        // The weapon's controller pays, who may be the other player when the unit changed hands.
        const verb = `${rune.controllerId === unit.controllerId ? "" : "对手"}回收一枚${saved.rune}，${saved.by}`;
        const group = row.groups.find((g) => g.verb === verb);
        if (group) group.options.push({ choice: c, object: rune });
        else row.groups.push({ verb, options: [{ choice: c, object: rune }] });
        continue;
      }
      const trait = /:TRAIT:(.+)$/.exec(c.id)?.[1] ?? (c.id.startsWith("PAID_RECALL:") ? "red" : undefined);
      const label =
        saved && !c.id.includes(":RUNE:")
          ? `支付 1 点${trait ? traitColor(trait) : "通用"}符能，${saved.by}`
          : // The unit's card stands beside the button, so its name in front is left out.
            nameObjectIds(c.label.split(`（${id}）：`).pop()!, objects);
      row.answers.push({ ...c, label });
    }
    return [row];
  });
}

function tableObject(c: Choice, objects: Record<string, GameObject>) {
  return choiceObjectIds(c)
    .map((id) => objects[id])
    .find((o) => o?.cardNo && o.tags.some((t) => t === "CARD_TYPE:RUNE" || t === "CARD_TYPE:UNIT"));
}

export function ruleChoiceParts(choices: Choice[], objects: Record<string, GameObject>, kind?: string | null): RuleChoiceParts {
  const parts: RuleChoiceParts = { rescues: rescuesOf(choices, objects, kind), amounts: [], groups: [], more: [], rest: [], long: false };
  const placed = new Set(parts.rescues.flatMap((r) => [...r.answers, ...r.groups.flatMap((g) => g.options.map((o) => o.choice))]).map((c) => c.id));
  // Options on a table object, keyed by what they do: the id and the words with the object's id taken out. Words that
  // still differ (移除 盖伦, 移除 诺克萨斯) name their objects already and stay buttons.
  const byVerb = new Map<string, OnObject[]>();
  const verbs = new Map<string, string>();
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
    const words = c.label.split(object.objectId).join("*");
    const key = `${c.id.split(object.objectId).join("*")}|${words}`;
    // The words shown above the cards: shortened for runes, else the options' shared sentence without the id.
    if (!verbs.has(key)) verbs.set(key, VERB.find(([re]) => re.test(c.id))?.[1] ?? words.replace(/\s*（?\*）?\s*/g, ""));
    byVerb.set(key, [...(byVerb.get(key) ?? []), { choice: c, object }]);
  }
  for (const [key, options] of byVerb) {
    const verb = verbs.get(key)!;
    // Tapping and recycling runes are always the runes themselves. Another single option reads fine as a button, and
    // so do two that name the same card.
    const runeVerb = VERB.some(([, v]) => v === verb);
    if (runeVerb || (options.length > 1 && new Set(options.map((o) => o.object.objectId)).size === options.length)) parts.groups.push({ verb, options });
    else parts.rest.push(...options.map((o) => o.choice));
  }
  // Among the ways to save a unit only 鲜血祭坛 has runes recycled first and paid after, and one rune is not enough.
  if (kind === DESTRUCTION)
    for (const g of parts.groups) if (g.options[0].choice.id.startsWith("RECYCLE_RUNE:")) g.verb += "，攒够 3 点可支付鲜血祭坛";
  parts.amounts.sort((a, b) => a.n - b.n);
  // Mana only helps a question that asks for mana; otherwise tapping stays with the other rare ways to pay.
  const asksMana = parts.rest.some((c) => c.label.includes("法力"));
  const tap = parts.groups.find((g) => g.options[0].choice.id.startsWith("TAP_RUNE:"));
  if (tap && !asksMana && parts.amounts.length) {
    parts.groups = parts.groups.filter((g) => g !== tap);
    parts.more.push(...tap.options.map((o) => o.choice));
  }
  parts.long = !parts.rescues.length && !parts.amounts.length && !parts.groups.length && parts.rest.filter((c) => !/DECLINE/.test(c.id)).length > LONG_LIST;
  return parts;
}

/**
 * The cards and places on the table that answer the question when clicked, each with its answer. One that several
 * options name (a rune to tap or to recycle, one 中娅沙漏 for two dying units) answers nothing there: which of them is
 * meant is chosen in the decision box, where each says what it does.
 */
export function answersOnTable(choices: Choice[]): Map<string, string> {
  const named = new Map<string, string[]>();
  for (const c of choices) for (const id of choiceObjectIds(c)) named.set(id, [...(named.get(id) ?? []), c.id]);
  return new Map([...named].flatMap(([id, options]) => (options.length === 1 ? [[id, options[0]] as const] : [])));
}

/** Worth laying out: units to save, amounts, repeated per-object options or a long list, which read badly as a column of buttons. */
export const needsLayout = (p: RuleChoiceParts) => p.rescues.length > 0 || p.amounts.length > 1 || p.groups.length > 0 || p.long;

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
  COUNTER_TARGET_MANA_PAYMENT: { title: "是否支付法力", note: REASON },
  OPTIONAL_SPELL_CONTROL_PAYMENT: { title: "是否支付符能", note: REASON },
  SPELL_CHOICE_REMAKE: { title: "为法术重新选择" },
  [DESTRUCTION]: {
    title: "单位即将被摧毁",
    // Beside each unit stands what saves it, which says as much.
    note: (r, choices) => (!r.startsWith("当前可用") ? r : rescuedUnits(choices, DESTRUCTION).length ? undefined : "可以用下面的效果代替摧毁"),
    decline: giveUp,
  },
  DESTRUCTION_REPLACEMENT_POWER_PAYMENT: { title: "选择支付的符能", note: REASON },
  DISTRIBUTED_DAMAGE_AMOUNT: { title: "分配伤害", note: REASON },
  DISTRIBUTED_DAMAGE_TARGETS: { title: "移除一个伤害目标", note: REASON },
  MOVEMENT_SELECTION: { title: "选择移动", note: REASON },
  MOVEMENT_DESTINATION: { title: "选择移动到的战场" },
  EACH_PLAYER_DESTROY_OWN_UNIT: { title: "选择要摧毁的单位", note: REASON },
  MASS_DESTRUCTION_SURVIVOR: { title: "选择保留的单位", note: REASON },
  OWNER_MAIN_DECK_POSITION: { title: "放到主牌堆顶部还是底部" },
  FIRST_DEATH_OCCURRENCE: { title: "选择首次死亡", note: REASON },
  TARGETED_ACTION_REPLACEMENT: { title: "选择生效的效果", note: REASON },
  DECK_TOP_TYPE_GUESS: { title: "猜牌堆顶的类型" },
  ATTACHMENT_COPY_SELECTION: { title: "选择复制的单位", note: REASON },
  OWNED_UNIT_REPLAY_SELECTION: { title: "选择放逐的单位" },
  OWNED_UNIT_REPLAY_ORDER: { title: "选择下一张打出的单位", note: REASON },
  HAND_DISCARD_REPLACEMENT_ORDER: { title: "选择先处理的弃牌", note: REASON },
  DECK_REVEAL: { title: "是否展示牌堆顶", note: REASON },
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

/** The options, giving up in plainer words where this kind of question has them. */
export function plainDecline(choices: Choice[], kind: string | null | undefined, objects: Record<string, GameObject>): Choice[] {
  const label = kind ? RULE_TITLE[kind]?.decline?.(choices, objects) : undefined;
  return label ? choices.map((c) => (c.id === "DECLINE" ? { ...c, label } : c)) : choices;
}

/** Title and note for a rule choice of this kind; undefined when the server's title already reads well. */
export function ruleChoiceTitle(kind: string | null | undefined, reason: string | undefined, objects: Record<string, GameObject>, choices: Choice[]) {
  const t = kind ? RULE_TITLE[kind] : undefined;
  if (!t) return undefined;
  const note = typeof t.note === "function" ? (reason ? t.note(nameObjectIds(reason, objects), choices) : undefined) : t.note;
  return { title: t.title, note, stack: t.stack };
}
