import { choiceObjectIds } from "./actions";
import { nameObjectIds } from "./cards";
import type { Choice, GameObject } from "./types";

/**
 * A rule choice asked midway through an effect arrives as one flat list of the server's options: every amount of
 * power, every amount of each colour, and for each rune "tap it" and "recycle it" under the same words. Sorted by what
 * each option does, the list reads as a question: a row of numbers, the runes or units as cards under one line saying
 * what clicking them does, and the rarely needed ways to pay kept out of the way.
 */
export type RuleChoiceParts = {
  /** "Pay N power" of any colour, by amount. */
  amounts: { n: number; choice: Choice }[];
  /** Options that do the same thing, each to its own rune or unit on the table (回收符文 ×3): shown as the cards. */
  groups: { verb: string; options: { choice: Choice; object: GameObject }[] }[];
  /** Paying with a chosen colour, splitting by colour, typing a larger amount; and tapping when no mana is asked. */
  more: Choice[];
  /** Everything else (paying, declining, the effect's own options), as the server words them. */
  rest: Choice[];
  /** Only names to pick from, too many for a column of buttons (every spell name, every attribute): searched instead. */
  long: boolean;
};

/** More answers than this, and nothing else to lay out, and the names are searched instead of listed as buttons. */
const LONG_LIST = 16;

const ANY_AMOUNT = /^SPEND_POWER:(\d+)$/;
const BY_COLOUR = /^SPEND_POWER:[^:]+:|^SPEND_POWER:ALLOCATE$/;
/** The same words for each rune, shortened: the cards below say which rune. */
const VERB: [RegExp, string][] = [
  [/^RECYCLE_RUNE:/, "回收符文，每枚 +1 符能"],
  [/^TAP_RUNE:/, "横置符文，每枚 +1 法力"],
];

function tableObject(c: Choice, objects: Record<string, GameObject>) {
  return choiceObjectIds(c)
    .map((id) => objects[id])
    .find((o) => o?.cardNo && o.tags.some((t) => t === "CARD_TYPE:RUNE" || t === "CARD_TYPE:UNIT"));
}

export function ruleChoiceParts(choices: Choice[], objects: Record<string, GameObject>): RuleChoiceParts {
  const parts: RuleChoiceParts = { amounts: [], groups: [], more: [], rest: [], long: false };
  // Options on a table object, keyed by what they do: the id and the words with the object's id taken out. Words that
  // still differ (移除 盖伦, 移除 诺克萨斯) name their objects already and stay buttons.
  const byVerb = new Map<string, { choice: Choice; object: GameObject }[]>();
  const verbs = new Map<string, string>();
  for (const c of choices) {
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
  parts.amounts.sort((a, b) => a.n - b.n);
  // Mana only helps a question that asks for mana; otherwise tapping stays with the other rare ways to pay.
  const asksMana = parts.rest.some((c) => c.label.includes("法力"));
  const tap = parts.groups.find((g) => g.options[0].choice.id.startsWith("TAP_RUNE:"));
  if (tap && !asksMana && parts.amounts.length) {
    parts.groups = parts.groups.filter((g) => g !== tap);
    parts.more.push(...tap.options.map((o) => o.choice));
  }
  parts.long = !parts.amounts.length && !parts.groups.length && parts.rest.filter((c) => !/DECLINE/.test(c.id)).length > LONG_LIST;
  return parts;
}

/** Worth laying out: amounts, repeated per-object options or a long list, which read badly as a column of buttons. */
export const needsLayout = (p: RuleChoiceParts) => p.amounts.length > 1 || p.groups.length > 0 || p.long;

/** The server's sentence, shown as it is. */
const REASON = (reason: string) => reason;

type RuleTitle = {
  title: string;
  /** A line under the title: fixed, or made from the server's sentence (which names the card and the stakes). */
  note?: string | ((reason: string) => string | undefined);
  /** Asked while the top of the chain resolves, so the box can name that card. */
  stack?: boolean;
};

/**
 * What each kind of rule choice asks, where the server's title is rules wording ("支付结算指令费用", "指示物急速支付") or
 * the catch-all "选择摧毁替换" for a question that has nothing to do with destruction. Kinds not listed keep the
 * server's own title, which already says what is chosen.
 */
const RULE_TITLE: Record<string, RuleTitle> = {
  INSTRUCTION_POWER_PAYMENT: { title: "支付几点符能", note: "付几点，就造成几点伤害", stack: true },
  MODE_INSTRUCTION_PAYMENT: { title: "是否支付符能", note: REASON, stack: true },
  IMPOSED_MOVEMENT_POWER_PAYMENT: { title: "支付移动费用", note: REASON },
  TOKEN_HASTE_PAYMENT: { title: "是否支付急速", note: REASON },
  COUNTER_TARGET_MANA_PAYMENT: { title: "是否支付法力", note: REASON },
  OPTIONAL_SPELL_CONTROL_PAYMENT: { title: "是否支付符能", note: REASON },
  SPELL_CHOICE_REMAKE: { title: "为法术重新选择" },
  DESTRUCTION_REPLACEMENT: { title: "单位即将被摧毁", note: (r) => (r.startsWith("当前可用") ? "可以用下面的效果代替摧毁" : r) },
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

/** Title and note for a rule choice of this kind; undefined when the server's title already reads well. */
export function ruleChoiceTitle(kind: string | null | undefined, reason: string | undefined, objects: Record<string, GameObject>) {
  const t = kind ? RULE_TITLE[kind] : undefined;
  if (!t) return undefined;
  const note = typeof t.note === "function" ? (reason ? t.note(nameObjectIds(reason, objects)) : undefined) : t.note;
  return { title: t.title, note, stack: t.stack };
}
