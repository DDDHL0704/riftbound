import { abilityText, cardInfo, nameCardNumbers } from "./cards";
import type { Candidate, Choice, GameObject, Prompt, Snapshot } from "./types";

/**
 * One selectable step of an action, e.g. "choose target 1" or "choose where to move".
 * Choices always come from the server prompt; the client never invents legal options.
 */
export type ActionStep = {
  key: string;
  /**
   * `move` picks where the matching target goes, for spells that move each target separately. `show` picks the card to
   * show for 亮出; optional targets after it are there only for one that is shown. `repeat` begins one more time the
   * spell is carried out and answers itself; `effect` picks which of the card's effects that time has.
   */
  role: "target" | "destination" | "move" | "show" | "cost" | "repeat" | "effect";
  label: string;
  required: boolean;
  choices: Choice[];
  /** For a modal spell, the chosen mode this target belongs to. */
  mode?: string;
  /** The echo this step belongs to, by the cost that pays for it; none for what the play itself asks. */
  repeat?: string;
  /** What leaving an optional step empty means, when the server's wording says it (e.g. 不选友方单位). */
  skipLabel?: string;
};

/** An action anchored to a source object (a hand card, unit, rune, legend…). */
export type ObjectAction = {
  key: string;
  cmdType: string;
  label: string;
  detail?: string;
  sourceObjectId: string;
  candidate: Candidate;
  requirement?: Record<string, any>;
  steps: ActionStep[];
  /** Costs the server marks as required are always sent; the rest are opt-in. */
  requiredCosts: string[];
  /** Extra costs the player may opt into; rune taps and recycles are listed apart. */
  optionalCosts: Choice[];
  /** Runes the command itself may tap for mana; the server lists none where the pool has enough. */
  taps: string[];
  /** The runes not exhausted yet, by their own ids, whether this needs mana or not. */
  ready: string[];
  /** Runes the command itself may recycle for power. */
  recycles: Choice[];
  /** Mana the pool can't cover yet, nor a legend that has to pay; the command taps runes for it. */
  manaShortfall: number;
  /** Power the pool can't cover yet; the player picks runes to recycle for it. */
  powerShortfall: number;
  /** Taps and recycles preselected to cover the shortfalls (the player may change the recycles). */
  presetCosts: string[];
  /** Legend payments on offer (雷克顿), at most one per play; the ordinary taps stay the other way to pay. */
  legends: LegendPay[];
  /** The ordinary way cannot cover the mana, so one of `legends` must pay. */
  legendNeeded: boolean;
  /** The only legend payment there is, as the server worked it out: its runes, then the legend. */
  presetLegend?: string[];
  /** Modes chosen for a modal spell, each with its own targets (sent as `modeChoices`). */
  modes?: string[];
  /** Which effect this play has, for a card with several to choose from ("摧毁一件装备"). */
  effect?: string;
  /** What an echo may do, chosen anew each time (CN 820.2.a): the plays of this card's effects, this one included. */
  repeatPlays?: ObjectAction[];
  /** For targets that must go together (`targetGroupConstraint`): each one's might and whose it is, as the table shows them. */
  targetUnits?: Record<string, { might: number; player?: string }>;
  /**
   * For an assembly of 武装 that 发条魔灵 made a unit: paid for as ever, it goes on nothing, neither on another unit nor on
   * itself, which the server lists too (CN 818.1.c.2, 435.1.h.1).
   */
  staysOff?: boolean;
  /** For a unit with several ways to move (`joinMoves`): what going to each place is sent with. */
  ways?: Record<string, Pick<ObjectAction, "requirement" | "requiredCosts">>;
  /** Prefix of a declared extra power amount the player may add (e.g. "ADDITIONAL_POWER:"). */
  variablePower?: string;
  /** The prompt this action was offered in; a submission after that prompt changed is stale. */
  promptId?: string;
};

/** What each payment on offer brings. `powerSpend` is what a legend takes for it from the pool ("POWER_SPEND:A:1,red:1"). */
export type PowerByChoice = Record<string, { power?: number; trait?: string; mana?: number; powerSpend?: string }>;

const NORMAL_GRAVEYARD_PLAY = "NORMAL_GRAVEYARD_PLAY";
const SPELL_MANA_ALTERNATIVE_COST = "SPELL_MANA_ALTERNATIVE_COST:";
const TRAIT_LABEL: Record<string, string> = { red: "红", green: "绿", blue: "蓝", orange: "橙", purple: "紫", yellow: "黄" };

/** A power trait as a color word, e.g. red → "红色". */
export const traitColor = (trait: string) => `${TRAIT_LABEL[trait] ?? trait}色`;

export const isRecycle = (id: string) => id.startsWith("RECYCLE_RUNE:");
export const isTap = (id: string) => id.startsWith("TAP_RUNE:");
export const isLegendPay = (id: string) => id.startsWith("LEGEND_RESOURCE:");
const isShown = (id: string) => id.startsWith("SHOWCASE:");

/**
 * A legend that pays part of a unit's mana (雷克顿 VEN·141/190): it spends 2 power, some or all of it from runes
 * recycled for it, and gives 2 mana that only a unit or a unit's ability may use.
 */
export type LegendPay = {
  id: string;
  /** What it takes and gives, in the server's words. */
  label: string;
  /** Any this many runes, picked by the player: the runes' colors are the power it spends. */
  runeCount: number;
  /** Runes of these colors recycled for it, by count, before the legend pays. */
  runesByTrait: Record<string, number>;
  /** The legend card on the table. */
  sourceObjectId?: string;
};

/** Mana a legend's payment gives. */
const LEGEND_MANA = 2;

/** The traits a play's printed power may have; none when any will do. */
export const printedTraits = (req: Record<string, any> | undefined): string[] => req?.printedPowerTraits ?? Object.keys(req?.powerCostByTrait ?? {});

/** Power gained by the given payment choices that can pay a cost of the given traits, the printed cost's unless named. */
export function powerFrom(req: Record<string, any> | undefined, chosen: string[], traits = printedTraits(req)) {
  const byChoice: PowerByChoice = req?.paymentResourcePowerByChoice ?? {};
  return anyPowerFrom(req, chosen.filter((id) => !traits.length || !byChoice[id]?.trait || traits.includes(byChoice[id].trait!)));
}

/** The color power must have, e.g. "红色" or "红/紫色"; empty when any will do. */
export const powerTraitLabel = (traits: string[]) => (traits.length ? `${traits.map((t) => TRAIT_LABEL[t] ?? t).join("/")}色` : "");

/** Power from recycle choices regardless of trait, for generic costs such as targeting taxes. A rune tapped for mana brings none. */
export function anyPowerFrom(req: Record<string, any> | undefined, chosen: string[]) {
  const byChoice: PowerByChoice = req?.paymentResourcePowerByChoice ?? {};
  return chosen.reduce((n, id) => n + (byChoice[id]?.power ?? 0), 0);
}

/** The rune a tap or recycle choice is about. */
const runeOf = (id: string) => id.split(":").pop() ?? id;

/** The runes to recycle, exhausted ones first: a ready one is still good for mana. */
export const recyclesByLoss = ({ recycles, ready }: Pick<ObjectAction, "recycles" | "ready">) =>
  recycles.map((c) => c.id).sort((a, b) => Number(ready.includes(runeOf(a))) - Number(ready.includes(runeOf(b))));

/** The one skill the server turns down with a rune tapped for it, though it has it recycled all the same (猩红玫瑰, for a target's 法盾). */
const NO_TAPS = "CRIMSON_ROSE_EXPERIENCE3_EXHAUST_READY_UNIT";

/**
 * A rune can be exhausted for mana and still be recycled for power. When a payment recycles a rune that is still
 * ready, the same command exhausts it first (taps are sent before recycles), so its mana is not lost with the rune;
 * the play's other taps shrink by the mana this adds. One command, no separate TAP_RUNE round trip.
 */
export function tapBeforeRecycle(action: ObjectAction, sel: Selection): Selection {
  if (action.requirement?.abilityId === NO_TAPS) return sel;
  const recycled = new Set([...(sel.legend ?? []), ...sel.optionalCosts].filter(isRecycle).map(runeOf));
  const taps = sel.optionalCosts.filter(isTap);
  const own = [...recycled].filter((id) => action.ready.includes(id) && !taps.some((t) => runeOf(t) === id));
  if (!own.length) return sel;
  // The taps to give up are those of runes that stay; a recycled one's own tap is what this is about.
  const drop = new Set(taps.filter((t) => !recycled.has(runeOf(t))).slice(0, own.length));
  const added = own.map((id) => action.taps.find((t) => runeOf(t) === id) ?? `TAP_RUNE:${id}`);
  return { ...sel, optionalCosts: [...sel.optionalCosts.filter((c) => !drop.has(c)), ...added] };
}

const total = (amounts: Record<string, number> = {}) => Object.values(amounts).reduce((a, n) => a + n, 0);

/** Power a cost takes: so much of each color, and so much of any. */
type PowerCost = { byTrait: Record<string, number>; generic: number };
/** Power there is to pay with: per color, and power that pays any color. */
type PowerPool = { byTrait: Record<string, number>; rainbow: number };

/**
 * The runes to recycle for the power a cost takes beyond the pool. A color is paid by its own power in the pool, then
 * by power of any color, then by runes of that color; the rest of the cost takes what is left there, then any rune.
 * Runes already exhausted go before ready ones; those in `taken` are spoken for.
 */
function runesFor(action: ObjectAction, cost: PowerCost, pool: PowerPool, taken: string[] = []): string[] {
  const byChoice: PowerByChoice = action.requirement?.paymentResourcePowerByChoice ?? {};
  const order = recyclesByLoss(action).filter((id) => !taken.includes(id));
  const runes: string[] = [];
  const take = (missing: number, fits: (id: string) => boolean) => {
    for (const id of order) {
      if (missing <= 0) break;
      if (runes.includes(id) || !fits(id)) continue;
      runes.push(id);
      missing -= byChoice[id]?.power ?? 1;
    }
  };
  let { rainbow } = pool;
  let left = rainbow + total(pool.byTrait);
  for (const [trait, n] of Object.entries(cost.byTrait)) {
    const own = Math.min(n, pool.byTrait[trait] ?? 0);
    const any = Math.min(rainbow, n - own);
    rainbow -= any;
    left -= own + any;
    take(n - own - any, (id) => byChoice[id]?.trait === trait);
  }
  take(cost.generic - left, () => true);
  return runes;
}

/** The pool's power by color, with what the runes chosen to be recycled add to it. */
function powerWith(req: Record<string, any>, chosen: string[]) {
  const byChoice: PowerByChoice = req.paymentResourcePowerByChoice ?? {};
  const byTrait: Record<string, number> = { ...req.availablePowerByTrait };
  for (const id of chosen.filter(isRecycle)) {
    const trait = byChoice[id]?.trait ?? "";
    byTrait[trait] = (byTrait[trait] ?? 0) + (byChoice[id]?.power ?? 0);
  }
  return byTrait;
}

/** An ability of a card or of the legend. */
export const isAbility = ({ cmdType }: { cmdType: string }) => cmdType === "ACTIVATE_ABILITY" || cmdType === "LEGEND_ACT";

export const isAssembly = ({ cmdType }: { cmdType: string }) => cmdType === "ASSEMBLE_EQUIPMENT";

/** No price is asked for an ability or an assembly: its requirement names the whole cost. */
export const namesCost = (action: { cmdType: string }) => isAbility(action) || isAssembly(action);

/** The mana an assembly takes on each unit, where that goes by the unit (海克斯科技护手); null where it does not. */
function manaByUnit(req: Record<string, any> = {}): Record<string, number> | null {
  const byUnit: Record<string, number> = req.manaCostByTargetObjectId ?? {};
  return new Set(Object.values(byUnit)).size > 1 ? byUnit : null;
}
export const manaCostOn = (action: ObjectAction, unit: string): number | null => manaByUnit(action.requirement)?.[unit] ?? null;

/**
 * An assembly's cost on the unit chosen and in the way chosen: an alternative way (放逐之锋) carries its own cost in
 * `costsByChoice`. Its power counts the colored part in.
 */
function assemblyCost(req: Record<string, any>, chosen: string[], unit = "") {
  const way = chosen.map((id) => req.costsByChoice?.[id]).find(Boolean);
  const all = Number(way?.power ?? req.powerCost ?? 0);
  const byTrait: Record<string, number> = all ? req.powerCostByTrait ?? {} : {};
  return {
    mana: Number(way?.mana ?? req.manaCostByTargetObjectId?.[unit] ?? req.manaCost ?? 0),
    experience: Number(way?.experience ?? req.experienceCost ?? 0),
    power: { byTrait, generic: Math.max(0, all - total(byTrait)) },
  };
}

/**
 * What an ability or an assembly costs with its targets chosen, and the power there is to pay it with, the chosen runes
 * included. An ability's requirement gives the part of each color apart from the part of any color, and what each target
 * adds to that (法盾).
 */
export function ownCost(action: ObjectAction, sel: Selection): { mana: number; experience: number; power: PowerCost; pool: PowerPool } {
  const req = action.requirement ?? {};
  const byChoice: PowerByChoice = req.paymentResourcePowerByChoice ?? {};
  let rainbow = Number(req.availablePower ?? 0) - total(req.availablePowerByTrait);
  // A legend paying the mana takes its power first: from the runes recycled for it, and what it names from the pool.
  // One that takes any two runes names nothing, and those two are all it spends.
  const spend = sel.legend?.map((id) => byChoice[id]?.powerSpend).find(Boolean);
  const byTrait = powerWith(req, [...sel.optionalCosts, ...(spend ? sel.legend! : [])]);
  for (const [, key, n] of spend?.matchAll(/(\w+):(\d+)/g) ?? []) {
    if (key === "A") rainbow -= Number(n);
    else byTrait[key] = (byTrait[key] ?? 0) - Number(n);
  }
  const pool = { byTrait, rainbow };
  if (isAssembly(action)) return { ...assemblyCost(req, [...action.requiredCosts, ...sel.optionalCosts], sel.targets[0]), pool };
  const taxes: Record<string, number> = req.spellshieldTaxPowerByTargetObjectId ?? {};
  const generic = sel.targets.reduce((n, id) => n + Number(taxes[id] ?? 0), Number(req.powerCost ?? 0));
  return { mana: Number(req.manaCost ?? 0), experience: Number(req.experienceCost ?? 0), power: { byTrait: req.powerCostByTrait ?? {}, generic }, pool };
}

/** Prefix of the choice of which mana pays: "MANA_SOURCE:UNRESTRICTED:1". */
export const MANA_SOURCE = "MANA_SOURCE:";

/** Mana the chosen legend payment brings. */
const legendMana = ({ requirement }: ObjectAction, { legend = [] }: Selection) =>
  legend.reduce((n, id) => n + ((requirement?.paymentResourcePowerByChoice as PowerByChoice | undefined)?.[id]?.mana ?? 0), 0);

/**
 * The ways to pay an assembly's mana out of what is for units only (雷克顿's) and what pays for anything, where the server
 * lets the player say which: the way it takes by itself first, with as much as there is for units only. Each comes with
 * the runes to exhaust for it, and says how many are in the end: a ready one that is recycled is as well (`tapBeforeRecycle`).
 */
export function manaWays(action: ObjectAction, sel: Selection): { choice: Choice; taps: number }[] {
  const pool: Record<string, number> | undefined = action.requirement?.availableManaBySource;
  if (!isAssembly(action) || !pool) return [];
  const { mana } = ownCost(action, sel);
  const most = Math.min(mana, pool.UNIT_PLAY_OR_UNIT_ABILITY_ONLY + legendMana(action, sel));
  const least = Math.max(0, mana - pool.UNRESTRICTED - action.taps.length);
  const recycled = [...sel.optionalCosts, ...(sel.legend ?? [])].filter((c) => isRecycle(c) && action.ready.includes(runeOf(c))).length;
  return Array.from({ length: Math.max(0, most - least + 1) }, (_, i) => {
    const [unit, any] = [most - i, mana - most + i];
    const taps = Math.max(0, any - pool.UNRESTRICTED);
    const exhausted = Math.max(taps, recycled);
    // The server wants the kinds in this order, and none of nothing.
    const parts = [unit && `UNIT_PLAY_OR_UNIT_ABILITY_ONLY:${unit}`, any && `UNRESTRICTED:${any}`].filter(Boolean);
    const words = [unit && `${unit} 点单位专用法力`, any && `${any} 点普通法力`].filter(Boolean).join("和 ");
    return { choice: { id: MANA_SOURCE + parts.join(","), label: `花 ${words}${exhausted ? `，横置 ${exhausted} 枚符文` : ""}` }, taps };
  });
}

/** Whether it cannot be paid for without a legend. What an assembly costs is known once its unit and its way are. */
export const needsLegend = (action: ObjectAction, sel: Selection) =>
  isAssembly(action)
    ? action.legends.length > 0 && ownCost(action, sel).mana > Number(action.requirement?.availableMana ?? 0) + action.taps.length
    : action.legendNeeded;

const CONVERSION = "BORROWED_CONVERSION:";

/**
 * The runes to exhaust for a choice of how much mana to turn into power (黑默丁格 with 远古簇碑's skill): as many as the
 * pool lacks. For the other way round, power into mana, the server lists no rune to exhaust.
 */
export function conversionTaps({ taps, requirement }: ObjectAction, choice: string): string[] {
  return choice.startsWith(CONVERSION) ? taps.slice(0, Math.max(0, Number(choice.slice(CONVERSION.length)) - Number(requirement?.availableMana ?? 0))) : [];
}

/**
 * The selection with the runes recycled that an ability or an assembly still needs for its power, and those exhausted for
 * the mana an ability turns into power. The mana of an assembly is counted anew, as it may go by the unit: the legend it
 * cannot do without if there is one only, which mana pays where there is a choice, and the runes to exhaust.
 */
export function ownPayment(action: ObjectAction, chosen: Selection): Selection {
  const sel = isAssembly(action) && !chosen.legend && action.legends.length === 1 && needsLegend(action, chosen)
    ? { ...chosen, legend: legendRunes(action, chosen, action.legends[0]) }
    : chosen;
  const { mana, power, pool } = ownCost(action, sel);
  const ways = manaWays(action, sel);
  const way = ways.find((w) => sel.optionalCosts.includes(w.choice.id)) ?? ways[0];
  const taps = action.taps.slice(0, way?.taps ?? Math.max(0, mana - Number(action.requirement?.availableMana ?? 0) - legendMana(action, sel)));
  const kept = isAssembly(action)
    ? [...sel.optionalCosts.filter((c) => !isTap(c) && !c.startsWith(MANA_SOURCE)), ...(ways.length > 1 ? [way.choice.id] : []), ...taps]
    : [...new Set([...sel.optionalCosts.flatMap((c) => conversionTaps(action, c)), ...sel.optionalCosts])];
  return { ...sel, optionalCosts: [...kept, ...runesFor(action, power, pool, [...kept, ...(sel.legend ?? [])])] };
}

function presetRecycles(req: Record<string, any>, runes: Pick<ObjectAction, "recycles" | "ready">, shortfall: number) {
  const out: string[] = [];
  for (const id of recyclesByLoss(runes)) {
    if (powerFrom(req, out) >= shortfall) break;
    if (powerFrom(req, [id]) > 0) out.push(id);
  }
  return out;
}

function uniqueChoices(choices: Choice[]) {
  return choices.filter((c, i) => choices.findIndex((x) => x.id === c.id) === i);
}

export type Selection = {
  targets: string[];
  destination?: string;
  /** One destination per target, in target order (BASE:<player> or BATTLEFIELD:<id>). */
  movements?: string[];
  optionalCosts: string[];
  /** Targets per chosen mode of a modal spell. */
  modeTargets?: Record<string, string[]>;
  /** The legend payment chosen: the runes recycled for it, then the legend's id. */
  legend?: string[];
  /** What each echo paid for does, by its cost: which of the action's `repeatPlays`, and what is chosen for that one. */
  repeats?: Record<string, { play: string; sel: Selection }>;
};

/** A fresh selection for an action: its preset rune payments, and the legend payment when only one is possible. */
export function initialSelection(action: ObjectAction): Selection {
  const sel: Selection = { targets: [], optionalCosts: [...action.presetCosts] };
  if (action.presetLegend) return withLegend(action, sel, [...action.presetLegend]);
  if (action.legendNeeded && action.legends.length === 1) return withLegend(action, sel, legendRunes(action, sel, action.legends[0]));
  return sel;
}

/**
 * The selection paying with the given legend payment (its runes, then its id), or with none. A legend the play does
 * not need stands in for up to two of the automatic taps (its 2 mana); the server's quote adds a tap back if the play
 * still lacks mana. A ready rune recycled for the legend is tapped first, so its mana is not lost, in place of
 * another tap.
 */
export function withLegend(action: ObjectAction, sel: Selection, legend: string[] | undefined): Selection {
  const others = sel.optionalCosts.filter((c) => !isTap(c) && !legend?.includes(c));
  const preset = action.presetCosts.filter(isTap);
  if (!legend) return { ...sel, optionalCosts: [...others, ...preset], legend: undefined };
  const base = action.legendNeeded ? preset : preset.slice(0, Math.max(0, preset.length - LEGEND_MANA));
  const own = legend.filter(isRecycle).flatMap((r) => action.taps.filter((t) => runeOf(t) === runeOf(r)));
  const rest = base.filter((t) => !own.includes(t)).slice(0, Math.max(0, base.length - own.length));
  return { ...sel, optionalCosts: [...others, ...rest, ...own], legend };
}

/**
 * The runes a legend payment recycles, then its id. Runes of a named color are taken already exhausted first, as
 * for any payment; runes the player picks (`runeCount`) start empty. With too few left on the table he takes some the
 * play recycles, those the player added on top (`own`) before the ones it needs.
 */
export function legendRunes(action: ObjectAction, sel: Selection, pay: LegendPay, own: string[] = []): string[] {
  const byChoice: PowerByChoice = action.requirement?.paymentResourcePowerByChoice ?? {};
  const rank = (id: string) => (!sel.optionalCosts.includes(id) ? 0 : own.includes(id) ? 1 : 2);
  const order = recyclesByLoss(action).sort((a, b) => rank(a) - rank(b));
  const runes: string[] = [];
  for (const [trait, n] of Object.entries(pay.runesByTrait)) runes.push(...order.filter((id) => byChoice[id]?.trait === trait).slice(0, n));
  return [...runes, pay.id];
}

const ONE_OF_COST_PREFIXES = ["RECYCLE_GRAVEYARD_CARD:", "CONVERT_MANA_TO_GENERIC_POWER:", "CONVERT_GENERIC_POWER_TO_MANA:"];

const ANCHORED = new Set([
  "PLAY_CARD",
  // An effect's required play (增援 and the like) may decline the leftover cost with the same declaration.
  "REFUSE_PLAY_PAYMENT",
  "MOVE_UNIT",
  "TAP_RUNE",
  "RECYCLE_RUNE",
  "ACTIVATE_ABILITY",
  "LEGEND_ACT",
  "HIDE_CARD",
  "REVEAL_CARD",
  "ASSEMBLE_EQUIPMENT",
]);

const VERB: Record<string, string> = {
  PLAY_CARD: "打出",
  REFUSE_PLAY_PAYMENT: "拒绝支付费用",
  MOVE_UNIT: "移动",
  TAP_RUNE: "横置 +1 法力",
  RECYCLE_RUNE: "回收 +1 符能",
  ACTIVATE_ABILITY: "技能",
  LEGEND_ACT: "传奇技能",
  HIDE_CARD: "布置待命",
  REVEAL_CARD: "翻开待命",
  ASSEMBLE_EQUIPMENT: "装配",
};

function targetSteps(req: Record<string, any>, label: string): ActionStep[] {
  const byIndex: Record<string, Choice[]> = { ...req.targetChoicesByIndex };
  // The second target may hang on the first (阿兹尔: 武装 on the unit he trades places with). Here it may be any of them; once
  // the first is taken, only its own are left (see `targetOptions`).
  if (req.targetChoicesByFirstTarget) byIndex[1] = uniqueChoices(Object.values(req.targetChoicesByFirstTarget as Record<string, Choice[]>).flat());
  const moves: Record<string, Choice[]> | null = req.movementDestinationChoicesByIndex ?? null;
  const max = Number(req.maxTargetCount ?? Object.keys(byIndex).length);
  const min = Number(req.minTargetCount ?? 0);
  // A two-part scope such as "敌方战场单位，然后可选友方单位" (天顶之刃) names each target in turn: label each
  // step with its own part, so an optional second step reads "选择友方单位" and skipping it "不选友方单位".
  // With more targets than parts (阿尔法突袭: one friendly unit, then any number of enemies), the targets past
  // the first parts all belong to the last one (AUD-041).
  const parts = typeof req.targetScopeLabel === "string" ? req.targetScopeLabel.split("，然后") : [];
  // Such a second target is named apart: "确认武装目标".
  if (req.additionalTargetLabel) parts.push(req.additionalTargetLabel.replace(/^确认|目标$/g, ""));
  const own =
    max > 1 && parts.length > 1 && parts.length <= max && label.startsWith("选择")
      ? Array.from({ length: max }, (_, i) => parts[Math.min(i, parts.length - 1)].replace(/^(可选择?|选择)|（需要亮出）$/g, ""))
      : null;
  // What only a shown card gives (战前仪式's runes) is listed also when there is none to show, and refused then.
  const showable = (req.optionalCostChoices ?? []).some((c: Choice) => isShown(c.id));
  const forShown = (i: number) => own !== null && parts[Math.min(i, parts.length - 1)].endsWith("（需要亮出）");
  const steps: ActionStep[] = [];
  for (let i = 0; i < max; i++) {
    if (forShown(i) && !showable) continue;
    const choices = byIndex[String(i)] || [];
    if (!choices.length && i >= min) continue;
    steps.push({
      key: `target-${i}`,
      role: "target",
      label: own ? `选择${own[i]}` : max > 1 ? `${label} ${i + 1}` : label,
      required: i < min,
      choices,
      ...(own ? { skipLabel: `不选${own[i]}` } : {}),
    });
    if (moves?.[String(i)]?.length) {
      steps.push({ key: `move-${i}`, role: "move", label: "移到哪里", required: true, choices: moves[String(i)] });
    }
  }
  return steps;
}

function destinationStep(choices: Choice[] | undefined, label: string): ActionStep[] {
  if (!choices || choices.length === 0) return [];
  return [{ key: "destination", role: "destination", label, required: true, choices }];
}

function costLabel(req: Record<string, any>) {
  const parts: string[] = [];
  const mana = req.minimumManaCost ?? req.manaCost;
  if (typeof mana === "number" && mana > 0) parts.push(`${mana} 法力`);
  for (const [trait, n] of Object.entries(req.powerCostByTrait ?? {})) parts.push(`${n} ${traitColor(trait)}符能`);
  const power = req.minimumPowerCost ?? req.powerCost;
  if (typeof power === "number" && power > 0) parts.push(`${power} ${powerTraitLabel(wayCost(req)?.traits ?? [])}符能`);
  if (typeof req.experienceCost === "number" && req.experienceCost > 0) parts.push(`${req.experienceCost} 经验`);
  return parts.join(" + ");
}

/** Whether an ability's text names all of a cost by itself ("支付 1 法力和 1 蓝色符能，抽 1 张牌"). */
export const saysCost = (text: string, cost: string) => cost.split(" + ").every((part) => text.replaceAll(" ", "").includes(part.replaceAll(" ", "")));

/** Mana a play costs at a place, where places differ (猎风广场: a player's first unit or gear played there on their own turn costs 1 less). */
export function manaCostAt(action: ObjectAction, destination: string | undefined): number | null {
  const mana = destination ? action.requirement?.manaCostByDestination?.[destination] : undefined;
  return typeof mana === "number" ? mana : null;
}

/**
 * The play's cost line once its place is chosen: that place's mana and the runes tapped for it. The line
 * built from the requirement shows the cheapest place; the server's quote taps any rune the chosen one adds.
 */
export function detailAt(action: ObjectAction, destination: string | undefined): string | undefined {
  const req = action.requirement ?? {};
  const mana = manaCostAt(action, destination);
  if (mana == null || !action.detail || action.cmdType !== "PLAY_CARD" || req.spellManaAlternativeCostChoiceId) return action.detail;
  const parts = action.detail.split(" · ").filter((p) => !p.startsWith("自动横置"));
  parts[0] = costLabel({ ...req, minimumManaCost: mana }) || "免费";
  const taps = Math.min(action.taps.length, Math.max(0, mana - Number(req.availableMana ?? 0)));
  if (taps > 0) parts.push(`自动横置 ${taps} 枚符文`);
  return parts.join(" · ");
}

/** The alternative base cost this requirement pays, e.g. "1 蓝色符能" (#559). */
function alternativeCostLabel(req: Record<string, any>) {
  const alt = (req.spellManaAlternativeCostChoices ?? []).find((c: any) => c.id === req.spellManaAlternativeCostChoiceId);
  const power = Number(alt?.power ?? 0);
  if (!alt || power <= 0) return "免费";
  const traits: string[] = alt.traits ?? [];
  return `${power} ${traits.map((t) => TRAIT_LABEL[t] ?? t).join("/")}${traits.length ? "色" : ""}符能`;
}

/**
 * What names the way a card is played. One playable several ways (flow cost, its normal cost from the graveyard, or an
 * alternative base cost such as Jhin's after a 4-mana spell, #559) comes as one requirement per way; the command names
 * the way, or the server uses the normal cost.
 */
const wayOf = (req: Record<string, any> = {}): string[] => [req.flowCostChoiceId, req.normalGraveyardPlayChoiceId, req.spellManaAlternativeCostChoiceId].filter(Boolean);

/** The price of a way other than the printed cost, whose colors the printed fields do not give: 流转, or a card's own out of the graveyard (不死军团). */
const wayCost = (req: Record<string, any>): { power: number; traits: string[] } | undefined =>
  req.graveyardPlayCost ?? [...(req.flowCostChoices ?? []), ...(req.spellManaAlternativeCostChoices ?? [])].find((c) => wayOf(req).includes(c.id));

function fromRequirement(candidate: Candidate, req: Record<string, any>, index: number, tappable: string[]): ObjectAction | null {
  if (req.composable === false) return null;
  const action = candidate.action;
  const sourceObjectId: string = req.sourceObjectId;
  if (!sourceObjectId) return null;
  let steps: ActionStep[] = [];
  let label = VERB[action] ?? candidate.label;
  let detail: string | undefined;
  let effect: string | undefined;

  switch (action) {
    case "PLAY_CARD":
    case "REFUSE_PLAY_PAYMENT":
    case "REVEAL_CARD":
      steps = [...targetSteps(req, req.targetScopeLabel ? `选择${req.targetScopeLabel}` : "选择目标")];
      if ((req.destinationChoices?.length ?? 0) > 1) steps.push(...destinationStep(req.destinationChoices, req.destinationLabel || "选择位置"));
      if (req.mode && req.modeLabel && req.modeLabel !== "默认") effect = req.modeLabel;
      if (effect) label = `${label} · ${effect}`;
      detail = costLabel(req) || "免费";
      break;
    case "HIDE_CARD":
      steps = destinationStep(req.destinationChoices, "选择待命位置");
      break;
    case "MOVE_UNIT":
      steps = destinationStep(req.destinationChoices, "选择移动目的地");
      label = req.modeLabel ? `移动 · ${req.modeLabel}` : label;
      break;
    case "ACTIVATE_ABILITY":
    case "LEGEND_ACT":
      steps = targetSteps(req, req.targetScopeLabel && !["无目标", "服务端目标"].includes(req.targetScopeLabel) ? `选择${req.targetScopeLabel}` : "选择目标");
      // 被遗忘的路标 moves one unit and exhausts another: what happens to the first is said of each unit.
      if (req.additionalCostChoiceIdsByTargetObjectId && steps[0]?.choices[0]?.reason) steps[0].label = steps[0].choices[0].reason;
      label = abilityText(req.abilityLabel, req.cardNo) || label;
      detail = saysCost(label, costLabel(req)) ? undefined : costLabel(req);
      break;
    case "ASSEMBLE_EQUIPMENT":
      steps = req.targetChoices?.length
        ? [{ key: "target-0", role: "target", label: "选择装配单位", required: true, choices: req.targetChoices }]
        : [];
      break;
  }

  const variant = wayOf(req);
  if (req.flowCostChoiceId) label = `${label} · 流转`;
  else if (req.spellManaAlternativeCostChoiceId) {
    label = `${label} · 替代费用`;
    detail = alternativeCostLabel(req);
  } else if (req.normalGraveyardPlayChoiceId) label = `${label} · 普通费用`;
  else if ((req.spellManaAlternativeCostChoices?.length ?? 0) > 0) label = `${label} · 普通费用`;
  // The other ways are separate actions, never extra costs of this one.
  const costChoices: Choice[] = (req.optionalCostChoices ?? []).filter(
    (c: Choice) => !variant.includes(c.id) && c.id !== NORMAL_GRAVEYARD_PLAY && !c.id.startsWith(SPELL_MANA_ALTERNATIVE_COST),
  );
  const resources = uniqueChoices([...costChoices, ...(req.paymentResourceChoices ?? [])]);
  const taps = resources.filter((c) => isTap(c.id)).map((c) => c.id);
  const recycles = resources.filter((c) => isRecycle(c.id));
  const ready = [...new Set([...taps.map(runeOf), ...tappable])];
  const extras = costChoices.filter((c) => !isTap(c.id) && !isRecycle(c.id) && !isLegendPay(c.id));
  // The legend's mana is for units only: its payments never go on a spell's or a gear's play.
  const payMeta: Record<string, any> = req.paymentResourcePowerByChoice ?? {};
  const category = action === "PLAY_CARD" ? cardInfo(req.cardNo)?.category : undefined;
  const legends: LegendPay[] = resources
    .filter((c) => isLegendPay(c.id) && !(category && !category.includes("单位") && payMeta[c.id]?.unitPlayOrUnitAbilityOnly))
    .map((c) => ({
      id: c.id,
      label: c.label,
      runeCount: Number(payMeta[c.id]?.requiredRecycleRuneCount ?? 0),
      runesByTrait: payMeta[c.id]?.requiredRecycleRunePowerByTrait ?? {},
      sourceObjectId: payMeta[c.id]?.sourceObjectId,
    }));
  // When the legend is the only way to pay and the server knows its runes, it lists them in order: runes, then legend.
  const serverRequired: string[] = req.requiredOptionalCosts ?? [];
  const presetLegend = legends.length && serverRequired.some(isLegendPay) ? serverRequired.filter((c) => isRecycle(c) || isLegendPay(c)) : undefined;
  // Mandatory additional costs: the player picks exactly this many of the listed options.
  const mandatory: Choice[] = uniqueChoices(req.additionalCostChoices ?? []);
  const mandatoryCount = Number(req.requiredAdditionalCostChoiceCount ?? 0);
  // A cost picked from units reads as what happens to them ("横置友方单位"), not as a generic "选择费用".
  const costLabelOf = (choices: Choice[]) => {
    if (choices.every((c) => c.id.startsWith("EXHAUST_FRIENDLY_UNIT:"))) return "让友方单位变为休眠状态";
    const kinds = new Set(choices.map((c) => c.label.split(/[：:]/)[0]));
    return kinds.size === 1 && choices[0]?.label.includes("：") ? [...kinds][0] : action === "HIDE_CARD" ? "选择待命费用" : "选择费用";
  };
  // What the server takes in any case, besides what the player picks and what the legend's payment covers.
  let required = serverRequired.filter((c) => !presetLegend?.includes(c) && !mandatory.some((m) => m.id === c));
  let optional: Choice[];
  if (mandatoryCount > 0 && mandatory.length > 0) {
    if (mandatory.length <= mandatoryCount) {
      // The only legal way to pay: taken automatically, but named so it's never a surprise.
      required.push(...mandatory.map((c) => c.id));
      detail = `${detail ? `${detail} · ` : ""}需${mandatory.map((c) => nameCardNumbers(c.label)).join("、")}`;
    } else {
      for (let i = 0; i < mandatoryCount; i++)
        steps.push({ key: `cost-${i}`, role: "cost", label: mandatoryCount > 1 ? `${costLabelOf(mandatory)} ${i + 1}` : costLabelOf(mandatory), required: true, choices: mandatory });
    }
    optional = extras.filter((c) => !mandatory.some((m) => m.id === c.id));
  } else {
    // Some costs take exactly one option (the server rejects zero or several), though older
    // requirements don't mark it: recycling a graveyard card for an ability, and the amount a
    // conversion equipment (Ancient Stele, Hextech Anomaly) turns between mana and power.
    const oneOf = ONE_OF_COST_PREFIXES.find((p) => extras.length > 0 && extras.every((c) => c.id.startsWith(p)));
    const pickOne = Number(req.requiredOptionalCostChoiceCount) === 1 || (action === "ACTIVATE_ABILITY" && Boolean(oneOf));
    if (pickOne && extras.length > 1) steps.push({ key: "cost", role: "cost", label: costLabelOf(extras), required: true, choices: extras });
    if (pickOne && extras.length === 1) required = [extras[0].id];
    optional = pickOne ? [] : extras;
  }
  // 亮出 is a step of its own rather than one more box to tick, as 洪荒咆哮 is paid in full and does nothing without it.
  const shown = optional.filter((c) => isShown(c.id));
  const given = steps.findIndex((s) => s.role === "target" && !s.required);
  if (shown.length) steps.splice(given < 0 ? steps.length : given, 0, { key: "show", role: "show", label: "亮出", required: false, choices: shown, skipLabel: "不亮出" });
  optional = optional.filter((c) => !isShown(c.id));
  required = [...variant, ...required];
  // With a cost per option the shortfall is only known once the option is chosen. A refusal pays nothing.
  const perOption = Boolean(req.costsByChoice) || action === "REFUSE_PLAY_PAYMENT";
  const manaCost = Number(req.minimumManaCost ?? req.manaCost ?? 0);
  // The runes for an ability or an assembly are chosen once its targets are, with what those add (see `ownPayment`).
  const shortfall = perOption || namesCost({ cmdType: action }) ? 0 : Math.max(0, Number(req.minimumPrintedPowerShortfall ?? (typeof req.availablePower === "number" && req.powerCost ? req.powerCost - req.availablePower : 0)));
  const legendNeeded = legends.length > 0 && (Boolean(presetLegend) || (!perOption && Number(req.availableMana ?? 0) + taps.length < manaCost));
  // Where the legend has to pay, only what his mana leaves open is tapped for.
  const missingMana = manaCost - req.availableMana - (legendNeeded ? LEGEND_MANA : 0);
  const manaShortfall = !perOption && !manaByUnit(req) && typeof req.availableMana === "number" ? Math.min(taps.length, Math.max(0, missingMana)) : 0;
  if (manaShortfall > 0) detail = `${detail ? `${detail} · ` : ""}自动横置 ${manaShortfall} 枚符文`;
  if (action === "REFUSE_PLAY_PAYMENT") detail = undefined;
  return {
    key: `${action}:${sourceObjectId}:${index}`,
    cmdType: action,
    label,
    effect,
    detail,
    sourceObjectId,
    candidate,
    requirement: req,
    steps,
    requiredCosts: required,
    optionalCosts: optional.filter((c) => !required.includes(c.id)),
    taps,
    ready,
    recycles,
    manaShortfall,
    powerShortfall: shortfall,
    presetCosts: [...taps.slice(0, manaShortfall), ...(shortfall > 0 ? presetRecycles(req, { recycles, ready }, shortfall) : [])],
    legends,
    legendNeeded,
    presetLegend,
    variablePower: req.variableAdditionalPowerCost?.choicePrefix,
  };
}

const MODE_NAMES: Record<string, string> = { DAMAGE: "伤害", MINIONS: "随从", MIGHT: "战力", LOOK: "查看" };

function combinations<T>(items: T[], k: number): T[][] {
  if (k === 0) return [[]];
  return items.flatMap((x, i) => combinations(items.slice(i + 1), k - 1).map((rest) => [x, ...rest]));
}

/**
 * A modal spell ("choose two") becomes one action per combination of modes, so the menu reads like
 * the card; each chosen mode then asks for its own targets. The server lists every mode, even one that has to have a
 * target and finds none: chosen, it would leave the player at a step with no choice.
 */
function fromModalRequirement(candidate: Candidate, req: Record<string, any>, index: number, tappable: string[]): ObjectAction[] {
  const modes = (req.modeChoices as Record<string, any>[]).filter((m) => targetSteps(m, "").every((s) => s.choices.length > 0));
  const base = fromRequirement(candidate, { ...req, targetChoicesByIndex: {}, maxTargetCount: 0, minTargetCount: 0 }, index, tappable);
  if (!base) return [];
  return combinations(modes, Number(req.requiredModeCount)).map((combo) => {
    const names = combo.map((m) => MODE_NAMES[m.mode] ?? m.mode);
    const steps = combo.flatMap((m, j) =>
      targetSteps(m, `${names[j]}：选择目标`).map((step) => ({ ...step, key: `${m.mode}-${step.key}`, mode: m.mode })),
    );
    const effect = names.join("＋");
    return { ...base, key: `${base.key}:${combo.map((m) => m.mode).join("+")}`, label: `${base.label} · ${effect}`, effect, modes: combo.map((m) => m.mode), steps: [...steps, ...base.steps] };
  });
}

const unitsToTarget = (steps: ActionStep[], objects: Record<string, GameObject>): ObjectAction["targetUnits"] =>
  Object.fromEntries(
    steps.flatMap((s) => (s.role === "target" ? s.choices : [])).map(({ id }) => [id, { might: objects[id]?.effectivePower ?? 0, player: objects[id]?.location?.playerId }]),
  );

/**
 * A unit's moves as one action. The server lists going home, 游走 and the way between two 男爵巢穴 apart, each with its own
 * origin and costs; the player only chooses where the unit goes, and units that can all go to one place go there together.
 */
export function joinMoves(actions: Map<string, ObjectAction[]>): Map<string, ObjectAction[]> {
  const joined = (list: ObjectAction[]) => {
    const moves = list.filter((a) => a.cmdType === "MOVE_UNIT");
    if (moves.length < 2) return list;
    const ways: NonNullable<ObjectAction["ways"]> = {};
    for (const { steps, requirement, requiredCosts } of moves) for (const { id } of steps.flatMap((s) => s.choices)) ways[id] ??= { requirement, requiredCosts };
    const destinationChoices = uniqueChoices(moves.flatMap((a) => a.steps.flatMap((s) => s.choices)));
    const steps = destinationStep(destinationChoices, moves[0].steps[0]?.label);
    const move = { ...moves[0], label: VERB.MOVE_UNIT, requirement: { ...moves[0].requirement, destinationChoices }, steps, ways };
    return list.flatMap((a) => (a === moves[0] ? move : moves.includes(a) ? [] : a));
  };
  return new Map([...actions].map(([id, list]) => [id, joined(list)]));
}

/**
 * What moving `count` units to a place together costs, for what the other player has there. It is paid once for the whole
 * move: 重力场 takes the same however many go, 搜魔人巡管 only for those after the first.
 */
export function moveFee({ candidate: { metadata } }: ObjectAction, destination: string, count: number): string {
  const at = (fees: string) => Number(metadata?.[fees]?.[destination] ?? 0);
  const mana = at("manaPerMoveByDestination");
  const power = at("powerPerMoveByDestination") + at("powerPerExtraUnitByDestination") * (count - 1);
  return [mana && `${mana} 法力`, power && `${power} 符能`].filter(Boolean).join(" + ");
}

/** Every enabled, object-anchored action in the prompt, grouped by source object id. `objects` is what is on the table. */
export function objectActions(prompt: Prompt | null, objects: Record<string, GameObject> = {}): Map<string, ObjectAction[]> {
  const map = new Map<string, ObjectAction[]>();
  const add = (a: ObjectAction) => {
    const list = map.get(a.sourceObjectId) ?? [];
    list.push({
      ...a,
      promptId: prompt?.promptId,
      targetUnits: a.requirement?.targetGroupConstraint && unitsToTarget(a.steps, objects),
      staysOff: isAssembly(a) && objects[a.sourceObjectId]?.tags?.includes("CARD_TYPE:UNIT"),
    });
    map.set(a.sourceObjectId, list);
  };
  const tappable = (enabledCandidate(prompt, "TAP_RUNE")?.sources ?? []).map((s) => s.id);
  for (const candidate of prompt?.candidates ?? []) {
    if (!candidate.enabled || !ANCHORED.has(candidate.action) || !candidate.commandTemplate) continue;
    const reqs: Record<string, any>[] | undefined = candidate.metadata?.sourceRequirements;
    if (reqs?.length) {
      reqs.forEach((req, i) => {
        if (req.modeChoices?.length && Number(req.requiredModeCount) > 0) fromModalRequirement(candidate, req, i, tappable).forEach(add);
        else {
          const a = fromRequirement(candidate, req, i, tappable);
          if (a) add(a);
        }
      });
    } else {
      for (const source of candidate.sources ?? []) {
        add({
          key: `${candidate.action}:${source.id}`,
          cmdType: candidate.action,
          label: VERB[candidate.action] ?? candidate.label,
          sourceObjectId: source.id,
          candidate,
          steps: [],
          requiredCosts: [],
          optionalCosts: [],
          taps: [],
          ready: [],
          recycles: [],
          manaShortfall: 0,
          powerShortfall: 0,
          presetCosts: [],
          legends: [],
          legendNeeded: false,
        });
      }
    }
  }
  for (const list of map.values())
    for (const a of list) {
      if (!a.requirement?.repeatCostChoiceIds?.length) continue;
      const way = wayOf(a.requirement).join();
      // An effect the server cannot repeat with choices of its own yet (指令：攻击's look at the deck) is no way to repeat another.
      const ways = list.filter((b) => b.cmdType === a.cmdType && wayOf(b.requirement).join() === way && (b === a || b.requirement?.supportsSeparateExecutions !== false));
      a.repeatPlays = ways.map(({ repeatPlays: _own, ...b }) => b);
    }
  return map;
}

/**
 * The cards offered for a play beside the table. While an effect waits for this player to play a card, that is every card
 * it lets them play, wherever it is: in the hand (峡谷先锋), a pile (幽灵主母, 卡洛克斯 the other player's) or on its way
 * from the deck (增援). Otherwise only one with no object to click.
 */
export function effectPlays(actions: Map<string, ObjectAction[]>, snapshot: Snapshot, me: string, objects: Record<string, GameObject>) {
  const waits = snapshot.timing.pendingEffectPlay?.playerId === me;
  return [...actions].filter(([id, list]) => (waits || !objects[id]) && list.some((a) => a.cmdType === "PLAY_CARD" || a.cmdType === "REFUSE_PLAY_PAYMENT"));
}

/**
 * Extra costs that neither take mana or power nor stand in for some, as equipment taken back does for 鹰翼中队: a card is
 * exhausted or destroyed for one more effect.
 */
const NO_FEE = /^(ENTER_READY_CANNOT_MOVE|EXHAUST_LEGEND|EXHAUST_FRIENDLY_UNIT|DESTROY_FRIENDLY_PERMANENT)(:|$)/;

/**
 * Whether a card can be played in a way that takes mana or power: by its price at one of its places, by an extra cost the
 * player may choose or do without, by any amount of power on top (时空断裂), or by a target with 法盾. The server gives the
 * price of every 法盾, also of a unit there is not the power for, which cannot be chosen.
 */
function mayCost({ requirement: req = {}, steps, optionalCosts, variablePower }: ObjectAction) {
  const wards: Record<string, number> = req.targetPayment?.spellshieldTaxPowerByTargetObjectId ?? {};
  const targets = steps.flatMap((s) => (s.role === "target" ? s.choices : []));
  const prices = [req.minimumManaCost, ...Object.values(req.manaCostByDestination ?? {}), req.minimumPowerCost, ...targets.map(({ id }) => wards[id])];
  return variablePower || prices.some((n) => Number(n) > 0) || optionalCosts.some((c) => !NO_FEE.test(c.id));
}

/**
 * The actions without the refusals that say nothing of their own: those the server would turn down, as a fee of nothing
 * cannot be refused (CN 445.1.b), and all of them where the play can be left out as it is (`skippable`), which ends the same.
 */
export function onOffer(actions: Map<string, ObjectAction[]>, skippable = false) {
  return new Map([...actions].map(([id, list]) => [id, list.filter((a) => a.cmdType !== "REFUSE_PLAY_PAYMENT" || (!skippable && mayCost(a)))]));
}

/**
 * What each echo paid for does, in the order they were chosen: an effect of the card with its own targets and places. The
 * server takes a place left out for the one of the play itself, so one without says so. A spell of two effects names
 * everything in those.
 */
function repeatChoices(action: ObjectAction, repeats: NonNullable<Selection["repeats"]>) {
  return Object.values(repeats).map(({ play, sel }) => {
    const { mode = "", targetObjectIds = [], destination = "", movementDestinations = [], modeChoices } = buildCommand(action.repeatPlays!.find((p) => p.key === play)!, sel);
    return { mode, targetObjectIds, destination, ...(modeChoices ? { modeChoices } : { movementDestinations }) };
  });
}

/** Fills the server's command template with the player's selection. */
export function buildCommand(chosen: ObjectAction, sel: Selection): Record<string, unknown> {
  const action = { ...chosen, ...chosen.ways?.[sel.destination ?? ""] };
  const template = action.candidate.commandTemplate!;
  const req = action.requirement ?? {};
  const cmd: Record<string, unknown> = { cmdType: template.cmdType };
  const destination = sel.destination ?? (req.destinationChoices?.length === 1 ? req.destinationChoices[0].id : undefined);

  for (const b of template.bindings) {
    let value: unknown;
    switch (b.source) {
      case "selectedSource":
        value = action.sourceObjectId;
        break;
      case "selectedTarget":
        value = sel.targets[0];
        break;
      case "selectedTargets":
        value = sel.targets;
        break;
      case "selectedDestination":
        value = destination;
        break;
      case "selectedMode":
        value = req.mode ?? undefined;
        break;
      case "selectedOptionalCosts": {
        // The server pays in this order: a rune may be tapped and then recycled, never the other way round. A legend
        // payment comes after the taps, its own runes right before it, and the runes recycled for the play after it.
        const legend = sel.legend ?? [];
        const costs = [...new Set([...action.requiredCosts, ...sel.optionalCosts])].filter((c) => !legend.includes(c));
        value = [...costs.filter((c) => !isRecycle(c)), ...legend, ...costs.filter(isRecycle)];
        break;
      }
      case "requirementMetadata":
      case "candidateMetadata": {
        const bag = b.source === "requirementMetadata" ? req : action.candidate.metadata ?? {};
        for (const k of b.metadataKeys ?? (b.metadataKey ? [b.metadataKey] : [])) {
          if (bag[k] != null) {
            value = bag[k];
            break;
          }
        }
        break;
      }
    }
    if (b.asArray && value != null && !Array.isArray(value)) value = [value];
    if (value == null || value === "") continue;
    if (Array.isArray(value) && value.length === 0 && b.omitEmpty && !b.required) continue;
    cmd[b.field] = value;
  }
  if (action.modes) {
    // Each mode names its own targets. The spell has none of its own, but the server takes no play without the list.
    cmd.modeChoices = action.modes.map((mode) => ({ mode, targetObjectIds: sel.modeTargets?.[mode] ?? [] }));
    cmd.targetObjectIds = [];
  }
  // Sequential-movement spells name a destination per target instead of one shared destination.
  if (req.movementDestinationChoicesByIndex && sel.movements?.length) {
    delete cmd.destination;
    cmd.movementDestinations = sel.movements;
  }
  if (sel.repeats && Object.keys(sel.repeats).length) cmd.repeatChoices = repeatChoices(action, sel.repeats);
  return cmd;
}

export function enabledCandidate(prompt: Prompt | null, action: string) {
  return prompt?.candidates?.find((c) => c.action === action && c.enabled);
}

/** Object ids a choice refers to; destination ids look like "BATTLEFIELD:<id>". */
export function choiceObjectIds(choice: Choice): string[] {
  const ids = new Set<string>(choice.objectIds ?? []);
  ids.add(choice.id);
  const tail = choice.id.split(":").pop();
  if (tail) ids.add(tail);
  return [...ids];
}
