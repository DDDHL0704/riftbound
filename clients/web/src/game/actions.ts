import { abilityText, cardInfo, nameCardNumbers } from "./cards";
import type { Candidate, Choice, Prompt } from "./types";

/**
 * One selectable step of an action, e.g. "choose target 1" or "choose where to move".
 * Choices always come from the server prompt; the client never invents legal options.
 */
export type ActionStep = {
  key: string;
  /** `move` picks where the matching target goes, for spells that move each target separately. */
  role: "target" | "destination" | "move" | "cost";
  label: string;
  required: boolean;
  choices: Choice[];
  /** For a modal spell, the chosen mode this target belongs to. */
  mode?: string;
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
  /** Runes the command itself may tap for mana. */
  taps: string[];
  /** Runes the command itself may recycle for power. */
  recycles: Choice[];
  /** Mana the pool can't cover yet; the command taps runes for it. */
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

/** The traits a play's printed power may have; none when any will do. */
export const printedTraits = (req: Record<string, any> | undefined): string[] => req?.printedPowerTraits ?? Object.keys(req?.powerCostByTrait ?? {});

/** Power gained by the given payment choices that can pay a cost of the given traits, the printed cost's unless named. */
export function powerFrom(req: Record<string, any> | undefined, chosen: string[], traits = printedTraits(req)) {
  const byChoice: PowerByChoice = req?.paymentResourcePowerByChoice ?? {};
  return anyPowerFrom(req, chosen.filter((id) => !traits.length || !byChoice[id]?.trait || traits.includes(byChoice[id].trait!)));
}

/** The color power must have, e.g. "红色" or "红/紫色"; empty when any will do. */
export const powerTraitLabel = (traits: string[]) => (traits.length ? `${traits.map((t) => TRAIT_LABEL[t] ?? t).join("/")}色` : "");

/**
 * Power from recycle choices regardless of trait, for generic costs such as targeting taxes. A rune tapped for mana brings
 * none, though the server puts 1 beside those an ability offers.
 */
export function anyPowerFrom(req: Record<string, any> | undefined, chosen: string[]) {
  const byChoice: PowerByChoice = req?.paymentResourcePowerByChoice ?? {};
  return chosen.reduce((n, id) => n + (isTap(id) ? 0 : byChoice[id]?.power ?? 0), 0);
}

/** A rune with no tap choice is already tapped, so recycling it first throws no mana away. */
export function recyclesByLoss(recycles: string[], taps: string[]) {
  const tappable = new Set(taps.map((id) => id.split(":").pop()));
  return [...recycles].sort((a, b) => Number(tappable.has(a.split(":").pop())) - Number(tappable.has(b.split(":").pop())));
}

/**
 * A rune can be exhausted for mana and still be recycled for power. When a payment recycles a rune that is still
 * ready, the same command exhausts it first (taps are sent before recycles), so its mana is not lost with the rune;
 * the play's other taps shrink by the mana this adds. One command, no separate TAP_RUNE round trip.
 */
export function tapBeforeRecycle(action: ObjectAction, sel: Selection, ready: (runeId: string) => boolean): Selection {
  const objectOf = (id: string) => id.split(":").pop() ?? id;
  const recycled = new Set([...(sel.legend ?? []), ...sel.optionalCosts].filter(isRecycle).map(objectOf));
  const taps = sel.optionalCosts.filter(isTap);
  const own = [...recycled].filter((id) => ready(id) && !taps.some((t) => objectOf(t) === id));
  if (!own.length) return sel;
  // The taps to give up are those of runes that stay; a recycled one's own tap is what this is about.
  const drop = new Set(taps.filter((t) => !recycled.has(objectOf(t))).slice(0, own.length));
  const added = own.map((id) => action.taps.find((t) => objectOf(t) === id) ?? `TAP_RUNE:${id}`);
  return { ...sel, optionalCosts: [...sel.optionalCosts.filter((c) => !drop.has(c)), ...added] };
}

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
  const order = recyclesByLoss(action.recycles.map((c) => c.id), action.taps).filter((id) => !taken.includes(id));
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
  let left = Object.values(pool.byTrait).reduce((a, n) => a + n, rainbow);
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

/**
 * The rune taps and recycles that pay an assembly (#740, #751). Its mana cost depends on the unit it goes
 * on (`manaCostByTargetObjectId`: some equipment costs less on a stronger unit), so it is only known once
 * the target is chosen. An alternative way (放逐之锋) carries its own cost in `costsByChoice`; the free way
 * pays nothing. Taps are worked out anew; the runes chosen to be recycled stay, and others join them only for power
 * they leave open.
 */
export function assemblyPayment(action: ObjectAction, sel: Selection): Selection {
  const req = action.requirement ?? {};
  const way = [...action.requiredCosts, ...sel.optionalCosts].find((c) => !isTap(c) && !isRecycle(c));
  const wayCost = way ? req.costsByChoice?.[way] : undefined;
  const mana = Number(wayCost ? wayCost.mana ?? 0 : req.manaCostByTargetObjectId?.[sel.targets[0] ?? ""] ?? req.manaCost ?? 0);
  const taps = action.taps.slice(0, Math.max(0, mana - Number(req.availableMana ?? 0)));

  const byTrait: Record<string, number> = wayCost && !Number(wayCost.power) ? {} : req.powerCostByTrait ?? {};
  // Its power cost counts the colored part in; what no color names can come from any rune.
  const colored = Object.values(byTrait).reduce((a, n) => a + n, 0);
  const generic = Math.max(0, Number(wayCost ? wayCost.power ?? 0 : req.powerCost ?? 0) - colored);
  const kept = sel.optionalCosts.filter((c) => !isTap(c));
  const recycles = runesFor(action, { byTrait, generic }, { byTrait: powerWith(req, kept), rainbow: Number(req.availableRainbowPower ?? 0) }, kept);
  return { ...sel, optionalCosts: [...kept, ...taps, ...recycles] };
}

/** An ability of a card or of the legend. No price is asked for it: its requirement names the whole cost. */
export const isAbility = (action: ObjectAction) => action.cmdType === "ACTIVATE_ABILITY" || action.cmdType === "LEGEND_ACT";

/**
 * The power an ability costs with its targets chosen, and what there is to pay it with, the chosen runes included. The
 * requirement gives the part of each color apart from the part of any color, and what each target adds to that (法盾).
 */
export function abilityPower(action: ObjectAction, sel: Selection): { cost: PowerCost; pool: PowerPool } {
  const req = action.requirement ?? {};
  const byChoice: PowerByChoice = req.paymentResourcePowerByChoice ?? {};
  const taxes: Record<string, number> = req.spellshieldTaxPowerByTargetObjectId ?? {};
  let rainbow = Number(req.availablePower ?? 0) - Object.values<number>(req.availablePowerByTrait ?? {}).reduce((a, n) => a + n, 0);
  // A legend paying the mana takes its power first: from the runes recycled for it, and what it names from the pool.
  // One that takes any two runes names nothing, and those two are all it spends.
  const spend = sel.legend?.map((id) => byChoice[id]?.powerSpend).find(Boolean);
  const byTrait = powerWith(req, [...sel.optionalCosts, ...(spend ? sel.legend! : [])]);
  for (const [, key, n] of spend?.matchAll(/(\w+):(\d+)/g) ?? []) {
    if (key === "A") rainbow -= Number(n);
    else byTrait[key] = (byTrait[key] ?? 0) - Number(n);
  }
  const generic = sel.targets.reduce((n, id) => n + Number(taxes[id] ?? 0), Number(req.powerCost ?? 0));
  return { cost: { byTrait: req.powerCostByTrait ?? {}, generic }, pool: { byTrait, rainbow } };
}

/** The selection with the runes recycled that an ability still needs for its power. */
export function abilityPayment(action: ObjectAction, sel: Selection): Selection {
  const { cost, pool } = abilityPower(action, sel);
  const runes = runesFor(action, cost, pool, [...sel.optionalCosts, ...(sel.legend ?? [])]);
  return runes.length ? { ...sel, optionalCosts: [...sel.optionalCosts, ...runes] } : sel;
}

function presetRecycles(req: Record<string, any>, recycles: Choice[], taps: string[], shortfall: number) {
  const out: string[] = [];
  for (const id of recyclesByLoss(recycles.map((c) => c.id), taps)) {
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
  const base = action.legendNeeded ? preset : preset.slice(0, Math.max(0, preset.length - 2));
  const runeOf = (id: string) => id.split(":").pop();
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
  const order = recyclesByLoss(action.recycles.map((c) => c.id), action.taps).sort((a, b) => rank(a) - rank(b));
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
  const byIndex: Record<string, Choice[]> = req.targetChoicesByIndex || {};
  const moves: Record<string, Choice[]> | null = req.movementDestinationChoicesByIndex ?? null;
  const max = Number(req.maxTargetCount ?? Object.keys(byIndex).length);
  const min = Number(req.minTargetCount ?? 0);
  // A two-part scope such as "敌方战场单位，然后可选友方单位" (天顶之刃) names each target in turn: label each
  // step with its own part, so an optional second step reads "选择友方单位" and skipping it "不选友方单位".
  // With more targets than parts (阿尔法突袭: one friendly unit, then any number of enemies), the targets past
  // the first parts all belong to the last one (AUD-041).
  const parts = typeof req.targetScopeLabel === "string" ? req.targetScopeLabel.split("，然后") : [];
  const own =
    max > 1 && parts.length > 1 && parts.length <= max && label.startsWith("选择")
      ? Array.from({ length: max }, (_, i) => parts[Math.min(i, parts.length - 1)].replace(/^(可选择?|选择)/, ""))
      : null;
  const steps: ActionStep[] = [];
  for (let i = 0; i < max; i++) {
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
  const power = req.printedPowerCost ?? req.powerCost;
  if (typeof power === "number" && power > 0) parts.push(`${power} 符能`);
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

function fromRequirement(candidate: Candidate, req: Record<string, any>, index: number): ObjectAction | null {
  if (req.composable === false) return null;
  const action = candidate.action;
  const sourceObjectId: string = req.sourceObjectId;
  if (!sourceObjectId) return null;
  let steps: ActionStep[] = [];
  let label = VERB[action] ?? candidate.label;
  let detail: string | undefined;

  switch (action) {
    case "PLAY_CARD":
    case "REFUSE_PLAY_PAYMENT":
    case "REVEAL_CARD":
      steps = [...targetSteps(req, req.targetScopeLabel ? `选择${req.targetScopeLabel}` : "选择目标")];
      if ((req.destinationChoices?.length ?? 0) > 1) steps.push(...destinationStep(req.destinationChoices, req.destinationLabel || "选择位置"));
      if (req.mode && req.modeLabel && req.modeLabel !== "默认") label = `${label} · ${req.modeLabel}`;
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
      steps = targetSteps(req, req.targetScopeLabel && req.targetScopeLabel !== "无目标" ? `选择${req.targetScopeLabel}` : "选择目标");
      label = abilityText(req.abilityLabel, req.cardNo) || label;
      detail = saysCost(label, costLabel(req)) ? undefined : costLabel(req);
      break;
    case "ASSEMBLE_EQUIPMENT":
      steps = req.targetChoices?.length
        ? [{ key: "target-0", role: "target", label: "选择装配单位", required: true, choices: req.targetChoices }]
        : [];
      break;
  }

  // A card playable several ways (flow cost, its normal cost from the graveyard, or an alternative
  // base cost such as Jhin's after a 4-mana spell, #559) comes as one requirement per way; the
  // command names the way, or the server uses the normal cost.
  const variant: string[] = [req.flowCostChoiceId, req.normalGraveyardPlayChoiceId, req.spellManaAlternativeCostChoiceId].filter(Boolean);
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
    const kinds = new Set(choices.map((c) => c.label.split(/[：:]/)[0]));
    return kinds.size === 1 && choices[0]?.label.includes("：") ? [...kinds][0] : action === "HIDE_CARD" ? "选择待命费用" : "选择费用";
  };
  let required: string[];
  let optional: Choice[];
  if (mandatoryCount > 0 && mandatory.length > 0) {
    if (mandatory.length <= mandatoryCount) {
      // The only legal way to pay: taken automatically, but named so it's never a surprise.
      required = mandatory.map((c) => c.id);
      detail = `${detail ? `${detail} · ` : ""}需${mandatory.map((c) => nameCardNumbers(c.label)).join("、")}`;
    } else {
      required = [];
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
    required = pickOne && extras.length === 1 ? [extras[0].id] : serverRequired.filter((c) => !presetLegend?.includes(c));
    optional = pickOne ? [] : extras;
  }
  required = [...variant, ...required];
  // With a cost per option the shortfall is only known once the option is chosen. A refusal pays nothing.
  const perOption = Boolean(req.costsByChoice) || action === "REFUSE_PLAY_PAYMENT";
  const manaCost = Number(req.minimumManaCost ?? req.manaCost ?? 0);
  const manaShortfall = !perOption && typeof req.availableMana === "number" ? Math.min(taps.length, Math.max(0, manaCost - req.availableMana)) : 0;
  // An ability's runes are chosen once its targets are, with what those add (see `abilityPayment`).
  const shortfall = perOption || action === "ACTIVATE_ABILITY" || action === "LEGEND_ACT" ? 0 : Math.max(0, Number(req.minimumPrintedPowerShortfall ?? (typeof req.availablePower === "number" && req.powerCost ? req.powerCost - req.availablePower : 0)));
  if (manaShortfall > 0) detail = `${detail ? `${detail} · ` : ""}自动横置 ${manaShortfall} 枚符文`;
  const legendNeeded = legends.length > 0 && (Boolean(presetLegend) || (!perOption && Number(req.availableMana ?? 0) + taps.length < manaCost));
  if (action === "REFUSE_PLAY_PAYMENT") detail = undefined;
  return {
    key: `${action}:${sourceObjectId}:${index}`,
    cmdType: action,
    label,
    detail,
    sourceObjectId,
    candidate,
    requirement: req,
    steps,
    requiredCosts: required,
    optionalCosts: optional.filter((c) => !required.includes(c.id)),
    taps,
    recycles,
    manaShortfall,
    powerShortfall: shortfall,
    presetCosts: [...taps.slice(0, manaShortfall), ...(shortfall > 0 ? presetRecycles(req, recycles, taps, shortfall) : [])],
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
 * the card; each chosen mode then asks for its own targets.
 */
function fromModalRequirement(candidate: Candidate, req: Record<string, any>, index: number): ObjectAction[] {
  const modes: Record<string, any>[] = req.modeChoices;
  const base = fromRequirement(candidate, { ...req, targetChoicesByIndex: {}, maxTargetCount: 0, minTargetCount: 0 }, index);
  if (!base) return [];
  return combinations(modes, Number(req.requiredModeCount)).map((combo) => {
    const names = combo.map((m) => MODE_NAMES[m.mode] ?? m.mode);
    const steps = combo.flatMap((m, j) =>
      targetSteps(m, `${names[j]}：选择目标`).map((step) => ({ ...step, key: `${m.mode}-${step.key}`, mode: m.mode })),
    );
    return { ...base, key: `${base.key}:${combo.map((m) => m.mode).join("+")}`, label: `${base.label} · ${names.join("＋")}`, modes: combo.map((m) => m.mode), steps: [...steps, ...base.steps] };
  });
}

/** Every enabled, object-anchored action in the prompt, grouped by source object id. */
export function objectActions(prompt: Prompt | null): Map<string, ObjectAction[]> {
  const map = new Map<string, ObjectAction[]>();
  const add = (a: ObjectAction) => {
    const list = map.get(a.sourceObjectId) ?? [];
    list.push({ ...a, promptId: prompt?.promptId });
    map.set(a.sourceObjectId, list);
  };
  for (const candidate of prompt?.candidates ?? []) {
    if (!candidate.enabled || !ANCHORED.has(candidate.action) || !candidate.commandTemplate) continue;
    const reqs: Record<string, any>[] | undefined = candidate.metadata?.sourceRequirements;
    if (reqs?.length) {
      reqs.forEach((req, i) => {
        if (req.modeChoices?.length && Number(req.requiredModeCount) > 0) fromModalRequirement(candidate, req, i).forEach(add);
        else {
          const a = fromRequirement(candidate, req, i);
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
  return map;
}

/** Fills the server's command template with the player's selection. */
export function buildCommand(action: ObjectAction, sel: Selection): Record<string, unknown> {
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
