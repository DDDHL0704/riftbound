import { anyPowerFrom, choiceObjectIds, detailAt, initialSelection, isAbility, isAssembly, isRecycle, isTap, legendRunes, MANA_SOURCE, manaWays, namesCost, needsLegend, ownCost, ownPayment, powerFrom, powerTraitLabel, printedTraits, recyclesByLoss, saysCost, tapBeforeRecycle, traitColor, withLegend, type ActionStep, type ObjectAction, type PowerByChoice, type Selection } from "../../game/actions";
import { cardInfo } from "../../game/cards";
import type { Choice, PlayCostQuote, RunePool } from "../../game/types";

/** `group` holds extra units moving together with the source (one destination, CN 144.3). */
export type Pick = {
  action: ObjectAction;
  sel: Selection;
  step: number;
  group: string[];
  /** Total recycled power the server's cost quote says this play needs (target taxes included). */
  powerNeed?: number;
  /** The payments that quote was for (see `payments`); once the player changes them, it is asked for again. */
  quotedCosts?: string[];
  /**
   * There while the last payment changed was a rune, picked or put back by the player, so what is recycled is what they
   * want: the runes picked since anything else changed, and those of their own from before.
   */
  handPicked?: string[];
  /** Runes the player picked with nothing missing: a wish of their own, so they stay whatever else of the payment changes. */
  ownRunes?: string[];
  /** Runes the quote leaves unclear the use of: the server is asked what the play costs without the first. */
  doubtful?: string[];
  /** The colors that power may have, by the quote; empty when any will do. */
  powerTraits?: string[];
  /** What the quote says is missing that recycled runes cannot give ("2 点法力"). */
  lacks?: string[];
  /** The server's reason when it turns the play down and no figure says why. */
  refused?: string;
  /** The play's whole cost as the quote counts it ("3 法力 + 2 符能"), for the bar's title. */
  costText?: string;
  /** The runes tapped on top of the chosen payments, for mana the quote found missing. */
  addedTaps?: string[];
  /** The quote comes to no mana and no power, so there is nothing to refuse to pay (CN 445.1.b). */
  nothingToRefuse?: boolean;
  /**
   * The answer given at each step so far, so any step can be taken back: null for an optional step the player
   * left empty, false for one left empty by itself (see `skipDeadTargets`), which has nothing to take back.
   */
  trail?: (string | null | false)[];
  /** An ability or an assembly as it stood, paid for, before a step was taken back (see `priced`). */
  before?: Pick;
};

/** An action and what is chosen for it so far: all that narrowing the next step needs, for the table and the practice opponent. */
type Chosen = { action: ObjectAction; sel: Selection };

/** What a step's choices have to go with: the play itself, or the echo the step belongs to, which has the same costs paid. */
export function chosenFor(pick: Chosen, step: ActionStep | undefined): Chosen {
  const repeat = step?.repeat && pick.sel.repeats?.[step.repeat];
  if (!repeat) return pick;
  return { action: playOf(pick.action, repeat.play), sel: { ...repeat.sel, optionalCosts: pick.sel.optionalCosts } };
}

const playOf = (action: ObjectAction, key: string) => action.repeatPlays!.find((p) => p.key === key)!;

/** Prefix of the pseudo-choices that add or remove a unit from a group move. */
export const GROUP = "__unit:";
/** The player names the color that pays the printed cost of a two-color card. */
const PRINTED_POWER = "PRINTED_POWER:";
/** Which power a reduction takes off; left to the server, it goes by what can be paid. */
const SPELL_POWER_REDUCTION = "SPELL_POWER_REDUCTION:";
/**
 * Optional costs of which a play takes at most one: the reduction names the whole power it takes off, 急速 granted to
 * a card of two colors is paid in either, one card is discarded (怒吼清算) or one unit exhausted (冥想), and an assembly's
 * mana is paid in one way.
 */
const EXCLUSIVE_COST_PREFIXES = [MANA_SOURCE, PRINTED_POWER, SPELL_POWER_REDUCTION, "HASTE_READY:", "DISCARD_HAND_CARD:", "EXHAUST_FRIENDLY_UNIT:"];
export const TARGETED_SPELL_REDUCTION = "TARGETED_SPELL_REDUCTION:";
export const BOON_PLAY_COST = "BOON_PLAY_COST:";

/** Mirrors an entry of the requirement's `boonAdditionalCostGroups`: one unit whose boons may pay. */
export type BoonCostGroup = { choiceId: string; choicePrefix: string; sourceObjectId: string; maximumCount: number; maximumTotalCount?: number | null };

export function boonGroups(action: ObjectAction): BoonCostGroup[] {
  return action.requirement?.boonAdditionalCostGroups ?? [];
}

const HASTE_READY = "HASTE_READY";
const isRune = (id: string) => isTap(id) || isRecycle(id);

/** The costs that have the spell carried out once more, that time with choices of its own (CN 820.2.a). */
const repeatCosts = (action: ObjectAction): string[] => action.requirement?.repeatCostChoiceIds ?? [];

/**
 * Mirrors an entry of the requirement's `optionalCostReductionGroups`: a unit such as 伊泽瑞尔 that takes 1 mana
 * or 1 power off an optional extra cost (急速, 回响). While that cost is paid the server takes exactly one choice
 * of the group and refuses the play without one (CN 356.4.c); `requiresOneOfOptionalCostSelections` lists the
 * cost sets the group reduces.
 */
type ReductionGroup = { choiceIds: string[]; requiresOneOfOptionalCostSelections?: string[][] };

function reductionGroups(action: ObjectAction): ReductionGroup[] {
  return action.requirement?.optionalCostReductionGroups ?? [];
}

const reduces = (g: ReductionGroup, chosen: string[]) =>
  (g.requiresOneOfOptionalCostSelections ?? []).some((set) => set.length > 0 && set.every((id) => chosen.includes(id)));

/** One of a reduction group's choices is always taken, as is one of the kinds of mana that may pay: they read as radio buttons. */
export function isRadioChoice(action: ObjectAction, id: string) {
  return id.startsWith(MANA_SOURCE) || reductionGroups(action).some((g) => g.choiceIds.includes(id));
}

/** Keeps each reduction group in step with the costs chosen: one choice while its cost is paid (the first unless the player switched), none otherwise. */
function withReductions(action: ObjectAction, chosen: string[]): string[] {
  let out = chosen;
  for (const g of reductionGroups(action)) {
    const own = out.filter((c) => g.choiceIds.includes(c));
    const rest = out.filter((c) => !g.choiceIds.includes(c));
    if (!reduces(g, rest)) out = rest;
    else {
      // Rune payments stay last, as everywhere else.
      const runes = rest.filter((c) => isTap(c) || isRecycle(c));
      out = [...rest.filter((c) => !isTap(c) && !isRecycle(c)), own[own.length - 1] ?? g.choiceIds[0], ...runes];
    }
  }
  return out;
}

/**
 * Power the chosen 急速 adds beyond the printed cost, after a reduction taken in power and pool power the printed
 * cost leaves over. Only counted when 急速 asks for the printed cost's color (千尾监视者: blue and blue); otherwise
 * the server's quote names what is missing.
 */
function hastePower(pick: Pick) {
  const req = pick.action.requirement ?? {};
  const chosen = pick.sel.optionalCosts;
  const trait: string = req.hasteReadyPowerTrait ?? "";
  const traits: string[] = req.printedPowerTraits ?? [];
  if (!chosen.includes(HASTE_READY) || (trait && traits.length && !traits.includes(trait))) return 0;
  const hasteGroups = reductionGroups(pick.action).filter((g) => g.requiresOneOfOptionalCostSelections?.some((set) => set.includes(HASTE_READY)));
  const cut = chosen.filter((c) => c.includes(":POWER") && hasteGroups.some((g) => g.choiceIds.includes(c))).length;
  const pool = (trait ? Number(req.availablePowerByTrait?.[trait] ?? 0) : Number(req.availablePower ?? 0)) + Number(req.availableRainbowPower ?? 0);
  const spare = Math.max(0, pool - (Number(req.printedPowerCost ?? 0) - pick.action.powerShortfall));
  return Math.max(0, Number(req.hasteReadyPowerCost ?? 0) - cut - spare);
}

/** Recycles enough runes of the cost's color for `need` power, and drops ones no longer needed, newest first. The player's own stay. */
function fitRecycles(pick: Pick, chosen: string[], need: number): string[] {
  const p: Pick = { ...pick, sel: { ...pick.sel, optionalCosts: chosen } };
  let out = chosen;
  for (const id of recyclesByLoss({ ...pick.action, recycles: payingRecycles(p) })) {
    if (providedPower(p, out) >= need) break;
    if (!out.includes(id)) out = [...out, id];
  }
  const others = (costs: string[]) => costs.filter((c) => !pick.ownRunes?.includes(c));
  for (const id of others(out).filter(isRecycle).reverse()) {
    const without = out.filter((c) => c !== id);
    if (providedPower(p, others(without)) >= need) out = without;
  }
  return out;
}

/**
 * The key shared by optional costs that exclude each other, or null. A targeted spell reduction
 * ("TARGETED_SPELL_REDUCTION:<source>:MANA|POWER") takes one dimension per source; boons that ignore the
 * base cost may come from one unit only.
 */
export function exclusiveKey(action: ObjectAction, id: string): string | null {
  const prefix = EXCLUSIVE_COST_PREFIXES.find((p) => id.startsWith(p));
  if (prefix) return prefix;
  if (id.startsWith(TARGETED_SPELL_REDUCTION)) return id.slice(0, id.lastIndexOf(":") + 1);
  if (id.startsWith(BOON_PLAY_COST) && boonGroups(action).some((g) => g.maximumTotalCount === 1)) return BOON_PLAY_COST;
  return null;
}

/** The pick paid in another way. */
export const withCosts = (pick: Pick, optionalCosts: string[]): Pick => ({ ...pick, handPicked: undefined, sel: { ...pick.sel, optionalCosts } });

/** Toggles one optional cost, dropping any it excludes. An echo then asks what it does. */
export function toggleCost(pick: Pick, id: string): Pick {
  const next = withoutLostCuts(withRepeats(withCosts(pick, toggledCosts(pick, id))));
  if (!isRune(id)) return priced(next);
  // What is recycled beyond the need now is what the player wants on top; a rune that fills a need goes with it. That
  // goes by number until the new price tells which ones (see `withQuote`).
  const costs = next.sel.optionalCosts;
  const spare = providedPower(next, costs) - neededPower(next);
  const withThis = (runes: string[] = []) => [...runes.filter((c) => c !== id), id].filter((c) => costs.includes(c));
  return priced({ ...next, handPicked: withThis(pick.handPicked ?? pick.ownRunes), ownRunes: spare > 0 ? withThis(pick.ownRunes).slice(-spare) : [] });
}

/** Mana a payment brings by itself: 拉克丝's 2 for a spell. */
const manaOf = (action: ObjectAction, id: string) => (action.requirement?.paymentResourcePowerByChoice as PowerByChoice | undefined)?.[id]?.mana ?? 0;

/** The chosen costs with the automatic taps less the mana the others bring; the quote taps again for what is then missing. */
function withFewerTaps(action: ObjectAction, chosen: string[]) {
  const others = chosen.filter((c) => !isTap(c));
  const taps = action.presetCosts.filter(isTap);
  return [...others, ...taps.slice(0, Math.max(0, taps.length - sum(others.map((c) => manaOf(action, c)))))];
}

function toggledCosts(pick: Pick, id: string): string[] {
  const chosen = pick.sel.optionalCosts;
  const group = reductionGroups(pick.action).find((g) => g.choiceIds.includes(id));
  // A reduction is switched, never cleared: one of its group must stay picked while its cost is paid.
  if (group && chosen.includes(id)) return chosen;
  const key = group ? null : exclusiveKey(pick.action, id);
  const next = chosen.includes(id)
    ? chosen.filter((c) => c !== id)
    : [...chosen.filter((c) => !(group ? group.choiceIds.includes(c) : key && c.startsWith(key))), id];
  const paid = withReductions(pick.action, manaOf(pick.action, id) && !isTap(id) ? withFewerTaps(pick.action, next) : next);
  // 急速, what takes off its cost and a targeted reduction change the power to recycle by an amount the page knows.
  if (id !== HASTE_READY && !group && !id.startsWith(TARGETED_SPELL_REDUCTION)) return paid;
  const printed = (costs: string[]) => neededPower({ ...withCosts(pick, costs), powerNeed: undefined });
  if (pick.powerNeed == null) return fitRecycles(pick, paid, printed(paid));
  const need = quoteStale(pick) ? providedPower(pick, chosen.filter((c) => !pick.ownRunes?.includes(c))) : neededPower(pick);
  return fitRecycles(pick, paid, need + printed(paid) - printed(chosen));
}

/** Power the targeted reductions among the chosen costs take off, 1 each. */
const powerCut = (chosen: string[]) => chosen.filter((c) => c.startsWith(TARGETED_SPELL_REDUCTION) && c.endsWith(":POWER")).length;

/**
 * A spell aimed at 艾瑞莉娅 costs 1 mana or 1 power less. Where the runes there are to recycle do not cover its power, that
 * is taken in power from the start: left to choose, the server goes by the pool as it stands and does not see that
 * runes could be tapped for the mana.
 */
export function withPowerCut(pick: Pick): Pick {
  const { action, sel } = pick;
  const gap = action.powerShortfall - powerFrom(action.requirement, sel.optionalCosts) - powerCut(sel.optionalCosts);
  if (gap <= 0) return pick;
  // One the player has settled already stays as it is.
  const settled = (id: string) => sel.optionalCosts.some((c) => exclusiveKey(action, c) === exclusiveKey(action, id));
  const cuts = offeredCosts(pick).filter((c) => powerCut([c.id]) && !settled(c.id)).slice(0, gap).map((c) => c.id);
  return cuts.length ? { ...pick, sel: { ...sel, optionalCosts: [...cuts, ...sel.optionalCosts] } } : pick;
}

/**
 * A chosen target is offered again only when the play may hit one unit more than once (星落 OGN·029). Of the two effects of
 * 炫音返场 each may take the same unit, once.
 */
export function targetTaken(pick: Pick, id: string) {
  const step = pick.action.steps[pick.step];
  const { action, sel } = chosenFor(pick, step);
  if (step?.mode) return Boolean(sel.modeTargets?.[step.mode]?.includes(id));
  return sel.targets.includes(id) && !action.requirement?.allowsRepeatedTargets;
}

/** Every unit the selection targets, in any mode and by any echo. */
export function chosenTargets(sel: Selection): Set<string> {
  return new Set([...sel.targets, ...Object.values(sel.modeTargets ?? {}).flat(), ...Object.values(sel.repeats ?? {}).flatMap((r) => [...chosenTargets(r.sel)])]);
}

/** The optional costs the targets chosen cannot do without: 强制征召 takes a unit of more than 3 might only with its 5 experience paid. */
export function targetCosts({ action, sel }: Chosen): string[] {
  const byTarget: Record<string, string[]> = action.requirement?.targetPayment?.requiredOptionalCostsByTargetObjectId ?? {};
  return [...new Set([...chosenTargets(sel)].flatMap((id) => byTarget[id] ?? []))];
}

/**
 * The optional costs worth offering once the targets are known: a targeted spell reduction only
 * applies when the spell targets its unit, and the server rejects it otherwise. It is listed with the
 * effects that can take that unit, so it may come from the one an echo has alone (火箭轰击). A boon group
 * with more than one boon to spend gets a stepper instead of a checkbox (see `boonSteppers`). An echo
 * needs an effect left for it to have. Which mana pays for an assembly is asked where there is a choice.
 */
export function offeredCosts(pick: Pick): Choice[] {
  const targets = chosenTargets(pick.sel);
  const echoed = Object.values(pick.sel.repeats ?? {}).flatMap((r) => playOf(pick.action, r.play).optionalCosts.filter((c) => c.id.startsWith(TARGETED_SPELL_REDUCTION)));
  const listed = [...pick.action.optionalCosts, ...echoed].filter((c, i, all) => all.findIndex((x) => x.id === c.id) === i);
  const steppers = new Set(boonSteppers(pick.action).map((g) => g.choiceId));
  // A reduction shows only while the cost it reduces is chosen.
  const idle = new Set(reductionGroups(pick.action).filter((g) => !reduces(g, pick.sel.optionalCosts)).flatMap((g) => g.choiceIds));
  const spent = new Set(playsLeft(pick).length ? [] : repeatCosts(pick.action).filter((id) => !pick.sel.optionalCosts.includes(id)));
  const offered = listed.filter((c) => {
    if (steppers.has(c.id) || idle.has(c.id) || spent.has(c.id)) return false;
    if (!c.id.startsWith(TARGETED_SPELL_REDUCTION)) return true;
    return (c.objectIds ?? []).some((id) => targets.has(id));
  });
  const ways = manaWays(pick.action, pick.sel);
  return ways.length > 1 ? [...offered, ...ways.map((w) => w.choice)] : offered;
}

/** Boon groups the player may spend several boons from, each one lowering the cost. */
export function boonSteppers(action: ObjectAction): BoonCostGroup[] {
  return boonGroups(action).filter((g) => g.maximumCount > 1 && g.maximumTotalCount !== 1);
}

/** The pick without the reductions its targets no longer give (the echo aimed at 艾瑞莉娅 is given up), as if the player had put them back. */
function withoutLostCuts(pick: Pick): Pick {
  const offered = offeredCosts(pick).map((c) => c.id);
  const lost = pick.sel.optionalCosts.filter((c) => c.startsWith(TARGETED_SPELL_REDUCTION) && !offered.includes(c));
  return lost.reduce((p, id) => withCosts(p, toggledCosts(p, id)), pick);
}

/**
 * A step the player may answer ahead of the current one. 残酷复活 takes the unit to destroy first just as well as the
 * one to bring back, by a click on it or by dropping the card there: either then narrows the other.
 */
export function aheadStep(pick: Pick): ActionStep | undefined {
  const { steps, requirement } = pick.action;
  if (steps[pick.step]?.role !== "target" || !requirement?.targetObjectIdsByAdditionalCost) return undefined;
  return steps.slice(pick.step + 1).find((s) => s.role === "cost");
}

/** Steps in the order an action asks for them: what it costs comes last. */
const inTurn = (steps: ActionStep[]) => [...steps].sort((a, b) => Number(a.role === "cost") - Number(b.role === "cost"));

/** A selection with one step's choice added. */
function withChoice(sel: Selection, step: ActionStep, choiceId: string): Selection {
  switch (step.role) {
    case "destination":
      return { ...sel, destination: choiceId };
    case "move":
      return { ...sel, movements: [...(sel.movements ?? []), choiceId] };
    // Cost steps add up when a cost takes several options; rune payments stay last.
    case "show":
    case "cost":
      return { ...sel, optionalCosts: [...sel.optionalCosts.filter((c) => !isRune(c)), choiceId, ...sel.optionalCosts.filter(isRune)] };
    default:
      if (step.mode) return { ...sel, modeTargets: { ...sel.modeTargets, [step.mode]: [...(sel.modeTargets?.[step.mode] ?? []), choiceId] } };
      return { ...sel, targets: [...sel.targets, choiceId] };
  }
}

/**
 * Applies one choice to a pick, returning the next pick (pure, so drops and clicks share it). A step answered ahead
 * of its turn moves up, so the trail keeps the order the answers came in.
 */
export function applyChoice(pick: Pick, step: ActionStep, choiceId: string): Pick {
  const { steps } = pick.action;
  const action = steps[pick.step] === step ? pick.action : { ...pick.action, steps: [...steps.slice(0, pick.step), step, ...steps.slice(pick.step).filter((s) => s !== step)] };
  const next: Pick = { ...pick, action, step: pick.step + 1, trail: [...(pick.trail ?? []), choiceId] };
  const { sel } = pick;
  if (step.role === "repeat") return begun(next, step);
  if (step.role === "effect") return withPlay(next, step.repeat!, playOf(action, choiceId));
  const repeat = step.repeat && sel.repeats?.[step.repeat];
  if (!repeat) return { ...next, sel: withChoice(sel, step, choiceId) };
  return { ...next, sel: { ...sel, repeats: { ...sel.repeats, [step.repeat!]: { ...repeat, sel: withChoice(repeat.sel, step, choiceId) } } } };
}

/** What the next echo may do: any effect of the card, or one no other time has where each must have its own (完美谢幕). */
function playsLeft({ action, sel }: Chosen): ObjectAction[] {
  const plays = action.repeatPlays ?? [];
  if (!action.requirement?.requiresDistinctRepeatModes) return plays;
  const used = [action.key, ...Object.values(sel.repeats ?? {}).map((r) => r.play)];
  return plays.filter((p) => !used.includes(p.key));
}

const withSteps = (pick: Pick, steps: ActionStep[]): Pick => ({
  ...pick,
  action: { ...pick.action, steps: [...pick.action.steps.slice(0, pick.step), ...steps, ...pick.action.steps.slice(pick.step)] },
});

/** The step that begins an echo. It shows where in the row its choices start, and taking it back gives the echo up. */
const repeatStep = (id: string): ActionStep => ({ key: id, role: "repeat", repeat: id, label: "回响", required: true, choices: [] });

/** An echo's turn to be chosen for: which effect it has, unless there is one only, then what that effect needs. */
function begun(pick: Pick, step: ActionStep): Pick {
  const id = step.repeat!;
  const plays = pick.action.repeatPlays!;
  const left = playsLeft(pick);
  if (left.length > 1)
    return withSteps(pick, [{ key: `${id}-effect`, role: "effect", repeat: id, label: "选择效果", required: true, choices: plays.map((p) => ({ id: p.key, label: p.effect ?? p.label })) }]);
  // The last effect there is stands in the row by name, as it is no choice of the player's to take back.
  const last = plays.length > 1 ? { ...step, label: `${step.label} · ${left[0].effect}` } : step;
  const action = { ...pick.action, steps: pick.action.steps.map((s) => (s === step ? last : s)) };
  return withPlay({ ...pick, action }, id, left[0]);
}

/** What a card costs and shows is settled once for the play, and not again by its echoes. */
const echoAsks = (s: ActionStep) => s.role !== "cost" && s.role !== "show";

/** An echo with its effect settled, and the steps that one needs right after it. */
function withPlay(pick: Pick, id: string, play: ObjectAction): Pick {
  const steps = play.steps.filter(echoAsks).map((s) => ({ ...s, key: `${id}-${s.key}`, repeat: id }));
  return { ...withSteps(pick, steps), sel: { ...pick.sel, repeats: { ...pick.sel.repeats, [id]: { play: play.key, sel: { targets: [], optionalCosts: [] } } } } };
}

/**
 * The echoes paid for that have anything to choose. The server repeats the rest as they are, and refuses choices for an
 * effect it cannot do otherwise with yet.
 */
function paidRepeats({ action, sel }: Chosen): string[] {
  const plays = action.repeatPlays ?? [];
  const asks = action.requirement?.supportsSeparateExecutions !== false && (plays.length > 1 || plays[0]?.steps.some(echoAsks));
  return asks ? sel.optionalCosts.filter((c) => repeatCosts(action).includes(c)) : [];
}

/** The pick with steps for each echo paid for: a new one comes last and is asked about next, one given up takes its own along. */
function withRepeats(pick: Pick): Pick {
  const { action, sel, trail = [] } = pick;
  const paid = paidRepeats(pick);
  const stays = action.steps.map((s) => !s.repeat || paid.includes(s.repeat));
  const added = paid.filter((id) => !action.steps.some((s) => s.repeat === id));
  if (!added.length && stays.every(Boolean)) return pick;
  return skipDeadTargets({
    ...pick,
    action: { ...action, steps: [...action.steps.filter((_, i) => stays[i]), ...added.map(repeatStep)] },
    sel: { ...sel, repeats: Object.fromEntries(Object.entries(sel.repeats ?? {}).filter(([id]) => paid.includes(id))) },
    step: stays.slice(0, pick.step).filter(Boolean).length,
    trail: trail.filter((_, i) => stays[i]),
  });
}

/** Leaves the current optional step empty; `auto` when no choice could be made there. */
export function skipped(pick: Pick, auto = false): Pick {
  return { ...pick, step: pick.step + 1, trail: [...(pick.trail ?? []), auto ? false : null] };
}

/**
 * What still goes with the answers so far where the unit destroyed to pay decides which targets the play can take
 * (残酷复活 brings back one that costs no more): the server lists the targets of each. Null when it lists none.
 */
function paidOptions(pick: Chosen, step: ActionStep | undefined): Choice[] | null {
  const byCost: Record<string, string[]> | undefined = pick.action.requirement?.targetObjectIdsByAdditionalCost;
  if (!byCost || (step?.role !== "target" && step?.role !== "cost")) return null;
  if (step.role === "cost") return step.choices.filter((c) => pick.sel.targets.every((id) => byCost[c.id]?.includes(id)));
  const paid = [...pick.action.requiredCosts, ...pick.sel.optionalCosts].find((id) => byCost[id]);
  return paid ? step.choices.filter((c) => byCost[paid].includes(c.id)) : step.choices;
}

/**
 * What still goes with the answers so far where the target decides what may pay: the server lists the costs of each. The
 * unit 被遗忘的路标 moves is not the one exhausted for it; the one that gets 破败王者之刃 may be the one destroyed for it, where
 * something can keep it there. Null when it lists none.
 */
function costOptions({ action, sel }: Chosen, step: ActionStep | undefined): Choice[] | null {
  const byTarget: Record<string, string[]> | undefined = action.requirement?.additionalCostChoiceIdsByTargetObjectId;
  if (!byTarget || (step?.role !== "target" && step?.role !== "cost")) return null;
  if (step.role === "cost") return step.choices.filter((c) => byTarget[sel.targets[0]]?.includes(c.id));
  return step.choices.filter((c) => byTarget[c.id]?.length > 0);
}

/**
 * What may be returned to pay for 时光交错: a unit it aims at, by an echo too, only where there is no other (CN 357.3). Null
 * for anything else.
 */
function returnOptions({ action, sel }: Chosen, step: ActionStep | undefined): Choice[] | null {
  if (!action.requirement?.returnCostExcludesTargets || step?.role !== "cost") return null;
  const targets = chosenTargets(sel);
  const others = step.choices.filter((c) => !choiceObjectIds(c).some((id) => targets.has(id)));
  return others.length ? others : step.choices;
}

/** The first target says how many there may be in all (阿尔法突袭: the unit, and one for each point of its might). */
const takesNoMore = ({ action, sel }: Chosen) => sel.targets.length >= (action.requirement?.maxTargetCountByFirstTargetObjectId?.[sel.targets[0]] ?? Infinity);

/**
 * What still goes with the units chosen so far where a play takes any number of them together: those of one player, with no
 * more than a total might between them (顽皮触手). That they stand in one place is seen to by `placeFiltered`. Null for
 * anything else.
 */
function groupOptions({ action, sel }: Chosen, step: ActionStep | undefined): Choice[] | null {
  const units = action.targetUnits;
  if (!units || step?.role !== "target") return null;
  const { shareController, maxTotalPower } = action.requirement!.targetGroupConstraint;
  const chosen = sel.targets.map((id) => units[id]);
  const left = (maxTotalPower || Infinity) - sum(chosen.map((u) => u.might));
  return step.choices.filter(({ id }) => units[id].might <= left && (!shareController || chosen.every((u) => u.player === units[id].player)));
}

/**
 * Every combination of targets where the server lists the second ones under the first instead (阿兹尔): one that has any goes
 * with each of them, never alone.
 */
function pairedTargets(req: Record<string, any> | undefined): string[][] | undefined {
  const second: Record<string, Choice[]> | undefined = req?.targetChoicesByFirstTarget;
  return second && Object.entries(second).flatMap(([id, choices]) => (choices.length ? choices.map((c) => [id, c.id]) : [[id]]));
}

/**
 * What a target step may take, from the server's list of every legal target combination (#734): the cards that
 * extend the targets chosen so far into one of them, and whether the chosen ones already form one, so the step
 * may stay empty. Targets go to the server as one ordered list, so the next one lands at `targets.length`
 * whatever earlier steps were left out. Null when the step is no plain target step or the server lists nothing:
 * an empty list means the targets constrain nothing between them (星落 may hit any unit twice); a play is
 * only offered when it has a legal target, so empty never means "none". A target tied to the cost that pays for it,
 * and that cost, go by what pairs with the other instead, and units taken together by what they come to. None is left once
 * there are as many as the first allows. An echo takes any effect left for it.
 */
export function targetOptions(pick: Chosen, step: ActionStep | undefined): { choices: Choice[]; canSkip: boolean } | null {
  if (step?.role === "effect") {
    const left = playsLeft(pick);
    return { choices: step.choices.filter((c) => left.some((p) => p.key === c.id)), canSkip: false };
  }
  const { action, sel } = chosenFor(pick, step);
  if (step?.role === "target" && !step.mode && takesNoMore({ action, sel })) return { choices: [], canSkip: true };
  const paired = paidOptions({ action, sel }, step) ?? costOptions({ action, sel }, step) ?? returnOptions({ action, sel }, step) ?? groupOptions({ action, sel }, step);
  if (paired) return { choices: paired, canSkip: !step?.required };
  const listed: string[][] | undefined = action.requirement?.legalTargetSelections ?? pairedTargets(action.requirement);
  if (step?.role !== "target" || step.mode || !Array.isArray(listed) || !listed.length) return null;
  const chosen = sel.targets;
  const fits = listed.filter((s) => chosen.every((id, k) => s[k] === id));
  const next = new Set(fits.filter((s) => s.length > chosen.length).map((s) => s[chosen.length]));
  return { choices: step.choices.filter((c) => next.has(c.id)), canSkip: fits.some((s) => s.length === chosen.length) };
}

/** Places every listed object can go, or null for none listed. */
function sharedPlaces(perTarget: Record<string, Choice[]>, ids: string[]) {
  return ids.reduce<Set<string> | null>((acc, id) => {
    const own = new Set(perTarget[id].map((d) => d.id));
    return acc ? new Set([...acc].filter((d) => own.has(d))) : own;
  }, null);
}

/**
 * A step's choices that go with the places of the targets chosen so far, where the server lists each target's
 * places: where moving targets can all go (#478), or the battlefield all targets must share (灼热焦土). A target
 * must still share a place with the earlier ones, and the place chosen must suit them all. Where the server names the one
 * target that moves (升龙踢 stuns the other), only that one counts. Targets that each go their own way (虚空来袭) share
 * nothing: a move takes the places of the unit chosen right before it.
 */
export function placeFiltered(pick: Chosen, step: ActionStep | undefined, choices: Choice[]): Choice[] {
  const { action, sel } = chosenFor(pick, step);
  if (step?.role === "move") {
    const own: Choice[] | undefined = action.requirement?.movementDestinationChoicesByTargetObjectId?.[sel.targets.at(-1) ?? ""];
    return own ? choices.filter((c) => own.some((d) => d.id === c.id)) : choices;
  }
  const perTarget: Record<string, Choice[]> | null = action.requirement?.destinationChoicesByTargetObjectId ?? null;
  if (!perTarget || (step?.role !== "target" && step?.role !== "destination")) return choices;
  const only: number | null = action.requirement?.movementTargetIndex ?? null;
  const counts = (index: number) => only === null || index === only;
  const placed = sel.targets.filter((id, i) => counts(i) && perTarget[id]);
  if (step.role === "destination") {
    const shared = sharedPlaces(perTarget, placed);
    return shared ? choices.filter((c) => shared.has(c.id)) : choices;
  }
  if (!counts(sel.targets.length)) return choices;
  return choices.filter((c) => !perTarget[c.id] || (sharedPlaces(perTarget, [...placed, c.id])?.size ?? 0) > 0);
}

/**
 * What a card dropped on the table answers right away: the first step, or the one that may come before it. `ids` run
 * from the top down, so of units lying over each other the uppermost that can be chosen is taken. A unit it happens to
 * land on is not the card to show.
 */
export function droppedChoice(pick: Pick, ids: string[]): { step: ActionStep; choice: Choice } | undefined {
  const open = [pick.action.steps[pick.step], aheadStep(pick)].flatMap((step) =>
    step && step.role !== "show" ? placeFiltered(pick, step, targetOptions(pick, step)?.choices ?? step.choices).map((choice) => ({ step, choice })) : [],
  );
  for (const id of ids) {
    const hit = open.find(({ choice }) => choiceObjectIds(choice).includes(id));
    if (hit) return hit;
  }
  return undefined;
}

/** The scope the server gives a spell that names no targets, and that of one that looks through its player's own deck. */
const NO_TARGETS = ["BATTLEFIELD_UNIT", "FRIENDLY_MAIN_DECK_CARD"];

/**
 * Whether a card takes targets by its text. How many it can take now does not say: of any number (禁军之墙) that is none
 * once there is no unit to take. A spell of two effects asks for the targets of each.
 */
function takesTargets({ requirement: req = {}, modes }: ObjectAction) {
  if (Number(req.maxTargetCount) > 0) return true;
  return !modes && Boolean(req.targetGroupConstraint || (req.targetScope && !NO_TARGETS.includes(req.targetScope)));
}

/**
 * A spell that takes targets and finds none: no unit in play, or a 法盾 on each that there is no power for. The player
 * hears of it before the card goes, as 风箱炎息 would be spent on nothing. Until the card list is there, any card may be one.
 */
export const nothingToTake = ({ action }: Pick) =>
  takesTargets(action) && !action.steps.some((s) => s.role === "target") && (cardInfo(action.requirement?.cardNo)?.category.includes("法术") ?? true);

/**
 * Whether a play with every step answered still waits for the player: for a cost to choose, or for something to read
 * before it is sent. A legend it cannot do without is shown once, with what it takes and gives. After 亮出 it always
 * waits: 不亮出 pays in full for less, and a slip can be taken back there.
 */
export function needsConfirm(pick: Pick): boolean {
  const { steps, powerShortfall, variablePower, staysOff } = pick.action;
  return (
    nothingToTake(pick) ||
    Boolean(staysOff) ||
    steps.some((s) => s.role === "show") ||
    offeredCosts(pick).length > 0 ||
    boonSteppers(pick.action).length > 0 ||
    powerShortfall > 0 ||
    neededPower(pick) > 0 ||
    Boolean(variablePower || needsLegend(pick.action, pick.sel))
  );
}

/**
 * Passes over target steps that can take nothing, so the player is never left at a step with no choice and
 * no way on (风箱炎息 hits up to three units in one place: with one unit there, the second and third have
 * none). An optional step whose every choice is in another place than the targets taken is dead too
 * (灼热焦土 after the last unit of that battlefield, AUD-037). Once a target is left out every later one is too,
 * with its move: a later target would shift into the empty place in the ordered list and mean something else. So are the
 * targets a shown card gives when none is shown (战前仪式's runes). An echo has a list of its own, as has each effect of a
 * spell with two (炫音返场); the step that begins an echo asks nothing. Nor is there a place to choose for units to go to when
 * none was taken (顽皮触手, CN 355.13). With all answered, what was returned to pay may have to be chosen again.
 */
export function skipDeadTargets(pick: Pick): Pick {
  let p = pick;
  for (let step = p.action.steps[p.step]; step && ["target", "move", "repeat", "destination"].includes(step.role); step = p.action.steps[p.step]) {
    const { role, repeat, mode } = step;
    if (role === "repeat") {
      p = applyChoice(p, step, repeat!);
      continue;
    }
    if (role === "destination") {
      const { action, sel } = chosenFor(p, step);
      if (!action.requirement?.destinationChoicesByTargetObjectId || sel.targets.length) break;
      p = skipped(p, true);
      continue;
    }
    const leftOut = p.action.steps.slice(0, p.step).some((s, i) => typeof p.trail?.[i] !== "string" && (s.role === "show" ? !step.required : s.role === "target" && s.mode === mode && s.repeat === repeat));
    const options = targetOptions(p, step);
    const live = step.role === "target" ? placeFiltered(p, step, options?.choices ?? step.choices).filter((c) => !targetTaken(p, c.id)) : null;
    const dead = live !== null && live.length === 0 && (options ? options.canSkip : !step.required);
    if (!leftOut && !dead) break;
    p = skipped(p, true);
  }
  return p.step < p.action.steps.length ? p : returnedAnew(p);
}

/**
 * The pick with the unit to return asked for again, last, once it may not be that one: an echo taken on since aims at it, or
 * one given up leaves another unit free.
 */
function returnedAnew(pick: Pick): Pick {
  const { action, trail = [] } = pick;
  const k = action.steps.findIndex((s, i) => returnOptions(pick, s)?.every((c) => c.id !== trail[i]));
  return k < 0 ? pick : askedLast(pick, k);
}

/** The pick with the cost of step `k` taken back alone, to be asked for again after all the targets. */
function askedLast(pick: Pick, k: number): Pick {
  const { action, sel, trail = [] } = pick;
  const others = <T,>(list: T[]) => list.filter((_, i) => i !== k);
  const p = withCosts(pick, sel.optionalCosts.filter((c) => c !== trail[k]));
  return { ...p, action: { ...action, steps: [...others(action.steps), action.steps[k]] }, step: pick.step - 1, trail: others(trail) };
}

/**
 * The pick as it stood when the echo of step `k` had its effect and nothing more, or had yet to get one when that is step
 * `k`. The effects settled before stay as they are: asked for anew, an echo may have others left to take by now, with one
 * before it given up and paid for again. Those after it ask again, as does what was asked for after an echo (see
 * `returnedAnew`).
 */
function echoBegun(pick: Pick, k: number): Pick {
  const { action, sel, trail = [] } = pick;
  const { role, repeat } = action.steps[k];
  const settled = action.steps.slice(0, k).filter((s) => !repeat || s.repeat !== repeat || s.role === "repeat" || s.role === "effect");
  const later = action.steps.slice(k).filter((s) => s.role === "repeat" || !s.repeat).map((s) => (s.repeat ? repeatStep(s.repeat) : s));
  const unpaid = trail.filter((_, i) => i >= k && !action.steps[i].repeat);
  const earlier = Object.entries(sel.repeats!).filter(([id]) => id !== repeat && settled.some((s) => s.repeat === id));
  const p: Pick = {
    ...pick,
    action: { ...action, steps: [...settled, ...later] },
    sel: { ...sel, optionalCosts: sel.optionalCosts.filter((c) => !unpaid.includes(c)), repeats: Object.fromEntries(earlier) },
    step: settled.length,
    trail: trail.slice(0, settled.length),
  };
  if (!repeat) return p;
  return role === "effect" ? withSteps(p, [action.steps[k]]) : withPlay(p, repeat!, playOf(action, sel.repeats![repeat!].play));
}

/**
 * The pick as it stood before step `k` was answered: that answer and every later one are taken back. The
 * selection is rebuilt from the start, so costs and quotes that depended on the old targets go too, and what was
 * answered ahead of its turn waits for it again. An echo's own answers leave what is paid as it is, but for what a unit
 * no longer aimed at took off, and so does the unit returned for 时光交错: no target goes by it, while an echo taken on since
 * may have left more of them to choose from.
 */
export function rewind(pick: Pick, k: number): Pick {
  const { action, trail = [] } = pick;
  const { role, repeat } = action.steps[k];
  if (role === "repeat") return toggleCost(pick, repeat!);
  if (returnOptions(pick, action.steps[k])) return askedLast(pick, k);
  const own = action.steps.filter((s) => !s.repeat);
  const fresh = { ...action, steps: [...own.slice(0, k), ...inTurn(own.slice(k))] };
  let p: Pick = action.steps.slice(0, k + 1).some((s) => s.repeat) ? echoBegun(pick, k) : { action: fresh, sel: initialSelection(fresh), step: 0, group: pick.group, trail: [] };
  for (const id of trail.slice(p.step, k)) p = typeof id === "string" ? applyChoice(p, p.action.steps[p.step], id) : skipped(p, id === false);
  const paid = namesCost(action) && pick.step >= action.steps.length;
  return { ...withoutLostCuts(p), before: paid ? { ...pick, before: undefined } : pick.before };
}

/** The player declares the play only to turn its cost down (REFUSE_PLAY_PAYMENT): nothing is paid. */
export const refusesCost = (pick: Pick) => pick.action.cmdType === "REFUSE_PLAY_PAYMENT";

/**
 * Power the play needs from recycles, as far as known: the last quote's figure, else the printed shortfall less a
 * targeted reduction taken in power, plus 急速.
 */
export function neededPower(pick: Pick) {
  if (refusesCost(pick)) return 0;
  return pick.powerNeed ?? Math.max(0, pick.action.powerShortfall - powerCut(pick.sel.optionalCosts)) + hastePower(pick);
}

/** All the price goes by once the targets are chosen: the extra costs and runes, the legend's payment, and what the echoes do. */
const payments = (sel: Selection) => [...sel.optionalCosts, ...(sel.legend ?? []), ...Object.entries(sel.repeats ?? {}).map((r) => JSON.stringify(r))];
const sameCosts = (a: string[], b: string[]) => a.length === b.length && a.every((c) => b.includes(c));

/**
 * The requirement can only give the lowest price, which may hang on the targets, or take an extra cost that is still
 * the player's to choose: 粗鲁的海盗 is listed at 4 and costs 6 unless a card is discarded.
 */
function lowestPriceOnly({ action }: Pick) {
  const { targetDependentCosts, manaCost = 0, minimumManaCost = manaCost, printedPowerCost = 0 } = action.requirement ?? {};
  return Boolean(targetDependentCosts) || (action.optionalCosts.length > 0 && (minimumManaCost < manaCost || action.powerShortfall < printedPowerCost));
}

/** The play is paid the way it was offered, and by the printed cost that is enough. */
const paidAsOffered = (pick: Pick) =>
  sameCosts(payments(pick.sel), payments(initialSelection(pick.action))) && providedPower(pick, pick.sel.optionalCosts) >= neededPower(pick);

/**
 * The bar needs a quote it does not have: the last one was for other costs than the ones now chosen (AUD-005). It waits
 * until every step is answered, an echo's too. Before the first, the printed cost does for a card that targets nothing
 * (法盾 adds to it) and is paid as offered, unless it is only the lowest there is. Anything else is the server's to say:
 * 海妖猎手, for one, costs less power for every boon spent. Only a card being played has a quote; an ability's costs are
 * all in its requirement. A refusal goes by the same quote, always: it needs a price other than nothing.
 */
export function quoteStale(pick: Pick) {
  if ((pick.action.cmdType !== "PLAY_CARD" && !refusesCost(pick)) || pick.step < pick.action.steps.length) return false;
  if (refusesCost(pick)) return !pick.quotedCosts || !sameCosts(payments(pick.sel), pick.quotedCosts);
  if (pick.powerNeed == null) return lowestPriceOnly(pick) || chosenTargets(pick.sel).size > 0 || !paidAsOffered(pick);
  return !pick.quotedCosts || !sameCosts(payments(pick.sel), pick.quotedCosts);
}

/**
 * A plain play — no target, no chosen place, no power, nothing picked beyond the preset rune taps nor left to pick —
 * costs what its requirement already says, so it goes straight to the server instead of waiting on a quote first.
 * Targets (法盾), places and extra costs still get quoted.
 */
export function plainPlay({ action, sel }: Pick) {
  const { targetDependentCosts, costsByChoice } = action.requirement ?? {};
  const chosen = sel.targets.length || sel.modeTargets || sel.destination || sel.legend || !sameCosts(sel.optionalCosts, action.presetCosts);
  return !chosen && !action.optionalCosts.length && !action.powerShortfall && !action.variablePower && !targetDependentCosts && !costsByChoice;
}

type QuotedCost = NonNullable<PlayCostQuote["cost"]>;
const FREE = "免费";
const sum = (ns: number[]) => ns.reduce((a, n) => a + n, 0);

/** The colors a card may be paid in where it has more than one. Those of an ability are each a part of their own. */
const eitherColor = (action: ObjectAction): string[] => action.requirement?.printedPowerTraits ?? [];
/** The amounts a choice names per color: "PRINTED_POWER:blue:1,red:1". */
const amountsOf = (id = "") => Object.fromEntries([...id.matchAll(/(\w+):(\d+)/g)].map(([, trait, n]) => [trait, Number(n)]));

/** Colored power, and the colors that pay it. */
type Part = { colors: string[]; power: number };

/** The colored power in a quoted cost, each color a part of its own. */
const asSplit = (cost: QuotedCost): Part[] => Object.entries(cost.powerByTrait ?? {}).flatMap(([t, power]) => (power > 0 ? [{ colors: [t], power }] : []));

/**
 * How much of a quoted cost is sure to be of one of the card's colors: what the player named it for, less what a reduction
 * may take off just there (实干研究员), and what an extra cost asks for in that color by its own words, as 辛德拉's echo
 * takes purple.
 */
function surePower({ action, sel }: Pick, cost: QuotedCost, trait: string) {
  const chosen = action.optionalCosts.filter((c) => sel.optionalCosts.includes(c.id));
  const ids = (prefix: string) => chosen.map((c) => c.id).filter((id) => id.startsWith(prefix));
  const cuts = ids(SPELL_POWER_REDUCTION).length ? ids(SPELL_POWER_REDUCTION) : (cost.spellPowerReductionChoices ?? []).map((c) => c.id);
  const amount = (id = "") => amountsOf(id)[trait] ?? 0;
  const named = Math.max(0, amount(ids(PRINTED_POWER)[0]) - Math.max(0, ...cuts.map(amount)));
  const worded = chosen
    .filter((c) => !c.id.startsWith(PRINTED_POWER) && !c.id.startsWith(SPELL_POWER_REDUCTION))
    .flatMap((c) => [...c.label.matchAll(new RegExp(`(减少 )?(\\d+) ${traitColor(trait)}符能`, "g"))])
    .map(([, less, n]) => (less ? -n : Number(n)));
  return Math.min(cost.powerByTrait?.[trait] ?? 0, named + Math.max(0, sum(worded)));
}

/**
 * The colored power in a quoted cost by what can pay it. A quote settles on one color for every part that takes either
 * color of a card of two; those are one part here, after the ones that are sure to be of one color.
 */
function coloredParts(pick: Pick, cost: QuotedCost): Part[] {
  const either = eitherColor(pick.action);
  const sure = asSplit(cost).map(({ colors: [t], power }) => ({ colors: [t], power: either.includes(t) ? surePower(pick, cost, t) : power }));
  const open = sum(asSplit(cost).map((n) => n.power)) - sum(sure.map((n) => n.power));
  return [...sure, { colors: either, power: open }].filter((n) => n.power > 0);
}

/**
 * The power a quoted cost lacks in a pool, counted as the server does: power of any color pays a color too, another
 * color does not. `colored` is the part only `colors` can make up, `all` the whole of it.
 */
function powerLack(cost: QuotedCost, parts: Part[], pool = cost.availablePowerByTrait ?? {}) {
  const left = { ...pool };
  const short = parts.flatMap(({ colors, power }) => {
    let lack = power;
    for (const t of colors) {
      const paid = Math.min(lack, left[t] ?? 0);
      left[t] = (left[t] ?? 0) - paid;
      lack -= paid;
    }
    return lack > 0 ? [{ colors, lack }] : [];
  });
  const rainbow = cost.availableRainbowPower ?? 0;
  const colored = Math.max(0, sum(short.map((n) => n.lack)) - rainbow);
  const rest = (cost.genericPower ?? 0) + sum(parts.map((n) => n.power)) - rainbow - sum(Object.values(pool));
  return { colors: colorsOf(short), colored, all: Math.max(colored, rest) };
}

const colorsOf = (parts: { colors: string[] }[]) => [...new Set(parts.flatMap((n) => n.colors))];

/**
 * The colors a rune may have to help with the quoted power; none when any will do. Next to a tax of any color every
 * rune helps, until only the play's own color is missing.
 */
function quotedTraits(pick: Pick, cost: QuotedCost, missing: number) {
  const parts = coloredParts(pick, cost);
  const { colors, colored } = powerLack(cost, parts);
  if (missing > 0 && colored >= missing) return colors;
  if (cost.genericPower) return [];
  // The two colors together would do, so what is missing is a part with a color of its own that no words tell.
  if (missing > 0) return powerLack(cost, asSplit(cost)).colors;
  return parts.length ? colorsOf(parts) : eitherColor(pick.action);
}

/**
 * The chosen costs without the recycles that bring the quoted cost no closer to being paid: the player's own first, then
 * the newest.
 */
function withoutSpareRunes(pick: Pick, cost: QuotedCost, parts: Part[]) {
  const byChoice: PowerByChoice = pick.action.requirement?.paymentResourcePowerByChoice ?? {};
  const lack = (pool: Record<string, number>) => Math.max(0, powerLack(cost, parts, pool).all);
  let [pool, costs] = [cost.availablePowerByTrait ?? {}, pick.sel.optionalCosts];
  const own = pick.ownRunes ?? [];
  const runes = costs.filter(isRecycle).reverse();
  for (const id of [...runes.filter((c) => own.includes(c)), ...runes.filter((c) => !own.includes(c))]) {
    const { power = 0, trait = "" } = byChoice[id] ?? {};
    const without = { ...pool, [trait]: (pool[trait] ?? 0) - power };
    if (power > 0 && lack(without) <= lack(pool)) [pool, costs] = [without, costs.filter((c) => c !== id)];
  }
  return costs;
}

/**
 * The recycles that may be spare though the quoted split of the cost uses them, newest first: a card of two colors with
 * something on top does not say which parts take either color, and there is power left over once all is paid.
 */
function unclearRunes({ action, sel, ownRunes = [] }: Pick, cost: QuotedCost) {
  if (eitherColor(action).length < 2 || sel.optionalCosts.every(isRune)) return [];
  const pool = (cost.availableRainbowPower ?? 0) + sum(Object.values(cost.availablePowerByTrait ?? {}));
  const left = pool - (cost.genericPower ?? 0) - sum(Object.values(cost.powerByTrait ?? {})) - anyPowerFrom(action.requirement, ownRunes);
  return left > 0 ? sel.optionalCosts.filter((c) => isRecycle(c) && !ownRunes.includes(c)).reverse() : [];
}

/** The pick without the first rune in doubt, to ask the price of; null when there is none. */
export const withoutDoubtful = (pick: Pick): Pick | null =>
  pick.doubtful?.length ? withCosts(pick, pick.sel.optionalCosts.filter((c) => c !== pick.doubtful![0])) : null;

/** A quoted cost in words, as the title gives it. */
export function costInWords(cost: Partial<QuotedCost>, nothing = FREE) {
  const parts = [
    [cost.mana, "法力"],
    ...Object.entries(cost.powerByTrait ?? {}).map(([t, n]) => [n, `${traitColor(t)}符能`]),
    [cost.genericPower, "符能"],
    [cost.experience, "经验"],
  ];
  return parts.flatMap(([n, unit]) => (n ? [`${n} ${unit}`] : [])).join(" + ") || nothing;
}

/**
 * The pick with the server's quote for its current costs: the power still missing on top of what the chosen recycles
 * give, the colors it may have, what else is missing, and the whole cost for the title (AUD-040). `reason` is the
 * server's for a quote that cannot be paid; it is shown when nothing is known to be missing.
 */
export function withQuote(pick: Pick, quote: PlayCostQuote | null, reason?: string): Pick {
  const { optionalCosts: costs } = pick.sel;
  const { requirement, taps } = pick.action;
  const quotedCosts = payments(pick.sel);
  const cost = quote?.isValid ? quote.cost : undefined;
  if (refusesCost(pick)) return { ...pick, quotedCosts, nothingToRefuse: cost && !cost.mana && !cost.genericPower && !sum(Object.values(cost.powerByTrait ?? {})) };
  if (!cost) return { ...pick, powerNeed: anyPowerFrom(requirement, costs), quotedCosts, powerTraits: [], lacks: [], refused: reason, costText: undefined };
  const missingPower = quote!.canPay ? 0 : cost.missingPower;
  // After an extra cost or a reduction changed (回响 left out again), runes that no longer help stay on the table. One too
  // many that the player picked is theirs to put back, and does not make the need any bigger. Only the printed cost alone
  // is sure to take either color; with anything on top it is left as the quote splits it.
  const needed = withoutSpareRunes(pick, cost, costs.every(isRune) ? coloredParts(pick, cost) : asSplit(cost));
  // Of runes picked by hand, those beyond the need are the player's own, as is one of a color the cost does not take. One
  // taken by itself that is spare too was for a price that has changed meanwhile.
  const paying = pick.handPicked ? withoutSpareRunes(pick, cost, coloredParts(pick, cost)) : needed;
  const own = pick.handPicked ? pick.handPicked.filter((c) => !paying.includes(c)) : (pick.ownRunes ?? []);
  const wanted = costs.filter((c) => paying.includes(c) || own.includes(c));
  const kept = wanted.length === costs.length ? costs : wanted;
  // The mana is quoted without the runes left to tap when they do not cover it.
  const missingMana = cost.missingMana - taps.filter((t) => !costs.includes(t)).length;
  const lacks = quote!.canPay ? [] : [missingMana > 0 ? `${missingMana} 点法力` : "", cost.missingExperience > 0 ? `${cost.missingExperience} 点经验` : ""].filter(Boolean);
  return {
    ...pick,
    sel: kept === costs ? pick.sel : { ...pick.sel, optionalCosts: kept },
    powerNeed: anyPowerFrom(requirement, missingPower ? kept : needed) + missingPower,
    quotedCosts,
    ownRunes: own,
    doubtful: quote!.canPay && !pick.handPicked ? unclearRunes(pick, cost) : [],
    powerTraits: quotedTraits(pick, cost, missingPower),
    lacks,
    refused: missingPower || lacks.length ? undefined : reason,
    costText: costInWords(cost),
  };
}

/**
 * The pick with more runes recycled for the power of the card's own colors that a quote finds missing; null when none is, or
 * no rune gives any. What the targets add (法盾) takes any color, and is left out.
 */
export function withOwnPower(pick: Pick, quote: PlayCostQuote | null): Pick | null {
  const cost = quote?.isValid ? quote.cost : undefined;
  if (!cost) return null;
  const { requirement } = pick.action;
  const { colors, colored } = powerLack(cost, coloredParts(pick, cost));
  const costs = pick.sel.optionalCosts;
  const more: string[] = [];
  for (const id of recyclesByLoss(pick.action)) {
    if (powerFrom(requirement, more, colors) >= colored) break;
    if (!costs.includes(id) && powerFrom(requirement, [id], colors) > 0) more.push(id);
  }
  return more.length ? withCosts(pick, [...costs, ...more]) : null;
}

/**
 * An ability or an assembly with its price for the targets and payment chosen, its missing power recycled from runes unless
 * the player is picking those. With a step taken back and the same chosen again, it is paid for as it was before, the
 * runes picked included. The price of a play is the server's to say, so that only gets the costs its targets ask for.
 */
export function priced(pick: Pick): Pick {
  const { action, before, trail = [] } = pick;
  if (pick.step < action.steps.length) return pick;
  if (!namesCost(action)) {
    const due = targetCosts(pick).filter((c) => !pick.sel.optionalCosts.includes(c));
    return due.length ? { ...pick, sel: { ...pick.sel, optionalCosts: [...due, ...pick.sel.optionalCosts] } } : pick;
  }
  if (before && trail.join() === before.trail?.join()) return priced({ ...pick, sel: before.sel, handPicked: before.handPicked, ownRunes: before.ownRunes, before: undefined });
  const sel = pick.handPicked ? pick.sel : ownPayment(action, pick.sel);
  const { mana, experience, power, pool } = ownCost(action, sel);
  const cost: QuotedCost = {
    mana,
    experience,
    powerByTrait: power.byTrait,
    genericPower: power.generic,
    availablePowerByTrait: pool.byTrait,
    availableRainbowPower: pool.rainbow,
    // It is only offered while its mana and experience can be paid.
    missingMana: 0,
    missingExperience: 0,
    missingPower: 0,
  };
  cost.missingPower = Math.max(0, powerLack(cost, asSplit(cost)).all);
  return withQuote({ ...pick, sel }, { isValid: true, canPay: !cost.missingPower, message: "", cost });
}

/** The pick with its chosen option paid for from runes where the pool is short (待命). An ability or an assembly has its runes by now. */
export function withOptionPayment(pick: Pick, pool: RunePool): Pick {
  const { action, sel } = pick;
  if (namesCost(action)) return pick;
  const option = [...action.requiredCosts, ...sel.optionalCosts].find((c) => !isTap(c) && !isRecycle(c));
  const cost = action.requirement?.costsByChoice?.[option ?? ""];
  if (!cost) return pick;
  const taps = action.taps.slice(0, Math.max(0, Number(cost.mana ?? 0) - (pool.mana ?? 0)));
  const recycles = recyclesByLoss(action).slice(0, Math.max(0, Number(cost.power ?? 0) - (pool.power ?? 0)));
  return withCosts(pick, [...sel.optionalCosts, ...taps, ...recycles]);
}

/** The payment as it goes to the server: with the runes the quote added, those recycled while ready tapped first. */
export const asPaid = ({ action, sel, addedTaps = [] }: Pick) => tapBeforeRecycle(action, { ...sel, optionalCosts: [...addedTaps, ...sel.optionalCosts] });

/** The power is not all there: the pool and the runes chosen do not cover it, as far as known. */
export const lacksPower = (pick: Pick) => providedPower(pick, pick.sel.optionalCosts) < neededPower(pick);

/**
 * What the bar says about paying: what is still missing and whether runes can cover it, or which of them pay.
 * `short` holds the play back. With a new quote on its way the last figures stay up, so the bar does not jump, but
 * hold nothing back: confirming asks again anyway.
 */
export function paymentLine(pick: Pick): { text: string; short: boolean } | null {
  const short = !quoteStale(pick);
  if (refusesCost(pick)) return short && pick.nothingToRefuse ? { text: "现在不用付费，不能拒付", short } : null;
  if (!short && pick.powerNeed == null && lowestPriceOnly(pick)) return null;
  if (pick.refused) return { text: pick.refused, short };
  const lacks = pick.lacks ?? [];
  const costs = pick.sel.optionalCosts;
  const need = neededPower(pick);
  const have = providedPower(pick, costs);
  const color = neededPowerColor(pick);
  const runes = payingRecycles(pick).map((c) => c.id);
  const missing = Math.max(0, need - have);
  if (!missing) return lacks.length ? { text: `还差 ${lacks.join("、")}`, short } : need > 0 ? { text: `需回收符文支付 ${need} ${color}符能 · 已选 ${have}`, short: false } : null;
  const covered = providedPower(pick, [...new Set([...costs, ...runes])]) >= need;
  const how = covered ? "勾选要回收的符文" : runes.length ? `可回收的${color}符文不够` : `没有可回收的${color}符文`;
  return { text: `还差 ${[...lacks, `${missing} 点${color}符能`].join("、")}，${how}`, short };
}

/** The bar's cost line: the quote's whole cost once there is one, else the printed cost at the chosen place. */
export function pickDetail(pick: Pick) {
  let detail = detailAt(pick.action, pick.sel.destination);
  // The legend's mana stands in for some of the automatic taps.
  if (detail && pick.sel.legend) {
    const taps = pick.sel.optionalCosts.filter(isTap).length;
    detail = [...detail.split(" · ").filter((p) => !p.startsWith("自动横置")), ...(taps ? [`自动横置 ${taps} 枚符文`] : [])].join(" · ");
  }
  if (!pick.costText) return detail;
  // The printed figure and its automatic taps give way to what was counted; a card or unit taken by itself stays named.
  const taken = (detail ?? "").split(" · ").filter((p) => !p.startsWith("自动横置"));
  if (!taken[0]?.startsWith("需")) taken.shift();
  // An ability's text names its cost: only what a target adds to it is news (法盾).
  const said = isAbility(pick.action) && (pick.costText === FREE || saysCost(pick.action.label, pick.costText));
  return [...(said ? [] : [pick.costText]), ...taken].join(" · ") || undefined;
}

/**
 * The same action offered again by a new prompt while a rewind was asked for, refused or withdrawn: the
 * player's unsent choices carry over and the cost is asked again (AUD-046). Anything else starts over.
 */
export function carryPick(pick: Pick | null, actions: Map<string, ObjectAction[]>): Pick | null {
  if (!pick) return null;
  const offer = ({ promptId: _p, repeatPlays, ...a }: ObjectAction) =>
    JSON.stringify({ ...a, steps: inTurn(a.steps.filter((s) => !s.repeat)), repeatPlays: repeatPlays?.map(({ promptId: _q, ...b }) => b) });
  const same = (actions.get(pick.action.sourceObjectId) ?? []).find((a) => a.key === pick.action.key && offer(a) === offer(pick.action));
  return same ? { ...pick, action: { ...same, steps: pick.action.steps }, quotedCosts: pick.powerNeed != null ? undefined : pick.quotedCosts } : null;
}

export function providedPower(pick: Pick, chosen: string[]) {
  return pick.powerNeed != null ? anyPowerFrom(pick.action.requirement, chosen) : powerFrom(pick.action.requirement, chosen);
}

/** The color the missing power must have ("红色"), or empty when any color will do. */
export function neededPowerColor(pick: Pick) {
  return powerTraitLabel(pick.powerNeed != null ? (pick.powerTraits ?? []) : printedTraits(pick.action.requirement));
}

/**
 * Runes whose recycling helps pay: those of the colors the quote, or before one the printed cost, takes (an orange
 * rune cannot pay a red cost, so it is not offered). One already chosen stays listed so it can be undone.
 */
export function payingRecycles(pick: Pick): Choice[] {
  // Runes recycled for the legend pay the legend, not the play.
  const recycles = pick.action.recycles.filter((c) => !pick.sel.legend?.includes(c.id));
  const traits = pick.powerNeed != null ? (pick.powerTraits ?? []) : undefined;
  return recycles.filter((c) => pick.sel.optionalCosts.includes(c.id) || powerFrom(pick.action.requirement, [c.id], traits) > 0);
}

/** The legend payments to choose from. They pay mana, and an assembly may come to none on the unit chosen (海克斯科技护手). */
export const legendsOffered = ({ action, sel }: Pick) => (isAssembly(action) && !ownCost(action, sel).mana ? [] : action.legends);

/** The legend payment chosen, if any. */
export function chosenLegend(pick: Pick) {
  const id = pick.sel.legend?.[pick.sel.legend.length - 1];
  return pick.action.legends.find((l) => l.id === id);
}

/** Chooses a legend payment, or none for the ordinary taps. */
export function chooseLegend(pick: Pick, id: string | null): Pick {
  const { action } = pick;
  const pay = action.legends.find((l) => l.id === id);
  // The legend may need the very rune recycled for an ability or an assembly by itself, so that one is chosen after the
  // legend's. One the player took instead stays.
  const unpaid = { ...pick.sel, optionalCosts: pick.sel.optionalCosts.filter((c) => !isRecycle(c)) };
  const byItself = namesCost(action) ? ownPayment(action, unpaid).optionalCosts.filter(isRecycle) : [];
  const spare = (c: string) => byItself.includes(c) && !pick.ownRunes?.includes(c);
  const sel = { ...pick.sel, optionalCosts: pick.sel.optionalCosts.filter((c) => !spare(c)) };
  const legend = pay && legendRunes(action, sel, pay, pick.ownRunes);
  const next = { ...pick, handPicked: undefined, ownRunes: pick.ownRunes?.filter((c) => !legend?.includes(c)), sel: withLegend(action, sel, legend) };
  // A play makes up for a rune he took from it with another, and takes one again when he is left out.
  return namesCost(action) ? priced(next) : withCosts(next, fitRecycles(next, next.sel.optionalCosts, neededPower(pick)));
}

/** The runes the player may pick for a legend payment that takes any runes; none for one that names its colors. */
export function legendRuneChoices(pick: Pick): Choice[] {
  return chosenLegend(pick)?.runeCount ? pick.action.recycles.filter((c) => !pick.sel.optionalCosts.includes(c.id)) : [];
}

/** Picks or drops a rune for the legend; past the count it takes, the first one picked gives way. */
export function toggleLegendRune(pick: Pick, id: string): Pick {
  const pay = chosenLegend(pick);
  if (!pay?.runeCount) return pick;
  const runes = (pick.sel.legend ?? []).filter((c) => c !== pay.id);
  const next = runes.includes(id) ? runes.filter((c) => c !== id) : [...runes, id].slice(-pay.runeCount);
  return priced({ ...pick, handPicked: undefined, sel: withLegend(pick.action, pick.sel, [...next, pay.id]) });
}

/** The legend side of the payment is settled: none needed and none chosen, or one chosen with all its runes. */
export function legendReady(pick: Pick) {
  const pay = chosenLegend(pick);
  if (!pay) return !needsLegend(pick.action, pick.sel);
  return (pick.sel.legend?.length ?? 1) - 1 >= pay.runeCount + sum(Object.values(pay.runesByTrait));
}
